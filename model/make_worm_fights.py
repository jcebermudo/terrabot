"""Make training data for the Eater of Worlds from simulated fights, with the planner's judgement on every move.

    python make_worm_fights.py --output ../data-ideal-v2/eater-of-worlds --name planner --moments 60000
    python make_worm_fights.py --output ../data-ideal-v2/eater-of-worlds --name round1 --moments 60000 --player checkpoints/x.pt

Without --player the planner (worm_expert.py) plays, and now and then a random move is held for a quarter second, so
the data shows how to get out of trouble. With --player a trained model plays, as it would in the game, and the
planner only judges: that gives the right moves for the spots this model gets into.

Each fight starts from a random moment of a recorded one (half of them from the start) and lasts up to a minute.
Every 4th decision is saved in the recorder's format, plus "move_odds": how good the planner finds each of the 9
moves, as odds. The trainer learns those odds instead of the move that was played.
"""
from __future__ import annotations

import argparse
import gzip
import json
from multiprocessing import Pool
from pathlib import Path

import numpy as np

from worm_expert import Expert
from worm_sim import TICKS, Fight

FIGHT_STEPS, SAVE_EVERY = 1200, 4
SLIP_CHANCE, SLIP_STEPS = 0.05, 5
TEMPERATURE = 0.25  # damage points; a move this much worse than the best gets 37% of its odds


def odds(values: np.ndarray) -> list[float]:
    weights = np.exp((values - values.max()) / TEMPERATURE)
    return [round(float(weight), 4) for weight in weights / weights.sum()]


def load_player(checkpoint: Path):
    """The model as ai_server.py plays it with Move Randomness 1: a function from (observation, held move) to a move."""
    import torch
    import ai_server
    torch.set_num_threads(1)
    model, encoder = ai_server.load_policy(checkpoint, torch.device("cpu"))
    settings = argparse.Namespace(temperature=1.0, redraw=0.125, keep_ratio=0.4)
    return lambda observation, held, rng: ai_server.answer(observation, model, encoder, "cpu", settings, held, rng)[0]


def make(job: tuple[Path, int, argparse.Namespace]) -> tuple[int, int, int]:
    recording, seed, options = job
    rng = np.random.default_rng(seed)
    with gzip.open(recording, "rt", encoding="utf-8") as stream:
        meta, *steps, _ = [line for line in stream]
    start = 1 if rng.random() < 0.5 else int(rng.integers(1, len(steps) - 200))
    fight, expert = Fight(json.loads(steps[start])["observation"], seed), Expert()
    player = load_player(options.player) if options.player else None
    rows, held, slip, slipped = [], None, 0, 0
    for n in range(FIGHT_STEPS):
        save = n % SAVE_EVERY == 0
        observation = fight.observation() if save or player else None
        if save:
            row = {"record_type": "step", "tick": n * TICKS, "observation": observation, "action_source": "planner",
                   "move_odds": odds(expert.values(fight, elapsed=SAVE_EVERY) if player else expert.values(fight)),
                   "terminated": False, "truncated": False}
        if player:
            held = player(observation, held, rng)
        else:
            if slip == 0 and rng.random() < SLIP_CHANCE:
                slip, slipped = SLIP_STEPS, int(rng.integers(9))
            best = int(expert.values(fight, held).argmax())
            held, slip = (slipped, slip - 1) if slip else (best, 0)
        if save:
            rows.append({**row, "action_executed": held})
        fight.step(held)
        if fight.over:
            break
    if len(rows) < 3:
        return 0, 0, 0
    rows[-1]["terminated"] = True
    name = f"eater-of-worlds_{options.name}_{seed:05d}"
    meta = {**json.loads(meta), "episode_id": name, "simulated": True, "decision_cadence_ticks": TICKS * SAVE_EVERY,
            "player": str(options.player or "planner")}
    summary = {"record_type": "episode_summary", "outcome": "victory" if fight.over != "player_death" else fight.over,
               "total_steps": len(rows), "duration_sec": (n + 1) / 20, "weapons_used": ["TendonBow"]}
    with gzip.open(options.output / f"{name}.jsonl.gz", "wt", encoding="utf-8", compresslevel=3) as stream:
        for row in (meta, *rows, summary):
            stream.write(json.dumps(row, separators=(",", ":")) + "\n")
    return len(rows), n + 1, fight.w.hits


def main() -> None:
    parser = argparse.ArgumentParser(description="Make Eater of Worlds training data from simulated fights.")
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--name", required=True, help="goes into the file names; use a new one for every round")
    parser.add_argument("--player", type=Path, help="checkpoint of the model that plays (default: the planner)")
    parser.add_argument("--moments", type=int, default=60000, help="steps to save, roughly")
    parser.add_argument("--seed", type=int, default=0)
    parser.add_argument("--recordings", type=Path, default=Path("../data/eater-of-worlds"), help="where fights start from")
    parser.add_argument("--workers", type=int, default=8)
    options = parser.parse_args()
    options.output.mkdir(parents=True, exist_ok=True)
    recordings = sorted(options.recordings.glob("*.jsonl.gz"))
    saved = played = hits = fights = 0
    with Pool(options.workers) as pool:
        jobs = ((recordings[i % len(recordings)], options.seed + i, options) for i in range(options.moments))
        for rows, steps, fight_hits in pool.imap_unordered(make, jobs):
            saved, played, hits, fights = saved + rows, played + steps, hits + fight_hits, fights + 1
            if saved >= options.moments:
                break
        pool.terminate()
    print(f"{options.name}: {fights} fights, {saved} moments saved, {hits / (played / 1200):.1f} hits per minute")


if __name__ == "__main__":
    main()
