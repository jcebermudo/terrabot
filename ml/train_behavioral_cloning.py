"""Train Terrabot's movement policy by copying recorded human play (behavioral cloning).

Usage:
    python train_behavioral_cloning.py --recordings <folder of recorded .jsonl.gz fights>

The idea
    The mod records boss fights played by a human. Every 3 game ticks (1/20 s) it saves one step: an observation
    of the game (the player, the boss and its projectiles, the terrain around the player) and which of 9 moves the
    human was pressing (Idle, Left, Right, Jump, Left + Jump, ...). Aiming and attacking are automatic, so the human
    only moves. This script trains a network to look at an observation and predict the human's move, which makes
    it a 9-way classification problem.

What main() does, in order
    1. Load the fights and keep the steps worth copying.
    2. Split whole fights into train, validation and test.
    3. Turn every observation into arrays of numbers (policy.ObservationEncoder).
    4. Train the network (policy.TerrabotPolicy) and save the epoch that does best on validation.

Output
    checkpoints/behavioral_cloning.pt        the best epoch; AI play in the mod loads this file
    checkpoints/behavioral_cloning_last.pt   the final epoch

Three training choices
    A human's move at one step is almost always their move at the step before, so a network can score well by
    repeating the last move, and in game it then never starts moving from a standstill. Two settings work
    against that:
    - Steps where the human changed move count 5 times as much in the loss (--change-weight). Accuracy on those
      steps is printed as change_acc, and it is the number to watch.
    - The player's own velocity and jump state are hidden on half the training steps (--motion-dropout), so the
      network has to read the boss, projectiles and terrain.
    Every training step is also added flipped left to right (--no-mirror turns it off). Terraria plays the same
    both ways, so this doubles the data.

policy.py holds everything shared with AI play: reading recordings, the encoder and the network.
"""
from __future__ import annotations

import argparse
import dataclasses
import hashlib
from collections import Counter
from itertools import chain
from pathlib import Path

import numpy as np
import torch
from torch.nn import functional as F

from policy import (ACTION_LABELS, MIRROR_ACTION, SELF_MOTION_FIELDS, Episode, ObservationEncoder, TerrabotPolicy,
                    batch_samples, mirror_observation, read_recordings)

# A run only mixes fights recorded with the same file format, mod version, world and auto-combat setting
# (notes/DATA_PIPELINE.md §5).
SETUP_KEYS = ("schema_version", "mod_version", "world_id", "auto_combat")


def main():
    args = parse_args()
    np.random.seed(args.seed)
    torch.manual_seed(args.seed)
    device = torch.device(("cuda" if torch.cuda.is_available() else "cpu") if args.device == "auto" else args.device)
    if device.type == "cpu":
        torch.set_num_threads(max(1, args.cpu_threads))

    # 1. Load.
    fights = load_fights(args.recordings, args.boss, args.keep_zenith)

    # 2. Split.
    train_fights, val_fights = split_fights(fights, args.validation_fraction)

    # 3. Encode.
    encoder = fit_encoder(train_fights, args.mirror)
    train_samples = encode(train_fights, encoder, mirror=args.mirror)
    val_samples = encode(val_fights, encoder)
    for fight in fights + train_fights + val_fights:
        fight.steps = []  # the raw recordings are large; only the encoded arrays are needed from here on

    # 4. Train.
    model_config = {  # sized to the encoder's output; saved so AI play can rebuild the same network
        "fixed_dim": len(encoder.fixed_mean),
        "entity_numeric_dim": 2 * len(encoder.entity_numeric_keys),  # each number plus a "was present" flag
        "category_sizes": {key: len(labels) + 1 for key, labels in encoder.entity_category_values.items()},  # +1: ID 0 = unknown
        "actions": len(ACTION_LABELS),
    }
    model = TerrabotPolicy(**model_config).to(device)
    optimizer = torch.optim.AdamW(model.parameters(), lr=args.learning_rate, weight_decay=1e-4)
    own_motion_columns = [encoder.fixed_names.index(name) for name in SELF_MOTION_FIELDS if name in encoder.fixed_names]

    action_counts = Counter(sample["action"] for sample in train_samples)
    trained_on = {  # stored in the checkpoint as a record of this run
        "train_action_counts": {str(k): int(v) for k, v in action_counts.items()},
        "train_episode_ids": sorted({fight.metadata["episode_id"] for fight in train_fights}),
        "validation_episode_ids": sorted({fight.metadata["episode_id"] for fight in val_fights}),
        "bosses": sorted({fight.metadata["boss"] for fight in fights}),
        "mirrored": args.mirror,
        "change_weight": args.change_weight,
        "motion_dropout": args.motion_dropout,
    }
    print(f"train_steps={len(train_samples)} (mirrored copies included: {args.mirror}) "
          f"validation_steps={len(val_samples)} device={device}")
    print("train_action_counts=" + str({f"{i}:{label}": action_counts[i] for i, label in enumerate(ACTION_LABELS)}))
    if missing := [label for i, label in enumerate(ACTION_LABELS) if not action_counts[i]]:
        print("WARNING: no training examples for " + ", ".join(missing))
    print(f"changed_steps={sum(s['action_changed'] for s in train_samples)} weighted x{args.change_weight}; hiding "
          f"{[encoder.fixed_names[i] for i in own_motion_columns]} on {args.motion_dropout:.0%} of training steps")

    best_loss, best_epoch = float("inf"), 0
    for epoch in range(1, args.epochs + 1):
        train_loss, train_acc, train_change_acc = run_epoch(model, train_samples, args, device, own_motion_columns, optimizer)
        val_loss, val_acc, val_change_acc = run_epoch(model, val_samples, args, device, own_motion_columns)
        print(f"epoch={epoch:03d} train_loss={train_loss:.4f} train_acc={train_acc:.3f} train_change_acc={train_change_acc:.3f} "
              f"val_loss={val_loss:.4f} val_acc={val_acc:.3f} val_change_acc={val_change_acc:.3f}")
        if val_loss < best_loss:
            best_loss, best_epoch = val_loss, epoch
            save_checkpoint(args.output, model, encoder, model_config, epoch, val_loss, trained_on)

    last_path = args.output.with_name(f"{args.output.stem}_last{args.output.suffix or '.pt'}")
    save_checkpoint(last_path, model, encoder, model_config, args.epochs, val_loss, trained_on)
    print(f"best_checkpoint={args.output} best_epoch={best_epoch} best_validation_loss={best_loss:.4f}")
    print(f"last_checkpoint={last_path}")


def load_fights(root: Path, bosses: list[str] | None, keep_zenith: bool) -> list[Episode]:
    """Read every recording under root and keep the fights and steps worth copying.
    policy.read_recordings has already rejected broken files and dropped steps with NaN values."""
    fights, errors = read_recordings(root)
    for path, error in errors:
        print(f"SKIP {path}: {error}")
    if not fights:
        raise SystemExit(f"No valid completed v1.0 recordings found under {root}")
    fights_per_boss = Counter(fight.metadata["boss"] for fight in fights)
    print("fights_per_boss=" + str(dict(fights_per_boss.most_common())))

    if bosses:
        fights = [fight for fight in fights if fight.metadata["boss"] in bosses]
        if not fights:
            raise SystemExit(f"No fights against {', '.join(bosses)}; recorded bosses: {', '.join(sorted(fights_per_boss))}")
    if not keep_zenith:
        fights = drop_zenith_wins(fights)
    keep_human_steps(fights)
    fights = [fight for fight in fights if len(fight.steps) >= 2]
    if not fights:
        raise SystemExit("No recordings have enough human steps for a train/validation split")
    return keep_most_common_setup(fights)


def drop_zenith_wins(fights: list[Episode]) -> list[Episode]:
    """Drop fights where the Zenith was used. It is a very strong sword the loadout carries as a backup; fights won
    with it are short and have little dodging, and copying them teaches the policy to stand still.
    "zenith" matches the internal item name the recorder saves and the English name older recordings used."""
    kept = []
    for fight in fights:
        if any("zenith" in str(weapon).lower() for weapon in fight.summary.get("weapons_used", [])):
            print(f"SKIP {fight.path}: the backup Zenith was used (--keep-zenith keeps these)")
        else:
            kept.append(fight)
    return kept


def keep_human_steps(fights: list[Episode]) -> None:
    """Keep only steps where a human was moving. Steps the AI drove (during takeover) would teach the policy its
    own mistakes. Also drop steps after auto-combat (the mod's automatic aiming and attacking) was switched mid-fight,
    because the rest of that fight no longer matches the setting it was recorded with."""
    ai_steps = switched_steps = 0
    for fight in fights:
        human = [step for step in fight.steps if step.get("action_source") == "human"]
        setting = fight.metadata.get("auto_combat")
        kept = [step for step in human if step.get("auto_combat", setting) == setting]
        ai_steps += len(fight.steps) - len(human)
        switched_steps += len(human) - len(kept)
        fight.steps = kept
    if ai_steps:
        print(f"Dropped {ai_steps} non-human steps (action_source != 'human')")
    if switched_steps:
        print(f"Dropped {switched_steps} steps recorded after auto-combat was switched mid-fight")
    if bad_steps := sum(fight.bad_value_steps for fight in fights):
        print(f"Dropped {bad_steps} steps with NaN or infinite values")


def keep_most_common_setup(fights: list[Episode]) -> list[Episode]:
    """Keep the fights recorded with the most common setup (SETUP_KEYS) and report the rest."""
    setup_of = lambda fight: tuple(fight.metadata.get(key) for key in SETUP_KEYS)
    setup = Counter(map(setup_of, fights)).most_common(1)[0][0]
    for fight in fights:
        if setup_of(fight) != setup:
            print(f"SKIP {fight.path}: setup {dict(zip(SETUP_KEYS, setup_of(fight)))} differs from the run's")
    print("setup=" + str(dict(zip(SETUP_KEYS, setup))))
    return [fight for fight in fights if setup_of(fight) == setup]


def split_fights(fights: list[Episode], val_fraction: float) -> tuple[list[Episode], list[Episode]]:
    """Return (train fights, validation fights). Each fight goes to train (80%), validation (10%) or test (10%),
    picked by a hash of its ID, so a fight stays in the same split as more are recorded (notes/DATA_PIPELINE.md §5).
    Whole fights are split, never single steps: steps are 1/20 s apart, so validating on steps from a training
    fight would measure memory, not skill. Test fights are kept for a final check and not used here."""
    splits = {"train": [], "val": [], "test": []}
    for fight in fights:
        h = int(hashlib.sha256(fight.metadata["episode_id"].encode()).hexdigest(), 16) % 10
        splits["train" if h < 8 else "val" if h == 8 else "test"].append(fight)
    train, val = splits["train"], splits["val"]
    print(f"fights: {len(train)} train, {len(val)} validation, {len(splits['test'])} test (held out)")
    if not train:
        raise SystemExit(f"None of the {len(fights)} fights falls in the train split; record more fights")
    if val:
        return train, val

    # Too few fights for any to land in validation: hold out the end of each training fight instead.
    print("WARNING: no fight falls in the validation split yet; validation is the final segment of each "
          "training fight, so it measures memorizing those fights more than handling new ones.")
    cuts = [max(1, min(len(fight.steps) - 1, int(len(fight.steps) * (1.0 - val_fraction)))) for fight in train]
    return ([dataclasses.replace(fight, steps=fight.steps[:cut]) for fight, cut in zip(train, cuts)],
            [dataclasses.replace(fight, steps=fight.steps[cut:]) for fight, cut in zip(train, cuts)])


def fit_encoder(train_fights: list[Episode], mirror: bool) -> ObservationEncoder:
    """Learn how to turn observations into numbers: which fields and labels exist, and each number's average and
    spread. Only training fights are used, so a label seen only in validation maps to "unknown" rather than to an
    untrained embedding. With mirroring the averages include the flipped copies, so left-right fields such as
    velocity average to about 0."""
    observations = [step["observation"] for fight in train_fights for step in fight.steps]
    flipped = map(mirror_observation, observations) if mirror else []
    return ObservationEncoder.fit(observations, chain(observations, flipped))


def encode(fights: list[Episode], encoder: ObservationEncoder, mirror: bool = False) -> list[dict]:
    """One sample per step: the encoded observation, the human's move as "action" (the label to predict), and
    "action_changed" when that move differs from the step before. Changes (starting, stopping, turning, jumping)
    are about 1 step in 25 but are the decisions worth learning.
    With mirror, each step is followed by its flipped copy, with Left and Right swapped in the label."""
    samples = []
    for fight in fights:
        previous = None
        for step in fight.steps:
            observation, action = step["observation"], step["action_executed"]
            changed = previous is not None and action != previous
            previous = action
            samples.append({**encoder.encode(observation), "action": action, "action_changed": changed})
            if mirror:
                samples.append({**encoder.encode(mirror_observation(observation)),
                                "action": MIRROR_ACTION[action], "action_changed": changed})
    return samples


def run_epoch(model, samples, args, device, own_motion_columns, optimizer=None) -> tuple[float, float, float]:
    """One pass over samples, learning from them when given an optimizer and only measuring otherwise.
    Returns (loss, accuracy, change accuracy). Accuracy is the share of steps where the network's top move was
    the human's; change accuracy is the same over only the steps where the human changed move."""
    training = optimizer is not None
    model.train(training)
    order = np.random.permutation(len(samples)) if training else np.arange(len(samples))

    loss_sum = weight_sum = correct = change_correct = change_count = 0
    for start in range(0, len(order), args.batch_size):
        batch = [samples[i] for i in order[start:start + args.batch_size]]
        inputs, actions = batch_samples(batch, device)
        changed = torch.as_tensor([sample["action_changed"] for sample in batch], device=device)
        weights = 1.0 + (args.change_weight - 1.0) * changed.float()  # 1 for most steps, change_weight for changes
        if training and own_motion_columns and args.motion_dropout > 0:
            # Set the player's velocity and jump state to 0 (the training average) on some steps.
            hide = torch.rand(len(batch), 1, device=device) < args.motion_dropout
            fixed = inputs["fixed"]
            fixed[:, own_motion_columns] = fixed[:, own_motion_columns].masked_fill(hide, 0.0)

        with torch.set_grad_enabled(training):
            scores, _ = model(**inputs)  # a score per move; the second output (the critic) is for later PPO training
            losses = F.cross_entropy(scores, actions, reduction="none")  # low when the human's move scored highest
            loss = (losses * weights).sum() / weights.sum()
            if training:
                optimizer.zero_grad(set_to_none=True)
                loss.backward()
                torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
                optimizer.step()

        hits = scores.argmax(-1) == actions
        loss_sum += float((losses.detach() * weights).sum())
        weight_sum += float(weights.sum())
        correct += int(hits.sum())
        change_correct += int(hits[changed].sum())
        change_count += int(changed.sum())
    return loss_sum / max(weight_sum, 1e-9), correct / max(len(samples), 1), change_correct / max(change_count, 1)


def save_checkpoint(path: Path, model, encoder, model_config, epoch, val_loss, trained_on: dict) -> None:
    """Save everything ai_server.py needs to rebuild the policy, plus a record of what it was trained on."""
    path.parent.mkdir(parents=True, exist_ok=True)
    torch.save({
        "format": "terrabot_behavioral_cloning_v1",
        "training_stage": "behavioral_cloning",
        "value_head_trained": False,
        "epoch": epoch,
        "validation_loss": val_loss,
        "action_labels": list(ACTION_LABELS),
        "encoder": encoder.to_state(),
        "model_config": model_config,
        "model_state": model.state_dict(),
        **trained_on,
    }, path)


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Train Terrabot's 9-action movement policy from recorded fights.")
    parser.add_argument("--recordings", type=Path, required=True, help="TerrabotRecordings folder or a folder containing .jsonl.gz episodes")
    parser.add_argument("--boss", nargs="+", metavar="NAME",
                        help="train only on fights against these bosses, e.g. --boss plantera (default: every boss)")
    parser.add_argument("--keep-zenith", action="store_true",
                        help="keep fights where the loadout's backup Zenith was used (skipped by default)")
    parser.add_argument("--no-mirror", dest="mirror", action="store_false",
                        help="don't add left-right mirrored copies of the training steps")
    parser.add_argument("--output", type=Path,
                        help="where to save the best epoch (default: checkpoints/behavioral_cloning.pt, the model AI play "
                             "loads; with --boss, checkpoints/<boss>.pt so an experiment can't replace it)")
    parser.add_argument("--epochs", type=int, default=30)
    parser.add_argument("--batch-size", type=int, default=256)
    parser.add_argument("--learning-rate", type=float, default=3e-4)
    parser.add_argument("--validation-fraction", type=float, default=0.2,
                        help="share of each training fight held out, only when no fight falls in the validation split")
    parser.add_argument("--change-weight", type=float, default=5.0,
                        help="loss weight of steps where the human changed move (1 = no extra weight)")
    parser.add_argument("--motion-dropout", type=float, default=0.5,
                        help="share of training steps whose player velocity and jump state are hidden")
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--device", default="auto", help="auto, cpu, or a PyTorch device such as cuda")
    parser.add_argument("--cpu-threads", type=int, default=4, help="PyTorch CPU threads; keeps convolution training responsive on desktops")
    args = parser.parse_args()
    if args.epochs < 1 or args.batch_size < 1 or not 0.0 < args.validation_fraction < 1.0:
        parser.error("epochs/batch-size must be positive and validation-fraction must be between 0 and 1")
    if args.change_weight < 1.0 or not 0.0 <= args.motion_dropout <= 1.0:
        parser.error("change-weight must be at least 1 and motion-dropout between 0 and 1")
    if args.output is None:
        args.output = Path("checkpoints") / (f"{'+'.join(args.boss)}.pt" if args.boss else "behavioral_cloning.pt")
    return args


if __name__ == "__main__":
    main()
