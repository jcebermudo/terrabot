"""Does RL learn from the right thing? Run it after a change in rl/ or mod/RL/. It needs the game, but no model and no saved fights.

    model/.venv/bin/python rl/tests/check.py

    1. Points: a won and a lost fight score what rl/README.md says.
    2. Credit: a point counts for the moves that led to it, and not for another fight's.
    3. Learning: a move that earns points becomes more likely, and a high BC cost keeps the model as it was.

These mistakes don't stop a run, it would only learn the wrong thing. What does stop a run, or shows in its progress line, isn't checked.
"""
from __future__ import annotations

import sys
from copy import deepcopy
from pathlib import Path

import numpy as np
import torch

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "helpers"))
from env import BossFight  # first: it makes the files in model/ and headless/ importable
import headless
from helpers.encoder import ENTITY_LABELS, ObservationEncoder
from helpers.policy import TerrabotPolicy
from ppo import FUTURE, TRACE, give_credit, learn, predict_all

CPU = torch.device("cpu")
STAND_STILL, JUMP = 0, 3  # ACTION_LABELS in model/helpers/recordings.py


def main() -> None:
    points, moments = check_points()
    results = {"points": points, "credit": check_credit(), "learning": check_learning(moments)}
    for name, right in results.items():
        print(f"{'ok' if right else 'FAILED':6}  {name}")
    raise SystemExit(not all(results.values()))


# ---- 1. Points ---------------------------------------------------------

def check_points() -> tuple[bool, list[dict]]:
    """A player who stands still beats Skeletron and dies against the Wall of Flesh. Also returns the moments of the won fight."""
    headless.prepare()
    env = BossFight(ObservationEncoder({key: [] for key in ENTITY_LABELS}))
    try:
        won, points, health, lost, moments = fight(env, "skeletron")
        died, points_dead, _, lost_dead, _ = fight(env, "wall-of-flesh")
    finally:
        env.close()
    print(f"        Skeletron: {won}, {points:.2f} points, {lost:.2f} bars of health lost\n"
          f"        Wall of Flesh: {died}, {points_dead:.2f} points, {lost_dead:.2f} bars of health lost")
    return (won == "victory" and abs(points - (1 + health - 0.5 * lost)) < 1e-6  # 1 for winning, up to 1 for the boss's health
            and died == "player_death" and lost_dead > 0.99 and points_dead <= -0.5), moments


def fight(env: BossFight, boss: str) -> tuple[str, float, float, float, list[dict]]:
    """One fight, always with the same dice: how it ended, its points, the boss's health at the first decision (auto-combat shoots
    before it), the health the player lost, and every moment."""
    sample, info = env.reset(options={"boss": boss, "fight": 1})
    health = info["raw"]["encounter"]["encounter_hp_fraction"]
    points, lost, moments, ended = 0.0, 0.0, [], False
    while not ended:
        moments.append(sample)
        sample, gained, ended, _, info = env.step(STAND_STILL)
        points, lost = points + gained, lost + info["lost"]
    return info["outcome"], points, health, lost, moments


# ---- 2. Credit ---------------------------------------------------------

def check_credit() -> bool:
    """Three moves, and the last one earns a point."""
    def credit(end, expected):
        return give_credit(np.array([0, 0, 1]), np.array(end), np.array(expected), 0.0)
    reach = FUTURE * TRACE
    return (np.allclose(credit([0, 0, 1], [0, 0, 0]), [reach ** 2, reach, 1])            # earlier moves get a little less
            and np.allclose(credit([0, 1, 1], [0, 0, 0]), [0, 0, 1])                     # a fight ended before the last move
            and np.allclose(credit([0, 0, 1], [FUTURE ** 2, FUTURE, 1]), 0, atol=1e-6))  # no better than expected


# ---- 3. Learning -------------------------------------------------------

def check_learning(moments: list[dict]) -> bool:
    """A new network, for which every move is about equally likely. Only jumping earns a point, for four rounds."""
    torch.manual_seed(1)
    np.random.seed(1)
    new = TerrabotPolicy({key: 1 for key in ENTITY_LABELS}).eval()
    before, after = chances(new, moments)[:, JUMP].mean(), {}
    for bc_cost in (0.0, 100.0):
        model, critic = deepcopy(new), deepcopy(new)
        optimizers = [torch.optim.Adam(network.parameters(), lr=3e-4) for network in (model, critic)]
        for _ in range(4):
            moves = [int(np.random.choice(9, p=p)) for p in chances(model, moments)]
            samples = [{**moment, "action": move} for moment, move in zip(moments, moves)]
            size = len(samples)
            learn(model, critic, new, optimizers, [{
                "samples": samples, "drawn": [True] * size, "points": [float(move == JUMP) for move in moves], "end": [1] * size,
                "boss": ["skeletron"] * size, "next": samples[0]}], {"skeletron": bc_cost}, False, CPU)
        after[bc_cost] = chances(model, moments)[:, JUMP].mean()
    print(f"        the chance of a jump: from {before:.0%} to {after[0.0]:.0%}, and to {after[100.0]:.0%} with a high BC cost")
    return after[0.0] > before + 0.1 and abs(after[100.0] - before) < 0.03


def chances(model, moments: list[dict]) -> np.ndarray:
    """The chance of each of the 9 moves, for every moment."""
    found = predict_all(model, [{**moment, "action": 0} for moment in moments], CPU)[0].exp().numpy().astype(np.float64)
    return found / found.sum(1, keepdims=True)


if __name__ == "__main__":
    main()
