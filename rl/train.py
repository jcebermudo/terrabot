"""Phase 2: make the BC student win more, by letting it fight all 11 bosses and learn from its own fights (PPO).

    model/.venv/bin/python rl/train.py NAME --bc-student FILE starts a new run from this BC student
    model/.venv/bin/python rl/train.py NAME                   goes on where NAME stopped
    model/.venv/bin/python rl/train.py NAME --minutes 15      stops by itself after 15 minutes (default: 8 hours)
    model/.venv/bin/python rl/train.py NAME --games 4         fewer games at once, so the computer stays usable. A round only takes longer

It repeats rounds until the time is up or you press Ctrl+C:
    1. Up to 8 games play at once (play.py). Every boss gets at least 5% of the time, and the ones below 90% wins get the rest.
    2. The model learns from it (ppo.py). Not in the first 15 rounds: they show which bosses the BC student is weak against.
    3. Everything is saved, so a stop loses only the round that was going on.

In rl/checkpoints/NAME/:
    latest.pt     the model after the last round. AI play and Evaluate can load it like any other model
    best.pt       the model with the most bosses at 90% or more, then the most wins, then the fewest hits
    round-010.pt  a copy of every 10th round's model, in case best.pt isn't the best one
    state.pt      what training needs to go on
    bc-student.pt the run's own copy of the BC student it started from
    log.jsonl     one line of numbers per round
The numbers come from each boss's last 100 fights in this run. A new run has none, so early on they are partly luck. Later they change
slowly for the bosses with little playing time: a model that has become worse against the Eater of Worlds can look fine for 20 rounds.
To judge a model, use headless/headless.py evaluate all --model FILE --fights 100.
"""
from __future__ import annotations

import argparse
import ctypes
import json
import multiprocessing
import os
import subprocess
import sys
import time
from collections import deque
from pathlib import Path

import numpy as np
import torch

from bc_student import ROOT, keep_bc_student  # first: it makes the files in model/ and headless/ importable

import headless
from play import play_forever
from ppo import CRITIC_RATE, MODEL_RATE, learn, pick_device
from server import load_policy

# ---- Settings ----------------------------------------------------------

BOSSES = ("eye-of-cthulhu", "eater-of-worlds", "skeletron", "wall-of-flesh", "the-twins", "the-destroyer", "skeletron-prime",
          "plantera", "golem", "lunatic-cultist", "moon-lord")
GOAL = 0.9
SMALLEST_SHARE = 0.05  # of the playing time, for every boss, on average over many rounds
SECOND = 20            # decisions
DECISIONS = 131072     # per round, divided over the games: about 1.8 hours of fighting
# Rounds in which only the critic learns, because an untrained critic would teach the model nonsense. The model is still the BC
# student in them, so their fights, about 75 per boss, also decide which bosses are weak.
WARM_UP = 15
COPY_EVERY = 10        # rounds. A copy is 16 MB
# What playing differently from the BC student costs (ppo.py). It stays the same for the bosses that model already beats. For the
# weak ones it starts lower and gets 2% smaller every round until they reach the goal.
BC_COST, WEAK_BC_COST, SHRINK = 1.0, 0.3, 0.98


# ---- The loop ----------------------------------------------------------

def main() -> None:
    args = parse_args()
    folder = ROOT / "rl" / "checkpoints" / args.name
    keep_bc_student(folder, args.bc_student)
    device = pick_device()
    run = Run(folder, device)
    headless.prepare()
    stay_awake()

    print(f"{args.games} games at once, learning on {torch.cuda.get_device_name() if device.type == 'cuda' else device.type}. "
          "Ctrl+C stops it", flush=True)
    connections, games = start_games(folder / "bc-student.pt", args.games)
    end = time.time() + args.minutes * 60
    try:
        while time.time() < end:
            started = time.time()
            order = (run.weights(), DECISIONS // args.games, run.chances())
            for connection in connections:
                connection.send(order)
            parts = [connection.recv() for connection in connections]
            played = time.time()
            numbers = learn(run.model, run.critic, run.bc_student, run.optimizers, parts, run.bc_cost, run.weak is None, device)
            run.finish_round(parts, numbers, played - started, time.time() - played)
    except KeyboardInterrupt:
        print("\nStopped. The same command goes on after the last finished round.", flush=True)
    except EOFError:
        raise SystemExit("A game kept crashing, see above and .headless/rl*.log (the next run deletes those). "
                         "The same command goes on after the last finished round.") from None
    finally:
        for game in games:
            game.terminate()  # its game closes by itself, because its input ends


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Improve the BC student with reinforcement learning.")
    parser.add_argument("name", help="the run's folder in rl/checkpoints/. If it exists, the run goes on")
    parser.add_argument("--minutes", type=float, default=480,
                        help="stop after the round in which this time is up, counted from this start (default: 480, 8 hours)")
    parser.add_argument("--bc-student", type=Path, metavar="FILE",
                        help="the BC student a new run starts from. Every new run needs it, going on doesn't")
    parser.add_argument("--games", type=int, default=headless.games_at_once(),
                        help="how many games play at the same time (default for this computer: %(default)s)")
    args = parser.parse_args()
    if args.games < 1:
        parser.error("--games must be at least 1")
    return args


def stay_awake() -> None:
    """The computer doesn't go to sleep while this program runs. Closing a laptop can still do that."""
    if sys.platform == "darwin":
        subprocess.Popen(["caffeinate", "-i", "-w", str(os.getpid())])
    elif os.name == "nt":
        ctypes.windll.kernel32.SetThreadExecutionState(0x80000001)  # ES_CONTINUOUS and ES_SYSTEM_REQUIRED


def start_games(bc_student: Path, count: int) -> tuple[list, list]:
    context = multiprocessing.get_context("spawn")
    connections, games = [], []
    for slot in range(count):
        ours, theirs = context.Pipe()
        game = context.Process(target=play_forever, args=(theirs, slot, bc_student), daemon=True)
        game.start()
        theirs.close()  # so that a game that ends is noticed here
        connections.append(ours)
        games.append(game)
    return connections, games


# ---- What lasts longer than a round ------------------------------------

class Run:
    def __init__(self, folder: Path, device):
        self.folder, bc_student = folder, folder / "bc-student.pt"
        self.model, self.critic, self.bc_student = (load_policy(bc_student)[0].to(device) for _ in range(3))
        self.bc_file = torch.load(bc_student, map_location="cpu", weights_only=True)
        self.optimizers = (torch.optim.Adam(self.model.parameters(), lr=MODEL_RATE, eps=1e-5),
                           torch.optim.Adam(self.critic.parameters(), lr=CRITIC_RATE, eps=1e-5))
        self.round, self.seconds, self.best = 0, 0.0, None
        self.last = {boss: deque(maxlen=100) for boss in BOSSES}  # each boss's last 100 fights in this run, as (won, hits, decisions)
        self.weak = None  # the bosses below the goal, decided once, at the end of the warm-up. None until then
        self.bc_cost = dict.fromkeys(BOSSES, BC_COST)
        if (folder / "state.pt").exists():
            state = torch.load(folder / "state.pt", map_location=device, weights_only=True)
            for name, part in self._parts().items():
                part.load_state_dict(state[name])
            self.round, self.seconds, self.weak, self.bc_cost = state["round"], state["seconds"], state["weak"], state["bc_cost"]
            self.best = tuple(state["best"]) if state["best"] else None
            self.last = {boss: deque(map(tuple, fights), maxlen=100) for boss, fights in state["last"].items()}
            print(f"Going on after round {self.round}, {self.seconds / 3600:.1f} hours of training so far", flush=True)

    def _parts(self) -> dict:
        return {"model": self.model, "critic": self.critic,
                "model_optimizer": self.optimizers[0], "critic_optimizer": self.optimizers[1]}

    def weights(self) -> dict:
        return {name: value.cpu() for name, value in self.model.state_dict().items()}

    def wins(self, boss: str) -> float | None:
        return float(np.mean([won for won, _, _ in self.last[boss]])) if self.last[boss] else None

    def hits(self, boss: str) -> float | None:
        """Per minute."""
        fights = self.last[boss]
        return sum(hits for _, hits, _ in fights) / (sum(d for _, _, d in fights) / (60 * SECOND)) if fights else None

    def shares(self) -> dict[str, float]:
        """Of the playing time: SMALLEST_SHARE each, and the rest by how far a boss is below the goal."""
        gaps = {boss: max(0.0, GOAL - self.wins(boss)) for boss in self.last}
        spare, total = 1 - SMALLEST_SHARE * len(gaps), sum(gaps.values())
        return {boss: SMALLEST_SHARE + spare * (gap / total if total else 1 / len(gaps)) for boss, gap in gaps.items()}

    def chances(self) -> dict[str, float]:
        """How likely each boss is to be the next one. All the same in the warm-up, so that each gets about as many fights.
        After it, long fights need a smaller chance for the same time."""
        if self.weak is None:
            return dict.fromkeys(BOSSES, 1 / len(BOSSES))
        odds = {boss: share / np.mean([decisions for _, _, decisions in self.last[boss]]) for boss, share in self.shares().items()}
        return {boss: float(chance / sum(odds.values())) for boss, chance in odds.items()}

    def finish_round(self, parts: list[dict], numbers: dict, playing: float, learning: float) -> None:
        """numbers: from learn(). playing and learning: how long that took, in seconds."""
        warming_up = self.weak is None
        self.round += 1
        self.seconds += playing + learning
        fights = [fight for part in parts for fight in part["fights"]]
        for fight in fights:
            self.last[fight["boss"]].append((fight["outcome"] == "victory", fight["hits"], fight["decisions"]))
        if not warming_up:
            for boss in self.weak:
                if self.wins(boss) < GOAL:
                    self.bc_cost[boss] *= SHRINK
        elif self.round >= WARM_UP and all(self.last.values()):  # a boss without a finished fight makes the warm-up a round longer
            self.weak = [boss for boss in BOSSES if self.wins(boss) < GOAL]
            self.bc_cost.update(dict.fromkeys(self.weak, WEAK_BC_COST))
        for crash in (crash for part in parts for crash in part["crashes"]):
            print(f"  a game crashed and was started again: {crash}", flush=True)
        self.save(warming_up)
        self.log(parts, fights, {"play_seconds": playing, "learn_seconds": learning, **numbers})
        self.show(fights, playing, learning, warming_up)

    def save(self, warming_up: bool) -> None:
        file = {**self.bc_file, "training_stage": "reinforcement_learning", "epoch": self.round, "model_state": self.weights()}
        write(self.folder / "latest.pt", file)
        if self.round % COPY_EVERY == 0:
            write(self.folder / f"round-{self.round:03d}.pt", file)
        if not warming_up:
            wins = [self.wins(boss) for boss in BOSSES]
            score = (sum(w >= GOAL for w in wins), round(sum(wins), 4), -sum(self.hits(boss) for boss in BOSSES))
            if self.best is None or score > self.best:
                self.best = score
                write(self.folder / "best.pt", file)
        write(self.folder / "state.pt", {
            **{name: part.state_dict() for name, part in self._parts().items()},
            "round": self.round, "seconds": self.seconds, "weak": self.weak, "bc_cost": self.bc_cost, "best": self.best,
            "last": {boss: list(fights) for boss, fights in self.last.items()},
        })

    def log(self, parts: list[dict], fights: list[dict], numbers: dict) -> None:
        """One line in log.jsonl: the round's numbers, then the same few numbers for every boss."""
        played = [boss for part in parts for boss in part["boss"]]
        points = sum(sum(part["points"]) for part in parts)
        line = {"round": self.round, "hours": self.seconds / 3600, "fights": len(fights),
                "points_per_minute": points / (len(played) / (60 * SECOND)), **numbers, "bosses": {}}
        for boss in self.last:
            own = [fight for fight in fights if fight["boss"] == boss]
            line["bosses"][boss] = {
                "wins": self.wins(boss),            # of the last 100, or of as many as there are
                "counted": len(self.last[boss]),    # how many that is
                "hits_per_minute": self.hits(boss),
                "won": sum(fight["outcome"] == "victory" for fight in own),  # in this round, like the rest
                "fights": len(own),
                "boss_left": float(np.mean([fight["boss_left"] for fight in own])) if own else None,
                "time_share": played.count(boss) / len(played),
                "bc_cost": self.bc_cost[boss],
            }
        with (self.folder / "log.jsonl").open("a") as log:
            log.write(json.dumps(line, default=float) + "\n")

    def show(self, fights: list[dict], playing: float, learning: float, warming_up: bool) -> None:
        """One line in the terminal, with the weakest boss first. "of 25" behind a win rate: it comes from only 25 fights so far."""
        wins = {boss: self.wins(boss) for boss in BOSSES if self.last[boss]}
        counts = {boss: f" of {len(self.last[boss])}" if len(self.last[boss]) < 100 else "" for boss in wins}
        rates = {boss: f"{boss} {wins[boss]:.0%}{counts[boss]}" for boss in sorted(wins, key=wins.get)}
        left = [fight["boss_left"] for fight in fights if fight["boss"] == "moon-lord"]
        if left:  # he is hardly ever beaten at first, so his wins don't show progress
            rates["moon-lord"] += f" ({np.mean(left):.0%} of his health left)"
        reached = "" if self.weak is None else f"{sum(w >= GOAL for w in wins.values())} of 11 at 90%:  "
        print(f"round {self.round:3d}{' (only the critic learns)' if warming_up else ''}  {self.seconds / 3600:.2f} h  "
              f"{playing:.0f} s playing, {learning:.0f} s learning  {reached}"
              + "  ".join(rates.values()), flush=True)


def write(path: Path, content: dict) -> None:
    """First to another file, so that stopping during a save can't break the last good one."""
    unfinished = path.with_name(path.name + ".tmp")
    torch.save(content, unfinished)
    unfinished.replace(path)


if __name__ == "__main__":
    main()
