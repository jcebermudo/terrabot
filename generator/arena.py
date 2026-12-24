"""Print the arena as the recordings saw it, in world tiles: what a new boss's sim.py needs for its Arena.

    python generator/arena.py eater-of-worlds
"""
from __future__ import annotations

import sys
from collections import defaultdict
from itertools import groupby

from game import find_recordings, read_steps

NAMES = {"1": "solid", "3": "platform"}  # 2 is empty; mod/State/Features/7_TerrainFeatures.cs has the others


def seen_rows(boss: str) -> dict[int, dict[int, str]]:
    """{row: {x: tile class}} from the 33 x 33 tiles around the player, every quarter second."""
    rows = defaultdict(dict)
    for path in find_recordings(boss):
        for step in read_steps(path)[::5]:
            player, tiles = step["observation"]["player"], step["observation"]["terrain_33x33"]
            left, top = int(player["abs_x"]) - 16, int(player["abs_y"]) - 16
            for i, tile in enumerate(tiles):
                rows[top + i // 33][left + i % 33] = tile
    return rows


def runs(row: dict[int, str]) -> str:
    """'platform 840-959, solid 970-985': neighbouring tiles of one class, without the empty ones."""
    # Neighbours of one class have the same (class, x - position in the sorted list).
    groups = groupby(enumerate(sorted(row.items())), key=lambda item: (item[1][1], item[1][0] - item[0]))
    spans = [(kind, [x for _, (x, _) in items]) for (kind, _), items in groups if kind != "2"]
    return ", ".join(f"{NAMES.get(kind, 'class ' + kind)} {xs[0]}-{xs[-1]}" for kind, xs in spans) or "empty"


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit(__doc__)
    rows = {y: (min(row), max(row), runs(row)) for y, row in sorted(seen_rows(sys.argv[1]).items())}
    for content, group in groupby(rows.items(), key=lambda item: item[1][2]):
        same = list(group)
        first, last = same[0][0], same[-1][0]
        left, right = min(row[0] for _, row in same), max(row[1] for _, row in same)
        print(f"row {first}{f' to {last}' if last > first else ''}, seen x {left}-{right}: {content}")
