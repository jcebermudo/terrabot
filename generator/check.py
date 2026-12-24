"""Checks that stop a bad dataset: the simulator must match the recordings, and the dataset must look like them.

    python generator/check.py eater-of-worlds      only the simulator; run this while writing one

A wrong simulator teaches a model to win a fight that doesn't exist, so don't lower a pass mark to get past it. Find out
why the field differs. The recipe's [simulator] table lists the exceptions, each with its reason.
"""
from __future__ import annotations

import argparse
import math
import os
from collections import Counter
from multiprocessing import Pool
from pathlib import Path

import numpy as np

from game import find_recordings, load_fight, load_recipe
from encoder import SKIPPED_FIELDS, ObservationEncoder
from planner import plan_family
from recordings import read_episode

PASS = 0.97            # share of values that must match, unless the recipe says otherwise
WINDOW, EVERY = 20, 11  # replay 20 decisions (1 s) from every 11th step
# After a replay these can't match: the player's shots aren't recorded, so the replay has none.
NOT_REPLAYED = {"combat", "encounter", "entity.hp_fraction", "entity.is_selected_target"}
FAR = 30               # tiles; enemies further away than this aren't compared after a replay


def same(key: str, real, made) -> bool:
    if key == "rotation":
        return math.cos(real - made) > 0.99
    if isinstance(real, (int, float)) and isinstance(made, (int, float)):
        slack = 0.1 if key in ("rel_x", "rel_y") else 0.08 if key == "hp_fraction" else 0.03  # damage is partly random
        return abs(real - made) <= max(slack, abs(real) * 0.01)
    return real == made


def compare_observations(real: dict, made: dict, tally, replayed: bool) -> None:
    """Every field the model reads, one by one. The names start with "start." or "replay.", so that a simulator that
    only copies the recorded moment can't look good."""
    when = "replay" if replayed else "start"
    for section in ("player", "combat", "encounter", "environment"):
        if not (replayed and section in NOT_REPLAYED):
            for key in (real[section].keys() | made[section].keys()) - SKIPPED_FIELDS:
                tally(f"{when}.{section}.{key}", same(key, real[section].get(key), made[section].get(key)))
    tally(f"{when}.terrain", real["terrain_33x33"] == made["terrain_33x33"])
    ours = {e["entity_id"]: e for e in made["entities"]}
    for e in real["entities"]:
        if replayed and max(abs(e["rel_x"]), abs(e["rel_y"])) > FAR:
            continue
        o = ours.get(e["entity_id"])
        tally(f"{when}.entity.simulated", o is not None)
        for key in ((e.keys() | o.keys()) - SKIPPED_FIELDS if o else ()):
            if not (replayed and f"entity.{key}" in NOT_REPLAYED):
                tally(f"{when}.entity.{key}", same(key, e.get(key), o.get(key)))


def compare_recording(job: tuple[str, Path]) -> tuple[Counter, Counter]:
    """Start the simulator from many moments of one fight, replay the recorded moves for a second, and compare."""
    boss, path = job
    Fight, steps = load_fight(boss), read_episode(path).steps
    right, seen = Counter(), Counter()

    def tally(name: str, ok: bool) -> None:
        right[name] += bool(ok)
        seen[name] += 1

    chain = [sorted((e["entity_id"], e["entity_subtype"]) for e in step["observation"]["entities"]) for step in steps]
    family, rng = plan_family(40), np.random.default_rng(0)
    for start in range(1, len(steps) - WINDOW - 1, EVERY):
        recorded = steps[start]["observation"]
        fight = Fight(recorded)
        compare_observations(recorded, fight.observation(), tally, replayed=False)

        if start % (EVERY * 25) == 1:  # the planner's fast copy of the rules against the full one
            plans = family[rng.integers(len(family), size=8)]
            for plan, (_, _, hit_tick) in zip(plans, fight.grade(plans)):
                copy = Fight(recorded)
                first = next((n for n, move in enumerate(plan) if (copy.step(move, shooting=False), copy.w.p.hits)[1]), len(plan))
                tally("planner.first_hit", abs(first - hit_tick / 3) <= 1.4)

        if chain[start] != chain[start + WINDOW]:
            continue  # an enemy appeared or died, and what killed it isn't recorded
        for step in steps[start:start + WINDOW]:
            fight.step(step["action_executed"], shooting=False)
        real, made = steps[start + WINDOW]["observation"], fight.observation()
        immunity = [step["observation"]["player"]["immunity_time_remaining"] for step in steps[start:start + WINDOW + 1]]
        hits = sum(b > a + 0.05 for a, b in zip(immunity, immunity[1:]))
        if hits or fight.w.p.hits:  # most replays have none, and a simulator that never hits would get those right
            tally("replay.hits", fight.w.p.hits == hits)
        near = math.hypot(real["player"]["abs_x"] - made["player"]["abs_x"], real["player"]["abs_y"] - made["player"]["abs_y"]) < 0.1
        tally("replay.player.position", near)
        if near:
            compare_observations(real, made, tally, replayed=True)
    return right, seen


def check_simulator(boss: str, recordings: list[Path], workers: int) -> tuple[dict[str, float], list[str]]:
    """(share of matching values by name, the names under their pass mark)."""
    load_fight(boss)  # a missing file or a compile error should stop here, not in every worker
    marks = load_recipe(boss).get("simulator", {})
    right, seen = Counter(), Counter()
    with Pool(workers) as pool:
        for a, b in pool.imap_unordered(compare_recording, [(boss, path) for path in recordings]):
            right.update(a)
            seen.update(b)
    shares = {name: right[name] / seen[name] for name in sorted(seen)}
    failed = [name for name, share in shares.items() if share < marks.get(name, PASS)]
    replays, good = seen["replay.player.position"], right["replay.player.position"]
    print(f"  {seen['start.terrain']} moments and {replays} one-second replays from {len(recordings)} recordings, "
          f"{seen['replay.hits']} of them with hits")
    if good < replays:
        print(f"  The player ended in the right place in {good} replays; only those count for the other replay fields")
    for part, meaning in (("start.", "the same moment"), ("replay.", "after 1 second"), ("planner.", "the planner's copy")):
        names = [name for name in shares if name.startswith(part)]
        print(f"  {meaning}: {sum(name not in failed for name in names)} of {len(names)} fields pass")
        for name in sorted(names, key=lambda name: (name not in failed, shares[name]))[:max(3, sum(n in failed for n in names))]:
            print(f"    {name:40} {shares[name]:7.1%} of {seen[name]:<8} needs {marks.get(name, PASS):.0%}{'  FAILED' if name in failed else ''}")
    return shares, failed


# ---- The dataset ---------------------------------------------------------------------------------------------------

def read_moments(job: tuple[Path, int]) -> tuple[str | None, list[dict], int]:
    """(what is wrong with the file, every n-th observation, steps in it)."""
    path, every = job
    try:
        steps = read_episode(path).steps
    except Exception as error:
        return f"{path.name}: {error}", [], 0
    for step in steps:
        odds = step.get("move_odds")
        if odds is not None and (len(odds) != 9 or abs(sum(odds) - 1) > 0.003 or min(odds) < 0):
            return f"{path.name}: bad move_odds", [], 0
    return None, [step["observation"] for step in steps[::every]], len(steps)


def check_dataset(folder: Path, recordings: list[Path], workers: int) -> list[str]:
    """The trainer must be able to read every file, and real fights must look like the generated ones to the model."""
    with Pool(workers) as pool:
        made = pool.map(read_moments, [(path, 40) for path in sorted(folder.glob("*.jsonl.gz"))], chunksize=4)
        real = pool.map(read_moments, [(path, 40) for path in recordings], chunksize=1)
    problems = [error for error, _, _ in made if error]
    generated, recorded = ([o for _, some, _ in part for o in some] for part in (made, real))

    # The model scales each number by its spread in the training data and reads a number that never changes as 0. So a
    # field that is frozen or squeezed in the simulation would mislead it in the game, without any error.
    encoder, reference = ObservationEncoder.fit(generated), ObservationEncoder.fit(recorded)
    ours, theirs = (np.array([encoder.fixed_raw(o) for o in part]) for part in (generated, recorded))
    for name, a, b in zip(encoder.fixed_names, ours.T, theirs.T):
        if a.std() < 1e-6 and b.std() > 1e-6:
            problems.append(f"{name} never changes in the dataset, but does in the recordings")
        elif a.std() > 1e-6 and (share := np.mean(np.abs(b - a.mean()) > 6 * a.std())) > 0.02:
            problems.append(f"{name}: {share:.0%} of the recorded values are far outside the dataset's range")
    for part, known, wanted in (("entity.", encoder.entity_category_values, reference.entity_category_values),
                                ("", encoder.category_values, reference.category_values)):
        for key, labels in wanted.items():
            if missing := set(labels) - set(known.get(key, ())):
                problems.append(f"{part}{key}: the dataset never has {sorted(missing)}")
    print(f"  {len(made)} fights, {sum(count for _, _, count in made):,} moments, {len(problems)} problems")
    return problems


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Compare a boss's simulator with the recordings.")
    parser.add_argument("boss")
    parser.add_argument("--workers", type=int, default=max(1, os.cpu_count() - 2))
    options = parser.parse_args()
    _, failed = check_simulator(options.boss, find_recordings(options.boss), options.workers)
    if failed:
        raise SystemExit("FAILED: " + ", ".join(failed))
    print("  passed")
