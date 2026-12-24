"""Let models fight simulated Eater of Worlds fights (worm_sim.py), as the mod's Evaluate button does in the game.

    python sim_eval.py checkpoints/terrabot003.pt checkpoints/terrabot004.pt [--fights 25]
"""
from __future__ import annotations

import argparse
from multiprocessing import Pool
from pathlib import Path

import numpy as np

from worm_sim import Fight, read_steps

MAX_STEPS = 6 * 60 * 20  # the Evaluate button stops a fight after 6 minutes


def play(job: tuple[Path, Path, int]) -> dict:
    """One fight, from the first recorded step of a real one."""
    import torch
    import ai_server
    checkpoint, recording, seed = job
    torch.set_num_threads(1)
    device = torch.device("cpu")
    model, encoder = ai_server.load_policy(checkpoint, device)
    args = argparse.Namespace(temperature=1.0, redraw=0.125, keep_ratio=0.4)
    rng, current = np.random.default_rng(seed), None
    fight, steps = Fight(read_steps(recording)[1]["observation"], seed), 0
    while not fight.over and steps < MAX_STEPS:
        current, _ = ai_server.answer(fight.observation(), model, encoder, device, args, current, rng)
        fight.step(current)
        steps += 1
    return {"won": fight.over == "victory", "seconds": steps / 20, "hits": fight.w.hits, "left": fight.life_left()}


def report(name: str, fights: list[dict]) -> str:
    minutes = sum(f["seconds"] for f in fights) / 60
    lost = [f["left"] for f in fights if not f["won"]]
    return (f"{name:28} won {sum(f['won'] for f in fights):2} of {len(fights)}  hits/min {sum(f['hits'] for f in fights) / minutes:5.1f}  "
            f"average fight {60 * minutes / len(fights):4.0f} s  boss health left when lost {np.mean(lost) if lost else 0:.0%}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("checkpoints", type=Path, nargs="+")
    parser.add_argument("--fights", type=int, default=25)
    parser.add_argument("--recordings", type=Path, default=Path("../data/eater-of-worlds"))
    parser.add_argument("--workers", type=int, default=8)
    options = parser.parse_args()
    starts = sorted(options.recordings.glob("*.jsonl.gz"))
    jobs = [(checkpoint, starts[i % len(starts)], i + 1) for checkpoint in options.checkpoints for i in range(options.fights)]
    with Pool(options.workers) as pool:
        results = pool.map(play, jobs, chunksize=1)
    for c, checkpoint in enumerate(options.checkpoints):
        print(report(checkpoint.stem, results[c * options.fights:(c + 1) * options.fights]))
