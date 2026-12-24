"""The simulated Eater of Worlds fight. sim.c has the rules; this file fills it from a recorded observation and turns
it back into one."""
from __future__ import annotations

import ctypes
import math
from ctypes import c_float, c_int32, c_uint64
from pathlib import Path

from game import TILE, Arena, CPlayer, SimFight, build

SEGS, ARROWS = 72, 8
HEAD, BODY, TAIL = 13, 14, 15
DAMAGE = {HEAD: 22, BODY: 13, TAIL: 11}
SEGMENT_LIFE, WORM_LIFE = 150, 67 * 150


class CWorld(ctypes.Structure):
    _fields_ = [("p", CPlayer), ("n", c_int32)] + \
               [(name, c_float * SEGS) for name in ("x", "y", "vx", "vy")] + \
               [(name, c_int32 * SEGS) for name in ("type", "lead", "follow", "life", "fire", "dig", "id")] + \
               [(name, c_float * ARROWS) for name in ("ax", "ay", "avx", "avy")] + \
               [("age", c_int32 * ARROWS), ("target", c_int32), ("tick", c_int32)] + \
               [("state", c_int32 * SEGS), ("since", c_int32 * SEGS), ("rng", c_uint64)]


class Fight(SimFight):
    World = CWorld
    arena = Arena(room=(830, 609, 969, 658), platforms=[(row, 840, 959) for row in (635, 641, 647, 653)])  # arena B
    lib = build(Path(__file__).with_name("sim.c"))

    def read_enemies(self, observation: dict) -> None:
        w, player = self.w, observation["player"]
        w.age[:] = [-1] * ARROWS
        w.target = -1
        entities = sorted((e for e in observation["entities"] if e["entity_subtype"] in ("npc:13", "npc:14", "npc:15")),
                          key=lambda e: e["entity_id"])
        place = {e["entity_id"]: k for k, e in enumerate(entities)}
        w.n = len(entities)
        for k, e in enumerate(entities):
            w.id[k], w.type[k] = e["entity_id"], int(e["entity_subtype"][4:])
            w.x[k], w.y[k] = (e["rel_x"] + player["abs_x"]) * TILE - 19, (e["rel_y"] + player["abs_y"]) * TILE - 19
            w.vx[k], w.vy[k] = e["vel_x"] * TILE, e["vel_y"] * TILE
            w.life[k] = round(e["hp_fraction"] * SEGMENT_LIFE)
            w.follow[k] = place.get(int(e["raw_ai"][0]), -1) if w.type[k] != TAIL else -1
            w.lead[k] = place.get(int(e["raw_ai"][1]), -1) if w.type[k] != HEAD else -1
            w.state[k] = w.dig[k] = e["attack_state"] == "burrow_chase"
            w.since[k] = round(e["attack_state_timer"] * 60)
            if e["is_selected_target"]:
                w.target = k

    def alive(self) -> list[int]:
        return [k for k in range(self.w.n) if self.w.type[k]]

    def life_left(self) -> float:
        return sum(self.w.life[k] for k in self.alive()) / WORM_LIFE

    def enemies(self, x: float, y: float) -> list[dict]:
        w, entities = self.w, []
        for k in self.alive():
            kind, lead = w.type[k], w.lead[k]
            segment_x, segment_y = w.x[k] + 19, w.y[k] + 19
            if kind == HEAD:
                dx, dy = w.vx[k], w.vy[k]
            else:
                dx, dy = w.x[lead] + 19 - segment_x, w.y[lead] + 19 - segment_y
            entities.append({
                "rel_x": (segment_x - x) / TILE, "rel_y": (segment_y - y) / TILE,
                "vel_x": w.vx[k] / TILE if kind == HEAD else 0, "vel_y": w.vy[k] / TILE if kind == HEAD else 0,
                "hitbox_width": 2.375, "hitbox_height": 2.375, "damage": DAMAGE[kind],
                "rotation": math.atan2(dy, dx) + 1.57, "is_hostile": True, "is_selected_target": k == w.target,
                "entity_category": "boss" if kind == HEAD else "boss_part", "entity_subtype": f"npc:{kind}",
                "hp_fraction": w.life[k] / SEGMENT_LIFE, "is_damageable": True, "individual_phase": "none",
                "attack_state": ("airborne", "burrow_chase", "unknown")[w.state[k]],
                "attack_state_timer": w.since[k] / 60, "entity_id": w.id[k], "name": "Eater of Worlds",
                "raw_ai": [w.id[w.follow[k]] if w.follow[k] >= 0 else 0, w.id[lead] if lead >= 0 else 0, 0, 0],
            })
        return entities
