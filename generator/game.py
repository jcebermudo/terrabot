"""What every simulated fight shares: building the C code, the arena, the player, and the recorder's format.

A boss adds a folder in bosses/ with sim.py, sim.c and recipe.toml. Its sim.py has a class Fight(SimFight) that sets
World, arena and lib, and fills in read_enemies, enemies and life_left (see SimFight).
"""
from __future__ import annotations

import ctypes
import gzip
import hashlib
import importlib
import json
import math
import os
import subprocess
import sys
import tempfile
import tomllib
from ctypes import c_float, c_int32
from pathlib import Path

import numpy as np

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
sys.path.insert(0, str(ROOT / "model"))  # recordings.py, encoder.py, ai_server.py and the trainer

TILE = 16.0  # pixels
TICKS = 3    # game ticks per decision


def boss_folder(boss: str) -> Path:
    folder = HERE / "bosses" / boss.replace("-", "_")
    if not (folder / "sim.py").exists():
        names = sorted(path.parent.name.replace("_", "-") for path in HERE.glob("bosses/*/sim.py"))
        raise SystemExit(f"No simulator for {boss!r}. There is one for: {', '.join(names)}. README.md says how to add a boss.")
    return folder


def load_fight(boss: str) -> type[SimFight]:
    return importlib.import_module(f"bosses.{boss_folder(boss).name}.sim").Fight


def load_recipe(boss: str) -> dict:
    path = boss_folder(boss) / "recipe.toml"
    if not path.exists():
        raise SystemExit(f"{path} is missing. Copy another boss's and empty its [simulator] table.")
    return tomllib.loads(path.read_text(encoding="utf-8"))


def find_recordings(boss: str) -> list[Path]:
    paths = sorted((ROOT / "data" / boss).glob("*.jsonl.gz"))
    if not paths:
        raise SystemExit(f"No recordings in data/{boss}. The mod saves them there (mod/README.md, Recorder).")
    return paths


def read_steps(path: Path) -> list[dict]:
    with gzip.open(path, "rt", encoding="utf-8") as stream:
        return [json.loads(line) for line in stream][1:-1]


# ---- C -----------------------------------------------------------------------------------------------------------

class CPlayer(ctypes.Structure):
    _fields_ = [(name, c_float) for name in ("x", "y", "vx", "vy")] + \
               [(name, c_int32) for name in ("jump", "released", "cloud", "immune", "flight", "hp", "potion", "regen_time",
                                             "regen_count", "regen", "cooldown", "hits", "damage")]


class CArena(ctypes.Structure):
    _fields_ = [(name, c_int32) for name in ("x0", "y0", "w", "h")] + [("code", ctypes.c_void_p), ("blocks", ctypes.c_void_p)]


def build(source: Path) -> ctypes.CDLL:
    """Compile a boss's sim.c with the system's C compiler (or the one in $CC) and load it."""
    code = source.read_bytes() + (HERE / "player.h").read_bytes()
    library = Path(tempfile.gettempdir()) / f"terrabot_{source.parent.name}_{hashlib.sha256(code).hexdigest()[:16]}.so"
    if not library.exists():
        partial = library.with_suffix(f".{os.getpid()}")  # several processes may build at once
        # No -ffast-math and no fused multiply-add: every machine should round as the game does.
        subprocess.run([os.environ.get("CC", "cc"), "-O2", "-fno-math-errno", "-fno-trapping-math", "-ffp-contract=off",
                        "-shared", "-fPIC", "-I", str(HERE), str(source), "-o", str(partial), "-lm"], check=True)
        partial.replace(library)
    return ctypes.CDLL(str(library))


class Arena:
    """A room. Tile classes as in the recordings: 1 solid, 2 empty, 3 platform; everything outside the room is solid. For
    an arena without walls or a ceiling, put them where the recordings never reach. arena.py shows what they saw."""

    def __init__(self, room: tuple[int, int, int, int], platforms: list[tuple[int, int, int]], margin: int = 150):
        """room: first x, first y, last x, last y in tiles, both ends inside. platforms: (row, first x, last x)."""
        x0, y0, x1, y1 = room
        self.room, self.x0, self.y0 = room, x0 - margin, y0 - margin
        self.code = np.ones((y1 - y0 + 1 + 2 * margin, x1 - x0 + 1 + 2 * margin), np.uint8)
        self.code[margin:-margin, margin:-margin] = 2
        for row, first, last in platforms:
            self.code[row - self.y0, first - self.x0:last + 1 - self.x0] = 3
        self.blocks = np.pad((self.code != 2).cumsum(0).cumsum(1), ((1, 0), (1, 0))).astype(np.int32)
        height, width = self.code.shape
        self.c = CArena(self.x0, self.y0, width, height, self.code.ctypes.data, self.blocks.ctypes.data)


# ---- One fight ---------------------------------------------------------------------------------------------------

class SimFight:
    """One simulated fight, started from a recorded observation.

    A boss's Fight sets
        World    the C struct as a ctypes.Structure. Its first field is p, a CPlayer; it also has rng (c_uint64).
        arena    an Arena
        lib      build(...). The C code has world_tick(World*, Arena*, action, shooting) and grade_plans (see grade).
    and has
        read_enemies(observation)   fill self.w from the recorded entities
        enemies(x, y)               the entities as the mod records them, for a player whose center is at x, y (pixels)
        life_left()                 the boss's health, 0 to 1
    """
    World: type[ctypes.Structure]
    arena: Arena
    lib: ctypes.CDLL

    def __init__(self, observation: dict, seed: int = 1):
        # Fields the simulation doesn't change (gear, biome, ...) stay as recorded.
        self.template = {key: value for key, value in observation.items() if key not in ("entities", "terrain_33x33")}
        self.w, player = self.World(), observation["player"]
        self.max_hp = player["max_hp"]
        self.w.p = CPlayer(
            x=player["abs_x"] * TILE - 10, y=player["abs_y"] * TILE - 21, vx=player["vel_x"] * TILE, vy=player["vel_y"] * TILE,
            jump=round(player["jump_time_remaining"] * 60), released=not player["prev_jump_held"],
            cloud=player["extra_jumps_available"] > 0, immune=round(player["immunity_time_remaining"] * 60),
            flight=player["flight_time_fraction"] > 0, hp=round(player["hp_fraction"] * self.max_hp),
            potion=round(player["healing_cooldown"] * 60), regen=round(player["net_regen_rate"] * 2),
            regen_time=3600 if player["hp_fraction"] == 1 else 0,  # not recorded, so a guess
            cooldown=round(observation["combat"]["attack_cooldown"] * 60))
        self.w.rng = seed * 0x9E3779B97F4A7C15 % (1 << 64) or 1
        self.read_enemies(observation)

    def read_enemies(self, observation: dict) -> None:
        raise NotImplementedError

    def enemies(self, x: float, y: float) -> list[dict]:
        raise NotImplementedError

    def life_left(self) -> float:
        raise NotImplementedError

    @property
    def over(self) -> str | None:
        return "player_death" if self.w.p.hp <= 0 else "victory" if self.life_left() <= 0 else None

    def step(self, action: int, shooting: bool = True) -> None:
        """One decision: the action held for 3 ticks. shooting=False: no arrows, to compare with a recording."""
        for _ in range(TICKS):
            self.lib.world_tick(ctypes.byref(self.w), ctypes.byref(self.arena.c), int(action), int(shooting))
            if self.w.p.hp <= 0:  # or healing on the next tick could bring the player back
                break

    def grade(self, plans: np.ndarray, wanted: float = 3.0, half_life: float = 120.0) -> np.ndarray:
        """Play each of plans [count, steps] from here, without arrows. Returns [count, 3]:
            damage taken, a hit counting half as much every `half_life` ticks later
            closeness, 0 to 1: the average of (1 - gap / wanted)^2 for gaps to the boss under `wanted` tiles
            tick of the first hit (steps * 3 if there is none)"""
        plans = np.ascontiguousarray(plans, np.uint8)
        out = np.zeros((len(plans), 3), np.float32)
        self.lib.grade_plans(ctypes.byref(self.w), ctypes.byref(self.arena.c), plans.ctypes.data_as(ctypes.c_void_p), len(plans),
                             plans.shape[1], c_float(wanted), c_float(half_life), out.ctypes.data_as(ctypes.c_void_p))
        return out

    def observation(self) -> dict:
        """What the mod would record now (mod/State/Features/*.cs)."""
        p = self.w.p
        x, y = p.x + 10, p.y + 21
        grounded, on_platform = self.ground()
        entities = sorted(self.enemies(x, y), key=lambda e: math.hypot(e["rel_x"], e["rel_y"]))
        target = next((e for e in entities if e["is_selected_target"]), None)
        column, row = int(x // TILE) - self.arena.x0, int(y // TILE) - self.arena.y0
        return {
            "player": {**self.template["player"],
                       "vel_x": p.vx / TILE, "vel_y": p.vy / TILE, "frac_tile_x": x % TILE / TILE,
                       "frac_tile_y": y % TILE / TILE, "abs_x": x / TILE, "abs_y": y / TILE,
                       "is_grounded": grounded, "is_on_platform": on_platform, "jump_time_remaining": p.jump / 60,
                       "prev_jump_held": not p.released, "extra_jumps_available": int(p.cloud),
                       "flight_time_fraction": int(p.flight),
                       "hp_fraction": max(p.hp, 0) / self.max_hp, "immunity_time_remaining": p.immune / 60,
                       "healing_cooldown": p.potion / 60, "net_regen_rate": p.regen / 2},
            "combat": {**self.template["combat"], "attack_cooldown": p.cooldown / 60, "ready_to_attack": p.cooldown == 0,
                       "selected_target_rel_x": target["rel_x"] if target else 0,
                       "selected_target_rel_y": target["rel_y"] if target else 0,
                       "has_valid_target": target is not None, "line_of_sight_to_target": target is not None},
            "encounter": {**self.template["encounter"], "encounter_hp_fraction": self.life_left()},
            "environment": self.template["environment"],
            "entities": entities,
            "terrain_33x33": "".join(map(str, self.arena.code[row - 16:row + 17, column - 16:column + 17].ravel())),
        }

    def ground(self) -> tuple[bool, bool]:
        """(on a block or platform, on platforms only): MovementFeatures.IsGrounded and IsOnPlatform."""
        p = self.w.p
        if p.vy < 0:
            return False, False
        row = int((p.y + 44) // TILE) - self.arena.y0
        under = {int(self.arena.code[row, x - self.arena.x0]) for x in range(int(p.x // TILE), int((p.x + 19) // TILE) + 1)}
        return bool(under & {1, 3}), 3 in under and 1 not in under
