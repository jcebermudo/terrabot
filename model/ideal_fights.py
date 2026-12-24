"""Make "ideal" copies of recorded fights: every hit that could have been dodged is dodged.

Usage:
    python ideal_fights.py --check                     compare the simulation with the recordings
    python ideal_fights.py --output ../data-ideal      write the new fights (--recordings ../data by default)

How it works, for each hit in a fight
    1. Go back 20 steps (1 s) before the hit, or to just after the previous hit if that is later. If nothing works
       from there, go back 30.
    2. Try about 2,700 other ways to move from there. Each one keeps the human's moves for a while, then changes.
       ideal_physics.py works out where the player ends up, and the boss reacts: worm heads steer toward the new
       position, and an Eye of Cthulhu dash that starts later is aimed at it.
    3. Of those that aren't hit up to half a second past the original hit, keep the one with the best mix of
       distance to the boss, staying close to what the human did, and few changes of move (score_plans).
    4. Write it as new steps, with everything the model reads worked out for the new position.

Output, per fight, in the recorder's own format
    <boss>/<fight>.jsonl.gz           the fight, with the steps before each dodged hit marked "replaced". The trainer
                                      only learns from steps marked "human", so it skips them.
    <boss>/<fight>_dodge01.jsonl.gz   one file per dodge. It starts with the recorded step before the dodge, marked
                                      "context", so the trainer sees whether the first new move is a change.
The original recordings are only read.

What is not simulated: the player's arrows hit what they hit in the recording, and an Eye that is hovering keeps
its recorded path. Both are small over 1.5 s.
"""
from __future__ import annotations

import argparse
import copy
import gzip
import json
import math
import pickle
import tempfile
from collections import Counter
from multiprocessing import Pool
from pathlib import Path

import numpy as np

from ideal_physics import HEAD, HEIGHT, TILE, WIDTH, Arena, Players, Worm, move_player

LOOK_BACK = 20      # steps before a hit where the new moves start (the trainer's --hit-window)
LOOK_BACK_MORE = 30 # the same for hits that can't be avoided from there
LOOK_PAST = 10      # steps after the hit that must be safe too
STEP_TICKS = 3
SAFE_GAP = 0.1      # tiles between hitboxes that still count as a miss
WANTED_GAP = 1.5    # tiles; more distance than this earns nothing
SURVIVAL_FIELDS = ("hp_fraction", "healing_cooldown", "net_regen_rate", "dot_dps", "dot_time_remaining")


# ---- Bosses ------------------------------------------------------------------------------------------------------

class WormBoss:
    """The Eater of Worlds reacting to N versions of the player."""

    def __init__(self, fight: Fight, start: int, copies: int):
        self.fight, self.step = fight, start
        self.worm = Worm(fight.threats(start), fight.player(start), copies)

    def tick(self, tick: int, player_x, player_y) -> None:
        self.worm.move(player_x, player_y, self.fight.arena)
        if tick == STEP_TICKS - 1:
            self.step += 1
            self.worm.follow_recording(self.fight.threats(self.step), self.fight.player(self.step))

    def boxes(self):
        """Centers and half sizes of everything that hurts, in pixels."""
        return self.worm.x, self.worm.y, 19.0, 19.0

    def keep(self, which) -> None:
        self.worm.keep(which)

    def changed_fields(self) -> dict[int, dict]:
        """Entity id -> the fields that differ from the recording (version 0)."""
        worm, place = self.worm, {entity_id: k for k, entity_id in enumerate(self.worm.ids)}
        fields = {}
        for k, entity_id in enumerate(worm.ids):
            row = {"x": worm.x[0, k], "y": worm.y[0, k]}
            if worm.kind[k] == HEAD:
                dx, dy = worm.vx[0, k], worm.vy[0, k]
                row |= {"vel_x": dx / TILE, "vel_y": dy / TILE}
            elif worm.leader[k] in place:
                ahead = place[worm.leader[k]]
                dx, dy = worm.x[0, ahead] - worm.x[0, k], worm.y[0, ahead] - worm.y[0, k]
            else:
                dx = dy = 0.0
            if dx or dy:
                row["rotation"] = math.atan2(dy, dx) + math.pi / 2
            fields[entity_id] = row
        return fields


class EyeBoss:
    """The Eye of Cthulhu and its servants on their recorded paths. A dash that starts during the window is turned
    to aim at the new player position, as the game does; from then on it flies straight, so it stays exact."""

    def __init__(self, fight: Fight, start: int, copies: int):
        self.fight, self.step = fight, start
        self.angle = np.zeros(copies)                  # how far the current dash is turned from the recorded one
        self.pivot = np.zeros(2)                       # where the recorded dash started
        self.new_pivot = np.zeros((copies, 2))         # where this version's dash started
        self.path = self.recorded_path()
        self.place(0)

    def recorded_path(self) -> dict[int, np.ndarray]:
        """Entity id -> its center at this step and after each of the next 3 ticks [4, 2]."""
        now, later = self.fight.centers(self.step), self.fight.centers(self.step + 1)
        path = {}
        for entity_id, (x, y, vx, vy) in now.items():
            end = later.get(entity_id, (x + vx * STEP_TICKS, y + vy * STEP_TICKS))
            path[entity_id] = np.linspace((x, y), end[:2], STEP_TICKS + 1)
        self.launch = self.fight.dash_start(self.step)
        if self.launch:  # straight up to the dash's first tick, straight on after it
            tick, at, _ = self.launch
            boss = self.fight.boss_id(self.step)
            start, end = path[boss][0], path[boss][-1]
            path[boss] = np.array([start + (at - start) * t / tick if t <= tick else
                                   at + (end - at) * (t - tick) / (STEP_TICKS - tick) for t in range(STEP_TICKS + 1)]
                                  if tick else [at + (end - at) * t / STEP_TICKS for t in range(STEP_TICKS + 1)])
        return path

    def turned(self, point) -> np.ndarray:
        """Recorded boss position -> this version's [N, 2]."""
        dx, dy = np.asarray(point) - self.pivot
        cos, sin = np.cos(self.angle), np.sin(self.angle)
        return self.new_pivot + np.stack([dx * cos - dy * sin, dx * sin + dy * cos], axis=-1)

    def place(self, tick: int) -> None:
        boss = self.fight.boss_id(self.step)
        spots = [self.turned(path[tick]) if entity_id == boss else np.broadcast_to(path[tick], (len(self.angle), 2))
                 for entity_id, path in self.path.items()]
        self.ids = list(self.path)
        sizes = [self.fight.size(self.step, entity_id) for entity_id in self.ids]
        self.x, self.y = (np.stack([spot[:, axis] for spot in spots], axis=1) for axis in (0, 1))
        self.half_x, self.half_y = (np.array([size[axis] / 2 for size in sizes]) for axis in (0, 1))

    def tick(self, tick: int, player_x, player_y) -> None:
        if self.launch and self.launch[0] == tick:
            _, at, recorded_angle = self.launch
            spot = self.turned(at)
            self.pivot, self.new_pivot = at, spot
            self.angle = np.arctan2(player_y - spot[:, 1], player_x - spot[:, 0]) - recorded_angle
        self.place(tick + 1)
        if tick == STEP_TICKS - 1:
            self.step += 1
            self.path = self.recorded_path()
            self.place(0)

    def boxes(self):
        return self.x, self.y, self.half_x, self.half_y

    def keep(self, which) -> None:
        self.angle, self.new_pivot = self.angle[which], self.new_pivot[which]
        self.x, self.y = self.x[which], self.y[which]

    def changed_fields(self) -> dict[int, dict]:
        boss, angle = self.fight.boss_id(self.step), float(self.angle[0])
        fields = {entity_id: {"x": self.x[0, k], "y": self.y[0, k]} for k, entity_id in enumerate(self.ids)}
        if angle and boss in fields:
            _, _, vx, vy = self.fight.centers(self.step)[boss]
            cos, sin = math.cos(angle), math.sin(angle)
            fields[boss] |= {"vel_x": (vx * cos - vy * sin) / TILE, "vel_y": (vx * sin + vy * cos) / TILE, "turn": angle}
        return fields


# ---- A recorded fight --------------------------------------------------------------------------------------------

class Fight:
    def __init__(self, path: Path, arena_tiles: dict | None = None):
        with gzip.open(path, "rt", encoding="utf-8") as stream:
            self.meta, *self.steps, self.summary = [json.loads(line) for line in stream if line.strip()]
        self.path, self.boss = path, self.meta["boss"]
        self.actions = np.array([step["action_executed"] for step in self.steps])
        self.arena = Arena({**(arena_tiles or {}), **self.tiles()}, self.boss)

    def tiles(self) -> dict[tuple[int, int], int]:
        rows = {}
        for step in self.steps:
            player, grid = step["observation"]["player"], step["observation"]["terrain_33x33"]
            left, top = int(player["abs_x"]) - 16, int(player["abs_y"]) - 16
            for row in range(33):
                rows.setdefault((left, top + row), grid[row * 33:row * 33 + 33])
        return {(left + i, y): int(code) for (left, y), row in rows.items() for i, code in enumerate(row)}

    def player(self, i: int) -> dict:
        return self.steps[i]["observation"]["player"]

    def threats(self, i: int) -> list[dict]:
        return [e for e in self.steps[i]["observation"]["entities"] if e["is_hostile"] and e["damage"] > 0]

    def centers(self, i: int) -> dict[int, tuple]:
        player = self.player(i)
        return {e["entity_id"]: ((e["rel_x"] + player["abs_x"]) * TILE, (e["rel_y"] + player["abs_y"]) * TILE,
                                 e["vel_x"] * TILE, e["vel_y"] * TILE) for e in self.threats(i)}

    def size(self, i: int, entity_id: int) -> tuple[float, float]:
        return next((e["hitbox_width"] * TILE, e["hitbox_height"] * TILE)
                    for e in self.threats(i) if e["entity_id"] == entity_id)

    def boss_part(self, i: int) -> dict | None:
        return next((e for e in self.threats(i) if e["entity_category"] == "boss"), None)

    def boss_id(self, i: int) -> int | None:
        part = self.boss_part(i)
        return part and part["entity_id"]

    def dash_start(self, i: int) -> tuple[int, np.ndarray, float] | None:
        """If the Eye starts a dash between steps i and i + 1: (ticks after step i, where it was, the dash's angle).
        raw_ai[1] is 2 while dashing and raw_ai[2] counts the dash's ticks (BOSS_AI.md)."""
        now, later = self.boss_part(i), self.boss_part(i + 1)
        if not now or not later or later["raw_ai"][1] != 2 or later["raw_ai"][0] not in (0, 3):
            return None
        if now["raw_ai"][1] == 2 and now["raw_ai"][2] < later["raw_ai"][2]:
            return None
        moves = min(int(later["raw_ai"][2]) + 1, STEP_TICKS)
        x, y, vx, vy = self.centers(i + 1)[later["entity_id"]]
        return STEP_TICKS - moves, np.array([x - vx * moves, y - vy * moves]), math.atan2(vy, vx)

    def make_boss(self, start: int, copies: int):
        return (WormBoss if self.boss == "eater-of-worlds" else EyeBoss)(self, start, copies)


def find_hits(steps: list[dict]) -> list[int]:
    """As train_behavioral_cloning.find_hits: the steps where hit immunity jumps up."""
    immunity = [step["observation"]["player"]["immunity_time_remaining"] for step in steps]
    return [i for i in range(1, len(steps)) if immunity[i] > immunity[i - 1] + 0.05]


# ---- Finding a dodge ---------------------------------------------------------------------------------------------

def gap_to_boss(players: Players, boss) -> np.ndarray:
    """[N] smallest distance between the player's hitbox and anything that hurts, in tiles. Below 0 they overlap."""
    x, y, half_x, half_y = boss.boxes()
    if not x.shape[1]:
        return np.full(len(players.x), 99.0)
    player_x, player_y = players.center
    return np.maximum(np.abs(x - player_x[:, None]) - half_x - WIDTH / 2,
                      np.abs(y - player_y[:, None]) - half_y - HEIGHT / 2).min(axis=1) / TILE


def simulate(fight: Fight, start: int, plans: np.ndarray, drop_hit: bool = True):
    """Play plans [N, L] from step start. Returns ([N] smallest gap while the player could be hit, [N] first step
    with a hit or L). With drop_hit a version stops when it is hit, which saves most of the work."""
    count, length = plans.shape
    players, boss = Players.from_step(fight.player(start), count), fight.make_boss(start, count)
    smallest, hit_at, alive = np.full(count, 99.0), np.full(count, length), np.arange(count)
    for n in range(length):
        for tick in range(STEP_TICKS):
            players = move_player(players, plans[alive, n], fight.arena)
            boss.tick(tick, *players.center)
            gap = np.where(players.immune > 0, 99.0, gap_to_boss(players, boss))
            smallest[alive] = np.minimum(smallest[alive], gap)
        hit_at[alive] = np.where((smallest[alive] < 0) & (hit_at[alive] == length), n, hit_at[alive])
        if drop_hit:
            safe = smallest[alive] >= SAFE_GAP
            alive, players = alive[safe], players.pick(safe)
            boss.keep(safe)
            if not len(alive):
                break
    return smallest, hit_at


def make_plans(recorded: np.ndarray, length: int) -> np.ndarray:
    """[N, length] ways to move: the human's moves up to some step, then one move for a while, then another."""
    base = np.concatenate([recorded, np.full(length, recorded[-1])])[:length]
    plans = set()
    for first in range(0, min(len(recorded), 17), 2):
        for a in range(9):
            for hold in (2, 4, 7, 11, length):
                second = min(first + hold, length)
                for b in range(9) if second < length else (a,):
                    plan = base.copy()
                    plan[first:second], plan[second:] = a, b
                    plans.add(tuple(plan))
        for side in range(3):  # jump, let go for one step, double jump, then run on
            plan = base.copy()
            for step, move in enumerate([side + 3] * 5 + [side] + [side + 3] * 5):
                plan[min(first + step, length - 1)] = move
            plan[min(first + 11, length - 1):] = side
            plans.add(tuple(plan))
    return np.array(sorted(plans))


def score_plans(plans: np.ndarray, gaps: np.ndarray, recorded: np.ndarray) -> np.ndarray:
    """Higher is better. Distance counts most, then doing what the human did, then few changes of move."""
    same = (plans[:, :len(recorded)] == recorded).mean(axis=1)
    changes = (np.diff(plans, axis=1) != 0).sum(axis=1)
    return np.where(gaps < SAFE_GAP, -np.inf, np.minimum(gaps, WANTED_GAP) / WANTED_GAP + 0.5 * same - 0.1 * changes)


def find_dodge(fight: Fight, start: int, hit: int) -> tuple[np.ndarray, float] | None:
    """The best moves from step start that avoid the hit, and their gap to the boss, or None if every try is hit."""
    length = min(hit - start + LOOK_PAST, len(fight.steps) - 1 - start)
    recorded = fight.actions[start:hit]
    plans = make_plans(recorded, length)
    gaps, _ = simulate(fight, start, plans)
    scores = score_plans(plans, gaps, recorded)
    best = int(scores.argmax())
    return (plans[best], float(gaps[best])) if np.isfinite(scores[best]) else None


# ---- Writing the new steps ---------------------------------------------------------------------------------------

def play(fight: Fight, start: int, moves: np.ndarray, hit: int) -> list[dict] | None:
    """The steps of one dodge, or None if the new path leaves the tiles the recording knows."""
    players, boss, steps = Players.from_step(fight.player(start)), fight.make_boss(start, 1), []
    for n, move in enumerate(moves):
        i = start + n
        observation = new_observation(fight, i, min(i, hit - 1), players, boss)
        if observation is None:
            return None
        steps.append({**fight.steps[i], "observation": observation, "action_executed": int(move),
                      "action_source": "human", "synthetic": True, "terminated": False, "truncated": False})
        for tick in range(STEP_TICKS):
            players = move_player(players, np.array([move]), fight.arena)
            boss.tick(tick, *players.center)
    return steps


def new_observation(fight: Fight, i: int, healthy: int, players: Players, boss) -> dict | None:
    """Recorded step i with the player and the boss where the simulation has them. healthy: the last step before the
    hit, which health and its timers come from."""
    observation = copy.deepcopy(fight.steps[i]["observation"])
    center_x, center_y = (float(value[0]) for value in players.center)
    terrain = fight.arena.window(center_x, center_y)
    if terrain is None:
        return None
    observation["terrain_33x33"] = terrain
    grounded, on_platform = (bool(value[0]) for value in players.ground(fight.arena))
    observation["player"] |= {
        "vel_x": float(players.vx[0]) / TILE, "vel_y": float(players.vy[0]) / TILE,
        "frac_tile_x": center_x % TILE / TILE, "frac_tile_y": center_y % TILE / TILE,
        "abs_x": center_x / TILE, "abs_y": center_y / TILE,
        "is_grounded": grounded, "is_on_platform": on_platform,
        "jump_time_remaining": int(players.jump[0]) / 60, "prev_jump_held": not bool(players.released[0]),
        "extra_jumps_available": int(players.cloud[0]), "immunity_time_remaining": int(players.immune[0]) / 60,
        **{key: fight.player(healthy)[key] for key in SURVIVAL_FIELDS},
    }
    changed = boss.changed_fields()
    for entity in observation["entities"]:
        entity["rel_x"] += fight.player(i)["abs_x"] - center_x / TILE
        entity["rel_y"] += fight.player(i)["abs_y"] - center_y / TILE
        if new := changed.get(entity["entity_id"]):
            entity["rel_x"], entity["rel_y"] = float(new["x"] - center_x) / TILE, float(new["y"] - center_y) / TILE
            entity["rotation"] = float(new.get("rotation", entity["rotation"] + new.get("turn", 0.0)))
            entity |= {key: float(new[key]) for key in ("vel_x", "vel_y") if key in new}
        if entity["is_selected_target"]:
            observation["combat"] |= {"selected_target_rel_x": entity["rel_x"], "selected_target_rel_y": entity["rel_y"]}
    return observation


def improve(job: tuple[Path, Path, Path]) -> Counter:
    """Write one fight's files. Returns counts for the report."""
    path, output, tiles = job
    fight, counts = Fight(path, pickle.loads(tiles.read_bytes())[path.name.split("_")[0]]), Counter(fights=1)
    replaced, previous = set(), -1
    for hit in find_hits(fight.steps):
        starts = sorted({max(hit - back, previous + 1, 1) for back in (LOOK_BACK, LOOK_BACK_MORE)}, reverse=True)
        previous = hit
        counts["hits"] += 1
        steps = None
        for start in starts:
            if found := find_dodge(fight, start, hit) if hit - start >= 3 else None:
                steps = play(fight, start, found[0], hit)
            if steps:
                break
        if not steps:
            counts["not_dodged"] += 1
            continue
        counts["dodged"] += 1
        counts["moves_changed"] += int((found[0][:hit - start] != fight.actions[start:hit]).sum())
        counts["steps_before_hits"] += hit - start
        counts["gap_x100"] += round(100 * min(found[1], WANTED_GAP))
        for step in steps:
            counts[f"action_{step['action_executed']}"] += 1
        replaced.update(range(start, hit))
        counts["new_steps"] += len(steps)
        steps = [{**fight.steps[start - 1], "action_source": "context"}, *steps]
        steps[-1]["terminated"] = True  # the reader expects the last step to end the fight
        name = f"{fight.meta['episode_id']}_dodge{counts['dodged']:02d}"
        write(output / fight.boss / f"{name}.jsonl.gz", {**fight.meta, "episode_id": name, "synthetic": True}, steps,
              {**fight.summary, "total_steps": len(steps), "duration_sec": len(steps) / 20})
    counts["replaced_steps"] += len(replaced)

    for i in replaced:
        fight.steps[i] = {**fight.steps[i], "action_source": "replaced"}
    write(output / fight.boss / path.name, fight.meta, fight.steps, fight.summary)
    return counts


def read_tiles(path: Path) -> tuple[str, dict]:
    fight = Fight(path)
    return path.name.split("_")[0], fight.tiles()


def write(path: Path, meta: dict, steps: list[dict], summary: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with gzip.open(path, "wt", encoding="utf-8", compresslevel=4) as stream:
        for row in (meta, *steps, summary):
            stream.write(json.dumps(row, separators=(",", ":")) + "\n")


# ---- Checking ----------------------------------------------------------------------------------------------------

def check(path: Path) -> Counter:
    """Play the recorded moves through the simulation and compare it with the recording, and with its hits."""
    fight, counts = Fight(path), Counter(fights=1)
    hits = find_hits(fight.steps)
    for hit in hits:  # the recorded moves must end in the recorded hit
        start = max([hit - LOOK_BACK, 1] + [h + 1 for h in hits if h < hit])
        if hit - start >= 3:
            _, hit_at = simulate(fight, start, fight.actions[None, start:min(hit + 3, len(fight.steps) - 1)], drop_hit=False)
            counts["hits"] += 1
            counts["hits_reproduced"] += abs(start + int(hit_at[0]) + 1 - hit) <= 1
    near_hit = {i for hit in hits for i in range(hit, hit + LOOK_BACK)}
    for start in range(1, len(fight.steps) - LOOK_BACK - 1, 97):
        if near_hit & set(range(start, start + LOOK_BACK)):
            continue
        steps = play(fight, start, fight.actions[start:start + LOOK_BACK], len(fight.steps))
        if steps is None:
            counts["left_known_tiles"] += 1
            continue
        for n, step in enumerate(steps):
            compare(step["observation"], fight.steps[start + n]["observation"], counts)
    return counts


def compare(new: dict, old: dict, counts: Counter) -> None:
    counts["steps"] += 1
    counts["terrain_same"] += new["terrain_33x33"] == old["terrain_33x33"]
    player_same = all(abs(float(new["player"][key]) - float(old["player"][key])) < 0.02
                      for key in old["player"] if isinstance(old["player"][key], (int, float)) and "frac" not in key
                      and key not in SURVIVAL_FIELDS)
    counts["player_same"] += player_same
    if not player_same:
        for key, value in old["player"].items():
            if isinstance(value, (int, float)) and abs(float(new["player"][key]) - float(value)) >= 0.02:
                counts[f"player_differs_{key}"] += 1
    for a, b in zip(new["entities"], old["entities"]):
        if b["is_hostile"] and b["damage"] > 0 and max(abs(b["rel_x"]), abs(b["rel_y"])) < 30:
            counts["entities"] += 1
            counts["entity_within_0.1_tile"] += math.hypot(a["rel_x"] - b["rel_x"], a["rel_y"] - b["rel_y"]) < 0.1
            counts["entity_within_1_tile"] += math.hypot(a["rel_x"] - b["rel_x"], a["rel_y"] - b["rel_y"]) < 1
            counts["rotation_same"] += math.cos(a["rotation"] - b["rotation"]) > 0.99


def main() -> None:
    parser = argparse.ArgumentParser(description="Make copies of recorded fights in which the hits are dodged.")
    parser.add_argument("--recordings", type=Path, default=Path("../data"))
    parser.add_argument("--output", type=Path, help="folder for the new fights; it must not exist yet")
    parser.add_argument("--check", action="store_true", help="only compare the simulation with the recordings")
    parser.add_argument("--workers", type=int, default=6)
    args = parser.parse_args()
    if not args.check and (args.output is None or args.output.exists()):
        parser.error("give --output a folder that doesn't exist yet, or use --check")

    paths = sorted(args.recordings.rglob("*.jsonl.gz"), key=lambda path: -path.stat().st_size)
    totals: dict[str, Counter] = {}
    with Pool(args.workers) as pool, tempfile.TemporaryDirectory() as temporary:
        if args.check:
            jobs = pool.imap(check, paths)
        else:  # a dodge can leave the tiles its own fight saw, so every fight gets the tiles of all fights in the arena
            arenas: dict[str, dict] = {}
            for boss, tiles in pool.imap_unordered(read_tiles, paths):
                arenas.setdefault(boss, {}).update(tiles)
            shared = Path(temporary) / "tiles.pickle"
            shared.write_bytes(pickle.dumps(arenas))
            jobs = pool.imap(improve, [(path, args.output, shared) for path in paths])
        for path, counts in zip(paths, jobs):
            totals.setdefault(path.name.split("_")[0], Counter()).update(counts)
    for boss, counts in sorted(totals.items()):
        print(boss, json.dumps(dict(sorted(counts.items()))))


if __name__ == "__main__":
    main()
