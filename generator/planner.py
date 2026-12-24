"""The "ideal" player: tries about 490 ways to move over the next 2 seconds of a simulated fight and rates the 9 moves
by how the best of them turns out. Nothing here is learned, and nothing is about one boss: a boss with dashes or
projectiles may need more kinds of plans in plan_family."""
from __future__ import annotations

from dataclasses import dataclass

import numpy as np

from game import SimFight


@dataclass
class Settings:
    steps: int = 40           # how far ahead, in decisions (20 per second)
    wanted: float = 3.0       # tiles; closer to the boss than this costs something even without a hit
    closeness: float = 10.0   # what being right next to it the whole time costs, in damage points
    half_life: float = 120.0  # ticks after which a hit counts half as much
    change: float = 0.05      # what each change of move costs


def plan_family(steps: int) -> np.ndarray:
    """Every plan that holds one move, then another, plus double jumps and there-and-back moves."""
    plans = {(a,) * steps for a in range(9)}
    for a in range(9):
        for b in range(9):
            if a != b:
                plans |= {(a,) * hold + (b,) * (steps - hold) for hold in (1, 2, 4, 7, 11, 16)}
    for side in range(3):
        for wait in (0, 3, 6):
            for after in range(3):
                double_jump = (side,) * wait + (side + 3,) * 5 + (side,) + (side + 3,) * 4
                plans.add(double_jump + (after,) * (steps - len(double_jump)))
        for down in (1, 2, 4):
            for between in (4, 8):
                drops = ((side + 6,) * down + (side,) * between) * 4
                plans.add((drops + (side,) * steps)[:steps])
    return np.array(sorted(plans), np.uint8)


class Planner:
    def __init__(self, settings: Settings = Settings()):
        self.settings, self.family = settings, plan_family(settings.steps)
        self.last: np.ndarray | None = None

    def values(self, fight: SimFight, current: int | None = None, elapsed: int = 1) -> np.ndarray:
        """[9] how good each move is now: minus the damage expected with the best plan that starts with it.
        current: the move being held, if keeping it should count as one change less. elapsed: decisions since the
        last call."""
        s, plans = self.settings, self.family
        if self.last is not None:  # carry on with the last plan, too, whatever its shape
            shifted = np.concatenate([self.last[elapsed:], np.repeat(self.last[-1], elapsed)])
            plans = np.concatenate([plans, np.stack([np.concatenate([[a], shifted[1:]]) for a in range(9)]).astype(np.uint8)])
        damage, closeness, _ = fight.grade(plans, s.wanted, s.half_life).T
        changes = (np.diff(plans, axis=1) != 0).sum(axis=1) + (plans[:, 0] != current if current is not None else 0)
        score = -damage - s.closeness * closeness - s.change * changes
        self.last = plans[int(score.argmax())]
        best = np.full(9, -np.inf)
        np.maximum.at(best, plans[:, 0], score)
        return best
