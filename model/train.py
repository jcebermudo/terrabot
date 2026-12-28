"""Train Terrabot's movement policy by copying recorded human play (behavioral cloning).

Usage:
    python train.py --recordings <folder of recorded .jsonl.gz fights>

The idea
    The mod records boss fights played by a human. Every 3 game ticks (1/20 s) it saves one step: an observation
    of the game (the player, the boss and its projectiles, the terrain around the player) and which of 9 moves the
    human was pressing (Idle, Left, Right, Jump, Left + Jump, ...). Aiming and attacking are automatic, so the human
    only moves. This script trains a network to look at an observation and predict the human's move, which makes
    it a 9-way classification problem.

What main() does, in order
    1. Read the fights once and pick the ones worth copying.
    2. Split whole fights into train and validation.
    3. Turn every observation into arrays of numbers (encoder.ObservationEncoder).
    4. Train the network (policy.TerrabotPolicy) and save the epoch that does best on validation.
    The fights of all bosses don't fit in memory as they are recorded. So only one fight's steps are in memory at a
    time, and steps 1 and 3 read the files again (with_steps). The arrays of step 3 stay in memory.

Output
    checkpoints/behavioral_cloning.pt        the best epoch; AI play in the mod loads this file
    checkpoints/behavioral_cloning_last.pt   the final epoch
    With --all-fights there is no validation, so only the final epoch is saved, to the first path.

Training choices
    A human's move at one step is almost always their move at the step before, so a network can score well by
    repeating the last move, and in game it then never starts moving from a standstill. Two settings work
    against that:
    - Steps where the human changed move count 5 times as much in the loss (--change-weight). Accuracy on those
      steps is printed as change_acc, and it is the number to watch. near_change_acc (validation only) also
      counts the new move guessed one step early or late.
    - The player's own velocity and jump state are hidden on half the training steps (--motion-dropout), so the
      network has to read the boss, projectiles and terrain.
    Every training step is also used flipped left to right (--no-mirror turns it off). Terraria plays the same
    both ways, so this doubles the data. The flipped copy is made when it is used (WithFlipped).
    Three more settings use the fact that the recordings show when the player was hit (find_hits):
    - The steps in the second before a hit count less (--hit-weight), so the network copies dodges more than
      moves that ran into an attack.
    - Next to a change of move, part of the label goes to the neighbouring step's move (--change-softness), so a
      guess one step early or late is partly right. Human timing varies by more than one step.
    - The critic output learns "will the player be hit within --hit-window steps?" (--hit-loss). Answering that
      makes the shared layers track threats, which dodging needs too.
    Validation always uses the plain labels and no hit weights, so its numbers stay comparable between runs.

Shared code in helpers/: recordings.py reads the fights, encoder.py turns observations into arrays, policy.py is
the network.
"""
from __future__ import annotations

import argparse
import dataclasses
import hashlib
from collections import Counter
from pathlib import Path
from typing import Iterable, Iterator

import numpy as np
import torch
from torch.nn import functional as F

from helpers.encoder import SELF_MOTION_FIELDS, ObservationEncoder
from helpers.policy import TerrabotPolicy, batch_samples
from helpers.recordings import ACTION_LABELS, MIRROR_ACTION, Episode, read_episode, read_recordings

# A run only mixes fights recorded with the same file format, mod version, world and auto-combat setting
# (notes/DATA_PIPELINE.md §5).
SETUP_KEYS = ("schema_version", "mod_version", "world_id", "auto_combat")


def main():
    args = parse_args()
    np.random.seed(args.seed)
    torch.manual_seed(args.seed)
    best = "cuda" if torch.cuda.is_available() else "mps" if torch.backends.mps.is_available() else "cpu"
    device = torch.device(best if args.device == "auto" else args.device)
    if device.type == "cpu":
        torch.set_num_threads(max(1, args.cpu_threads))

    # 1. Pick the fights.
    fights = load_fights(args.recordings, args.boss, args.keep_zenith)

    # 2. Split.
    train_fights, val_fights = (fights, []) if args.all_fights else split_fights(fights, args.validation_fraction)

    # 3. Encode.
    encoder = fit_encoder(train_fights, args.mirror)
    train_samples = encode(with_steps(train_fights), encoder, args.hit_window, args.change_softness)
    if args.mirror:
        train_samples = WithFlipped(train_samples, encoder)
    val_samples = encode(with_steps(val_fights), encoder, args.hit_window)
    trained_on = run_record(args, fights, train_fights, val_fights, train_samples)

    # 4. Train.
    train(args, encoder, train_samples, val_samples, trained_on, device)


def load_fights(roots: list[Path], bosses: list[str] | None, keep_zenith: bool) -> list[Episode]:
    """Read every recording under the folders and pick the fights worth copying. They come back without their steps
    (with_steps reads those again). read_recordings has already rejected broken files and dropped steps with NaN values."""
    fights, fights_per_boss, totals = [], Counter(), Counter()
    for root in roots:
        found = 0
        for found, fight in enumerate(read_recordings(root), 1):
            boss = fight.metadata["boss"]
            fights_per_boss[boss] += 1
            if bosses and boss not in bosses:
                continue
            if not keep_zenith and used_zenith(fight):
                print(f"SKIP {fight.path}: the backup Zenith was used (--keep-zenith keeps these)")
                continue
            counts = keep_human_steps(fight)
            totals.update(counts)
            fight.steps = []
            if counts["kept"] >= 2:
                fights.append(fight)
        if not found:
            raise SystemExit(f"No valid completed v1.0 recordings found under {root}")

    print("fights_per_boss=" + str(dict(fights_per_boss.most_common())))
    if bosses and not fights_per_boss.keys() & set(bosses):
        raise SystemExit(f"No fights against {', '.join(bosses)}; recorded bosses: {', '.join(sorted(fights_per_boss))}")
    if totals["ai"]:
        print(f"Skipped {totals['ai']} AI steps (action_source != 'human'); they stay only as context for labels")
    if totals["takeovers"]:
        print(f"Takeover fights: {totals['takeovers']}, with {totals['corrections']} human correction steps")
    if totals["switched"]:
        print(f"Skipped {totals['switched']} steps recorded after auto-combat was switched mid-fight")
    if totals["bad"]:
        print(f"Dropped {totals['bad']} steps with NaN or infinite values")
    if not fights:
        raise SystemExit("No recordings have enough human steps for a train/validation split")
    return keep_most_common_setup(fights)


def with_steps(fights: Iterable[Episode]) -> Iterator[Episode]:
    """The fights with their steps, read from disk one fight at a time."""
    for fight in fights:
        full = read_episode(fight.path)
        keep_human_steps(full)
        yield dataclasses.replace(full, steps=full.steps[fight.part])


def used_zenith(fight: Episode) -> bool:
    """The Zenith is a very strong sword the loadout carries as a backup. Fights won with it are short and have little
    dodging, and copying them teaches the policy to stand still. "zenith" matches the internal item name the recorder
    saves and the English name older recordings used."""
    return any("zenith" in str(weapon).lower() for weapon in fight.summary.get("weapons_used", []))


def keep_human_steps(fight: Episode) -> Counter:
    """Mark the steps worth copying with step["train"]: a human was moving, with the auto-combat setting the fight
    was recorded with. Steps the AI drove would teach the policy its own mistakes, and steps after auto-combat (the
    mod's automatic aiming and attacking) was switched mid-fight no longer match the fight's setting.
    The other steps stay in the fight, unmarked, so labels that look at neighbouring steps (move changes, hits) see
    the fight as it happened. In a takeover fight (Phase 2, AI play with the human stepping in) the human steps are
    the corrections, and the AI steps around them are where the hits and move changes they respond to happen.
    Returns how many steps were kept and skipped, for the log."""
    counts = Counter(bad=fight.bad_value_steps)
    setting = fight.metadata.get("auto_combat")
    for step in fight.steps:
        human = step.get("action_source") == "human"
        step["train"] = human and step.get("auto_combat", setting) == setting or "move_odds" in step
        counts["kept" if step["train"] else "switched" if human else "ai"] += 1
    if counts["kept"] and any(step.get("action_source") == "agent" for step in fight.steps):
        counts.update(takeovers=1, corrections=counts["kept"])
    return counts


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
    """Return (train fights, validation fights). Each fight goes to train (80%) or validation (20%), picked by a
    hash of its ID, so a fight stays in the same split as more are recorded (notes/DATA_PIPELINE.md §5).
    Whole fights are split, never single steps: steps are 1/20 s apart, so validating on steps from a training
    fight would measure memory, not skill."""
    train, val = [], []
    for fight in fights:
        h = int(hashlib.sha256(fight.metadata["episode_id"].encode()).hexdigest(), 16) % 10
        (train if h < 8 else val).append(fight)
    print(f"fights: {len(train)} train, {len(val)} validation")
    if not train:
        raise SystemExit(f"None of the {len(fights)} fights falls in the train split; record more fights")
    if val:
        return train, val

    # Too few fights for any to land in validation: hold out the end of each training fight instead.
    print("WARNING: no fight falls in the validation split yet; validation is the final segment of each "
          "training fight, so it measures memorizing those fights more than handling new ones.")
    lengths = [fight.summary["total_steps"] - fight.bad_value_steps for fight in train]
    cuts = [max(1, min(length - 1, int(length * (1.0 - val_fraction)))) for length in lengths]
    return ([dataclasses.replace(fight, part=slice(cut)) for fight, cut in zip(train, cuts)],
            [dataclasses.replace(fight, part=slice(cut, None)) for fight, cut in zip(train, cuts)])


def fit_encoder(train_fights: list[Episode], mirror: bool) -> ObservationEncoder:
    """Learn how to turn observations into numbers: which fields and labels exist, and each number's average and
    spread. Only training fights are used, so a label seen only in validation maps to "unknown" rather than to an
    untrained embedding. With mirroring the averages include the flipped copies, so left-right fields such as
    velocity average to about 0."""
    observations = lambda: (step["observation"] for fight in with_steps(train_fights) for step in fight.steps if step["train"])
    return ObservationEncoder.fit(observations(), observations(), mirror)


def encode(fights: Iterable[Episode], encoder: ObservationEncoder, hit_window: int, softness: float = 0.0) -> list[dict]:
    """One sample per step: the encoded observation and
        "action"          the human's move (the label accuracy is measured against)
        "target"          the 9 move probabilities the loss trains toward (soft_targets; one-hot when softness is 0)
        "action_changed"  the move differs from the step before. Changes (starting, stopping, turning, jumping)
                          are about 1 step in 25 but are the decisions worth learning.
        "hit_soon"        the player is hit within the next hit_window steps (hit_soon)
        "fight", "step"   where the step is, so near_change_acc only compares steps that are next to each other
    Only steps marked "train" become samples (keep_human_steps), but the labels are worked out over the whole fight.
    So the first step of a takeover counts as a change when the human's move differs from the AI's before it, and a
    hit during AI steps still marks the human steps before it as "hit soon".
    A step from generator/ has "move_odds": the teacher's odds for the 9 moves. They are the target (see
    TEACHER_SHARPNESS), and the settings made for copying a human (weights, hidden motion, hit prediction) leave these steps alone."""
    samples = []
    for fight_index, fight in enumerate(fights):
        actions = [step["action_executed"] for step in fight.steps]
        train = [step.get("train", True) for step in fight.steps]
        targets = soft_targets(actions, softness, train)
        soon = hit_soon(fight.steps, hit_window)
        for i, step in enumerate(fight.steps):
            if not train[i]:
                continue
            odds = step.get("move_odds")
            labels = {"action_changed": not odds and i > 0 and actions[i] != actions[i - 1],
                      "hit_soon": not odds and bool(soon[i]), "taught": bool(odds), "fight": fight_index, "step": i}
            if odds:
                targets[i], actions[i] = odds, int(np.argmax(odds))
            samples.append({**encoder.encode(step["observation"]), **labels,
                            "action": actions[i], "target": targets[i]})
    return samples


class WithFlipped:
    """Every sample, each followed by its copy flipped left to right, with Left and Right swapped in the labels.
    A copy is made each time it is asked for. Keeping the copies would take twice the memory."""

    def __init__(self, samples: list[dict], encoder: ObservationEncoder):
        self.samples, self.encoder = samples, encoder

    def __len__(self) -> int:
        return 2 * len(self.samples)

    def __getitem__(self, i: int) -> dict:
        sample = self.samples[i // 2]
        if i % 2 == 0:
            return sample
        return {**self.encoder.flip(sample), "action": MIRROR_ACTION[sample["action"]],
                "target": sample["target"][list(MIRROR_ACTION)]}


def soft_targets(actions: list[int], softness: float, use: list[bool] | None = None) -> np.ndarray:
    """[N, 9] training targets. Each step is 100% its own move, except next to a change of move, where `softness`
    of it goes to the neighbouring step's move. A switch from Left to Right at step t with softness 0.3 gives
    step t-1 70% Left / 30% Right and step t 70% Right / 30% Left, so a guess one step early or late is partly
    right. A step that differs from both neighbours (a one-step jump tap) splits softness between them, so its
    own move keeps 1 - softness. Only neighbours marked in `use` (default: all) count: in a takeover fight the
    first human step must not borrow from the AI's move, which is the move being corrected."""
    use = use or [True] * len(actions)
    targets = np.eye(len(ACTION_LABELS), dtype=np.float32)[actions]
    for i, action in enumerate(actions):
        neighbours = [actions[j] for j in (i - 1, i + 1)
                      if 0 <= j < len(actions) and use[j] and actions[j] != action]
        for neighbour in neighbours:
            targets[i, action] -= softness / len(neighbours)
            targets[i, neighbour] += softness / len(neighbours)
    return targets


def find_hits(steps: list[dict]) -> list[int]:
    """Indexes of the steps where the player was hit: immunity_time_remaining (post-hit invulnerability) jumps up.
    Checked on 51 fights (2026-12-21): of 477 jumps, 426 came with a health drop in the same step, 40 were the
    Hallowed armor dodging a hit (no damage, about 1.3 s of immunity), 10 were a hit and a healing potion in the
    same step, 1 is unexplained. Health drops alone would miss the potion cases and count every burn or poison
    tick as a hit. A dodged hit counts: the move still let an attack connect."""
    immunity = [float(step["observation"].get("player", {}).get("immunity_time_remaining", 0.0)) for step in steps]
    return [i for i in range(1, len(steps)) if immunity[i] > immunity[i - 1] + 0.05]


def hit_soon(steps: list[dict], window: int) -> np.ndarray:
    """True for each step followed by a hit within `window` steps. The hit step itself is excluded: its
    observation already shows the hit, and its move can't have caused it."""
    soon = np.zeros(len(steps), dtype=bool)
    for hit in find_hits(steps):
        soon[max(0, hit - window):hit] = True
    return soon


def run_record(args, fights, train_fights, val_fights, train_samples) -> dict:
    """What this run trained on and with which settings. Stored in the checkpoint."""
    action_counts = Counter(sample["action"] for sample in train_samples)
    ids = lambda some_fights: sorted({fight.metadata["episode_id"] for fight in some_fights})
    return {
        "train_action_counts": {str(k): int(v) for k, v in action_counts.items()},
        "train_episode_ids": ids(train_fights),
        "validation_episode_ids": ids(val_fights),
        "takeover_episode_ids": ids(fight for fight in fights if fight.metadata.get("ai_play")),
        "bosses": sorted({fight.metadata["boss"] for fight in fights}),
        "mirrored": args.mirror,
        "change_weight": args.change_weight,
        "motion_dropout": args.motion_dropout,
        "change_softness": args.change_softness,
        "hit_window": args.hit_window,
        "hit_weight": args.hit_weight,
        "hit_loss": args.hit_loss,
        # The critic is not a PPO value yet: with hit_loss > 0 it outputs the logit of "hit within hit_window steps".
        "critic_target": "hit_soon" if args.hit_loss > 0 else None,
    }


def train(args, encoder, train_samples, val_samples, trained_on, device) -> None:
    """Build the network and train it for args.epochs. Saves the epoch with the lowest validation loss to
    args.output, and the final epoch next to it as <name>_last.pt. Without validation samples (--all-fights) it
    saves only the final epoch, to args.output."""
    model_config = {  # sized to the encoder's output; saved so AI play can rebuild the same network
        "fixed_dim": len(encoder.fixed_mean),
        "entity_numeric_dim": 2 * len(encoder.entity_numeric_keys),  # each number plus a "was present" flag
        "category_sizes": {key: len(labels) + 1 for key, labels in encoder.entity_category_values.items()},  # +1: ID 0 = unknown
        "actions": len(ACTION_LABELS),
    }
    model = TerrabotPolicy(**model_config).to(device)
    optimizer = torch.optim.AdamW(model.parameters(), lr=args.learning_rate, weight_decay=1e-4)
    own_motion_columns = [encoder.fixed_names.index(name) for name in SELF_MOTION_FIELDS if name in encoder.fixed_names]
    print_run_summary(args, encoder, train_samples, val_samples, own_motion_columns, device)

    best_loss, best_epoch = float("inf"), 0
    for epoch in range(1, args.epochs + 1):
        train_metrics = run_epoch(model, train_samples, args, device, own_motion_columns, optimizer)
        val_metrics = run_epoch(model, val_samples, args, device, own_motion_columns) if val_samples else {}
        print(" ".join([f"epoch={epoch:03d}"] + [f"train_{k}={v:.4f}" for k, v in train_metrics.items()]
                       + [f"val_{k}={v:.4f}" for k, v in val_metrics.items()]), flush=True)
        if not val_samples:
            continue
        val_loss = val_metrics["loss"]
        if val_loss < best_loss:
            best_loss, best_epoch = val_loss, epoch
            save_checkpoint(args.output, model, encoder, model_config, epoch, val_loss, trained_on)

    if not val_samples:
        save_checkpoint(args.output, model, encoder, model_config, args.epochs, None, trained_on)
        print(f"checkpoint={args.output} epoch={args.epochs} (no validation)")
        return
    last_path = args.output.with_name(f"{args.output.stem}_last{args.output.suffix or '.pt'}")
    save_checkpoint(last_path, model, encoder, model_config, args.epochs, val_loss, trained_on)
    print(f"best_checkpoint={args.output} best_epoch={best_epoch} best_validation_loss={best_loss:.4f}")
    print(f"last_checkpoint={last_path}")


def print_run_summary(args, encoder, train_samples, val_samples, own_motion_columns, device) -> None:
    """How much data there is, and how many steps each training setting acts on."""
    action_counts = Counter(sample["action"] for sample in train_samples)
    print(f"train_steps={len(train_samples)} (mirrored copies included: {args.mirror}) "
          f"validation_steps={len(val_samples)} device={device}")
    print("train_action_counts=" + str({f"{i}:{label}": action_counts[i] for i, label in enumerate(ACTION_LABELS)}))
    if missing := [label for i, label in enumerate(ACTION_LABELS) if not action_counts[i]]:
        print("WARNING: no training examples for " + ", ".join(missing))
    print(f"changed_steps={sum(s['action_changed'] for s in train_samples)} weighted x{args.change_weight}; hiding "
          f"{[encoder.fixed_names[i] for i in own_motion_columns]} on {args.motion_dropout:.0%} of training steps")
    print(f"hit_soon_steps={sum(s['hit_soon'] for s in train_samples)} (within {args.hit_window} steps before a hit) "
          f"weighted x{args.hit_weight}; change_softness={args.change_softness} hit_loss={args.hit_loss}")


# The teacher's odds are close together, because most moves are fine at most moments. A student that learns them as they
# are plays too loosely: 16 hits per minute in the simulated Eater fight. With its scores times 8 it took 3.9. So the
# model learns odds ** 8. Dividing its scores in the loss does that without giving tiny differences a sharp label.
TEACHER_SHARPNESS = 8.0


def run_epoch(model, samples, args, device, own_motion_columns, optimizer=None) -> dict[str, float]:
    """One pass over samples, learning from them when given an optimizer and only measuring otherwise.
    Returns, by name:
        loss             the move loss (with change weights; with hit weights only when training)
        acc              share of steps where the network's top move was the human's
        change_acc       the same over only the steps where the human changed move
        hit_loss         how well the critic output predicts a hit within hit_window steps (binary cross-entropy)
        near_change_acc  (measuring only) change_acc, also counting the new move guessed one step early or late"""
    training = optimizer is not None
    model.train(training)
    order = np.random.permutation(len(samples)) if training else np.arange(len(samples))

    totals, predictions = Counter(), []
    for start in range(0, len(order), args.batch_size):
        batch = [samples[i] for i in order[start:start + args.batch_size]]
        inputs, actions = batch_samples(batch, device)
        targets, changed, soon = batch_labels(batch, device)
        copied = torch.as_tensor([not sample["taught"] for sample in batch], device=device)
        weights = loss_weights(changed, soon, args, training)
        if training:
            hide_own_motion(inputs["fixed"], own_motion_columns, args.motion_dropout, copied)

        with torch.set_grad_enabled(training):
            scores, hit_logits = model(**inputs)  # a score per move, and the critic output
            sharp = torch.where(copied, 1.0, TEACHER_SHARPNESS)
            losses = F.cross_entropy(scores / sharp.unsqueeze(1), targets, reduction="none") * sharp  # low when the target moves scored highest
            hit_losses = F.binary_cross_entropy_with_logits(hit_logits, soon.float(), reduction="none") * copied
            loss = (losses * weights).sum() / weights.sum()
            if training:
                optimizer.zero_grad(set_to_none=True)
                (loss + args.hit_loss * hit_losses.mean()).backward()
                torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
                optimizer.step()

        guesses = scores.argmax(-1)
        right = guesses == actions
        totals["loss"] += float((losses.detach() * weights).sum())
        totals["weight"] += float(weights.sum())
        totals["hit_loss"] += float(hit_losses.detach().sum())
        totals["correct"] += int(right.sum())
        totals["change_correct"] += int(right[changed].sum())
        totals["changes"] += int(changed.sum())
        if not training:
            predictions += guesses.tolist()

    steps = max(len(samples), 1)
    metrics = {"loss": totals["loss"] / max(totals["weight"], 1e-9), "acc": totals["correct"] / steps,
               "change_acc": totals["change_correct"] / max(totals["changes"], 1), "hit_loss": totals["hit_loss"] / steps}
    if not training:
        metrics["near_change_acc"] = near_change_accuracy(samples, predictions)
    return metrics


def batch_labels(batch: list[dict], device) -> tuple[torch.Tensor, torch.Tensor, torch.Tensor]:
    """The batch's training targets [B, 9], "move changed" flags [B] and "hit soon" flags [B] as tensors."""
    targets = torch.as_tensor(np.stack([sample["target"] for sample in batch]), device=device)
    changed = torch.as_tensor([sample["action_changed"] for sample in batch], device=device)
    soon = torch.as_tensor([sample["hit_soon"] for sample in batch], device=device)
    return targets, changed, soon


def loss_weights(changed: torch.Tensor, soon: torch.Tensor, args, training: bool) -> torch.Tensor:
    """How much each step counts in the move loss: change_weight for a change of move, 1 otherwise, times
    hit_weight in the second before a hit (training only, so validation numbers stay comparable)."""
    weights = 1.0 + (args.change_weight - 1.0) * changed.float()
    if training:
        weights = weights * torch.where(soon, args.hit_weight, 1.0)
    return weights


def hide_own_motion(fixed: torch.Tensor, columns: list[int], share: float, copied: torch.Tensor) -> None:
    """Set the player's velocity and jump state to 0 (the training average) on `share` of the `copied` steps, in place."""
    if columns and share > 0:
        hide = (torch.rand(len(fixed), 1, device=fixed.device) < share) & copied.unsqueeze(1)
        fixed[:, columns] = fixed[:, columns].masked_fill(hide, 0.0)


def near_change_accuracy(samples: list[dict], predictions: list[int]) -> float:
    """Share of the human's move changes where the network guessed the new move on that step, the step before or
    the step after (only steps recorded next to each other in the same fight). samples must be in recorded order,
    as when measuring."""
    near = changes = 0
    for t, sample in enumerate(samples):
        if sample["action_changed"]:
            changes += 1
            near += any(0 <= u < len(samples) and samples[u]["fight"] == sample["fight"]
                        and abs(samples[u]["step"] - sample["step"]) <= 1
                        and predictions[u] == sample["action"] for u in (t - 1, t, t + 1))
    return near / max(changes, 1)


def save_checkpoint(path: Path, model, encoder, model_config, epoch, val_loss, trained_on: dict) -> None:
    """Save everything server.py needs to rebuild the policy, plus a record of what it was trained on."""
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
    parser.add_argument("--recordings", type=Path, nargs="+", required=True, metavar="FOLDER",
                        help="one or more folders with .jsonl.gz fights, recorded or made by generator/; subfolders count too")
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
    parser.add_argument("--all-fights", action="store_true",
                        help="train on every fight, with no validation; only the final epoch is saved, to --output")
    parser.add_argument("--change-weight", type=float, default=5.0,
                        help="loss weight of steps where the human changed move (1 = no extra weight)")
    parser.add_argument("--motion-dropout", type=float, default=0.5,
                        help="share of training steps whose player velocity and jump state are hidden")
    parser.add_argument("--change-softness", type=float, default=0.3,
                        help="share of the label moved to the neighbouring move next to a change, 0 to 0.5 (0 = off)")
    parser.add_argument("--hit-window", type=int, default=20,
                        help="steps before a hit that count as 'hit soon' (20 steps = 1 s)")
    parser.add_argument("--hit-weight", type=float, default=0.3,
                        help="loss weight of the steps within --hit-window before a hit, 0 to 1 (1 = off)")
    parser.add_argument("--hit-loss", type=float, default=0.25,
                        help="weight of the critic's 'hit soon' prediction in the training loss (0 = off)")
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--device", default="auto", help="auto (cuda, a Mac's mps, or cpu), or a PyTorch device")
    parser.add_argument("--cpu-threads", type=int, default=4, help="PyTorch CPU threads; keeps convolution training responsive on desktops")
    args = parser.parse_args()
    if args.epochs < 1 or args.batch_size < 1 or not 0.0 < args.validation_fraction < 1.0:
        parser.error("epochs/batch-size must be positive and validation-fraction must be between 0 and 1")
    if args.change_weight < 1.0 or not 0.0 <= args.motion_dropout <= 1.0:
        parser.error("change-weight must be at least 1 and motion-dropout between 0 and 1")
    if not 0.0 <= args.change_softness <= 0.5 or not 0.0 <= args.hit_weight <= 1.0 or args.hit_loss < 0 or args.hit_window < 1:
        parser.error("change-softness must be 0 to 0.5, hit-weight 0 to 1, hit-loss at least 0, hit-window at least 1")
    if args.output is None:
        args.output = Path("checkpoints") / (f"{'+'.join(args.boss)}.pt" if args.boss else "behavioral_cloning.pt")
    return args


if __name__ == "__main__":
    main()
