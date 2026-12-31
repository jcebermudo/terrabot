"""Is Phase 2 built right? Run it after a change in rl/ or mod/RL/. Takes about a minute.

    model/.venv/bin/python rl/check.py --bc-student FILE

    1. The credit for each move (ppo.py) is the same as adding it up by hand.
    2. Learning goes the right way: a move that earns points becomes more likely, and a high cost keeps the model at the BC student.
    3. The move rule is AI play's own.
    4. A new run knows no win rates. After the warm-up it decides from its own fights which bosses are weak, and still knows that
       when it is continued.
    5. The environment plays the same game: a saved fight's moves must give exactly the same fight again, moment by moment.
       Its points: in a won fight, the boss points add up to the health the boss had at the start. A death costs what was left.
    6. A game that dies is started again, and the round goes on.
"""
from __future__ import annotations

import argparse
import contextlib
import gzip
import json
import re
import tempfile
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

from train import BC_COST, BOSSES, WARM_UP, WEAK_BC_COST, Run  # before bc_student: after it, train would be model/train.py
from bc_student import ROOT, find_bc_student, keep_bc_student  # it makes the files in model/ and headless/ importable
from env import BOSS_HEALTH, LOSS, OWN_HEALTH, WIN, BossFight

import numpy as np
import torch
import headless
from play import Player
from ppo import FUTURE, TRACE, give_credit, learn, predict_all
from server import answer, load_policy


# ---- Without the game ---------------------------------------------------

def check_credit() -> None:
    dice = np.random.default_rng(1)
    points, expected, end, after = dice.normal(size=200), dice.normal(size=200), np.zeros(200), 0.7
    end[[60, 150]], end[100] = 1, 2
    following = [0.0 if end[i] == 1 else expected[i] if end[i] == 2 else after if i == 199 else expected[i + 1] for i in range(200)]
    surprise = [points[i] + FUTURE * following[i] - expected[i] for i in range(200)]
    for i, credit in enumerate(give_credit(points, end, expected, after)):
        last = next((j for j in range(i, 200) if end[j]), 199)
        assert abs(credit - sum((FUTURE * TRACE) ** (j - i) * surprise[j] for j in range(i, last + 1))) < 1e-4, f"credit of decision {i}"
    print("credit: the same as adding it up by hand")


def saved_moments() -> list[dict]:
    """What the player saw in one fight against The Twins."""
    path = sorted((ROOT / "data-generated").glob("the-twins/*_student_*.jsonl.gz"))[250]
    return [row["observation"] for row in map(json.loads, gzip.open(path, "rt")) if "observation" in row]


def check_learning(file: Path) -> None:
    """Moments of a saved fight, where only one move earns a point, and at once."""
    torch.manual_seed(1)
    good, dice, (_, encoder) = 3, np.random.default_rng(1), load_policy(file)
    moments = [encoder.encode(moment) for moment in saved_moments()] * 4
    device, chance = torch.device("cpu"), {}
    for bc_cost in (0.0, 100.0):
        model, critic, bc_student = (load_policy(file)[0] for _ in range(3))
        optimizers = [torch.optim.Adam(network.parameters(), lr=3e-4) for network in (model, critic)]
        odds = lambda: predict_all(model, [{**m, "action": 0} for m in moments], device)[0].exp().numpy().astype(np.float64)
        before = odds()[:, good].mean()
        for _ in range(4):
            moves = [int(dice.choice(9, p=p / p.sum())) for p in odds()]
            samples = [{**m, "action": move} for m, move in zip(moments, moves)]
            part = {"samples": samples, "drawn": [True] * len(moves), "points": [float(m == good) for m in moves],
                    "end": [1] * len(moves), "boss": ["the-twins"] * len(moves), "next": samples[0]}
            learn(model, critic, bc_student, optimizers, [part], {"the-twins": bc_cost}, False, device)
        chance[bc_cost] = odds()[:, good].mean()
    assert chance[0.0] > before + 0.1 and abs(chance[100.0] - before) < 0.03, (before, chance)
    print(f"learning: the good move went from {before:.0%} to {chance[0.0]:.0%}, and to {chance[100.0]:.0%} with a high cost")


def check_move_rule(file: Path) -> None:
    model, encoder = load_policy(file)
    moments = saved_moments()
    player, dice, move, drawn = Player(BossFight(encoder), model), np.random.default_rng(5), None, 0
    player.rng, player.move = np.random.default_rng(5), None
    for moment in moments:
        player.raw, move = moment, answer(moment, model, encoder, 1.0, move, dice)
        player.move, new = player.pick()
        drawn += new
        assert player.move == move, "the move rule isn't AI play's"
    print(f"move rule: the same {len(moments)} moves as AI play, {drawn / len(moments):.0%} of them drawn")


def check_win_rates(file: Path) -> None:
    """Made-up rounds in which every fight is won, except those against the Moon Lord."""
    fights = [{"boss": boss, "outcome": "player_death" if boss == "moon-lord" else "victory", "hits": 1, "decisions": 1200,
               "boss_left": 0.5} for boss in BOSSES]
    with tempfile.TemporaryDirectory() as name, contextlib.redirect_stdout(None):
        folder = Path(name)
        keep_bc_student(folder, file)
        run = Run(folder, torch.device("cpu"))
        assert not any(run.last.values()), "a new run already knows fights"
        for number in range(WARM_UP + 1):  # one more, because no fight against the Moon Lord (the last boss) ends in the warm-up
            assert run.weak is None and len(set(run.chances().values())) == 1, f"round {number}"
            run.finish_round([{"fights": fights if number == WARM_UP else fights[:-1], "crashes": [], "boss": list(BOSSES),
                               "points": [0.0]}], {}, 1.0, 1.0)
        again = Run(folder, torch.device("cpu"))
    for one in (run, again):
        assert one.weak == ["moon-lord"] and one.wins("golem") == 1 and one.wins("moon-lord") == 0
        assert one.bc_cost == {**dict.fromkeys(BOSSES, BC_COST), "moon-lord": WEAK_BC_COST}
        assert max(one.chances(), key=one.chances().get) == "moon-lord"
    print("win rates: a new run has none, and decides the weak bosses from its own fights")


# ---- In the game --------------------------------------------------------

def same_fight(env: BossFight, path: Path) -> str:
    rows = [json.loads(line) for line in gzip.open(path, "rt")]
    boss, steps, summary = rows[0]["boss"], rows[1:-1], rows[-1]
    started = time.time()
    _, info = env.reset(options={"boss": boss, "fight": int(re.search(r"_(\d+)\.jsonl", path.name)[1])})
    loading, boss_health = time.time() - started, env.boss_health
    moments, points, lost, hits, ended = 0, 0.0, 0.0, 0, False
    for step in steps:
        assert info["raw"] == step["observation"], f"{path.name}: moment {moments} isn't the same"
        moments += 1
        for move in step["moves"]:
            health = info["raw"]["player"]["hp_fraction"]
            _, gained, ended, _, info = env.step(move)
            points, lost, hits = points + gained, lost + info["lost"], hits + info["hits"]
    assert ended and (info["outcome"], hits) == (summary["outcome"], summary["hits"]), f"{path.name}: another ending"
    assert info["outcome"] != "player_death" or abs(info["lost"] - health) < 1e-3, f"{path.name}: died of {info['lost']} with {health} left"
    boss_points = points - OWN_HEALTH * lost - (WIN if info["outcome"] == "victory" else LOSS)
    assert info["outcome"] != "victory" or abs(boss_points - BOSS_HEALTH * boss_health) < 1e-6, f"{path.name}: boss points {boss_points}"
    return f"{path.name}: {moments} moments the same, {info['outcome']}, {points:+.2f} points, world loaded in {loading:.1f} s"


def survives_crash(player: Player) -> str:
    """The game is killed between two rounds, as if it died while the model was learning."""
    player.play(50, {"golem": 1.0})
    player.env.game.kill()
    player.env.game.wait()
    part = player.play(50, {"golem": 1.0})
    logs = player.env.log_path.read_text().count("HEADLESS STARTED")
    assert len(part["crashes"]) == 1 and len(part["samples"]) == 50 and logs == 2, (part["crashes"], len(part["samples"]), logs)
    return "crash: a killed game was started again, the round went on, and both games' logs are there"


def check_fights(file: Path) -> None:
    model, encoder = load_policy(file)
    files = [sorted((ROOT / "data-generated").glob(f"{boss}/*_{who}_*.jsonl.gz"))[at] for boss, who, at in (
        ("moon-lord", "student", 250), ("moon-lord", "teacher", 5), ("the-twins", "student", 250), ("the-destroyer", "student", 250),
        ("eater-of-worlds", "teacher", 5), ("lunatic-cultist", "student", 250), ("wall-of-flesh", "student", 250), ("golem", "teacher", 5))]
    headless.prepare()
    envs = [BossFight(encoder, slot) for slot in range(5)]
    try:
        with ThreadPoolExecutor(5) as pool:
            crash = pool.submit(survives_crash, Player(envs[4], model))
            # Each game plays two fights, so what the first leaves behind would show in the second.
            for lines in pool.map(lambda i: [same_fight(envs[i], files[i]), same_fight(envs[i], files[i + 4])], range(4)):
                print(*lines, sep="\n", flush=True)
            print(crash.result())
    finally:
        for env in envs:
            env.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Check that Phase 2 is built right.")
    parser.add_argument("--bc-student", type=Path, metavar="FILE", required=True, help="the BC student's file")
    file = find_bc_student(parser.parse_args().bc_student)
    check_credit()
    check_learning(file)
    check_move_rule(file)
    check_win_rates(file)
    check_fights(file)
