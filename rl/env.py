"""A boss fight in the real game, as a Gymnasium environment: one environment is one game without a window.

    env = BossFight(encoder)
    observation, info = env.reset(options={"boss": "moon-lord"})
    observation, points, ended, _, info = env.step(move)

What happens in a step
    1. Python sends the move (0 to 8). The game holds it for 3 ticks (0.05 s) and stops again.
    2. The game sends what the player sees now, the health lost, and the result if the fight is over (mod/RL/RlFight.cs).
    3. This file turns that into the arrays the network reads, and into points.
The game keeps running between fights. Only the world is loaded again, so no fight starts with leftovers of the last one.
"""
from __future__ import annotations

import json
import os
import socket
import sys
import threading
from pathlib import Path

import gymnasium
import numpy as np
from gymnasium import spaces

ROOT = Path(__file__).resolve().parent.parent
sys.path[:0] = [str(ROOT / "model"), str(ROOT / "headless")]
import headless  # noqa: E402
from helpers.encoder import ENTITY_CATEGORIES, TERRAIN_CLASSES, TERRAIN_SIZE, ObservationEncoder  # noqa: E402

BC_MODEL = ROOT / "model" / "checkpoints" / "terrabot-all-test-001.pt"  # Phase 2 starts from it, and never changes it

# The points of a fight. A death scores -0.5 at best, a timeout or a boss that leaves 0 at best. A win scores 2, minus 0.5 for
# every full bar of health lost on the way.
WIN = 1.0
LOSS = -1.0         # death, 6 minutes without a result, or the boss left
BOSS_HEALTH = 1.0   # for all of the boss's health, spread over the fight. Healing takes points away again
OWN_HEALTH = -0.5   # for one full bar of the player's health

REPLY_LIMIT = 60    # seconds; a decision takes about 0.003, loading the world a few seconds


class GameStopped(Exception):
    """The game crashed or hangs. The next reset() starts a new one."""


class BossFight(gymnasium.Env):
    def __init__(self, encoder: ObservationEncoder, slot: int = 0):
        """slot: a number of its own for every game that runs at the same time."""
        self.encoder, self.slot = encoder, slot
        self.game = self.pipe = None
        self.fighting = False
        self.log_path = headless.HOME / f"rl{slot}.log"
        self.log_path.unlink(missing_ok=True)  # the last run's
        self.action_space = spaces.Discrete(9)
        numbers = len(encoder.entity_numeric_keys)  # NaN where an entity doesn't have the field; batch_samples handles that
        self.observation_space = spaces.Dict({
            "fixed": spaces.Box(-np.inf, np.inf, encoder.fixed_mean.shape),
            "entity_numeric": spaces.Sequence(spaces.Box(-np.inf, np.inf, (numbers,)), stack=True),
            **{key: spaces.Sequence(spaces.Discrete(len(encoder.entity_label_ids[key]) + 1), stack=True) for key in ENTITY_CATEGORIES},
            "terrain": spaces.Box(0, TERRAIN_CLASSES - 1, (TERRAIN_SIZE ** 2,), np.uint8),
        })

    # ---- The fight ---------------------------------------------------------

    def reset(self, *, seed: int | None = None, options: dict | None = None):
        """options: "boss", and "fight" for the dice of one certain fight (else they are random)."""
        super().reset(seed=seed)
        if self.fighting or self.game is None or self.game.poll() is not None:
            self._start_game()
        self.boss = options["boss"]
        fight = options.get("fight", int(self.np_random.integers(2 ** 31 - 1)))
        self._send_job("rl", self.boss, fight, self.socket_path)
        self.fighting, self.boss_health = True, 1.0
        message = self._read()
        self.boss_health = self._boss_health(message["observation"])
        self.observation = self.encoder.encode(message["observation"])
        return self.observation, {"raw": message["observation"]}

    def step(self, action: int):
        try:
            self.pipe.sendall(bytes([action]))
        except OSError as error:  # it died since the last step, for example while the model was learning
            raise GameStopped(f"{error}, see {self.log_path}") from None
        message = self._read()
        outcome, points = message["outcome"], OWN_HEALTH * message["lost"]
        info = {"outcome": outcome, "hits": message["hits"], "lost": message["lost"]}
        if outcome is None:
            info["raw"] = message["observation"]
            now = self._boss_health(info["raw"])
            points += BOSS_HEALTH * (self.boss_health - now)
            self.boss_health = now
            self.observation = self.encoder.encode(info["raw"])
        else:  # the boss's health isn't read any more: when the player dies, the Moon Lord starts to leave and shows 0
            self.fighting = False
            points += WIN + BOSS_HEALTH * self.boss_health if outcome == "victory" else LOSS
        return self.observation, points, outcome is not None, False, info

    def _boss_health(self, raw: dict) -> float:
        """What is left of the boss's health, 1 to 0. The last known number while the game doesn't have one."""
        encounter = raw["encounter"]
        return encounter["encounter_hp_fraction"] if encounter["has_encounter_hp"] else self.boss_health

    # ---- The game ----------------------------------------------------------

    def _start_game(self) -> None:
        self.close()
        config = headless.HOME / f"config{self.slot}.txt"
        config.write_text(f"world={headless.HOME / 'Worlds' / headless.WORLD.name}\nmaxplayers=1\nport={17777 + self.slot}\n")
        if os.name == "nt":
            self.listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
            self.listener.bind(("127.0.0.1", 0))
            self.socket_path = f"tcp://127.0.0.1:{self.listener.getsockname()[1]}"
            self.job_file = headless.HOME / f"rl-job{self.slot}.txt"
            self.job_file.unlink(missing_ok=True)
            control = {"TERRABOT_HEADLESS_JOB_FILE": str(self.job_file)}
        else:
            self.socket_path = headless.HOME / f"rl{self.slot}.sock"
            self.socket_path.unlink(missing_ok=True)
            self.listener = socket.socket(socket.AF_UNIX)
            self.listener.bind(str(self.socket_path))
            control = None
        self.listener.listen(1)
        self.listener.settimeout(REPLY_LIMIT)
        self.game = headless.game("-nosteam", "-config", str(config), play=True, extra_env=control)
        started = threading.Event()
        threading.Thread(target=self._keep_log, args=(self.game, started), daemon=True).start()
        if not started.wait(headless.START_LIMIT) or self.game.poll() is not None:
            raise GameStopped(f"the mod didn't start, see {self.log_path}")

    def _keep_log(self, game, started: threading.Event) -> None:
        """Reads what the game prints, or it would stop when the pipe is full."""
        with self.log_path.open("a", buffering=1) as log:  # after a crash, the next game's log comes below the old one's
            for line in game.stdout:
                log.write(line)
                if line.startswith("HEADLESS STARTED"):
                    started.set()
        started.set()  # it ended

    def _send_job(self, *job) -> None:
        try:
            command = "\t".join(map(str, job))
            if os.name == "nt":
                headless.write_job(self.job_file, command)
            else:
                self.game.stdin.write(command + "\n")
                self.game.stdin.flush()
            if self.pipe is None:  # the game connects when it gets its first job
                self.pipe = self.listener.accept()[0]
                self.pipe.settimeout(REPLY_LIMIT)
                self.lines = self.pipe.makefile("rb")
        except OSError as error:
            raise GameStopped(f"{error}, see {self.log_path}") from None

    def _read(self) -> dict:
        try:
            line = self.lines.readline()
        except OSError:  # also a timeout
            line = b""
        if not line.endswith(b"\n"):  # nothing, or half a line
            raise GameStopped(f"no answer from the game, see {self.log_path}")
        return json.loads(line)

    def close(self) -> None:
        if self.game is not None:
            self.game.kill()
            self.game.wait()
            self.listener.close()
        if self.pipe is not None:
            self.pipe.close()
        self.game = self.pipe = None
        self.fighting = False
