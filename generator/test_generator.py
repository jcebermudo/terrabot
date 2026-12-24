"""Each check must catch the fault it is there for. Needs the Eater of Worlds recordings in data/.
Run: model/.venv/bin/python generator/test_generator.py"""
import contextlib
import copy
import io
import tempfile
from collections import Counter
from pathlib import Path
from unittest.mock import patch

import numpy as np

import check
import fights
import generate
from game import find_recordings, load_fight
from planner import Planner
from recordings import read_episode

BOSS = "eater-of-worlds"


class OneProcess:
    """Pool without the processes, so that a test can replace functions."""
    def __init__(self, workers): pass
    def __enter__(self): return self
    def __exit__(self, *_): pass
    def map(self, work, jobs, chunksize=1): return [work(job) for job in jobs]
    imap_unordered = map


def changed(observations, change):
    """A copy of the observations with change(entity) done to every enemy."""
    made = copy.deepcopy(observations)
    for observation in made:
        for entity in observation["entities"]:
            change(entity)
    return made


def failures(real, made):
    right, seen = Counter(), Counter()

    def tally(name, ok):
        right[name] += bool(ok)
        seen[name] += 1

    for a, b in zip(real, made):
        check.compare_observations(a, b, tally, replayed=False)
    return [name for name in seen if right[name] / seen[name] < check.PASS]


def test_simulator_check(recordings, observations):
    assert failures(observations, observations) == []
    wrong_head = changed(observations, lambda e: e.update(damage=e["damage"] + (e["entity_subtype"] == "npc:13")))
    assert failures(observations, wrong_head) == ["start.entity.npc:13.damage"], "65 body segments must not hide a wrong head"
    extra = [{**o, "entities": o["entities"] + [{**o["entities"][0], "entity_id": 9999}]} for o in observations]
    assert failures(observations, extra) == ["start.no_extra_enemies"]

    nothing_replayed = Counter({"start.terrain": 500})
    with patch.object(check, "Pool", OneProcess), patch.object(check, "compare_recording", lambda job: (nothing_replayed, nothing_replayed, Counter(), Counter())):
        assert set(check.check_simulator(BOSS, recordings, 1)[1]) == set(check.AT_LEAST)


def test_rare_enemies(recordings):
    """A minion that is seldom there for a whole replay gets a warning. A miss or two doesn't fail it, more do."""
    def result(count, right, created=40):
        seen = Counter({**check.AT_LEAST, "start.entity.npc:5.simulated": 40, "replay.entity.npc:5.simulated": count,
                        "replay.entity.npc:5.rel_x": count})
        good = Counter({**seen, "replay.entity.npc:5.rel_x": right, "start.entity.npc:5.simulated": created})
        text = io.StringIO()
        with patch.object(check, "Pool", OneProcess), patch.object(check, "compare_recording", lambda job: (good, +seen, Counter(), Counter())), \
                contextlib.redirect_stdout(text):
            return check.check_simulator(BOSS, recordings[:1], 1)[1], "WARNING replay.entity.npc:5" in text.getvalue()

    assert result(0, 0) == ([], True)
    assert result(10, 8) == ([], True)
    assert result(33, 0) == (["replay.entity.npc:5.rel_x"], True)
    assert result(0, 0, created=0) == (["start.entity.npc:5.simulated"], True), "the simulator never makes this enemy"
    assert result(100, 90) == (["replay.entity.npc:5.rel_x"], False)


def test_spawns(recordings):
    """An enemy that appears and dies within a replay, or that only the simulator spawns, isn't a mismatch, but is counted."""
    minion = lambda number: {**steps[0]["observation"]["entities"][0], "entity_id": number, "entity_subtype": "npc:5", "rel_x": 1, "rel_y": 1}
    steps = copy.deepcopy(read_episode(recordings[0]).steps[:60])
    Fight, plain = load_fight(BOSS), check.compare_recording((BOSS, recordings[0]))
    assert not plain[2] and not plain[3]

    steps[5]["observation"]["entities"].append(minion(9001))  # there for 1 step, in the middle of the first replay only
    with patch.object(check, "read_episode", lambda path: type("Fight", (), {"steps": steps})):
        right, seen, spawned, simulated = check.compare_recording((BOSS, None))
        assert spawned == {"npc:5": 1} and not simulated
        assert seen["start.terrain"] - seen["replay.player.position"] == 1, "that replay is skipped"

        enemies = Fight.enemies
        late = lambda self, x, y: enemies(self, x, y) + ([minion(9002)] if self.w.tick > 30 else [])
        with patch.object(Fight, "enemies", late):
            right, seen, spawned, simulated = check.compare_recording((BOSS, None))
        assert simulated["npc:5"] == seen["start.terrain"] and not any("extra" in name for name in seen if right[name] < seen[name])


def test_dataset_check(observations, folder):
    (folder / "fight.jsonl.gz").touch()

    def problems(change):
        made = changed(observations, change)
        read = lambda job: (None, made if job[0].parent == folder else observations, len(made))
        with patch.object(check, "Pool", OneProcess), patch.object(check, "read_moments", read):
            return check.check_dataset(folder, [Path("recording")], 1)

    flag = lambda rate: np.array([1.0] * round(1000 * rate) + [0.0] * round(1000 * (1 - rate)))
    assert check.far_off(flag(0.01), flag(0.04), 0.1) == 0, "a flag may be a bit rarer"
    assert check.far_off(flag(0.001), flag(0.5), 0.1) == 0.5 and check.far_off(flag(0), flag(0.04), 0.1) == 0.04

    assert problems(lambda e: None) == []
    assert problems(lambda e: e.update(vel_x=0)) == ["entity.vel_x never changes in the dataset, but does in the recordings"]
    assert problems(lambda e: e.pop("vel_x")) == ["entity.vel_x: the dataset doesn't have it"]
    assert "entity.rel_x" in problems(lambda e: e.update(rel_x=e["rel_x"] / 100))[0]
    for field, factor in (("damage", 0.6), ("vel_x", 0.05), ("hitbox_width", 0.1)):
        found = problems(lambda e: e.update({field: e[field] * factor}) if e["entity_subtype"] == "npc:13" else None)
        assert any(problem.startswith(f"entity.npc:13.{field}") for problem in found), f"a wrong {field} on the head: {found}"

    renamed = lambda e: e.update(entity_subtype="npc:14") if e["entity_subtype"] == "npc:13" else None
    assert any(problem.startswith("entity.npc:13: 0 in") for problem in problems(renamed)), "the dataset has no heads"


def test_planner_timing(recordings, folder):
    """`elapsed` must be the decisions since the last call, also on a saved step, which the planner rates twice."""
    clock, calls, Fight = [0], [], load_fight(BOSS)
    values, step = Planner.values, Fight.step

    def spy(self, fight, current=None, elapsed=1):
        calls.append((clock[0], elapsed))
        return values(self, fight, current, elapsed)

    def tick(self, *args, **kwargs):
        clock[0] += 1
        return step(self, *args, **kwargs)

    with patch.object(Planner, "values", spy), patch.object(Fight, "step", tick), \
            patch.object(fights, "FIGHT_STEPS", 40), patch.object(fights, "SLIP_CHANCE", 0):
        fights.play_and_save(fights.Job(BOSS, recordings[0], 1, folder / "planned.jsonl.gz"))
    assert len(calls) == 50, "40 decisions, 10 of them saved"
    assert all(elapsed == now - before for (before, _), (now, elapsed) in zip(calls, calls[1:]))


def test_human_hits():
    steps = [{"action_source": source, "observation": {"player": {"immunity_time_remaining": immunity}}}
             for source, immunity in zip(["human"] * 3 + ["agent"] * 3 + ["human"] * 3, [0, 1, 0, 1, 0, 0, 1, 0, 0])]
    with patch.object(generate, "read_episode", lambda path: type("Fight", (), {"steps": steps})):
        assert generate.human_hits(None) == (2, 6 / 1200), "a hit belongs to whoever moved the step before"


def test_stops(folder):
    """What stops a run, and what it leaves behind for the next one."""
    def run(name, edit_during=None, human=(70, 10.0), planner=1.0):
        """A run with a fake planner and trainer. edit_during: the batch or training during which the code changes."""
        code, output = ["old"], folder / name

        def work(step, path):
            path.write_text(code[0])
            if step == edit_during:
                code[0] = "new"

        def make_batch(boss, recipe, recordings, output, batch, player, workers):
            work(f"batch {batch}", output / f"{batch}.jsonl.gz")
            return {"hits_per_minute": planner}

        with patch.multiple(generate, Pool=OneProcess, fingerprint=lambda *_: code[0], check_simulator=lambda *_: ({}, []),
                            human_hits=lambda path: human, make_batch=make_batch, check_dataset=lambda output, used, workers: ["compared with unused"][:len(used) - 1],
                            train=lambda data, model, epochs: work("training", model)):
            try:
                generate.generate(BOSS, {"rounds": 1, "epochs": 1, "fights": 1}, [Path("recording"), Path("unused")], output, 2)
                message = "finished"
            except SystemExit as stop:
                message = str(stop)
        return message, sorted(path.name for path in output.rglob("*") if path.is_file() and path.name != "run.json")

    everything = ["0.jsonl.gz", "1.jsonl.gz", "round1.pt"]
    assert run("no edit") == ("finished", everything)
    for step, kept in (("batch 0", []), ("training", ["0.jsonl.gz"]), ("batch 1", ["0.jsonl.gz", "round1.pt"])):
        message, files = run(step, edit_during=step)
        assert "changed during the run" in message and files == kept, (step, message, files)
        assert run(step) == ("finished", everything), "after undoing the edit the same command goes on"

    assert "as often as the human" in run("bad planner", planner=8.0)[0]
    assert run("nobody is hit", human=(0, 10.0), planner=0.0)[0] == "finished"
    assert "minutes played by a human" in run("too little", human=(0, 0.5), planner=0.0)[0]


if __name__ == "__main__":
    paths = find_recordings(BOSS)[:2]
    moments = [step["observation"] for step in read_episode(paths[0]).steps[1::40]]
    with tempfile.TemporaryDirectory() as temporary:
        test_simulator_check(paths, moments)
        test_rare_enemies(paths)
        test_spawns(paths)
        test_dataset_check(moments, Path(temporary))
        test_planner_timing(paths, Path(temporary))
        test_human_hits()
        test_stops(Path(temporary))
    print("generator ok")
