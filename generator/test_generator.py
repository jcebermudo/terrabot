"""Each check must catch the fault it is there for. Needs the recordings in data/, but not the game.
Run: model/.venv/bin/python generator/test_generator.py"""
import contextlib
import copy
import io
import os
import subprocess
import sys
import tempfile
import time
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

import numpy as np

import check
import generate
import headless
from recordings import MIRROR_ACTION, read_episode

BOSS = "eater-of-worlds"


class OneProcess:
    """Pool without the processes, so that a test can replace functions."""
    def __init__(self, workers): pass
    def __enter__(self): return self
    def __exit__(self, *_): pass
    def map(self, work, jobs, chunksize=1): return [work(job) for job in jobs]


def changed(observations, change):
    """A copy of the observations with change(entity) done to every enemy."""
    made = copy.deepcopy(observations)
    for observation in made:
        for entity in observation["entities"]:
            change(entity)
    return made


def test_dataset_check(observations, folder):
    (folder / "fight.jsonl.gz").touch()

    def problems(change, recordings=(Path("recording"),)):
        made = changed(observations, change)
        read = lambda job: (None, made if job[0].parent == folder else observations, len(made), check.labels_of(made))
        with patch.object(check, "Pool", OneProcess), patch.object(check, "read_moments", read):
            return check.check_dataset(folder, recordings, 1)

    flag = lambda rate: np.array([1.0] * round(1000 * rate) + [0.0] * round(1000 * (1 - rate)))
    assert check.far_off(flag(0.01), flag(0.04), 0.1) == 0, "a flag may be a bit rarer"
    assert check.far_off(flag(0.001), flag(0.5), 0.1) == 0.5 and check.far_off(flag(0), flag(0.04), 0.1) == 0.04

    assert problems(lambda e: None) == []
    assert problems(lambda e: e.update(vel_x=0)) == [
        "entity.vel_x never changes or isn't there", "entity.vel_x never changes in the dataset, but does in the recordings"]
    assert "entity.vel_x: the dataset doesn't have it" in problems(lambda e: e.pop("vel_x"))
    assert problems(lambda e: None, recordings=()) == [] and problems(lambda e: e.update(vel_x=0), recordings=()) == [
        "entity.vel_x never changes or isn't there"], "a stuck value is also found for a boss without recordings"
    assert "entity.rel_x" in problems(lambda e: e.update(rel_x=e["rel_x"] / 100))[0]
    for field, factor in (("damage", 0.6), ("vel_x", 0.05), ("hitbox_width", 0.1)):
        found = problems(lambda e: e.update({field: e[field] * factor}) if e["entity_subtype"] == "npc:13" else None)
        assert any(problem.startswith(f"entity.npc:13.{field}") for problem in found), f"a wrong {field} on the head: {found}"

    renamed = lambda e: e.update(entity_subtype="npc:14") if e["entity_subtype"] == "npc:13" else None
    assert any(problem.startswith("entity.npc:13: 0 in") for problem in problems(renamed)), "the dataset has no heads"
    assert "entity.entity_subtype: the dataset never has npc:13" in problems(renamed)

    broken = lambda job: (None, observations, 1, set()) if job[0].parent == folder else ("recording: impossible", [], 0, set())
    with patch.object(check, "Pool", OneProcess), patch.object(check, "read_moments", broken), contextlib.redirect_stdout(io.StringIO()) as said:
        check.check_dataset(folder, [Path("recording")], 1)
    assert "left out: recording: impossible" in said.getvalue(), "a recording must not go missing without a word"

    with patch.object(check, "Pool", OneProcess):  # the empty file can't be read, also when there is nothing to compare it with
        assert len(check.check_dataset(folder, [], 1)) == 1
    for odds in (["NaN"] * 9, [0.5] * 9, [1.0]):
        with patch.object(check, "read_episode", lambda path: SimpleNamespace(steps=[{"move_odds": odds}])):
            assert "bad move_odds" in check.read_moments((Path("fight"), 1))[0], odds


def test_impossible(fight):
    """One fault for each rule, put into a real fight. Each must be found, and the fight without a fault must pass."""
    actions = [step["action_executed"] for step in fight.steps]
    steps = [{**step, "moves": actions[4 * i:4 * i + 4]} for i, step in enumerate(fight.steps[::4])]  # as generator/ saves them

    def found(change=lambda o, i: None, moves=lambda moves: moves):
        broken = [{**step, "observation": copy.deepcopy(step["observation"]), "moves": moves(step["moves"])} for step in steps]
        for i, step in enumerate(broken):
            change(step["observation"], i)
            step["action_executed"] = step["moves"][0]
        return check.impossible(broken, fight.metadata["boss"], True)

    def scale(kind, key, factor):
        return lambda o, i: [e.update({key: e[key] * factor}) for e in o["entities"] if e["entity_subtype"] == kind]

    def tiles(change):
        def put(o, i):  # with a wall, because this arena looks the same from both sides
            grid = np.array(list(o["terrain_33x33"]), int).reshape(33, 33)
            grid[:16, np.arange(int(o["player"]["abs_x"]) - 16, int(o["player"]["abs_x"]) + 17) % 50 == 0] = 1
            o["terrain_33x33"] = "".join(map(str, change(grid).flatten()))
        return put

    assert found() == found(tiles(lambda grid: grid)) == []
    for change, words in (
            (lambda o, i: o["encounter"].update(encounter_hp_fraction=1.0), "ends at 100%"),
            (lambda o, i: o["encounter"].update(encounter_hp_fraction=o["encounter"]["encounter_hp_fraction"] // 0.2 * 0.2 if i else 1.0),
             "the boss's health stays the same"),  # the Moon Lord's did until 2026-12-26
            (lambda o, i: o["encounter"].update(encounter_hp_fraction=1 - o["encounter"]["encounter_hp_fraction"]), "the boss's health starts at 0%"),
            (scale("npc:4", "vel_x", 1 / 3), "npc:4 (Eye of Cthulhu) moves 3.0 times as far sideways"),  # as lasers' speeds were
            (scale("npc:4", "vel_y", -1), "npc:4 (Eye of Cthulhu) moves -1.0 times as far up"),
            (lambda o, i: o["player"].update(vel_x=-o["player"]["vel_x"]), "the player moves -1.0 times as far sideways"),
            (lambda o, i: o["player"].update(vel_y=o["player"]["vel_x"], vel_x=o["player"]["vel_y"]), "the player moves"),
            (lambda o, i: o["player"].update(flight_time_fraction=1.24), "player.flight_time_fraction goes from 1.24"),  # as it was with wings
            (lambda o, i: o["player"].pop("defense") if i == 50 else None, "all the fields of player"),
            (lambda o, i: o["encounter"].update(boss_encounter_type="none") if i == 50 else None, "the boss isn't always"),
            (lambda o, i: o.update(entities=[]) if i == 50 else None, "no boss in"),
            (lambda o, i: o["entities"][0].update(attack_state="unknown") if i == 50 else None, "an unknown phase or attack"),
            (lambda o, i: o["encounter"].update(time_since_fight_started=i / 60), "clock"),
            (lambda o, i: o["combat"].update(selected_target_rel_x=o["combat"]["selected_target_rel_x"] + 1), "the target isn't"),
            (tiles(np.transpose), "of the tiles change"), (tiles(np.fliplr), "of the tiles change"),
            (tiles(lambda grid: np.roll(grid, -5, axis=0)), "a tile that is saved as empty")):
        assert any(words in wrong for wrong in found(change)), f"not found: {words}, but {found(change)}"
    assert "the moves don't fit the ticks" in found(moves=lambda moves: moves[:3])
    assert "moves to the left push to the right" in found(moves=lambda moves: [MIRROR_ACTION[move] for move in moves])


def test_game(folder):
    """What headless.py makes of games that work, fail, or never start the mod. The game here is a small program."""
    def result(each_job, jobs, games=1, quiet=False, start="print('HEADLESS STARTED', flush=True)"):
        program = f"""import sys, time
{start}
for line in sys.stdin:
    boss, seed = line.split()[1:]
    print('T fight', seed); print('game: Boss loop: OFF'); print('game: Evaluation: 7 of 15 won') if seed == '20' else None
    {each_job}
    print('HEADLESS DONE', flush=True)"""
        fake = lambda *_, play: subprocess.Popen([sys.executable, "-c", program], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
        text = io.StringIO()
        with patch.multiple(headless, HOME=folder, START_LIMIT=1, build=lambda: None, game=fake), contextlib.redirect_stdout(text):
            return headless.run_all([("fight", "boss", seed) for seed in range(jobs)], games, quiet), text.getvalue()

    assert result("time.sleep(.6)", 2) == (True, "[0] fight 0\n[0] fight 1\n"), "one game does both, and only the start has a time limit"
    assert result("time.sleep(.1)", 2, quiet=True) == (True, "")
    assert result("pass", 21)[1].endswith("[0] fight 20\n[0] Evaluation: 7 of 15 won\n"), "of the game's chat, only the result of an evaluation"
    good, text = result("time.sleep(.05)", 12, games=3)
    assert good and sorted(int(line.split()[-1]) for line in text.splitlines()) == list(range(12)), "every job once"
    assert {line[1] for line in text.splitlines()} == set("012"), "the games share the jobs"
    fail = "if seed == '1': print('HEADLESS FAILED: System.Exception: no loadout'); sys.exit(1)\n    time.sleep(.3)"
    good, text = result(fail, 50, games=2)
    assert not good and "FAILED: fight boss 1: System.Exception: no loadout" in text
    assert text.count("] fight") < 5, "no new fights after one failed, also while an earlier one goes on"
    good, text = result("pass", 1, start="print('Server started', flush=True); time.sleep(60)")
    assert not good and "the mod didn't start within 1 seconds" in text
    assert not result("pass", 1, start="print('Server started'); sys.exit(0)")[0], "a game that ends without the mod did nothing"
    left = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(60)", "tModLoader.dll", "-tmlsavedirectory", str(folder)])
    try:
        result("pass", 1)
        raise AssertionError("two commands must not play in one folder")
    except SystemExit as stop:
        assert str(left.pid) in str(stop)
    finally:
        left.kill()
        left.wait()


def test_world_copy(folder):
    """The game plays in a copy of the world, which must follow the original."""
    world, done = folder / "a.wld", subprocess.CompletedProcess([], 0)
    done.communicate = lambda: ("",)
    with patch.multiple(headless, HOME=folder / "home", WORLD=world, game=lambda *_: done):
        for text in ("old", "new"):
            for file in (world, world.with_suffix(".twld")):
                file.write_text(text)
                os.utime(file, (len(text), 1 if text == "old" else 2))
            headless.build()
            assert (folder / "home/Worlds/a.wld").read_text() == (folder / "home/Worlds/a.twld").read_text() == text


def test_fingerprint(folder):
    """A change to the mod, the game or the world counts. What an IDE's build writes into mod/obj/ doesn't."""
    for name in ("mod/Teacher.cs", "mod/obj/Debug/AssemblyInfo.cs", "mod/bin/A.cs", "game/tModLoader.dll", "a.wld", "a.twld",
                 "generator/generate.py", "generator/headless.py", *("model/" + name for name in generate.MODEL_FILES)):
        (folder / name).parent.mkdir(parents=True, exist_ok=True)
        (folder / name).write_text("old")
    with patch.object(generate, "ROOT", folder), patch.multiple(headless, WORLD=folder / "a.wld", find_tml=lambda: folder / "game"):
        before = generate.fingerprint(generate.RECIPE)
        for name, counts in (("mod/obj/Debug/AssemblyInfo.cs", False), ("mod/bin/A.cs", False), ("mod/Teacher.cs", True),
                             ("game/tModLoader.dll", True), ("a.twld", True)):
            (folder / name).write_text("new")
            assert (generate.fingerprint(generate.RECIPE) != before) == counts, name
            (folder / name).write_text("old")


def test_stops(folder):
    """What stops a run, and what it leaves behind for the next one."""
    def run(name, edit_during=None, wins=2):
        """A run with a fake trainer, and a fake teacher that wins so many of 4 fights. edit_during: the batch or training during
        which the code changes."""
        code, output = ["old"], folder / name

        def work(step, path):
            path.write_text(code[0])
            if step == edit_during:
                code[0] = "new"

        def make_batch(boss, recipe, output, batch, student, workers):
            work(f"batch {batch}", output / f"{batch}.jsonl.gz")
            return {"wins": 0 if student else wins, "fights": 4}

        with patch.multiple(generate, fingerprint=lambda *_: code[0], make_batch=make_batch, check_dataset=lambda *_: [], replay=lambda *_: None, train=lambda data, model, epochs: work("training", model)):
            try:
                generate.generate(BOSS, {"rounds": 1, "epochs": 1, "fights": 4, "wins": 0.5}, [], output, 2)
                message = "finished"
            except SystemExit as stop:
                message = str(stop)
        return message, sorted(path.name for path in output.rglob("*") if path.is_file() and path.name != "run.json")

    everything = ["0.jsonl.gz", "1.jsonl.gz", "student1.pt"]
    assert run("no edit") == ("finished", everything)
    for step, kept in (("batch 0", []), ("training", ["0.jsonl.gz"]), ("batch 1", ["0.jsonl.gz", "student1.pt"])):
        message, files = run(step, edit_during=step)
        assert "changed during the run" in message and files == kept, (step, message, files)
        assert run(step) == ("finished", everything), "after undoing the edit the same command goes on"

    message, files = run("bad teacher", wins=1)
    assert "won only 1 of 4" in message and files == ["0.jsonl.gz"], "no student learns from a teacher that loses"


if __name__ == "__main__":
    recording = lambda boss: read_episode(sorted((generate.ROOT / "data" / boss).glob("*.jsonl.gz"))[0])
    moments = [step["observation"] for step in recording(BOSS).steps[1::40]]
    test_impossible(recording("eye-of-cthulhu"))
    for test in (lambda folder: test_dataset_check(moments, folder), test_game, test_world_copy, test_fingerprint, test_stops):
        with tempfile.TemporaryDirectory() as temporary:
            test(Path(temporary))
    print("generator ok")
