"""Let models fight whole simulated fights, as the mod's Evaluate button does in the game. About 15 s per 16 fights.

    python generator/evaluate.py eater-of-worlds model/checkpoints/A.pt [B.pt ...] [--fights 25]
"""
from __future__ import annotations

import argparse
import os
from multiprocessing import Pool
from pathlib import Path

import numpy as np

from fights import load_player
from game import find_recordings, load_fight, read_steps

MAX_STEPS = 6 * 60 * 20  # the Evaluate button stops a fight after 6 minutes


def play(job: tuple[str, Path, Path, int]) -> dict:
    """One fight, from the first recorded step of a real one."""
    boss, checkpoint, recording, seed = job
    player, rng, held = load_player(checkpoint), np.random.default_rng(seed), None
    fight, steps = load_fight(boss)(read_steps(recording)[1]["observation"], seed), 0
    while not fight.over and steps < MAX_STEPS:
        held = player(fight.observation(), held, rng)
        fight.step(held)
        steps += 1
    return {"won": fight.over == "victory", "seconds": steps / 20, "hits": fight.w.p.hits, "left": fight.life_left()}


def report(name: str, fights: list[dict]) -> str:
    minutes = sum(f["seconds"] for f in fights) / 60
    lost = [f["left"] for f in fights if not f["won"]]
    return (f"{name:28} won {sum(f['won'] for f in fights):2} of {len(fights)}  hits/min {sum(f['hits'] for f in fights) / minutes:5.1f}  "
            f"average fight {60 * minutes / len(fights):4.0f} s  boss health left when lost {np.mean(lost) if lost else 0:.0%}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Test models in simulated fights.")
    parser.add_argument("boss")
    parser.add_argument("checkpoints", type=Path, nargs="+")
    parser.add_argument("--fights", type=int, default=25)
    parser.add_argument("--workers", type=int, default=max(1, os.cpu_count() - 2))
    options = parser.parse_args()
    load_fight(options.boss)  # stop here if there is no simulator, not in every worker
    for checkpoint in options.checkpoints:
        load_player(checkpoint)  # the same for a checkpoint that can't be used: in a worker it would hang the pool
    starts = find_recordings(options.boss)
    jobs = [(options.boss, checkpoint, starts[i % len(starts)], i + 1) for checkpoint in options.checkpoints for i in range(options.fights)]
    with Pool(options.workers) as pool:
        results = pool.map(play, jobs, chunksize=1)
    for c, checkpoint in enumerate(options.checkpoints):
        print(report(checkpoint.stem, results[c * options.fights:(c + 1) * options.fights]))
