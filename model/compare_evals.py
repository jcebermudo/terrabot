"""Compare two evaluations from the mod's Evaluate button (evals/*.json).

Usage:
    .venv/bin/python compare_evals.py ../evals/A.json ../evals/B.json

Two uses: the same model at normal and fast speed, to check that fast mode doesn't change the fights, and two models
on the same boss, to see which is better.

For each number it prints both averages and p: how often shuffling the fights between the two evaluations gives a
gap at least this big. A small p (below 0.05) means the gap is probably real. With 15 fights each, a large p only
means no big difference was found.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path

import numpy as np

SAME_SETUP = ("boss", "arena_id", "world_id", "mod_version", "policy_temperature", "enemies_on")
SHUFFLES = 20_000


def main():
    parser = argparse.ArgumentParser(description="Compare two evaluations.")
    parser.add_argument("a", type=Path)
    parser.add_argument("b", type=Path)
    args = parser.parse_args()
    a, b = (json.loads(path.read_text()) for path in (args.a, args.b))

    for name, run in (("A", a), ("B", b)):
        print(f"{name}: {run['policy_checkpoint']} ({run['policy_sha256']}) against {run['boss']}, "
              f"{len(run['fights'])} fights, {run['speed_mode']} speed ({run['speed']}x)")
        if run["incomplete_because"]:
            print(f"   WARNING: not complete: {run['incomplete_because']}")
        if run["late_moves"]:
            print(f"   WARNING: {run['late_moves']} of {run['decisions']} moves came late")
    for key in SAME_SETUP:
        if a.get(key) != b.get(key):
            print(f"WARNING: {key} differs: {a.get(key)} and {b.get(key)}")

    rng = np.random.default_rng(0)
    print(f"\n{'':24}{'A':>9}{'B':>9}{'p':>9}")
    for label, values in per_fight_numbers().items():
        x, y = (np.array([values(fight) for fight in run["fights"]], dtype=float) for run in (a, b))
        print(f"{label:24}{x.mean():9.2f}{y.mean():9.2f}{shuffle_p(x, y, rng):9.3f}")


def per_fight_numbers() -> dict:
    """Each compared number, as a function of one fight."""
    minutes = lambda fight: max(fight["duration_sec"], 1) / 60
    return {
        "win rate": lambda fight: fight["outcome"] == "victory",
        "length (s)": lambda fight: fight["duration_sec"],
        "hits per minute": lambda fight: fight["hits"] / minutes(fight),
        "damage per minute": lambda fight: fight["damage_taken"] / minutes(fight),
        "lowest health": lambda fight: fight["lowest_hp_fraction"],
        "boss health left": lambda fight: fight["boss_hp_left"],
        "outside arena (share)": lambda fight: fight["outside_arena_sec"] / max(fight["duration_sec"], 1),
    }


def shuffle_p(x: np.ndarray, y: np.ndarray, rng: np.random.Generator) -> float:
    """Permutation test on the difference of means, two-sided."""
    pooled = np.concatenate([x, y])
    gap = abs(x.mean() - y.mean())
    shuffled = rng.permuted(np.tile(pooled, (SHUFFLES, 1)), axis=1)
    gaps = np.abs(shuffled[:, :len(x)].mean(axis=1) - shuffled[:, len(x):].mean(axis=1))
    return float((1 + np.sum(gaps >= gap - 1e-9)) / (1 + SHUFFLES))


if __name__ == "__main__":
    main()
