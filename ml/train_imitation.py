"""Train Terrabot's movement policy by copying recorded human play (behavioral cloning).

Example:
    python train_imitation.py --recordings "C:/Users/me/Documents/My Games/Terraria/tModLoader/TerrabotRecordings"

What main() does, in order:
  1. Load fights   read the recordings, keep the chosen bosses (--boss), skip Zenith wins (--keep-zenith keeps
                   them), keep only human-driven steps recorded with the fight's auto-combat setting, keep fights
                   from one recording setup
  2. Split         put each fight in train / validation / test by a hash of its ID
  3. Encode        learn the ObservationEncoder from the data, then encode every step, plus a left-right mirrored
                   copy of every training step (--no-mirror turns it off); then drop the raw recordings
  4. Train         for each epoch, learn from the train steps and measure the validation steps;
                   save the epoch with the lowest validation loss, and the last epoch
"""
from __future__ import annotations

import argparse
import hashlib
from itertools import chain
from collections import Counter
from pathlib import Path

import numpy as np
import torch
from torch.nn import functional as F

from bc_model import ACTION_LABELS, MIRROR_ACTION, SELF_MOTION_FIELDS, Episode, mirror_observation, ObservationEncoder, TerrabotPolicy, batch_samples, read_recordings

# notes/DATA_PIPELINE.md §5: one training run only mixes fights recorded with the same setup.
SETUP_KEYS = ("schema_version", "mod_version", "world_id", "auto_combat")

Row = tuple[Episode, dict]  # one step and the fight it came from


# =====================================================================================================================
# 1. Load fights
# =====================================================================================================================

def load_fights(root: Path, bosses: list[str] | None, keep_zenith: bool) -> list[Episode]:
    """Read every recording under root and keep what behavioral cloning can learn from.
    bosses: only fights against these (episode_meta "boss", e.g. plantera); None keeps every boss.
    keep_zenith: keep fights where the loadout's backup Zenith was used (skipped by default)."""
    episodes, errors = read_recordings(root)
    for path, error in errors:
        print(f"SKIP {path}: {error}")
    if not episodes:
        raise SystemExit(f"No valid completed v1.0 recordings found under {root}")

    fights_per_boss = Counter(episode.metadata["boss"] for episode in episodes)
    print("fights_per_boss=" + str(dict(fights_per_boss.most_common())))
    if bosses:
        episodes = [episode for episode in episodes if episode.metadata["boss"] in bosses]
        if not episodes:
            raise SystemExit(f"No fights against {', '.join(bosses)}; recorded bosses: {', '.join(sorted(fights_per_boss))}")

    # Zenith wins are short fights with little dodging; copying them teaches the policy to stand still.
    # "zenith" matches the internal name the recorder saves and the English display name older recordings used.
    if not keep_zenith:
        zenith = [episode for episode in episodes
                  if any("zenith" in str(weapon).lower() for weapon in episode.summary.get("weapons_used", []))]
        for episode in zenith:
            print(f"SKIP {episode.path}: the backup Zenith was used (--keep-zenith keeps these)")
        episodes = [episode for episode in episodes if episode not in zenith]

    # Copy only the human (steps the AI drove would teach the policy its own lagged choices), and only steps
    # recorded with auto-combat as the fight started: toggling it mid-fight makes the rest different data.
    agent_steps = switched_steps = 0
    for episode in episodes:
        human = [step for step in episode.steps if step.get("action_source") == "human"]
        agent_steps += len(episode.steps) - len(human)
        fight_setting = episode.metadata.get("auto_combat")
        same = [step for step in human if step.get("auto_combat", fight_setting) == fight_setting]
        switched_steps += len(human) - len(same)
        episode.steps = same
    if agent_steps:
        print(f"Dropped {agent_steps} non-human steps (action_source != 'human')")
    if switched_steps:
        print(f"Dropped {switched_steps} steps recorded after auto-combat was switched mid-fight")
    bad_steps = sum(episode.bad_value_steps for episode in episodes)
    if bad_steps:
        print(f"Dropped {bad_steps} steps with NaN or infinite values")

    episodes = [episode for episode in episodes if len(episode.steps) >= 2]
    if not episodes:
        raise SystemExit("No recordings have enough human steps for a train/validation split")

    episodes, setup = same_setup(episodes)
    print("setup=" + str(dict(zip(SETUP_KEYS, setup))))
    return episodes


def same_setup(episodes: list[Episode]) -> tuple[list[Episode], tuple]:
    """Keep the fights of the most common recording setup and report the rest."""
    setup_of = lambda episode: tuple(episode.metadata.get(key) for key in SETUP_KEYS)
    setup = Counter(map(setup_of, episodes)).most_common(1)[0][0]
    for episode in episodes:
        if setup_of(episode) != setup:
            print(f"SKIP {episode.path}: setup {dict(zip(SETUP_KEYS, setup_of(episode)))} differs from the run's")
    return [episode for episode in episodes if setup_of(episode) == setup], setup


# =====================================================================================================================
# 2. Split
#
# Whole fights go to one split, never single steps: steps are 1/20 s apart, so a fight split across train and
# validation would be measured on near-copies of what it trained on.
# =====================================================================================================================

def split_of(episode_id: str) -> str:
    """80% train, 10% val, 10% test, decided by the fight's ID (DATA_PIPELINE.md §5).
    The same fight always lands in the same split, so adding recordings never moves old ones."""
    h = int(hashlib.sha256(episode_id.encode()).hexdigest(), 16) % 10
    return "train" if h < 8 else "val" if h == 8 else "test"


def split_episodes(episodes: list[Episode], val_fraction: float) -> tuple[list[Row], list[Row], int, bool]:
    """Returns (train rows, validation rows, number of test fights held out, whether validation fell back to
    segments of the training fights). Test fights are never loaded into training or validation."""
    splits: dict[str, list[Episode]] = {"train": [], "val": [], "test": []}
    for episode in episodes:
        splits[split_of(episode.metadata["episode_id"])].append(episode)
    if not splits["train"]:
        raise SystemExit(f"None of the {len(episodes)} fights falls in the train split; record more fights")

    rows = lambda fights: [(episode, step) for episode in fights for step in episode.steps]
    if splits["val"]:
        return rows(splits["train"]), rows(splits["val"]), len(splits["test"]), False

    # Too few fights for any to land in validation: hold out the final segment of each training fight instead.
    train_rows, val_rows = [], []
    for episode in splits["train"]:
        cut = max(1, min(len(episode.steps) - 1, int(len(episode.steps) * (1.0 - val_fraction))))
        train_rows += [(episode, step) for step in episode.steps[:cut]]
        val_rows += [(episode, step) for step in episode.steps[cut:]]
    return train_rows, val_rows, len(splits["test"]), True


# =====================================================================================================================
# 3. Encode
# =====================================================================================================================

def encode_rows(rows: list[Row], encoder: ObservationEncoder, mirror: bool = False) -> list[dict]:
    """Encode each step's observation and attach the move the human made, which is the label to learn.
    `changed` marks a step whose move differs from the step before in the same fight: starting, stopping,
    turning, jumping. They are about 1 step in 25 but are the decisions worth learning.

    mirror: also add each step flipped left to right (bc_model.mirror_observation), with Left and Right swapped
    in the label. The flipped observation is encoded at once and dropped, so the raw fight is never held twice."""
    samples, previous = [], (None, None)
    for episode, step in rows:
        sample = encoder.encode(step["observation"])
        sample["action"] = step["action_executed"]
        sample["changed"] = previous[0] is episode and previous[1] != sample["action"]
        previous = (episode, sample["action"])
        samples.append(sample)
        if mirror:
            twin = encoder.encode(mirror_observation(step["observation"]))
            twin["action"] = MIRROR_ACTION[sample["action"]]
            twin["changed"] = sample["changed"]  # a change of move is still a change once flipped
            samples.append(twin)
    return samples


# =====================================================================================================================
# 4. Train
# =====================================================================================================================

def run_epoch(model, samples, optimizer, device, batch_size, training,
              change_weight: float, motion_slots: list[int], motion_dropout: float) -> tuple[float, float, float]:
    """One pass over samples. Learns from them when training is True; only measures them otherwise.
    Returns (weighted average loss, share of steps where the top-scored move matched the human's,
    the same share over only the steps where the human changed move)."""
    model.train(training)
    order = np.arange(len(samples))
    if training:
        np.random.shuffle(order)

    loss_sum, weight_sum, correct, count, change_correct, change_count = 0.0, 0.0, 0, 0, 0, 0
    for start in range(0, len(order), batch_size):
        batch = [samples[i] for i in order[start:start + batch_size]]
        inputs, actions = batch_samples(batch, device)
        changed = torch.as_tensor([sample["changed"] for sample in batch], device=device)
        weights = 1.0 + (change_weight - 1.0) * changed.float()
        if training and motion_slots and motion_dropout > 0:
            # Hide the player's own motion on some steps (0 = the training average), so the policy has to find
            # the move from the boss, projectiles and terrain instead of repeating the last one.
            hide = torch.rand(len(batch), 1, device=device) < motion_dropout
            fixed = inputs["fixed"]
            fixed[:, motion_slots] = fixed[:, motion_slots].masked_fill(hide, 0.0)
        with torch.set_grad_enabled(training):
            scores, _ = model(**inputs)                 # the critic's output is unused in behavioral cloning
            losses = F.cross_entropy(scores, actions, reduction="none")  # low when the human's move scored high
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
        count += len(batch)
        change_correct += int(hits[changed].sum())
        change_count += int(changed.sum())
    return loss_sum / max(weight_sum, 1e-9), correct / max(count, 1), change_correct / max(change_count, 1)


def save_checkpoint(path: Path, model, encoder, model_config, epoch, val_loss, run_info: dict) -> None:
    """Everything ai_server.py needs to rebuild the policy, plus a record of what it was trained on."""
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
        **run_info,
    }, path)


# =====================================================================================================================
# Main
# =====================================================================================================================

def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Train Terrabot's 9-action movement policy from recorder episodes.")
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


def main():
    args = parse_args()
    np.random.seed(args.seed)
    torch.manual_seed(args.seed)
    device = torch.device(("cuda" if torch.cuda.is_available() else "cpu") if args.device == "auto" else args.device)
    if device.type == "cpu":
        torch.set_num_threads(max(1, args.cpu_threads))

    # 1-2. Load fights and split them.
    episodes = load_fights(args.recordings, args.boss, args.keep_zenith)
    train_rows, val_rows, test_count, segment_split = split_episodes(episodes, args.validation_fraction)
    real_train_steps = len(train_rows)
    train_ids = sorted({episode.metadata["episode_id"] for episode, _ in train_rows})
    val_ids = sorted({episode.metadata["episode_id"] for episode, _ in val_rows})
    bosses = sorted({episode.metadata["boss"] for episode in episodes})

    # 3. Encode. Layout and scales come from training steps only (scales also from their mirrored copies, which
    # centre the left-right fields): a label seen only in validation must map to "unknown" (ID 0), not to an
    # embedding row that was never trained. Validation stays real fights only.
    train_obs = [step["observation"] for _, step in train_rows]
    encoder = ObservationEncoder.fit(train_obs,
                                     scale_observations=chain(train_obs, map(mirror_observation, train_obs))
                                     if args.mirror else train_obs)
    train_samples = encode_rows(train_rows, encoder, mirror=args.mirror)
    val_samples = encode_rows(val_rows, encoder)
    # The raw recordings are no longer needed; drop them so only the encoded arrays stay in memory.
    del train_rows, val_rows, train_obs
    for episode in episodes:
        episode.steps = []

    train_counts = Counter(sample["action"] for sample in train_samples)
    absent = [f"{i}:{ACTION_LABELS[i]}" for i in range(len(ACTION_LABELS)) if train_counts[i] == 0]
    if absent:
        print("WARNING: no training examples for " + ", ".join(absent))
    if segment_split:
        print("WARNING: no fight falls in the validation split yet; validation is the final segment of each "
              "training fight, so it measures memorizing those fights more than handling new ones.")

    # 4. Build the network to fit the encoder's layout, then train.
    category_sizes = {key: len(labels) + 1 for key, labels in encoder.entity_category_values.items()}  # +1: ID 0
    model_config = {
        "fixed_dim": len(encoder.fixed_mean),
        "entity_numeric_dim": 2 * len(encoder.entity_numeric_keys),  # numbers + their present flags
        "category_sizes": category_sizes,
        "actions": len(ACTION_LABELS),
    }
    model = TerrabotPolicy(**model_config).to(device)
    optimizer = torch.optim.AdamW(model.parameters(), lr=args.learning_rate, weight_decay=1e-4)

    run_info = {
        "train_action_counts": {str(k): int(v) for k, v in train_counts.items()},
        "train_episode_ids": train_ids,
        "validation_episode_ids": val_ids,
        "bosses": bosses,
        "mirrored": args.mirror,
        "change_weight": args.change_weight,
        "motion_dropout": args.motion_dropout,
    }
    motion_slots = [encoder.fixed_names.index(name) for name in SELF_MOTION_FIELDS if name in encoder.fixed_names]
    tricks = (args.change_weight, motion_slots, args.motion_dropout)
    print(f"episodes={len(episodes)} train_fights={len(train_ids)} validation_fights={len(val_ids)} "
          f"test_fights_held_out={test_count} train_steps={len(train_samples)} (real {real_train_steps}, "
          f"mirrored {len(train_samples) - real_train_steps}) validation_steps={len(val_samples)} device={device}")
    print(f"fixed_features={model_config['fixed_dim']} entity_numeric_features={len(encoder.entity_numeric_keys)} entity_categories={category_sizes}")
    print("train_action_counts=" + str({f"{i}:{ACTION_LABELS[i]}": train_counts[i] for i in range(9) if train_counts[i]}))
    print(f"changed_steps={sum(s['changed'] for s in train_samples)} weighted x{args.change_weight}; "
          f"hiding {[encoder.fixed_names[i] for i in motion_slots]} on {args.motion_dropout:.0%} of steps")

    best_loss, best_epoch, val_loss = float("inf"), 0, float("inf")
    for epoch in range(1, args.epochs + 1):
        train_loss, train_acc, train_change_acc = run_epoch(model, train_samples, optimizer, device, args.batch_size, True, *tricks)
        val_loss, val_acc, val_change_acc = run_epoch(model, val_samples, None, device, args.batch_size, False, *tricks)
        print(f"epoch={epoch:03d} train_loss={train_loss:.4f} train_acc={train_acc:.3f} train_change_acc={train_change_acc:.3f} "
              f"val_loss={val_loss:.4f} val_acc={val_acc:.3f} val_change_acc={val_change_acc:.3f}")
        if val_loss < best_loss:
            best_loss, best_epoch = val_loss, epoch
            save_checkpoint(args.output, model, encoder, model_config, epoch, val_loss, run_info)

    last_path = args.output.with_name(f"{args.output.stem}_last{args.output.suffix or '.pt'}")
    save_checkpoint(last_path, model, encoder, model_config, args.epochs, val_loss, run_info)
    print(f"best_checkpoint={args.output} best_epoch={best_epoch} best_validation_loss={best_loss:.4f}")
    print(f"last_checkpoint={last_path}")


if __name__ == "__main__":
    main()
