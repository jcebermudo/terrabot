"""How the player and the Eater of Worlds move, for many "what if" versions of a moment at once (ideal_fights.py).

Player: the early loadout (Hermes Boots, Anklet of the Wind, Cloud in a Bottle, no wings). Worm: Classic difficulty,
from the AI notes in context/notes/BOSS_AI.md. Everything is in pixels and game ticks. `ideal_fights.py --check`
replays the recorded moves through this code and compares the result with what the game recorded.
"""
from __future__ import annotations

import numpy as np

TILE = 16
WIDTH, HEIGHT = 20, 42                                # the player's hitbox
RUN_GAIN, FRICTION, RUN_SPEED, BOOTS_SPEED = 0.088, 0.2, 3.3, 6.0
GRAVITY, FALL_SPEED, JUMP_SPEED, JUMP_TICKS, CLOUD_TICKS = 0.4, 10.0, 5.01, 15, 11
WORM_SPEED, WORM_TURN, SEGMENT = 10.0, 0.07, 38.0     # SEGMENT: hitbox size, and the gap between segments
HEAD = 13                                             # NPC type; 14 is a body segment and 15 a tail
SOLID, EMPTY, PLATFORM = 1, 2, 3                      # tile classes in the recordings (0 here: never seen)


class Arena:
    """The fight's tiles, put together from its 33 x 33 terrain windows."""

    def __init__(self, tiles: dict[tuple[int, int], int], boss: str):
        self.x0, self.y0 = min(x for x, _ in tiles) - 30, min(y for _, y in tiles) - 30
        width, height = max(x for x, _ in tiles) - self.x0 + 31, max(y for _, y in tiles) - self.y0 + 31
        self.code = np.zeros((height, width), np.uint8)
        for (x, y), code in tiles.items():
            self.code[y - self.y0, x - self.x0] = code
        self.seen = self.code > 0
        if boss == "eater-of-worlds":  # arena B is a closed room (x 830 to 969, y 609 to 658) with solid walls
            ys, xs = np.mgrid[0:height, 0:width]
            inside = (xs + self.x0 >= 830) & (xs + self.x0 <= 969) & (ys + self.y0 >= 609) & (ys + self.y0 <= 658)
            self.code[~self.seen] = np.where(inside, EMPTY, SOLID)[~self.seen]
        self.solid, self.platform = self.code == SOLID, self.code == PLATFORM
        self.blocks = self.solid | self.platform

    def tile(self, grid, x, y):
        return grid[np.clip(y - self.y0, 0, grid.shape[0] - 1), np.clip(x - self.x0, 0, grid.shape[1] - 1)]

    def any_in_box(self, grid, left, top, right, bottom, most):
        """Whether any tile of grid lies under each box (edges in pixels). most: the most tiles a box spans."""
        x1, x2, y1, y2 = (tiles_of(edge) for edge in (left, right, top, bottom))
        found = np.zeros(np.shape(left), bool)
        for i in range(most[0]):
            for j in range(most[1]):
                found |= self.tile(grid, np.minimum(x1 + i, x2), np.minimum(y1 + j, y2))
        return found

    def window(self, center_x: float, center_y: float) -> str | None:
        """The 33 x 33 terrain string around a player center, or None if part of it was never seen."""
        x, y = int(center_x // TILE) - self.x0, int(center_y // TILE) - self.y0
        box = self.code[max(y - 16, 0):y + 17, max(x - 16, 0):x + 17]
        return "".join(map(str, box.ravel())) if box.shape == (33, 33) and box.all() else None


def tiles_of(pixels):
    return np.floor(pixels / TILE).astype(int)


class Players:
    """N versions of the player. x, y: top left corner. jump: ticks of rise left. released: Jump was up last tick.
    cloud: the double jump is unused. immune: ticks of hit immunity left."""
    FIELDS = ("x", "y", "vx", "vy", "jump", "released", "cloud", "immune")

    def __init__(self, **values):
        self.__dict__.update(values)

    @classmethod
    def from_step(cls, player: dict, copies: int = 1) -> Players:
        one = dict(x=player["abs_x"] * TILE - WIDTH / 2, y=player["abs_y"] * TILE - HEIGHT / 2,
                   vx=player["vel_x"] * TILE, vy=player["vel_y"] * TILE, jump=round(player["jump_time_remaining"] * 60),
                   released=not player["prev_jump_held"], cloud=player["extra_jumps_available"] > 0,
                   immune=round(player["immunity_time_remaining"] * 60))
        return cls(**{key: np.full(copies, value) for key, value in one.items()})

    def pick(self, which) -> Players:
        return Players(**{key: getattr(self, key)[which] for key in self.FIELDS})

    @property
    def center(self):
        return self.x + WIDTH / 2, self.y + HEIGHT / 2

    def ground(self, arena: Arena):
        """(on a block or platform, on platforms only), as MovementFeatures.IsGrounded and IsOnPlatform."""
        feet = self.y + HEIGHT + 2
        under = lambda grid: arena.any_in_box(grid, self.x, feet, self.x + WIDTH - 1, feet, (3, 1)) & (self.vy >= 0)
        solid, platform = under(arena.solid), under(arena.platform)
        return solid | platform, platform & ~solid


def move_player(p: Players, action: np.ndarray, arena: Arena) -> Players:
    """One game tick with each player holding its action (0 to 8, recordings.ACTION_LABELS)."""
    side = np.where(np.isin(action, (1, 4, 7)), -1.0, np.where(np.isin(action, (2, 5, 8)), 1.0, 0.0))
    jump_key, down_key = (action >= 3) & (action <= 5), action >= 6
    grounded = p.vy == 0

    # Running: full acceleration up to RUN_SPEED, a fifth of it up to BOOTS_SPEED (only on the ground), else friction.
    along = p.vx * side
    running = (side != 0) & (along < RUN_SPEED)
    boots = (side != 0) & ~running & (along < BOOTS_SPEED)
    gain = np.where(running, np.where(along < -FRICTION, FRICTION, 0) + RUN_GAIN, np.where(grounded, RUN_GAIN / 5, 0))
    friction = np.where(grounded, FRICTION, FRICTION / 2)
    vx = np.where(running | boots, (along + gain) * side, np.sign(p.vx) * np.maximum(np.abs(p.vx) - friction, 0))

    # Jumping: a new press starts a jump on the ground, or the one cloud jump in the air. Holding keeps rising.
    cloud = p.cloud | grounded
    rising = jump_key & (p.jump > 0)
    start = jump_key & (p.jump <= 0) & p.released & (grounded | cloud)
    vy = np.where((rising & ~grounded) | start, -JUMP_SPEED, p.vy)
    jump = np.where(rising, np.where(grounded, 0, p.jump - 1),
                    np.where(start, np.where(grounded, JUMP_TICKS, CLOUD_TICKS), 0))
    cloud = cloud & ~(start & ~grounded)

    # Falling, then walls, floors, platforms (Down falls through them, unless already falling fast) and ceilings.
    vy = np.minimum(vy + GRAVITY, FALL_SPEED)
    feet = p.y + HEIGHT
    front = p.x + vx + np.where(vx > 0, WIDTH - 1e-3, 0)
    wall = arena.any_in_box(arena.solid, front, p.y + 1, front, feet - 1, (1, 4)) & (vx != 0)
    vx = np.where(wall, 0, vx)
    x = p.x + vx
    right = x + WIDTH - 1e-3
    row = tiles_of(feet + vy - 1e-3)
    top = row * TILE
    floor = arena.any_in_box(arena.solid, x, top, right, top, (3, 1))
    floor |= arena.any_in_box(arena.platform, x, top, right, top, (3, 1)) & ~(down_key & (vy <= 1))
    land = (vy > 0) & (top >= feet - 1e-3) & floor
    vy = np.where(land, top - feet, vy)  # on the landing tick the game keeps the distance fallen as the speed
    y = np.where(land, top - HEIGHT, p.y + vy)
    bump = (vy < 0) & arena.any_in_box(arena.solid, x, y, right, y, (3, 1))
    y, vy = np.where(bump, (tiles_of(y) + 1) * TILE, y), np.where(bump, 0.01, vy)
    return Players(x=x, y=y, vx=vx, vy=vy, jump=jump, released=~jump_key, cloud=cloud, immune=np.maximum(p.immune - 1, 0))


class Worm:
    """N versions of all Eater of Worlds segments. x, y: centers [N, K]; vx, vy only matter for heads.
    ids, kind, leader, digging: [K], as recorded at this step. leader is the id of the segment ahead."""

    def __init__(self, entities: list[dict], player: dict, copies: int = 1):
        column = lambda values: np.repeat(np.array([values], dtype=float), copies, axis=0)
        self.x = column([(e["rel_x"] + player["abs_x"]) * TILE for e in entities])
        self.y = column([(e["rel_y"] + player["abs_y"]) * TILE for e in entities])
        self.vx = column([e["vel_x"] * TILE for e in entities])
        self.vy = column([e["vel_y"] * TILE for e in entities])
        self.read_chain(entities)

    def read_chain(self, entities: list[dict]) -> None:
        self.ids = [e["entity_id"] for e in entities]
        self.kind = [int(e["entity_subtype"].split(":")[1]) for e in entities]
        self.leader = [int(e["raw_ai"][1]) for e in entities]
        self.digging = [e.get("attack_state") == "burrow_chase" for e in entities]

    def follow_recording(self, entities: list[dict], player: dict) -> None:
        """Take over the deaths and splits the recording has at this step; positions stay this version's own."""
        old = {entity_id: k for k, entity_id in enumerate(self.ids)}
        was_head = {entity_id for entity_id, kind in zip(self.ids, self.kind) if kind == HEAD}
        entities = [e for e in entities if e["entity_id"] in old]
        keep = [old[e["entity_id"]] for e in entities]
        self.x, self.y, self.vx, self.vy = (a[:, keep] for a in (self.x, self.y, self.vx, self.vy))
        self.read_chain(entities)
        for k, e in enumerate(entities):
            if self.kind[k] == HEAD and e["entity_id"] not in was_head:  # a split made this body a head
                self.vx[:, k], self.vy[:, k] = e["vel_x"] * TILE, e["vel_y"] * TILE

    def keep(self, which) -> None:
        self.x, self.y, self.vx, self.vy = (a[which] for a in (self.x, self.y, self.vx, self.vy))

    def move(self, player_x, player_y, arena: Arena) -> None:
        """One game tick. The game updates segments in id order, after the player."""
        place = {entity_id: k for k, entity_id in enumerate(self.ids)}
        for k in np.argsort(self.ids):
            if self.kind[k] == HEAD:
                x, y = self.x[:, k], self.y[:, k]
                box = (x - SEGMENT / 2, y - SEGMENT / 2, x + SEGMENT / 2 - 1e-3, y + SEGMENT / 2 - 1e-3, (4, 4))
                far = (np.abs(x - player_x) >= 1029) | (np.abs(y - player_y) >= 1040)
                known = arena.any_in_box(arena.seen, *box)  # outside the tiles ever seen, go by the recording
                digging = np.where(known, arena.any_in_box(arena.blocks, *box), self.digging[k]) | far
                self.vx[:, k], self.vy[:, k] = steer_head(x, y, self.vx[:, k], self.vy[:, k], player_x, player_y, digging)
                self.x[:, k] += self.vx[:, k]
                self.y[:, k] += self.vy[:, k]
            elif self.leader[k] in place:
                ahead = place[self.leader[k]]
                dx, dy = self.x[:, ahead] - self.x[:, k], self.y[:, ahead] - self.y[:, k]
                distance = np.maximum(np.hypot(dx, dy), 1e-6)
                self.x[:, k] += dx * (distance - SEGMENT) / distance
                self.y[:, k] += dy * (distance - SEGMENT) / distance


def steer_head(x, y, vx, vy, player_x, player_y, digging):
    """The head's new speed: it turns toward the player while digging, and falls in an arc in open air."""
    toward = lambda speed, wanted: np.sign(wanted - speed)
    away_from_zero = lambda speed: np.where(speed > 0, 1.0, -1.0)
    whole = lambda pixels: np.trunc(pixels / TILE) * TILE

    fall = np.minimum(vy + 0.11, WORM_SPEED)
    direction = np.where(vx < 0, -1.0, 1.0)
    air_x = vx + WORM_TURN * np.where(np.abs(vx) + np.abs(fall) < WORM_SPEED * 0.4, 1.1 * direction,
                                      np.where(fall == WORM_SPEED, toward(vx, whole(player_x) - whole(x)),
                                               np.where(fall > 4, -0.9 * direction, 0.0)))

    dx, dy = whole(player_x) - whole(x), whole(player_y) - whole(y)
    scale = WORM_SPEED / np.maximum(np.hypot(dx, dy), 1e-6)
    want_x, want_y = dx * scale, dy * scale
    # Already heading roughly the right way on some axis: turn on both, harder when nearly level with the player.
    right_way = (vx * want_x > 0) | (vy * want_y > 0)
    a_x, a_y = vx + toward(vx, want_x) * WORM_TURN, vy + toward(vy, want_y) * WORM_TURN
    a_y = a_y + np.where((np.abs(want_y) < WORM_SPEED * 0.2) & (a_x * want_x < 0), 2 * WORM_TURN * away_from_zero(a_y), 0)
    a_x = a_x + np.where((np.abs(want_x) < WORM_SPEED * 0.2) & (a_y * want_y < 0), 2 * WORM_TURN * away_from_zero(a_x), 0)
    # Heading away: turn on the longer axis, and keep up speed on the other one.
    b_x = vx + toward(vx, want_x) * WORM_TURN * 1.1
    b_y = vy + np.where(np.abs(b_x) + np.abs(vy) < WORM_SPEED * 0.5, WORM_TURN * away_from_zero(vy), 0)
    c_y = vy + toward(vy, want_y) * WORM_TURN * 1.1
    c_x = vx + np.where(np.abs(vx) + np.abs(c_y) < WORM_SPEED * 0.5, WORM_TURN * away_from_zero(vx), 0)
    wide = np.abs(dx) > np.abs(dy)
    dig_x = np.where(right_way, a_x, np.where(wide, b_x, c_x))
    dig_y = np.where(right_way, a_y, np.where(wide, b_y, c_y))
    return np.where(digging, dig_x, air_x), np.where(digging, dig_y, fall)
