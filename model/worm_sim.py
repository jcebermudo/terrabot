"""A simulated Eater of Worlds fight that produces the same observations as the mod's recorder.

worm_sim.c has the rules, from Terraria's decompiled code. This file builds it with the system's C compiler, starts
fights from a recorded step, and turns the simulated state back into an observation.

    python worm_sim.py ../data/eater-of-worlds      compare the simulation with the recorded fights
"""
from __future__ import annotations

import ctypes
import gzip
import json
import math
import subprocess
import sys
import tempfile
from collections import Counter
from ctypes import c_float, c_int32, c_uint64
from multiprocessing import Pool
from pathlib import Path

import numpy as np

SEGS, ARROWS, TILE, TICKS = 72, 8, 16.0, 3
HEAD, BODY, TAIL = 13, 14, 15
WORM_LIFE = 67 * 150
DAMAGE = {HEAD: 22, BODY: 13, TAIL: 11}
ROOM = (830, 609, 969, 658)  # arena B's inside, in tiles, both ends included (context/notes/WORLD.md)
PLATFORMS = (635, 641, 647, 653)  # rows, x 840 to 959


class CPlayer(ctypes.Structure):
    _fields_ = [(name, c_float) for name in ("x", "y", "vx", "vy")] + \
               [(name, c_int32) for name in ("jump", "released", "cloud", "immune", "flight")]


class CWorld(ctypes.Structure):
    _fields_ = [("p", CPlayer)] + [(name, c_int32) for name in ("hp", "potion", "regen_time", "regen_count", "n")] + \
               [(name, c_float * SEGS) for name in ("x", "y", "vx", "vy")] + \
               [(name, c_int32 * SEGS) for name in ("type", "lead", "follow", "life", "fire", "dig", "id")] + \
               [(name, c_float * ARROWS) for name in ("ax", "ay", "avx", "avy")] + [("age", c_int32 * ARROWS)] + \
               [(name, c_int32) for name in ("cooldown", "target", "tick", "hits", "damage", "regen")] + \
               [("state", c_int32 * SEGS), ("since", c_int32 * SEGS), ("rng", c_uint64)]


class CArena(ctypes.Structure):
    _fields_ = [(name, c_int32) for name in ("x0", "y0", "w", "h")] + [("code", ctypes.c_void_p), ("blocks", ctypes.c_void_p)]


def build() -> ctypes.CDLL:
    source = Path(__file__).with_name("worm_sim.c")
    library = Path(tempfile.gettempdir()) / f"worm_sim_{source.stat().st_mtime_ns}.so"
    if not library.exists():
        partial = library.with_suffix(f".{np.random.randint(1 << 30)}")
        subprocess.run(["cc", "-O3", "-fno-math-errno", "-fno-trapping-math", "-mcpu=native", "-ffp-contract=off", "-shared", "-fPIC", str(source), "-o", str(partial), "-lm"], check=True)
        partial.rename(library)
    return ctypes.CDLL(str(library))


def arena_b() -> np.ndarray:
    """Tile classes of arena B with rock around it: 1 solid, 2 empty, 3 platform."""
    code = np.ones((240, 440), np.uint8)
    x0, y0, x1, y1 = ROOM
    code[y0 - Y0:y1 + 1 - Y0, x0 - X0:x1 + 1 - X0] = 2
    for row in PLATFORMS:
        code[row - Y0, 840 - X0:960 - X0] = 3
    return code


X0, Y0 = 680, 510
CODE = arena_b()
BLOCKS = np.pad((CODE != 2).cumsum(0).cumsum(1), ((1, 0), (1, 0))).astype(np.int32)
ARENA = CArena(X0, Y0, CODE.shape[1], CODE.shape[0], CODE.ctypes.data, BLOCKS.ctypes.data)
LIB = build()


class Fight:
    """One simulated fight. `template` is a recorded observation; it fills in the fields that never change."""

    def __init__(self, observation: dict, seed: int = 1):
        self.template = {key: value for key, value in observation.items() if key not in ("entities", "terrain_33x33")}
        self.w = w = CWorld()
        player = observation["player"]
        w.p = CPlayer(player["abs_x"] * TILE - 10, player["abs_y"] * TILE - 21, player["vel_x"] * TILE, player["vel_y"] * TILE,
                      round(player["jump_time_remaining"] * 60), not player["prev_jump_held"],
                      player["extra_jumps_available"] > 0, round(player["immunity_time_remaining"] * 60),
                      player["flight_time_fraction"] > 0)
        w.hp, w.potion = round(player["hp_fraction"] * 100), round(player["healing_cooldown"] * 60)
        w.regen, w.regen_time = round(player["net_regen_rate"] * 2), 3600 if player["hp_fraction"] == 1 else 0
        w.cooldown = round(observation["combat"]["attack_cooldown"] * 60)
        w.age[:] = [-1] * ARROWS
        w.rng = seed * 0x9E3779B97F4A7C15 % (1 << 64) or 1
        w.target = -1
        entities = sorted((e for e in observation["entities"] if e["entity_subtype"] in ("npc:13", "npc:14", "npc:15")),
                          key=lambda e: e["entity_id"])
        place = {e["entity_id"]: k for k, e in enumerate(entities)}
        w.n = len(entities)
        for k, e in enumerate(entities):
            w.id[k], w.type[k] = e["entity_id"], int(e["entity_subtype"][4:])
            w.x[k], w.y[k] = (e["rel_x"] + player["abs_x"]) * TILE - 19, (e["rel_y"] + player["abs_y"]) * TILE - 19
            w.vx[k], w.vy[k] = e["vel_x"] * TILE, e["vel_y"] * TILE
            w.life[k] = round(e["hp_fraction"] * 150)
            w.follow[k] = place.get(int(e["raw_ai"][0]), -1) if w.type[k] != TAIL else -1
            w.lead[k] = place.get(int(e["raw_ai"][1]), -1) if w.type[k] != HEAD else -1
            w.state[k] = w.dig[k] = e["attack_state"] == "burrow_chase"
            w.since[k] = round(e["attack_state_timer"] * 60)
            if e["is_selected_target"]:
                w.target = k

    def copy(self) -> Fight:
        other = object.__new__(Fight)
        other.template, other.w = self.template, CWorld()
        ctypes.pointer(other.w)[0] = self.w
        return other

    def step(self, action: int, shooting: bool = True) -> None:
        """One decision: the action held for 3 ticks."""
        for _ in range(TICKS):
            LIB.world_tick(ctypes.byref(self.w), ctypes.byref(ARENA), int(action), int(shooting))

    def alive(self) -> list[int]:
        return [k for k in range(self.w.n) if self.w.type[k]]

    @property
    def over(self) -> str | None:
        return "player_death" if self.w.hp <= 0 else "victory" if not self.alive() else None

    def life_left(self) -> float:
        return sum(self.w.life[k] for k in self.alive()) / WORM_LIFE

    def grade(self, plans: np.ndarray, wanted: float = 3.0, half_life: float = 60.0) -> np.ndarray:
        """[count, 3] for plans [count, steps]: damage (later hits count less), closeness, tick of the first hit."""
        plans = np.ascontiguousarray(plans, np.uint8)
        out = np.zeros((len(plans), 3), np.float32)
        LIB.grade_plans(ctypes.byref(self.w), ctypes.byref(ARENA), plans.ctypes.data_as(ctypes.c_void_p), len(plans),
                        plans.shape[1], c_float(wanted), c_float(half_life), out.ctypes.data_as(ctypes.c_void_p))
        return out

    def observation(self) -> dict:
        """What the mod would record now (State/Features/*.cs)."""
        w, p = self.w, self.w.p
        center_x, center_y = p.x + 10, p.y + 21
        grounded, on_platform = self.ground()
        entities, target = [], None
        for k in self.alive():
            kind = w.type[k]
            x, y = w.x[k] + 19, w.y[k] + 19
            if kind == HEAD:
                dx, dy = w.vx[k], w.vy[k]
            else:
                dx, dy = w.x[w.lead[k]] + 19 - x, w.y[w.lead[k]] + 19 - y
            entity = {
                "rel_x": (x - center_x) / TILE, "rel_y": (y - center_y) / TILE,
                "vel_x": w.vx[k] / TILE if kind == HEAD else 0, "vel_y": w.vy[k] / TILE if kind == HEAD else 0,
                "hitbox_width": 2.375, "hitbox_height": 2.375, "damage": DAMAGE[kind],
                "rotation": math.atan2(dy, dx) + 1.57, "is_hostile": True, "is_selected_target": k == w.target,
                "entity_category": "boss" if kind == HEAD else "boss_part", "entity_subtype": f"npc:{kind}",
                "hp_fraction": w.life[k] / 150, "is_damageable": True, "individual_phase": "none",
                "attack_state": ("airborne", "burrow_chase", "unknown")[w.state[k]],
                "attack_state_timer": w.since[k] / 60, "entity_id": w.id[k], "name": "Eater of Worlds",
                "raw_ai": [w.id[w.follow[k]] if w.follow[k] >= 0 else 0, w.id[w.lead[k]] if w.lead[k] >= 0 else 0, 0, 0],
            }
            entities.append(entity)
            if k == w.target:
                target = entity
        entities.sort(key=lambda e: math.hypot(e["rel_x"], e["rel_y"]))
        x, y = int(center_x // TILE) - X0, int(center_y // TILE) - Y0
        return {
            "player": {**self.template["player"],
                       "vel_x": p.vx / TILE, "vel_y": p.vy / TILE, "frac_tile_x": center_x % TILE / TILE,
                       "frac_tile_y": center_y % TILE / TILE, "abs_x": center_x / TILE, "abs_y": center_y / TILE,
                       "is_grounded": grounded, "is_on_platform": on_platform, "jump_time_remaining": p.jump / 60,
                       "prev_jump_held": not p.released, "extra_jumps_available": int(p.cloud),
                       "flight_time_fraction": int(p.flight),
                       "hp_fraction": max(w.hp, 0) / 100, "immunity_time_remaining": p.immune / 60,
                       "healing_cooldown": w.potion / 60, "net_regen_rate": w.regen / 2},
            "combat": {**self.template["combat"], "attack_cooldown": w.cooldown / 60, "ready_to_attack": w.cooldown == 0,
                       "selected_target_rel_x": target["rel_x"] if target else 0,
                       "selected_target_rel_y": target["rel_y"] if target else 0,
                       "has_valid_target": target is not None, "line_of_sight_to_target": target is not None},
            "encounter": {**self.template["encounter"], "encounter_hp_fraction": self.life_left()},
            "environment": self.template["environment"],
            "entities": entities,
            "terrain_33x33": "".join(map(str, CODE[y - 16:y + 17, x - 16:x + 17].ravel())),
        }

    def ground(self) -> tuple[bool, bool]:
        """(on a block or platform, on platforms only): MovementFeatures.IsGrounded and IsOnPlatform."""
        p = self.w.p
        if p.vy < 0:
            return False, False
        row = int((p.y + 44) // TILE) - Y0
        under = {int(CODE[row, x - X0]) for x in range(int(p.x // TILE), int((p.x + 19) // TILE) + 1)}
        return bool(under & {1, 3}), 3 in under and 1 not in under


# ---- Checking against recordings ---------------------------------------------------------------------------------

def read_steps(path: Path) -> list[dict]:
    with gzip.open(path, "rt", encoding="utf-8") as stream:
        return [json.loads(line) for line in stream][1:-1]


def check(path: Path) -> Counter:
    """Replay 20 recorded steps (1 s) from many moments, hits included, and compare the result with the recording."""
    steps, counts = read_steps(path), Counter()
    chain = [sorted((e["entity_id"], e["entity_subtype"]) for e in step["observation"]["entities"]) for step in steps]
    for start in range(1, len(steps) - 21, 11):
        if chain[start] != chain[start + 20]:
            continue  # a segment died, and the arrows that did it aren't recorded
        fight = Fight(steps[start]["observation"])
        for step in steps[start:start + 20]:
            fight.step(step["action_executed"], shooting=False)
        real, made = steps[start + 20]["observation"], fight.observation()
        health = [step["observation"]["player"]["immunity_time_remaining"] for step in steps[start:start + 21]]
        hits = sum(b > a + 0.05 for a, b in zip(health, health[1:]))
        kind = "with_hits" if hits or fight.w.hits else "no_hits"
        counts[f"{kind}_windows"] += 1
        counts[f"{kind}_same_number_of_hits"] += fight.w.hits == hits
        off = math.hypot(real["player"]["abs_x"] - made["player"]["abs_x"], real["player"]["abs_y"] - made["player"]["abs_y"])
        counts[f"{kind}_player_within_0.1"] += off < 0.1
        numbers = ("vel_x", "vel_y", "jump_time_remaining", "immunity_time_remaining", "extra_jumps_available",
                   "flight_time_fraction", "is_grounded",
                   "is_on_platform", "prev_jump_held", "healing_cooldown")
        if kind == "no_hits":
            counts["terrain_same"] += real["terrain_33x33"] == made["terrain_33x33"]
            for key in numbers:
                counts[f"differs_{key}"] += abs(float(real["player"][key]) - float(made["player"][key])) > 0.02
        old = {e["entity_id"]: e for e in real["entities"]}
        for e in made["entities"]:
            o = old[e["entity_id"]]
            if max(abs(o["rel_x"]), abs(o["rel_y"])) < 30 and off < 0.1:
                kind = "head" if e["entity_subtype"] == "npc:13" else "body"
                counts[f"{kind}s"] += 1
                counts[f"{kind}_within_0.1"] += math.hypot(e["rel_x"] - o["rel_x"], e["rel_y"] - o["rel_y"]) < 0.1
                counts[f"{kind}_rotation"] += math.cos(e["rotation"] - o["rotation"]) > 0.99
                counts[f"{kind}_state"] += e["attack_state"] == o["attack_state"]
                counts[f"{kind}_timer"] += abs(e["attack_state_timer"] - o["attack_state_timer"]) < 0.03
    return counts


if __name__ == "__main__":
    total = Counter()
    with Pool(6) as pool:
        for counts in pool.imap_unordered(check, sorted(Path(sys.argv[1]).glob("*.jsonl.gz"))):
            total.update(counts)
    for key, value in sorted(total.items()):
        print(f"{key:36} {value}")
