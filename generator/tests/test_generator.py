"""Each check must catch the fault it is there for. Needs the recordings in data/, but not the game.
Run: model/.venv/bin/python generator/tests/test_generator.py"""
import contextlib
import copy
import gzip
import io
import json
import os
import re
import subprocess
import sys
import tempfile
import time
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
import check
import generate
import headless
from helpers.recordings import MIRROR_ACTION, read_episode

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

    def problems(change, recordings=(Path("recording"),), whole=lambda o: None):
        made = changed(observations, change)
        for observation in made:
            whole(observation)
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

    nothing = lambda e: None
    for whole, words in ((lambda o: o["player"].update(vel_x=o["player"]["vel_x"] / 20), "player.vel_x: "),
                         (lambda o: o["encounter"].update(encounter_hp_fraction=0.5), "encounter.encounter_hp_fraction never changes"),
                         (lambda o: o["environment"].update(active_biome_flags=[]), "ZoneCorrupt is always 0 in the dataset, but 1"),
                         (lambda o: o["environment"].update(world_depth_layer="space"), "world_depth_layer=cavern is always 0 in the dataset, but 1"),
                         (lambda o: o["player"].update(defense=99), "player.defense is always 99 in the dataset")):
        assert any(words in problem for problem in problems(nothing, whole=whole)), (words, problems(nothing, whole=whole))
    (folder / "same.jsonl.gz").touch()
    assert problems(nothing) == ["same.jsonl.gz is the same fight as fight.jsonl.gz"]
    (folder / "same.jsonl.gz").unlink()

    renamed = lambda e: e.update(entity_subtype="npc:14") if e["entity_subtype"] == "npc:13" else None
    assert any(problem.startswith("entity.npc:13: 0 in") for problem in problems(renamed)), "the dataset has no heads"
    assert "entity.entity_subtype: the dataset never has npc:13" in problems(renamed)

    broken = lambda job: (None, observations, 1, set()) if job[0].parent == folder else ("recording: impossible", [], 0, set())
    with patch.object(check, "Pool", OneProcess), patch.object(check, "read_moments", broken), contextlib.redirect_stdout(io.StringIO()) as said:
        check.check_dataset(folder, [Path("recording")], 1)
    assert "left out: recording: impossible" in said.getvalue(), "a recording must not go missing without a word"

    with patch.object(check, "Pool", OneProcess):  # the empty file can't be read, also when there is nothing to compare it with
        assert len(check.check_dataset(folder, [], 1)) == 1


def test_grades():
    """Every moment of a generated fight must have good grades, and the teacher must play what it graded as good."""
    good = [0.6, 0.4, *[0] * 7]

    def fight(odds=good, move=0, player="teacher", broken=0):
        step = {"action_executed": move, "action_source": player, "move_odds": odds}
        return SimpleNamespace(metadata={"simulated": True}, bad_value_steps=broken, steps=[step])

    assert check.grade_faults(fight()) is None and check.grade_faults(fight(move=1, player="student")) is None
    for bad, words in ((fight(["NaN"] * 9), "bad move_odds"), (fight([0.5] * 9), "bad move_odds"), (fight([1.0]), "bad move_odds"), (fight([]), "bad move_odds"),
                       (fight(move=1), "graded as bad"), (fight(broken=1), "1 moments have NaN")):
        with patch.object(check, "read_episode", lambda path: bad):
            assert words in check.read_moments((Path("fight"), 1))[0], words


def test_unreadable(fight):
    """A damaged file must give a message, and not stop the check of all the others."""
    def fault(change, moments):
        broken = [{**step, "observation": copy.deepcopy(step["observation"])} for step in fight.steps]
        for step in broken[10:10 + moments]:
            change(step["observation"])
        with patch.object(check, "read_episode", lambda path: SimpleNamespace(steps=broken, metadata=fight.metadata, summary=fight.summary)):
            return check.read_moments((Path("fight"), 1))[0]

    assert fault(lambda o: None, 0) is None
    assert fault(lambda o: o["player"].pop("vel_x"), 1) == "fight: a moment has no 'vel_x'"
    assert "cannot reshape" in fault(lambda o: o.update(terrain_33x33="222"), 1)


def test_broken_number(fight, folder):
    """The game itself can break a number. Such a fight is thrown away and another one is played, but only a few times."""
    rows = [fight.metadata, *copy.deepcopy(fight.steps), fight.summary]
    for step in rows[1:len(rows) // 2]:
        step["observation"]["player"]["vel_x"] = "NaN"
    file = folder / "nan.jsonl.gz"
    with gzip.open(file, "wt") as stream:
        stream.write("\n".join(map(json.dumps, rows)))
    assert check.read_moments((file, 1))[0].endswith(check.BROKEN), "the message must be the one that make_batch knows"

    def batch(name, faults, fights=20):
        """A batch in which these seeds have a fault: (the batch's result, the seeds in the dataset, those thrown away)."""
        output = folder / name / BOSS
        output.mkdir(parents=True, exist_ok=True)
        recipe, seed_of = {"seed": 0, "fights": fights}, lambda path: int(path.name.split("_")[-1].split(".")[0])

        def run_all(jobs, workers, quiet):
            for _, boss, seed, into in jobs:
                (into / boss / f"{boss}_teacher_{seed:04d}.jsonl.gz").touch()
            return True

        with patch.multiple(generate, Pool=OneProcess, read_moments=lambda job: (faults.get(seed_of(job[0])), [], 0, set()), read_result=lambda path: {
                "won": True, "moments": 1, "minutes": 1, "hits": 0, "sha256": ""}), patch.object(headless, "run_all", run_all):
            try:
                result = generate.make_batch(BOSS, recipe, output, 0, None, 1)["fights"]
            except SystemExit as stop:
                result = str(stop)
        return result, *([seed_of(path) for path in sorted(output.glob(f"*{end}"))] for end in ("gz", "broken"))

    broken = f"3 moments have {check.BROKEN}"
    assert batch("none", {}) == (20, [*range(20)], [])
    for again in range(2):  # the second time as after a stop: nothing is played twice
        assert batch("two", {1: broken, 20: broken}) == (20, [0, *range(2, 20), 21], [1, 20]), "also when the new fight is broken"
    assert "FAILED" in batch("many", {1: broken, 2: broken, 3: broken})[0], "a fault in the mod must not go on forever"
    assert "impossible health" in batch("other", {1: broken, 2: "impossible health"})[0], "only broken numbers are the game's fault"


def test_one_command(folder):
    """A second command must stop before it deletes something of the first."""
    with patch.multiple(headless, HOME=folder / "home", make_world=lambda: None), patch.object(generate, "generate", lambda *_: made.append("a dataset")), \
            patch.object(headless, "run_all", lambda *_: made.append("a fight")), patch.object(headless, "play_with_window", lambda *_: True):
        made = []
        headless.claim()
        (folder / "home/window").mkdir()
        for program, arguments in ((generate, [BOSS]), (headless, ["window", BOSS])):
            with patch.object(sys, "argv", ["program", *arguments]):
                try:
                    program.main()
                    raise AssertionError("two commands must not run at the same time")
                except SystemExit as stop:
                    assert "still running" in str(stop)
        assert made == [] and (folder / "home/window").exists()
        headless.lock.close()
        with patch.object(sys, "argv", ["program", BOSS]):
            generate.main()
        assert made == ["a dataset"], "after the first command ends, the next one runs"
        headless.lock.close()


def test_no_world(folder):
    """Without a world, it is made before anything else happens. One that fails its checks stops the command, and one that is there stays."""
    world, happened = folder / "worlds/a.wld", []

    def script(command, **_):
        happened.append("a world")
        if passes:
            world.parent.mkdir()
            world.touch()
        return SimpleNamespace(returncode=0 if passes else 1)

    with patch.multiple(headless, HOME=folder / "home", WORLD=world), patch.object(headless.subprocess, "run", script), \
            patch.object(headless, "check_no_games", lambda: None), patch.object(generate, "generate", lambda *_: happened.append("a dataset")), \
            patch.object(sys, "argv", ["program", BOSS]):
        for passes, expected in ((False, ["a world"]), (True, ["a world", "a dataset"]), (True, ["a dataset"])):
            happened.clear()
            try:
                generate.main()
            except SystemExit as stop:
                assert not passes and "couldn't be made" in str(stop)
            headless.lock.close()
            assert happened == expected


def test_impossible(fight):
    """One fault for each rule, put into a real fight. Each must be found, and the fight without a fault must pass."""
    actions = [step["action_executed"] for step in fight.steps]
    steps = [{**step, "moves": actions[4 * i:4 * i + 4]} for i, step in enumerate(fight.steps[::4])]  # as generator/ saves them

    def found(change=lambda o, i: None, moves=lambda moves: moves, played=lambda moves: moves[0]):
        broken = [{**step, "observation": copy.deepcopy(step["observation"]), "moves": moves(step["moves"])} for step in steps]
        for i, step in enumerate(broken):
            change(step["observation"], i)
            step["action_executed"] = played(step["moves"])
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
            (lambda o, i: o["encounter"].update(encounter_hp_fraction=o["encounter"]["encounter_hp_fraction"] + 0.2) if i == 300 else None, "rises by up to "),
            (lambda o, i: o["player"].pop("defense") if i == 50 else None, "all the fields of player"),
            (lambda o, i: o["combat"].pop("knockback") if i == 50 else None, "all the fields of combat"),
            (lambda o, i: o["encounter"].pop("has_encounter_hp") if i == 50 else None, "all the fields of encounter"),
            (lambda o, i: o["environment"].pop("is_daytime") if i == 50 else None, "all the fields of environment"),
            (lambda o, i: o["encounter"].update(boss_encounter_type="none") if i == 50 else None, "the boss isn't always"),
            (lambda o, i: o.update(entities=[]) if i == 50 else None, "no boss in"),
            (lambda o, i: o["entities"][0].update(attack_state="unknown") if i == 50 else None, "an unknown phase or attack"),
            (lambda o, i: o["encounter"].update(time_since_fight_started=i / 60), "clock"),
            (lambda o, i: o["combat"].update(selected_target_rel_x=o["combat"]["selected_target_rel_x"] + 1), "the target isn't"),
            (tiles(np.transpose), "of the tiles change"), (tiles(np.fliplr), "of the tiles change"),
            (tiles(lambda grid: np.roll(grid, -5, axis=0)), "a tile that is saved as empty")):
        assert any(words in wrong for wrong in found(change)), f"not found: {words}, but {found(change)}"

    def hungry(speed):  # a slow one that dies halfway, and the next one takes its place 40 tiles away
        def put(o, i):
            if i < 64:
                down = 1.2 * i + 40 * (i >= 32) - o["player"]["abs_y"]
                o["entities"].append({**o["entities"][0], "entity_id": 99, "entity_subtype": "npc:116", "name": "The Hungry", "vel_x": 0,
                                      "vel_y": speed, "rel_x": -o["player"]["abs_x"], "rel_y": down, "is_selected_target": False})
        return put

    assert found(hungry(0.1)) == [], "another enemy in a dead one's place is no fault"
    assert any("npc:116 (The Hungry) moves 2.0 times as far up" in wrong for wrong in found(hungry(0.05)))
    # A falling star may kill the Eye of Cthulhu when it has up to 41% left. A win with more left is no win.
    seen = [step["observation"] for step in steps]
    until = lambda left: [o for o in seen if o["encounter"]["encounter_hp_fraction"] > left]
    assert check.boss_faults(until(0.35), fight.metadata["boss"], True) == []
    assert "ends at 4" in check.boss_faults(until(0.45), fight.metadata["boss"], True)[0]
    assert "the moves don't fit the ticks" in found(moves=lambda moves: moves[:3])
    assert "the moves don't fit the ticks" in found(played=lambda moves: (moves[0] + 1) % 9)
    assert "moves to the left push to the right" in found(moves=lambda moves: [MIRROR_ACTION[move] for move in moves])
    assert "moves to the left push to the right" not in found(lambda o, i: o["player"].update(vel_x=0)), "a student that only runs into walls"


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
    """Every game plays in a copy of the world of its own, which must follow the original. The mod is built from a copy of mod/ as it is now."""
    world, done, mod = folder / "worlds/a.wld", subprocess.CompletedProcess([], 0), folder / "mod"
    done.communicate = lambda: ("",)
    world.parent.mkdir()
    mod.mkdir()
    (mod / "Old.cs").write_text("old")
    copy = folder / "home/ModSources" / headless.MOD_NAME
    copy.parent.mkdir(parents=True)
    copy.symlink_to(mod)  # as older versions did it
    with patch.multiple(headless, ROOT=folder, HOME=folder / "home", WORLD=world, game=lambda *_, **__: done):
        for text in ("old", "new"):
            for file in (world, world.with_suffix(".twld")):
                file.write_text(text)
                os.utime(file, (len(text), 1 if text == "old" else 2))
            headless.build()
            for slot in (0, 1):
                headless.start_game(slot)
                played = Path(re.search("world=(.*)", (folder / f"home/config{slot}.txt").read_text())[1])
                assert played.read_text() == played.with_suffix(".twld").read_text() == text
                assert played.parent.name == str(slot), "two games would open the same file"
            assert {path.name: path.read_text() for path in copy.iterdir()} == {path.name: path.read_text() for path in mod.iterdir()}
            assert not copy.is_symlink()
            (mod / "Old.cs").unlink(missing_ok=True)
            (mod / "New.cs").write_text("new")


def test_format(fight):
    """The README says what a dataset looks like. Its tables must have the fields that the mod writes, and its examples those of a real fight."""
    text = (generate.ROOT / "generator/README.md").read_text().split("## The format of the dataset")[1].split("\n## ")[0]
    explained = {name for line in text.splitlines() if line.startswith("| `") for name in re.findall(r"`(\w+)`", line.split("|")[1])}
    mod = generate.ROOT / "mod"
    code = "".join(path.read_text() for path in (*sorted((mod / "State/Features").glob("[1-6]_*.cs")), mod / "Recording/Episode.cs",
                                                 mod / "Teacher/HeadlessJobs.cs", mod / "AutoCombat/AiPlay.cs"))
    written = set(re.findall(r'(?:\{ |f\.Add\(|\[)"(\w+)"', code)) | {"abs_x", "abs_y", "raw_buff_ids", "raw_buff_times", "knockback"}  # of 8_DebugFeatures.cs
    written -= {"action_from_tick", "agent_action", "timing_errors", "weapons_used"}  # only in recordings
    assert explained == written, f"only in the README or only in the mod's code: {explained ^ written}"

    first, moment, last = (json.loads(block) for block in re.findall(r"```json\n(.*?)```", text, re.S))
    seen, real = moment["observation"], fight.steps[len(fight.steps) // 2]
    fields = lambda o: [o.keys(), *(o[part].keys() for part in ("player", "combat", "encounter", "environment"))]
    assert fields(seen) == fields(real["observation"])
    assert seen["entities"][0].keys() == next(e for e in real["observation"]["entities"] if e["entity_category"] == "boss").keys()
    assert moment.keys() - real.keys() <= {"auto_combat", "move_odds", "moves"} and real.keys() - {"train"} <= moment.keys()
    assert first.keys() | moment.keys() | last.keys() <= explained
    assert check.grade_faults(SimpleNamespace(metadata=first, bad_value_steps=0, steps=[moment])) is None


def test_fingerprint(folder):
    """A change to the mod, the game or the world counts. What an IDE's build writes into mod/obj/ doesn't."""
    for name in ("mod/Teacher.cs", "mod/build.txt", "mod/obj/Debug/AssemblyInfo.cs", "mod/bin/A.cs", "game/tModLoader.dll", "a.wld", "a.twld",
                 "generator/generate.py", "headless/headless.py", *("model/" + name for name in generate.MODEL_FILES)):
        (folder / name).parent.mkdir(parents=True, exist_ok=True)
        (folder / name).write_text("old")
    with patch.object(generate, "ROOT", folder), patch.multiple(headless, WORLD=folder / "a.wld", find_tml=lambda: folder / "game"):
        before = generate.fingerprint(generate.RECIPE)
        for name, counts in (("mod/obj/Debug/AssemblyInfo.cs", False), ("mod/bin/A.cs", False), ("mod/Teacher.cs", True), ("mod/build.txt", True),
                             ("game/tModLoader.dll", True), ("a.twld", True)):
            (folder / name).write_text("new")
            assert (generate.fingerprint(generate.RECIPE) != before) == counts, name
            (folder / name).write_text("old")


def test_stops(folder):
    """What stops a run, and what it leaves behind for the next one."""
    def run(name, edit_during=None, wins=2, problems=(), same=True):
        """A run with a fake trainer, and a fake teacher that wins so many of 4 fights. edit_during: the batch or training during
        which the code changes. problems: with the dataset. same: whether the fights are the same when they are played again."""
        code, output = ["old"], folder / name

        def work(step, path):
            path.write_text(code[0])
            if step == edit_during:
                code[0] = "new"

        def make_batch(boss, recipe, output, batch, student, workers):
            work(f"batch {batch}", output / f"{batch}.jsonl.gz")
            return {"wins": 0 if student else wins, "fights": 4}

        def run_all(jobs, workers, quiet):
            assert [(job, seed) for job, _, seed, _ in jobs] == [("replay", seed) for seed in (10003, 10002, 10001, 10000, 3, 2, 1, 0)], "every fight, the last one first"
            return same

        with patch.multiple(generate, fingerprint=lambda *_: code[0], make_batch=make_batch, check_dataset=lambda *_: list(problems),
                            train=lambda data, model, epochs: work("training", model)), patch.object(headless, "run_all", run_all):
            try:
                generate.generate(BOSS, {"rounds": 1, "epochs": 1, "fights": 4, "wins": 0.5, "seed": 0}, [], output, 2)
                message = "finished"
            except SystemExit as stop:
                message = str(stop)
        assert json.loads((output / "run/run.json").read_text())["finished"] == (message == "finished")
        return message, sorted(path.name for path in output.rglob("*") if path.is_file() and path.name != "run.json")

    everything = ["0.jsonl.gz", "1.jsonl.gz", "student1.pt"]
    assert run("no edit") == ("finished", everything)
    for step, kept in (("batch 0", []), ("training", ["0.jsonl.gz"]), ("batch 1", ["0.jsonl.gz", "student1.pt"])):
        message, files = run(step, edit_during=step)
        assert "changed during the run" in message and files == kept, (step, message, files)
        assert run(step) == ("finished", everything), "after undoing the edit the same command goes on"

    message, files = run("bad teacher", wins=1)
    assert "won only 1 of 4" in message and files == ["0.jsonl.gz"], "no student learns from a teacher that loses"
    assert "a stuck value" in run("bad dataset", problems=["a stuck value"])[0]
    assert "isn't the same" in run("bad replay", same=False)[0]

    with patch.multiple(generate, Pool=OneProcess, play_fights=lambda *_: [Path("fight")], read_result=lambda path: None,
                        read_moments=lambda job: ("impossible health", [], 0, set())):
        try:
            generate.make_batch(BOSS, {}, folder, 0, None, 1)
            raise AssertionError("a batch with a broken fight must stop the run")
        except SystemExit as stop:
            assert "impossible health" in str(stop)


if __name__ == "__main__":
    recording = lambda boss: read_episode(sorted((generate.ROOT / "data" / boss).glob("*.jsonl.gz"))[0])
    moments = [step["observation"] for step in recording(BOSS).steps[1::40]]
    test_impossible(recording("eye-of-cthulhu"))
    test_unreadable(recording("eye-of-cthulhu"))
    test_grades()
    test_format(recording("eye-of-cthulhu"))
    for test in (lambda folder: test_dataset_check(moments, folder), lambda folder: test_broken_number(recording(BOSS), folder), test_one_command, test_no_world, test_game, test_world_copy, test_fingerprint, test_stops):
        with tempfile.TemporaryDirectory() as temporary:
            test(Path(temporary))
    print("generator ok")
