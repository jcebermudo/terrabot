"""Checks the finished dataset: the trainer must be able to read it, nothing in it may be impossible in a real fight, and it must
look like the recordings."""
from __future__ import annotations

import json
import sys
from collections.abc import Iterator
from multiprocessing import Pool
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "model"))
from helpers.encoder import ENTITY_CATEGORIES, ObservationEncoder  # noqa: E402
from helpers.recordings import Episode, read_episode  # noqa: E402

FEW = 34  # a type of enemy seen fewer times gets a warning: that says little about it
# The game itself moves these in another way than their speed says, and the mod saves what the game has. Without any speed: the body
# and tail of a worm (Eater of Worlds, Leech, Destroyer, Phantasm Dragon), the Wall of Flesh's eyes and the Moon Lord's head. At half
# of it: the Lunatic Cultist while he glides. Not at all: his Ice Mist until it breaks. And his Lightning Orb Arcs turn too often.
# The Moon Lord's hands are held in a box around his body: at its edge the game moves them without changing their speed.
OWN_WAY = {*(f"npc:{kind}" for kind in (14, 15, 118, 119, 135, 136, 455, 456, 457, 458, 459, 114, 396, 397, 439)), "proj:464", "proj:466"}
# Parts that needn't die, so they don't count in the boss's health: Skeletron's hands, The Hungry, Skeletron Prime's arms, Golem's
# fists and free head, Plantera's hooks and tentacles, the Cultist's clones, the Moon Lord's free eyes.
OPTIONAL = {f"npc:{kind}" for kind in (36, 115, 116, 128, 129, 130, 131, 247, 248, 249, 263, 264, 440, 400)}
# At night stars fall from the sky, and one does up to 1,150 damage to a boss. For these two that is this share of their full health
# (4,400 and 2,800), so a star can kill them while they still have that much left. The others have more health, or no sky above them.
STAR = {"skeletron": 0.26, "eye-of-cthulhu": 0.41}
# Some recordings of arena A were made after Corruption had spread to it. The dataset's world is as it was built.
SPREAD = "environment.active_biome_flags=ZoneCorrupt"
# What no fight can go without. If one of these never changes in a dataset, it is stuck.
ALIVE = {f"player.{key}" for key in ("vel_x", "vel_y", "frac_tile_x", "frac_tile_y", "is_grounded", "hp_fraction", "immunity_time_remaining")} | {
    "combat.selected_target_rel_x", "combat.selected_target_rel_y", "combat.attack_cooldown", "encounter.encounter_hp_fraction",
    *(f"entity.{key}" for key in ("rel_x", "rel_y", "vel_x", "vel_y", "hp_fraction", "attack_state_timer", "rotation_sin"))}


BROKEN = "NaN or infinite values"  # what a fight's fault ends with when a number in it is broken, here and in recordings.py


def read_moments(job: tuple[Path, int]) -> tuple[str | None, list[dict], int, set[tuple[str, str]]]:
    """(what is wrong with the file, every n-th observation, steps in it, every label of an enemy in all of them)."""
    path, every = job
    try:
        fight = read_episode(path)
        steps = fight.steps
        wrong = grade_faults(fight) or "; ".join(impossible(steps, fight.metadata["boss"], fight.summary["outcome"] == "victory"))
        if not wrong:
            return None, [step["observation"] for step in steps[::every]], len(steps), labels_of([step["observation"] for step in steps])
    except KeyError as error:
        wrong = f"a moment has no {error}"
    except Exception as error:
        wrong = str(error)
    return f"{path.name}: {wrong}", [], 0, set()


def grade_faults(fight: Episode) -> str | None:
    """Only fights from generator/ have grades. There every moment must have them, and no number may be broken."""
    if not fight.metadata.get("simulated"):
        return None
    if fight.bad_value_steps:
        return f"{fight.bad_value_steps} moments have {BROKEN}"
    for step in fight.steps:
        odds = [float(value) for value in step.get("move_odds", ())]
        if not (len(odds) == 9 and abs(sum(odds) - 1) <= 0.003 and min(odds) >= 0):  # or "NaN"
            return "bad move_odds"
        # The teacher plays its best move, or keeps the one it holds if that is at most 0.05 points worse: e ** (-0.05 / 0.25) = 82%.
        if step["action_source"] == "teacher" and odds[step["action_executed"]] < 0.8 * max(odds):
            return "the teacher played a move that it graded as bad"
    return None


def labels_of(observations: list[dict]) -> set[tuple[str, str]]:
    return {(key, e[key]) for o in observations for e in o["entities"] for key in ENTITY_CATEGORIES if key in e}


def impossible(steps: list[dict], boss: str, won: bool) -> list[str]:
    """What can't be in a real fight: saved numbers that contradict each other, or what happened next."""
    seen, ticks = [step["observation"] for step in steps], np.diff([step["tick"] for step in steps])
    return field_faults(seen, ticks) + boss_faults(seen, boss, won) + speed_faults(seen, ticks) + tile_faults(seen) + move_faults(steps, ticks)


def column(seen: list[dict], section: str, *keys: str) -> np.ndarray:
    """The values of one field, or of several side by side."""
    values = np.array([[float(o[section][key]) for key in keys] for o in seen])
    return values if len(keys) > 1 else values[:, 0]


def tiles(seen: list[dict]) -> list[np.ndarray]:
    return [np.frombuffer(o["terrain_33x33"].encode(), np.uint8).reshape(33, 33) - ord("0") for o in seen]


def same_enemies(seen: list[dict]) -> Iterator[tuple[int, dict, dict]]:
    """(moment, enemy, the same enemy one moment later)."""
    for i, (now, later) in enumerate(zip(seen, seen[1:])):
        known = {(e["entity_id"], e["entity_subtype"]): e for e in now["entities"]}
        for e in later["entities"]:
            old = known.get((e["entity_id"], e["entity_subtype"]))
            if old and e.get("remaining_lifetime", 0) <= old.get("remaining_lifetime", 0):  # or it's a new shot in the old one's place
                yield i, old, e


def field_faults(seen: list[dict], ticks: np.ndarray) -> list[str]:
    wrong = [f"some moments don't have all the fields of {section}" for section in ("player", "combat", "encounter", "environment")
             if any(o[section].keys() != seen[0][section].keys() for o in seen)]
    for section, key in ((section, key) for section in ("player", "encounter") for key in seen[0][section] if "frac" in key):
        if (values := column(seen, section, key)).min() < 0 or values.max() > 1:
            wrong.append(f"{section}.{key} goes from {values.min():.2f} to {values.max():.2f}")
    if not np.allclose(np.diff(column(seen, "encounter", "time_since_fight_started")), ticks / 60, atol=0.01):
        wrong.append("the fight's clock doesn't fit the ticks")
    return wrong


def boss_faults(seen: list[dict], boss: str, won: bool) -> list[str]:
    wrong = []
    if any(o["encounter"]["boss_encounter_type"] != boss for o in seen):
        wrong.append(f"the boss isn't always {boss}")
    if share := np.mean([not any(e["entity_category"] in ("boss", "boss_part") for e in o["entities"]) for o in seen]):
        wrong.append(f"no boss in {share:.0%} of the moments")
    if unknown := {e["entity_subtype"] for o in seen for e in o["entities"] if "unknown" in (e.get("individual_phase"), e.get("attack_state"))}:
        wrong.append(f"an unknown phase or attack of {sorted(unknown)}")
    for o in seen:
        aimed = [(e["rel_x"], e["rel_y"]) for e in o["entities"] if e["is_selected_target"]]
        if aimed != [(o["combat"]["selected_target_rel_x"], o["combat"]["selected_target_rel_y"])] * o["combat"]["has_valid_target"]:
            wrong.append("the target isn't where the enemy aimed at is")
            break
    health = column(seen, "encounter", "encounter_hp_fraction")
    if health[0] < 0.9 or won and health[-1] > max(0.1, STAR.get(boss, 0)) or np.diff(health).max(initial=0) > 0.05:
        wrong.append(f"the boss's health starts at {health[0]:.0%}, ends at {health[-1]:.0%} and rises by up to {np.diff(health).max(initial=0):.0%}")
    # Each time a part that must die lost health: did the boss's fall too? The mod adds it up a tick before the last shots land,
    # so it may show one moment later.
    fell = [health[i + 1:i + 3].min() < health[i] for i, old, e in same_enemies(seen) if e["entity_category"] in ("boss", "boss_part")
            and e["entity_subtype"] not in OPTIONAL and old["hp_fraction"] - e["hp_fraction"] > 0.005]
    if fell and np.mean(fell) < 0.9:
        wrong.append(f"the boss's health stays the same in {1 - np.mean(fell):.0%} of the times that one of its parts loses some")
    return wrong


def speed_faults(seen: list[dict], ticks: np.ndarray) -> list[str]:
    """How far everything moved until the next moment, against its speeds at both. Only where the speed is steady and it moves over
    half a tile: the game shifts the Wall of Flesh up and down slowly, without a speed. It also lifts a player who walks up a hill
    without one, so up and down only counts in the air. In water everything goes at half its speed, so those moments don't count."""
    at, speed = column(seen, "player", "abs_x", "abs_y"), column(seen, "player", "vel_x", "vel_y")
    ground = column(seen, "player", "is_grounded") > 0
    wet = np.array([(grid[14:19, 15:19] == 4).any() for grid in tiles(seen)])  # around the player
    dry = ~(wet[1:] | wet[:-1])
    counts = np.stack([dry, dry & ~(ground[1:] | ground[:-1])], axis=1)
    paths = {"the player": [*zip((at[1:] - at[:-1]) * counts, speed[:-1] * ticks[:, None] * counts, speed[1:] * ticks[:, None] * counts)]}
    for i, old, e in same_enemies(seen):
        if dry[i] and e["entity_category"] != "hazard" and e["entity_subtype"] not in OWN_WAY:  # a beam turns, it doesn't fly
            moved = at[i + 1] - at[i] + [e["rel_x"] - old["rel_x"], e["rel_y"] - old["rel_y"]]
            paths.setdefault(f"{e['entity_subtype']} ({e['name']})", []).append(
                (moved, np.array([old["vel_x"], old["vel_y"]]) * ticks[i], np.array([e["vel_x"], e["vel_y"]]) * ticks[i]))
    wrong = []
    for name, rows in paths.items():
        for way, moved, first, last in zip(("sideways", "up and down"), *np.array(rows).transpose(1, 2, 0)):
            expected = (first + last) / 2
            steady = (np.abs(last - first) <= 0.2 * np.abs(expected)) & (np.abs(moved) + np.abs(expected) > 0.5)
            rows = np.flatnonzero(steady)
            if len(rows) < FEW:
                continue
            if name != "the player":  # without the 3 worst: now and then a new enemy takes a dead one's place, far from it
                rows = rows[np.argsort(np.abs(moved - expected)[rows])[:-3]]
            fit = (moved * expected)[rows].sum() / max((expected[rows] ** 2).sum(), 1e-9)
            if not 0.75 < fit < 1.33:
                wrong.append(f"{name} moves {fit:.1f} times as far {way} as its speed says")
    return wrong


def tile_faults(seen: list[dict]) -> list[str]:
    """Fights don't change the arena, so two windows that overlap must show the same tiles, and the player must stand on one."""
    grids = tiles(seen)
    at, size = column(seen, "player", "abs_x", "abs_y"), column(seen, "player", "hitbox_width", "hitbox_height")
    changed = shared = 0
    for a, b, (x, y) in zip(grids, grids[1:], np.diff(np.floor(at).astype(int), axis=0)):
        if abs(x) < 33 and abs(y) < 33:
            a, b = a[max(y, 0):33 + min(y, 0), max(x, 0):33 + min(x, 0)], b[max(-y, 0):33 + min(-y, 0), max(-x, 0):33 + min(-x, 0)]
            changed, shared = changed + (a != b).sum(), shared + a.size
    wrong = [f"{changed / shared:.1%} of the tiles change from one moment to the next"] if changed > 0.001 * shared else []
    for o, (x, y), (width, height), grid in zip(seen, at, size, grids):
        feet = 16 + int(y + height / 2 + 0.125) - int(y)  # 2 pixels below them, as in the mod
        under = grid[feet, 16 + int(x - width / 2) - int(x):17 + int(x + width / 2 - 0.0625) - int(x)]
        if o["player"]["is_grounded"] and not np.isin(under, (1, 3, 5)).any():
            return wrong + ["the player stands on a tile that is saved as empty"]
    return wrong


def move_faults(steps: list[dict], ticks: np.ndarray) -> list[str]:
    """Only fights from generator/ have "moves"."""
    if "moves" not in steps[0]:
        return []
    wrong, speed = [], column([step["observation"] for step in steps], "player", "vel_x", "vel_y")[:, 0]
    if any(step["moves"][0] != step["action_executed"] for step in steps) or any(len(step["moves"]) * 3 != gap for step, gap in zip(steps, ticks)):
        wrong.append("the moves don't fit the ticks")
    # The speed after four moves to one side, and not its change: someone who already runs at full speed gets no faster.
    left, right = ([after for step, after in zip(steps, speed[1:]) if {move % 3 for move in step["moves"]} == {side}] for side in (1, 2))
    if min(len(left), len(right)) >= FEW and np.median(left) > np.median(right):  # both are 0 for a student that only runs into walls
        wrong.append("moves to the left push to the right")
    return wrong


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
    """What is wrong, as a list. Real fights must look like the generated ones to the student. Without recordings of the boss, that
    part is left out."""
    with Pool(workers) as pool:
        paths = sorted(folder.glob("*.jsonl.gz"))
        made = pool.map(read_moments, [(path, 40) for path in paths], chunksize=4)
        real = pool.map(read_moments, [(path, 40) for path in recordings], chunksize=1)
    problems = [error for error, *_ in made if error]
    known = {}  # the same fight twice teaches nothing new. Every 40th moment is enough to tell
    problems += [f"{path.name} is the same fight as {first.name}" for path, (_, some, *_) in zip(paths, made)
                 if some and (first := known.setdefault(json.dumps(some), path)) != path]
    for error in (error for error, *_ in real if error):
        print(f"  WARNING this recording is left out: {error}")
    print(f"  {len(made)} fights, {sum(count for _, _, count, _ in made):,} moments")
    generated, recorded = ([o for _, some, *_ in part for o in some] for part in (made, real))
    if generated:
        encoder = ObservationEncoder.fit(generated)
        stds = [*zip(encoder.fixed_names, encoder.fixed_std), *((f"entity.{key}", std) for key, std in zip(encoder.entity_numeric_keys, encoder.entity_std))]
        changing = {name for name, std in stds if np.isfinite(std)}
        problems += [f"{name} never changes or isn't there" for name in sorted(ALIVE - changing)]
    if not recorded or not generated:
        print("  No usable recordings of this boss, so the dataset isn't compared with a human's fights")
        return problems

    # The student scales each number by its spread in the training data and reads a number that never changes as 0. So a
    # field that is frozen or squeezed in the dataset would mislead it in a real fight, without any error.
    reference = ObservationEncoder.fit(recorded)
    fixed = [np.array([encoder.fixed_raw(o) for o in part]) for part in (generated, recorded)]
    entities = [[e for o in part for e in o["entities"]] for part in (generated, recorded)]
    enemies = [encoder.entity_rows_raw(part) for part in entities]
    kinds = [np.array([e["entity_subtype"] for e in part]) for part in entities]
    # Each type of enemy also counts by itself, or a worm's 65 body segments would hide a wrong head.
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
                    if name == SPREAD:
                        continue
                    problems.append(f"{part}{name} never changes in the dataset, but does in the recordings")
                elif name in spread:
                    always = [np.nanmedian(rows[:, column]) for rows in tables[0][1]]
                    if not np.isclose(*always, rtol=0.01):
                        problems.append(f"{part}{name} is always {always[0]:g} in the dataset, but {always[1]:g} in the recordings")
                continue
            problems += [f"{label}{name}: {share:.0%} of the recorded values are outside the dataset's range or very rare in it"
                         for label, (made_rows, real_rows) in tables
                         if (share := far_off(made_rows[:, column], real_rows[:, column], width)) > 0.02]
    # A label can be rare (the Eye of Cthulhu's p2_dash_windup lasts one tick), so it counts from every moment of the dataset.
    known = set().union(*(labels for *_, labels in made))
    problems += [f"entity.{key}: the dataset never has {label}" for key, label in sorted(labels_of(recorded) - known)]
    problems += [f"{key}: the dataset never has {sorted(missing)}" for key, labels in reference.category_values.items()
                 if (missing := set(labels) - set(encoder.category_values.get(key, ())))]
    return problems
