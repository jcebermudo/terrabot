"""Turn the recordings of one boss into a better dataset for model/.

    python generator/generate.py eater-of-worlds            about 40 minutes; run it again to go on after a stop
    python generator/generate.py eater-of-worlds --quick    2 minutes, every step in small, keeps nothing

Steps
    1. Check the simulator against data/<boss>/. Stops if they don't match.
    2. The planner plays simulated fights and rates every move.
    3. In rounds: train a model on everything so far, let it play, and have the planner rate its moves.
    4. Check the dataset, and that the planner is hit less than the human was.
The result is data-generated/<boss>/: fights in the recorder's format, and run/ with run.json (recipe, code version,
results), the models of the rounds and their training logs.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import subprocess
import sys
import tempfile
import time
from collections.abc import Iterable
from multiprocessing import Pool
from pathlib import Path

from check import check_dataset, check_simulator
from fights import Job, play_and_save
from game import HERE, ROOT, boss_folder, find_recordings, load_recipe
from recordings import read_episode

QUICK = {"fights": 10, "rounds": 1, "epochs": 1}
HUMAN_MINUTES = 3  # with less human play than this, its hits per minute say little
MODEL_FILES = ("ai_server.py", "encoder.py", "policy.py", "recordings.py", "train_behavioral_cloning.py")


def say(text: str) -> None:
    print(f"{time.strftime('%H:%M:%S')} {text}", flush=True)


def fingerprint(boss: str, recipe: dict, recordings: list[Path]) -> str:
    """Changes when anything that decides the dataset does: the code, the recipe or the recordings. Not the checks."""
    digest = hashlib.sha256(json.dumps({**recipe, "simulator": None}, sort_keys=True).encode())
    code = [*(HERE / name for name in ("fights.py", "game.py", "generate.py", "planner.py", "player.h")), *boss_folder(boss).glob("sim.*"), *(ROOT / "model" / name for name in MODEL_FILES)]
    for path in sorted(code) + recordings:
        digest.update(path.name.encode() + path.read_bytes())
    return digest.hexdigest()[:16]


def git_version() -> str:
    run = lambda *command: subprocess.run(["git", *command], cwd=ROOT, capture_output=True, text=True).stdout.strip()
    return run("rev-parse", "--short", "HEAD") + (" with uncommitted changes" if run("status", "--porcelain") else "")


def human_hits(path: Path) -> tuple[int, float]:
    """(hits, minutes) of the steps in one recording where a human was moving. The mod saves AI fights there, too. A hit
    shows in the step after the move that led to it, so it belongs to whoever made that move."""
    from train_behavioral_cloning import find_hits
    steps = read_episode(path).steps
    human = [step.get("action_source") == "human" for step in steps]
    return sum(human[i - 1] for i in find_hits(steps)), sum(human) / 1200


def make_batch(boss: str, recipe: dict, recordings: list[Path], folder: Path, batch: int, player: Path | None, workers: int) -> dict:
    """Play the batch's missing fights. Fight i always starts from the same recording with the same seed."""
    kind = "model" if player else "planner"
    jobs = [Job(boss, recordings[i % len(recordings)], recipe["seed"] + batch * 10000 + i,
                folder / f"{boss}_{batch}-{kind}_{i:04d}.jsonl.gz", player, recipe["planner"]) for i in range(recipe["fights"])]
    missing = [job for job in jobs if not job.output.exists()]
    with Pool(workers) as pool:
        for _ in pool.imap_unordered(play_and_save, missing):
            pass
        played = pool.map(read_result, [job.output for job in jobs])
    result = {"player": kind, "fights": len(jobs), "moments": sum(p["moments"] for p in played),
              "hits_per_minute": round(sum(p["hits"] for p in played) / sum(p["minutes"] for p in played), 2),
              "sha256": hashlib.sha256("".join(p["sha256"] for p in played).encode()).hexdigest()[:16]}
    say(f"  batch {batch}, {kind} plays: {result['fights']} fights, {result['moments']:,} moments, {result['hits_per_minute']} hits per minute")
    return result


def read_result(path: Path) -> dict:
    summary = read_episode(path).summary
    return {"moments": summary["total_steps"], "minutes": summary["duration_sec"] / 60, "hits": summary["hits"],
            "sha256": hashlib.sha256(path.read_bytes()).hexdigest()}


def train(folder: Path, checkpoint: Path, epochs: int) -> None:
    """Train a model on the whole folder with model/train_behavioral_cloning.py."""
    log = checkpoint.with_suffix(".log")
    with log.open("w") as stream:
        done = subprocess.run([sys.executable, str(ROOT / "model" / "train_behavioral_cloning.py"), "--recordings", str(folder),
                               "--all-fights", "--epochs", str(epochs), "--output", str(checkpoint)], stdout=stream, stderr=stream)
    if done.returncode:
        raise SystemExit(f"Training failed, see {log}:\n{log.read_text()[-1500:]}")


def generate(boss: str, recipe: dict, recordings: list[Path], folder: Path, workers: int) -> None:
    run = folder / "run"
    record_path, mark = run / "run.json", fingerprint(boss, recipe, recordings)
    if folder.exists() and any(folder.iterdir()):
        old = json.loads(record_path.read_text())["fingerprint"] if record_path.exists() else None
        if old != mark:
            raise SystemExit(f"{folder} was made with other code, recordings or settings. Move it away or pick another --output.")
        say(f"Going on with {folder}")
    run.mkdir(parents=True, exist_ok=True)
    record = {"boss": boss, "fingerprint": mark, "code": git_version(), "recipe": recipe,
              "recordings": [path.name for path in recordings], "batches": [], "finished": False}
    save = lambda: record_path.write_text(json.dumps(record, indent=1))
    save()

    def check_unchanged(made: Iterable[Path] = ()) -> None:
        """Every batch and training loads the code again, so an edit during the run would mix two versions. made: files from
        since the last check. They may come from the edited code, so they go, or the next run would keep them."""
        if fingerprint(boss, recipe, recordings) != mark:
            for path in made:
                path.unlink()
            raise SystemExit("The code or the recordings changed during the run. Undo the change and run the same command to go "
                             "on, or start again with another --output.")

    def play(batch: int, player: Path | None) -> None:
        check_unchanged()
        before = set(folder.glob("*.jsonl.gz"))
        record["batches"].append(make_batch(boss, recipe, recordings, folder, batch, player, workers))
        check_unchanged(set(folder.glob("*.jsonl.gz")) - before)
        save()

    say("1/4 Checking the simulator against the recordings")
    record["simulator"], failed = check_simulator(boss, recordings, workers)
    save()
    if failed:
        raise SystemExit("FAILED, the simulator doesn't match the recordings: " + ", ".join(failed))
    with Pool(workers) as pool:
        hits, minutes = map(sum, zip(*pool.map(human_hits, recordings)))
    if minutes < HUMAN_MINUTES:
        raise SystemExit(f"The recordings in data/{boss} have {minutes:.1f} minutes played by a human. Record at least {HUMAN_MINUTES}, to "
                         "compare the planner with.")
    record["human_hits_per_minute"] = round(hits / minutes, 2)

    say("2/4 The planner plays")
    play(0, None)
    planner_hits = record["batches"][0]["hits_per_minute"]
    if planner_hits > 0 and planner_hits >= record["human_hits_per_minute"]:
        raise SystemExit(f"FAILED, the planner is hit as often as the human ({record['human_hits_per_minute']} per minute), so it "
                         "can't teach anything better. Improve planner.py or its settings in the recipe.")

    say(f"3/4 {recipe['rounds']} rounds: a model trains, then plays")
    for batch in range(1, recipe["rounds"] + 1):
        checkpoint = run / f"round{batch}.pt"
        if not checkpoint.exists():
            check_unchanged()
            partial = checkpoint.with_suffix(".partial")
            train(folder, partial, recipe["epochs"])
            check_unchanged([partial])
            partial.replace(checkpoint)
        play(batch, checkpoint)

    say("4/4 Checking the dataset")
    used = recordings[:recipe["fights"]]  # every batch starts its fights from these, see make_batch
    if problems := check_dataset(folder, used, workers):
        raise SystemExit("FAILED:\n  " + "\n  ".join(problems[:20]))
    record["finished"] = True
    save()
    say(f"Done. Human: {record['human_hits_per_minute']} hits per minute. Planner, with mistakes on purpose: "
        f"{record['batches'][0]['hits_per_minute']}. Last model: {record['batches'][-1]['hits_per_minute']}.")


def main() -> None:
    parser = argparse.ArgumentParser(description="Turn the recordings of one boss into a better dataset for model/.")
    parser.add_argument("boss", help="a folder in data/ that also has a simulator in generator/bosses/, e.g. eater-of-worlds")
    parser.add_argument("--output", type=Path, default=ROOT / "data-generated", help="the dataset goes into <output>/<boss>/")
    parser.add_argument("--quick", action="store_true", help="test every step in small, in a temporary folder")
    parser.add_argument("--workers", type=int, default=max(1, os.cpu_count() - 2))
    args = parser.parse_args()
    recipe, recordings = load_recipe(args.boss), find_recordings(args.boss)
    if args.quick:
        with tempfile.TemporaryDirectory() as temporary:
            generate(args.boss, {**recipe, **QUICK}, recordings, Path(temporary) / args.boss, args.workers)
        return
    folder = args.output.resolve() / args.boss
    generate(args.boss, recipe, recordings, folder, args.workers)
    print(f"\nTrain on it, with other bosses' folders added as you like:\n  python model/train_behavioral_cloning.py "
          f"--recordings {folder} --all-fights --output model/checkpoints/NAME.pt")


if __name__ == "__main__":
    main()
