"""Plays fights with the current model and writes down what happened. Every game has a process of its own that runs this file.

It plays exactly like AI play (model/server.py): a move is usually held, and a new one is drawn by chance, or at once when the
held move has become a bad one. PPO only learns about the drawn moves, because only those were the model's choice.

A round ends after a number of decisions, not after a fight. The fight simply goes on in the next round, with the improved model.

    python rl/play.py MODEL.pt      plays one short fight, to see whether everything works. setup.py does this
"""
from __future__ import annotations

import multiprocessing
import os
import signal
import sys
import threading
from collections import defaultdict

import numpy as np
import torch

from env import BossFight, GameStopped  # first: it makes the files in model/ and headless/ importable

import headless
from helpers.common import has_bad_value
from helpers.policy import predict_action
from server import KEEP_RATIO, REDRAW, load_policy, pick_move

CRASHES = 3  # in one round of one game: then something is wrong, and the run stops


# ---- The process -------------------------------------------------------

def play_forever(connection, slot: int, model_path) -> None:
    """The process: waits for weights, plays its part of a round, sends it back. Ends when train.py does."""
    signal.signal(signal.SIGINT, signal.SIG_IGN)  # Ctrl+C is for train.py, which then stops this process
    threading.Thread(target=end_with_training, daemon=True).start()
    torch.set_num_threads(1)
    model, encoder = load_policy(model_path)
    player = Player(BossFight(encoder, slot), model)
    try:
        while True:
            weights, decisions, chances = connection.recv()
            model.load_state_dict(weights)
            connection.send(player.play(decisions, chances))
    except (EOFError, ConnectionError):
        pass
    finally:
        player.env.close()


def end_with_training() -> None:
    """If train.py is killed, this process ends too, also in the middle of a round. Its game then closes, because its input ends."""
    multiprocessing.parent_process().join()
    os._exit(1)


# ---- The fights --------------------------------------------------------

class Player:
    def __init__(self, env: BossFight, model):
        self.env, self.model, self.rng = env, model, np.random.default_rng()
        self.fight = None  # the fight that is going on

    def play(self, decisions: int, chances: dict[str, float]) -> dict:
        """chances: how likely each boss is to be the next one.
        Returns one entry per decision, in order: samples (what the network read, and the move as "action"), drawn, points, end
        (0: goes on, 1: the fight ended, 2: the game crashed) and boss; what comes after the last one; and the finished fights."""
        part = {"samples": [], "drawn": [], "points": [], "end": [], "boss": [], "fights": [], "crashes": []}
        while len(part["samples"]) < decisions or self.fight is None:
            try:
                if self.fight is None:
                    self.start(str(self.rng.choice(list(chances), p=list(chances.values()))))
                else:
                    self.decide(part)
            except GameStopped as error:
                part["crashes"].append(str(error))
                if len(part["crashes"]) >= CRASHES:
                    raise
                if self.fight and self.fight["decisions"] and part["end"]:
                    part["end"][-1] = 2
                self.fight = None
                self.env.close()
        return {**part, "next": {**self.sample, "action": 0}}

    def start(self, boss: str) -> None:
        self.sample, info = self.env.reset(options={"boss": boss})
        self.raw, self.move = info["raw"], None
        self.fight = {"boss": boss, "decisions": 0, "hits": 0}

    def decide(self, part: dict) -> None:
        move, drawn = self.pick()
        sample = {**self.sample, "action": move}
        self.sample, points, ended, _, info = self.env.step(move)
        self.raw, self.move = info.get("raw"), move
        now = {"samples": sample, "drawn": drawn, "points": points, "end": int(ended), "boss": self.fight["boss"]}
        for key, value in now.items():
            part[key].append(value)
        self.fight["decisions"] += 1
        self.fight["hits"] += info["hits"]
        if ended:
            left = 0.0 if info["outcome"] == "victory" else self.env.boss_health
            part["fights"].append({**self.fight, "outcome": info["outcome"], "boss_left": left})
            self.fight = None

    def pick(self) -> tuple[int, bool]:
        """The move, and whether it was drawn now. The rule of server.py's answer() at Move Randomness 1 (check.py compares them)."""
        if has_bad_value(self.raw):
            return self.move or 0, False
        _, odds = predict_action(self.model, self.env.encoder, self.raw)
        if self.move is None or odds[self.move] < KEEP_RATIO * odds.max() or self.rng.random() < REDRAW:
            return pick_move(odds, 1.0, self.rng), True
        return self.move, False


# ---- One fight ---------------------------------------------------------

def main() -> None:
    model, encoder = load_policy(sys.argv[1])
    headless.prepare()
    player, part = Player(BossFight(encoder), model), defaultdict(list)
    try:
        player.start("wall-of-flesh")  # the shortest fight
        while player.fight:
            player.decide(part)
    finally:
        player.env.close()
    fight = part["fights"][0]
    print(f"Played a whole fight against the Wall of Flesh: {fight['outcome'].replace('_', ' ')} after {fight['decisions'] / 20:.0f} s")


if __name__ == "__main__":
    main()
