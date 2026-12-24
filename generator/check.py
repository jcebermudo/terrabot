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
# With fewer comparisons than this the check fails: it would say nothing about the simulator.
AT_LEAST = {"replay.player.position": 100, "replay.hits": 5, "planner.first_hit": 50}
FEW = 34               # a type of enemy compared fewer times gets a warning: that says little about it
MISSES = 2             # so many wrong values never fail a field of an enemy, or one miss could fail a rare one


def same(key: str, real, made) -> bool:
    if key == "rotation":
        return math.cos(real - made) > 0.99
    if isinstance(real, (int, float)) and isinstance(made, (int, float)):
        slack = 0.1 if key in ("rel_x", "rel_y") else 0.08 if key == "hp_fraction" else 0.03  # damage is partly random
        return abs(real - made) <= max(slack, abs(real) * 0.01)
    return real == made


def compare_observations(real: dict, made: dict, tally, replayed: bool) -> None:
    """Every field the model reads, one by one. The names start with "start." or "replay.", so that a simulator that
    only copies the recorded moment can't look good. Each type of enemy counts by itself, or the Eater's 65 body segments
    would hide a wrong head."""
    when = "replay" if replayed else "start"
    for section in ("player", "combat", "encounter", "environment"):
        if not (replayed and section in NOT_REPLAYED):
            for key in (real[section].keys() | made[section].keys()) - SKIPPED_FIELDS:
                tally(f"{when}.{section}.{key}", same(key, real[section].get(key), made[section].get(key)))
    tally(f"{when}.terrain", real["terrain_33x33"] == made["terrain_33x33"])
    ours = {e["entity_id"]: e for e in made["entities"]}
    compared = lambda e: not replayed or max(abs(e["rel_x"]), abs(e["rel_y"])) <= FAR
    for e in filter(compared, real["entities"]):
        o, kind = ours.get(e["entity_id"]), e["entity_subtype"]
        tally(f"{when}.entity.{kind}.simulated", o is not None)
        for key in ((e.keys() | o.keys()) - SKIPPED_FIELDS if o else ()):
            if not (replayed and f"entity.{key}" in NOT_REPLAYED):
                tally(f"{when}.entity.{kind}.{key}", same(key, e.get(key), o.get(key)))
    if not replayed:  # after a replay an extra enemy is one that just spawned, often at random: see count_spawns
        tally("start.no_extra_enemies", ours.keys() <= {e["entity_id"] for e in real["entities"]})


def count_spawns(moments: list[list[dict]]) -> Counter:
    """How many enemies of each type appear in a row of moments, each given as its list of enemies."""
    ids = [{e["entity_id"] for e in enemies} for enemies in moments]
    return Counter(e["entity_subtype"] for before, enemies in zip(ids, moments[1:]) for e in enemies if e["entity_id"] not in before)


def compare_recording(job: tuple[str, Path]) -> tuple[Counter, Counter, Counter, Counter]:
    """Start the simulator from many moments of one fight, replay the recorded moves for a second, and compare. Returns
    (values that match, values compared) by field, and (enemies that appear in the recording, in the replays) by type."""
    boss, path = job
    Fight, steps = load_fight(boss), read_episode(path).steps
    right, seen, spawned, simulated = Counter(), Counter(), Counter(), Counter()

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

        moments = [fight.enemies(0, 0)]
        for step in steps[start:start + WINDOW]:
            fight.step(step["action_executed"], shooting=False)
            moments.append(fight.enemies(0, 0))
        spawned += count_spawns([step["observation"]["entities"] for step in steps[start:start + WINDOW + 1]])
        simulated += count_spawns(moments)
        if any(enemies != chain[start] for enemies in chain[start:start + WINDOW + 1]):
            continue  # an enemy appeared or died, and what killed it isn't recorded
        real, made = steps[start + WINDOW]["observation"], fight.observation()
        immunity = [step["observation"]["player"]["immunity_time_remaining"] for step in steps[start:start + WINDOW + 1]]
        hits = sum(b > a + 0.05 for a, b in zip(immunity, immunity[1:]))
        if hits or fight.w.p.hits:  # most replays have none, and a simulator that never hits would get those right
            tally("replay.hits", fight.w.p.hits == hits)
        near = math.hypot(real["player"]["abs_x"] - made["player"]["abs_x"], real["player"]["abs_y"] - made["player"]["abs_y"]) < 0.1
        tally("replay.player.position", near)
        if near:
            compare_observations(real, made, tally, replayed=True)
    return right, seen, spawned, simulated


def check_simulator(boss: str, recordings: list[Path], workers: int) -> tuple[dict[str, float], list[str]]:
    """(share of matching values by name, the names under their pass mark or compared too few times). A type of enemy that
    is rarely there for a whole replay, such as a minion, also gets a warning, to be compared by hand."""
    load_fight(boss)  # a missing file or a compile error should stop here, not in every worker
    marks = load_recipe(boss).get("simulator", {})
    totals = right, seen, spawned, simulated = Counter(), Counter(), Counter(), Counter()
    with Pool(workers) as pool:
        for counts in pool.imap_unordered(compare_recording, [(boss, path) for path in recordings]):
            for total, count in zip(totals, counts):
                total.update(count)
    shares = {name: right[name] / seen[name] for name in sorted(seen)}
    too_few = [name for name, count in AT_LEAST.items() if seen[name] < count]
    rare = {f"{when}.entity.{kind}.": seen[f"{when}.entity.{kind}.simulated"] for when in ("start", "replay")
            for kind in sorted(name.split(".")[2] for name in seen if name.startswith("start.entity.") and name.endswith(".simulated"))}
    rare = {prefix: count for prefix, count in rare.items() if count < FEW}
    failed = [name for name, share in shares.items() if share < marks.get(name, PASS) and name not in too_few
              and (".entity." not in name or seen[name] - right[name] > MISSES
                   or not right[name] and name.startswith("start.") and name.endswith(".simulated"))]  # never simulated at all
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
    for kind in sorted(spawned | simulated):
        print(f"  {kind} appears {spawned[kind]} times in the recordings and {simulated[kind]} times in the replays of the same "
              "moments. Compare these by hand")
    for prefix, count in rare.items():
        worst = min((name for name in shares if name.startswith(prefix)), key=shares.get, default=None)
        print(f"  WARNING {prefix[:-1]}: compared only {count} times, which says little, so compare it by hand"
              + (f". Worst field: {worst.removeprefix(prefix)}, {shares[worst]:.0%} right" if worst else ""))
    for name in too_few:
        print(f"  {name}: compared only {seen[name]} times, needs {AT_LEAST[name]}  FAILED")
    return shares, failed + too_few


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


def far_off(made: np.ndarray, real: np.ndarray, spread: float) -> float:
    """The share of the recorded values that is far outside what the dataset has, beyond what the dataset itself has there.
    For a yes/no field: the share with the value that is 10 times rarer in the dataset, or not there.
    spread: that of the whole column; differences under a tenth of it don't count."""
    made, real = (values[~np.isnan(values)].astype(np.float64) for values in (made, real))  # NaN: an enemy without this field
    if not len(real) or not len(made):
        return float(len(real) > 0)
    if np.isin(made, (0, 1)).all() and np.isin(real, (0, 1)).all():
        return max(share if share > 10 * np.mean(made == value) else 0.0 for value in (0, 1) for share in [np.mean(real == value)])
    middle, limit = made.mean(), max(6 * made.std(), spread / 10)
    return np.mean(np.abs(real - middle) > limit) - np.mean(np.abs(made - middle) > limit)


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
    fixed = [np.array([encoder.fixed_raw(o) for o in part]) for part in (generated, recorded)]
    entities = [[e for o in part for e in o["entities"]] for part in (generated, recorded)]
    enemies = [encoder.entity_rows_raw(part) for part in entities]
    kinds = [np.array([e["entity_subtype"] for e in part]) for part in entities]
    # Each type of enemy also counts by itself, as in check_simulator.
    groups = []
    for kind in sorted(set(kinds[1])):
        rows = [table[kinds_here == kind] for table, kinds_here in zip(enemies, kinds)]
        expected = len(rows[1]) * len(generated) / len(recorded)
        if expected >= FEW and len(rows[0]) < expected / 5:
            problems.append(f"entity.{kind}: {len(rows[0])} in the checked moments of the dataset, but the recordings have so many "
                            f"that there should be about {expected:.0f}")
        elif min(map(len, rows)) < FEW:
            print(f"  WARNING entity.{kind}: only {len(rows[0])} in the checked moments of the dataset and {len(rows[1])} in those of the "
                  "recordings, too few to compare its numbers")
        else:
            groups.append((f"entity.{kind}.", rows))
    for part, names, std, tables, spread in (
            ("", encoder.fixed_names, encoder.fixed_std, [("", fixed)], dict(zip(reference.fixed_names, reference.fixed_std))),
            ("entity.", encoder.entity_numeric_keys, encoder.entity_std, [("entity.", enemies), *groups],
             dict(zip(reference.entity_numeric_keys, reference.entity_std)))):
        problems += [f"{part}{name}: the dataset doesn't have it" for name in spread if name not in names and "=" not in name]
        for column, (name, width) in enumerate(zip(names, std)):
            if np.isinf(width):  # the encoder's mark for a number that never changes
                if np.isfinite(spread.get(name, np.inf)):
                    problems.append(f"{part}{name} never changes in the dataset, but does in the recordings")
                continue
            problems += [f"{label}{name}: {share:.0%} of the recorded values are outside the dataset's range or very rare in it"
                         for label, (made_rows, real_rows) in tables
                         if (share := far_off(made_rows[:, column], real_rows[:, column], width)) > 0.02]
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
