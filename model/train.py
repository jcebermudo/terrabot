"""Train the movement policy to pick the moves the teacher grades best.

Usage:
    python model/train.py --output model/checkpoints/NAME.pt                                       every boss
    python model/train.py --output model/checkpoints/NAME.pt --recordings data-generated/golem     only some

Each step of a fight has an observation and the teacher's odds for the 9 moves. The network learns those odds, not
the move that was played. Fights without grades are skipped. Aiming and attacking are automatic.
Every step is also used flipped left to right (--no-mirror turns it off).

What main() does
    1. Pick the fights.
    2. Turn observations into arrays (helpers/encoder.py).
    3. Train the network (helpers/policy.py).
The raw fights don't fit in memory together, so they are read from disk one at a time.

The model is saved after every epoch, over the one before, so a run that stops early still leaves one. There is no score
on unseen fights: judge it by its fights in the game (headless.py evaluate, or the Evaluate button).
"""
from __future__ import annotations

import argparse
import json
import time
from collections import Counter
from pathlib import Path

import numpy as np
import torch
from torch.nn import functional as F

from helpers.encoder import ObservationEncoder
from helpers.policy import TerrabotPolicy, batch_samples
from helpers.recordings import ACTION_LABELS, MIRROR_ACTION, Episode, read_episode, read_recordings

HERE = Path(__file__).resolve().parent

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
    fights = load_fights(args.recordings)

    # 2. Encode.
    encoder = fit_encoder(fights, args.mirror)
    samples = encode(fights, encoder)
    if args.mirror:
        samples = WithFlipped(samples, encoder)

    # 3. Train.
    train(args, encoder, samples, run_record(args, fights, samples), device)


# ---- Settings --------------------------------------------------------------

def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Train Terrabot's 9-action movement policy from the teacher's grades.")
    parser.add_argument("--recordings", type=Path, nargs="+", default=[HERE.parent / "data-generated"], metavar="FOLDER",
                        help="folders with .jsonl.gz fights made by generator/; subfolders count too (default: data-generated/, every boss)")
    parser.add_argument("--no-mirror", dest="mirror", action="store_false",
                        help="don't add left-right mirrored copies of the training steps")
    parser.add_argument("--output", type=Path, default=HERE / "checkpoints" / "behavioral_cloning.pt",
                        help="where to save the model (default: model/checkpoints/behavioral_cloning.pt, the one AI play loads)")
    parser.add_argument("--epochs", type=int, default=30)
    parser.add_argument("--batch-size", type=int, default=256)
    parser.add_argument("--learning-rate", type=float, default=3e-4)
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--device", default="auto", help="auto (cuda, a Mac's mps, or cpu), or a PyTorch device")
    parser.add_argument("--cpu-threads", type=int, default=4, help="PyTorch CPU threads; keeps convolution training responsive on desktops")
    args = parser.parse_args()
    if args.epochs < 1 or args.batch_size < 1:
        parser.error("epochs and batch-size must be positive")
    return args


# ---- 1. Pick the fights ----------------------------------------------------

def load_fights(roots: list[Path]) -> list[Episode]:
    """Read the fights under the folders and keep the usable ones, without their steps (step 2 reads those again)."""
    for record in (path for root in roots for path in sorted(root.rglob("run/run.json"))):  # generate.py's record of a dataset
        if not json.loads(record.read_text()).get("finished"):
            print(f"WARNING: the {record.parent.parent.name} dataset isn't finished: its last check failed or didn't run. "
                  "Training on it anyway.", flush=True)

    fights, fights_per_boss, bad_steps = [], Counter(), 0
    for root in roots:
        found = 0
        for found, fight in enumerate(read_recordings(root), 1):
            fights_per_boss[fight.metadata["boss"]] += 1
            if not all("move_odds" in step for step in fight.steps):
                print(f"SKIP {fight.path}: it has steps without the teacher's grades")
                continue
            bad_steps += fight.bad_value_steps
            fight.steps = []
            fights.append(fight)
        if not found:
            raise SystemExit(f"No valid completed v1.0 recordings found under {root}")

    print("fights_per_boss=" + str(dict(fights_per_boss.most_common())))
    if bad_steps:
        print(f"Dropped {bad_steps} steps with NaN or infinite values")
    if not fights:
        raise SystemExit("No fights left to train on")
    return keep_most_common_setup(fights)


def keep_most_common_setup(fights: list[Episode]) -> list[Episode]:
    """Keep only the fights with the most common setup (SETUP_KEYS) and report the rest."""
    setup_of = lambda fight: tuple(fight.metadata.get(key) for key in SETUP_KEYS)
    setup = Counter(map(setup_of, fights)).most_common(1)[0][0]
    for fight in fights:
        if setup_of(fight) != setup:
            print(f"SKIP {fight.path}: setup {dict(zip(SETUP_KEYS, setup_of(fight)))} differs from the run's")
    print("setup=" + str(dict(zip(SETUP_KEYS, setup))))
    return [fight for fight in fights if setup_of(fight) == setup]


# ---- 2. Turn observations into arrays --------------------------------------

def fit_encoder(fights: list[Episode], mirror: bool) -> ObservationEncoder:
    """Learn which fields and labels exist, and the scale of every number."""
    observations = lambda: (step["observation"] for fight in fights for step in read_episode(fight.path).steps)
    return ObservationEncoder.fit(observations(), observations(), mirror)


def encode(fights: list[Episode], encoder: ObservationEncoder) -> list[dict]:
    """One sample per step: the encoded observation, the teacher's 9 odds ("target") and its best move ("action")."""
    return [{**encoder.encode(step["observation"]), "action": int(np.argmax(step["move_odds"])),
             "target": np.array(step["move_odds"], dtype=np.float32)}
            for fight in fights for step in read_episode(fight.path).steps]


class WithFlipped:
    """Each sample followed by its mirrored copy. Copies are made when asked for, to save memory."""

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


def run_record(args, fights, samples) -> dict:
    """The data and settings of this run, saved in the checkpoint."""
    return {
        "train_action_counts": {str(k): v for k, v in Counter(sample["action"] for sample in samples).items()},
        "train_episode_ids": sorted({fight.metadata["episode_id"] for fight in fights}),
        "bosses": sorted({fight.metadata["boss"] for fight in fights}),
        "mirrored": args.mirror,
    }


# ---- 3. Train --------------------------------------------------------------

def train(args, encoder, samples, trained_on, device) -> None:
    """Build the network, train it for args.epochs and save it to args.output after each one."""
    model_config = {  # sized to the encoder's output; saved so AI play can rebuild the same network
        "fixed_dim": len(encoder.fixed_mean),
        "entity_numeric_dim": 2 * len(encoder.entity_numeric_keys),  # each number plus a "was present" flag
        "category_sizes": {key: len(labels) + 1 for key, labels in encoder.entity_category_values.items()},  # +1: ID 0 = unknown
        "actions": len(ACTION_LABELS),
    }
    model = TerrabotPolicy(**model_config).to(device)
    optimizer = torch.optim.AdamW(model.parameters(), lr=args.learning_rate, weight_decay=1e-4)
    print_run_summary(args, samples, device)

    start = time.time()
    for epoch in range(1, args.epochs + 1):
        loss, accuracy = run_epoch(model, samples, args.batch_size, device, optimizer)
        save_checkpoint(args.output, model, encoder, model_config, epoch, trained_on)
        minutes = round((time.time() - start) / epoch * (args.epochs - epoch) / 60)
        print(f"epoch={epoch:03d}/{args.epochs} loss={loss:.4f} acc={accuracy:.4f} left={minutes // 60}h{minutes % 60:02d}m", flush=True)
    print(f"checkpoint={args.output}")



def print_run_summary(args, samples, device) -> None:
    """Print how much data there is and how often each move is the best one."""
    action_counts = Counter(sample["action"] for sample in samples)
    print(f"train_steps={len(samples)} (mirrored copies included: {args.mirror}) device={device}")
    print("train_action_counts=" + str({f"{i}:{label}": action_counts[i] for i, label in enumerate(ACTION_LABELS)}))
    if missing := [label for i, label in enumerate(ACTION_LABELS) if not action_counts[i]]:
        print("WARNING: no training examples for " + ", ".join(missing))


# The teacher's odds are close together, because most moves are fine at most moments. A student that learns them as they
# are plays too loosely: 16 hits per minute in the simulated Eater fight. With its scores times 8 it took 3.9. So the
# model learns odds ** 8. Dividing its scores in the loss does that without giving tiny differences a sharp label.
TEACHER_SHARPNESS = 8.0


def run_epoch(model, samples, batch_size, device, optimizer) -> tuple[float, float]:
    """Train on every sample once, in random order. Returns the average loss, and the share of steps where the network's
    top move is the teacher's."""
    order = np.random.permutation(len(samples))
    total_loss = correct = 0
    for start in range(0, len(order), batch_size):
        batch = [samples[i] for i in order[start:start + batch_size]]
        inputs, actions = batch_samples(batch, device)
        targets = torch.as_tensor(np.stack([sample["target"] for sample in batch]), device=device)

        scores, _ = model(**inputs)  # a score per move; the critic's output isn't trained here
        loss = F.cross_entropy(scores / TEACHER_SHARPNESS, targets) * TEACHER_SHARPNESS  # low when the best moves score highest
        optimizer.zero_grad(set_to_none=True)
        loss.backward()
        torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
        optimizer.step()

        total_loss += loss.item() * len(batch)
        correct += int((scores.argmax(-1) == actions).sum())
    return total_loss / len(samples), correct / len(samples)


def save_checkpoint(path: Path, model, encoder, model_config, epoch, trained_on: dict) -> None:
    """Save what server.py needs to rebuild the policy, and what it was trained on."""
    path.parent.mkdir(parents=True, exist_ok=True)
    unfinished = path.with_name(path.name + ".tmp")  # so that stopping during a save can't break the last good one
    torch.save({
        "format": "terrabot_behavioral_cloning_v1",
        "training_stage": "behavioral_cloning",
        "value_head_trained": False,
        "epoch": epoch,
        "action_labels": list(ACTION_LABELS),
        "encoder": encoder.to_state(),
        "model_config": model_config,
        "model_state": model.state_dict(),
        **trained_on,
    }, unfinished)
    unfinished.replace(path)


if __name__ == "__main__":
    main()
