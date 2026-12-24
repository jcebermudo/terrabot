"""Simulated fights: played by the planner or by a model, and saved with the planner's rating of all 9 moves.

A saved step has the recorder's format plus "move_odds": how good the planner finds each move, as odds. The trainer
learns those odds, not the move that was played (PLAN_SHARPNESS in model/train_behavioral_cloning.py).
"""
from __future__ import annotations

import argparse
import functools
import gzip
import json
from dataclasses import dataclass, field
from pathlib import Path

import numpy as np

from game import TICKS, load_fight
from planner import Planner, Settings

FIGHT_STEPS, SAVE_EVERY = 1200, 4  # up to a minute; neighbouring steps are nearly the same, so every 4th is saved
SLIP_CHANCE, SLIP_STEPS = 0.05, 5  # the planner's mistakes on purpose: a random move, held a quarter second
TEMPERATURE = 0.25                 # damage points; a move this much worse than the best gets 37% of its odds


@dataclass
class Job:
    boss: str
    recording: Path       # the fight starts from a moment of this one
    seed: int             # the same seed gives the same fight
    output: Path
    player: Path | None = None  # checkpoint of the model that plays; None: the planner
    planner: dict = field(default_factory=dict)  # planner.Settings from the recipe


def odds(values: np.ndarray) -> list[float]:
    weights = np.exp((values - values.max()) / TEMPERATURE)
    return [round(float(weight), 4) for weight in weights / weights.sum()]


@functools.lru_cache(maxsize=1)
def load_player(checkpoint: Path):
    """The model as the mod plays it with Move Randomness 1: a function (observation, held move, rng) -> move."""
    import torch
    import ai_server
    torch.set_num_threads(1)
    model, encoder = ai_server.load_policy(checkpoint, torch.device("cpu"))
    settings = argparse.Namespace(temperature=1.0, redraw=0.125, keep_ratio=0.4)
    return lambda observation, held, rng: ai_server.answer(observation, model, encoder, "cpu", settings, held, rng)[0]


def play_and_save(job: Job) -> None:
    """Play one fight and write it to job.output. Half the fights start at the start, half at any moment of the recording.
    When the planner plays, it makes mistakes on purpose, so the data shows how to get out of trouble. When a model plays,
    the planner only rates the moves: that covers the trouble this model gets into."""
    rng = np.random.default_rng(job.seed)
    with gzip.open(job.recording, "rt", encoding="utf-8") as stream:
        meta, *steps, _ = list(stream)
    start = 1 if rng.random() < 0.5 else int(rng.integers(1, max(2, len(steps) - 200)))
    fight = load_fight(job.boss)(json.loads(steps[start])["observation"], job.seed)
    planner = Planner(Settings(**job.planner))
    player = load_player(job.player) if job.player else None

    rows, held, slip, slipped = [], None, 0, 0
    for n in range(FIGHT_STEPS):
        save = n % SAVE_EVERY == 0
        observation = fight.observation() if save or player else None
        if save:
            values = planner.values(fight, elapsed=SAVE_EVERY if player else 1)
            rows.append({"record_type": "step", "tick": n * TICKS, "observation": observation, "action_source": "planner",
                         "move_odds": odds(values), "terminated": False, "truncated": False})
        if player:
            held = player(observation, held, rng)
        else:
            if slip == 0 and rng.random() < SLIP_CHANCE:
                slip, slipped = SLIP_STEPS, int(rng.integers(9))
            best = int(planner.values(fight, held, elapsed=0 if save else 1).argmax())  # a saved step was rated just above
            held, slip = (slipped, slip - 1) if slip else (best, 0)
        if save:
            rows[-1]["action_executed"] = held
        fight.step(held)
        if fight.over:
            break

    outcome = fight.over or "timeout"
    rows[-1]["truncated" if outcome == "timeout" else "terminated"] = True
    name = job.output.name.removesuffix(".jsonl.gz")
    meta = {**json.loads(meta), "episode_id": name, "simulated": True, "decision_cadence_ticks": TICKS * SAVE_EVERY,
            "started_from": f"{job.recording.name} step {start}"}
    summary = {"record_type": "episode_summary", "outcome": outcome, "total_steps": len(rows), "duration_sec": (n + 1) / 20,
               "hits": fight.w.p.hits}
    text = "".join(json.dumps(row, separators=(",", ":")) + "\n" for row in (meta, *rows, summary))
    partial = job.output.with_suffix(".partial")  # a fight is there whole or not at all, so a stopped run can go on
    partial.write_bytes(gzip.compress(text.encode(), compresslevel=3, mtime=0))
    partial.replace(job.output)
