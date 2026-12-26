"""Make the dataset a student learns from: fights in the real game against one boss, graded by the teacher.

    python generator/generate.py eater-of-worlds            hours; run it again to go on after a stop
    python generator/generate.py eater-of-worlds --quick    every step in small, keeps nothing

Steps
    1. The teacher plays fights and grades the 9 moves.
    2. In rounds: train a student on everything so far, let it play, and have the teacher grade the moves it had.
    3. Check the dataset.
The run stops after step 1 if the teacher loses too often. If data/<boss>/ has recordings, the dataset must look like them.
The result is data-generated/<boss>/: fights in the recorder's format, and run/ with run.json (recipe, code version,
results), the students of the rounds and their training logs.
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
from itertools import count, islice
from multiprocessing import Pool
from pathlib import Path

import headless
from check import BROKEN, check_dataset, read_moments  # first: it makes the files in model/ importable
from headless import ROOT
from recordings import read_episode

# fights: per batch. Batch 0 is the teacher's. Then each round trains a student, for so many epochs, and lets it play one more.
# wins: the part of batch 0 that the teacher must win, or it isn't good enough to learn from.
RECIPE = {"fights": 40, "wins": 0.5, "rounds": 4, "epochs": 12, "seed": 0}
# Shorter fights, so it takes more of them to make as many moments: about 40,000 per batch.
FIGHTS = {"eye-of-cthulhu": 80, "skeletron": 100, "wall-of-flesh": 140, "the-twins": 50, "the-destroyer": 60, "skeletron-prime": 50,
          "plantera": 50, "golem": 80, "lunatic-cultist": 60, "moon-lord": 50}
QUICK = {"fights": 8, "wins": 0, "rounds": 1, "epochs": 1}  # 8 fights are too few to judge the teacher by
MODEL_FILES = ("ai_server.py", "encoder.py", "policy.py", "recordings.py", "train_behavioral_cloning.py")


def say(text: str) -> None:
    print(f"{time.strftime('%H:%M:%S')} {text}", flush=True)


def mod_code() -> list[Path]:
    """The mod's own code and its version, without what an IDE's build writes next to it (obj/ has the commit's hash in it)."""
    mod = ROOT / "mod"
    return sorted(path for path in (mod / "build.txt", *mod.rglob("*.cs")) if path.relative_to(mod).parts[0] not in ("obj", "bin"))


def fingerprint(recipe: dict) -> str:
    """Changes when anything that decides the dataset does: the game, the mod, the world, the trainer or the recipe."""
    digest = hashlib.sha256(json.dumps(recipe, sort_keys=True).encode())
    for path in [headless.find_tml() / "tModLoader.dll", headless.WORLD, headless.WORLD.with_suffix(".twld"), *mod_code(),
                 *(ROOT / "generator" / name for name in ("generate.py", "headless.py")), *(ROOT / "model" / name for name in MODEL_FILES)]:
        digest.update(path.name.encode() + path.read_bytes())
    return digest.hexdigest()[:16]


def git_version() -> str:
    run = lambda *command: subprocess.run(["git", *command], cwd=ROOT, capture_output=True, text=True).stdout.strip()
    return run("rev-parse", "--short", "HEAD") + (" with uncommitted changes" if run("status", "--porcelain") else "")


def fight_files(boss: str, recipe: dict, folder: Path, batch: int) -> dict[int, Path]:
    """The batch's fights. Each has its own seed. Those of fights that were thrown away (make_batch) are skipped."""
    files = ((seed, folder / f"{boss}_{'student' if batch else 'teacher'}_{seed:04d}.jsonl.gz") for seed in count(recipe["seed"] + batch * 10000))
    return dict(islice(((seed, path) for seed, path in files if not Path(f"{path}.broken").exists()), recipe["fights"]))


def play_fights(boss: str, recipe: dict, folder: Path, batch: int, student: Path | None, workers: int) -> list[Path]:
    """Play the batch's missing fights in the game, without a window."""
    outputs = fight_files(boss, recipe, folder, batch)
    for left in folder.glob("*.partial"):
        left.unlink()  # from a stopped run
    jobs = [("make", boss, seed, folder.parent, *([student] if student else [])) for seed in outputs if not outputs[seed].exists()]
    if jobs and not headless.run_all(jobs, workers, quiet=True):
        raise SystemExit("A fight failed, see above. Run the same command to go on.")
    return list(outputs.values())


def make_batch(boss: str, recipe: dict, folder: Path, batch: int, student: Path | None, workers: int) -> dict:
    kind = "student" if student else "teacher"
    while True:
        outputs = play_fights(boss, recipe, folder, batch, student, workers)
        with Pool(workers) as pool:
            faults = {path: error for path, (error, *_) in zip(outputs, pool.map(read_moments, [(path, 10 ** 9) for path in outputs])) if error}
        if not faults:
            break
        # The game itself can break a number: when Skeletron Prime spins to exactly where the player is, it divides by 0. The same seed
        # would break it again, so another one is played. Any other fault, or many of these, stops the run now, and not after hours of
        # fights and students that trained on it.
        if not all(error.endswith(BROKEN) for error in faults.values()) or len(faults) + len([*folder.glob("*.broken")]) > max(1, recipe["fights"] // 10):
            raise SystemExit("FAILED:\n  " + "\n  ".join([*faults.values()][:20]))
        for path, error in faults.items():
            say(f"  thrown away, and another fight is played: {error}")
            path.rename(f"{path}.broken")
    with Pool(workers) as pool:
        played = pool.map(read_result, outputs)
    result = {"player": kind, "fights": len(outputs), "wins": sum(p["won"] for p in played), "moments": sum(p["moments"] for p in played),
              "hits_per_minute": round(sum(p["hits"] for p in played) / sum(p["minutes"] for p in played), 2),
              "sha256": hashlib.sha256("".join(p["sha256"] for p in played).encode()).hexdigest()[:16]}
    say(f"  batch {batch}, {kind} plays: {result['wins']} of {result['fights']} fights won, {result['moments']:,} moments, "
        f"{result['hits_per_minute']} hits per minute")
    return result


def replay(boss: str, recipe: dict, folder: Path, workers: int) -> None:
    """Play the last fight of each batch again with the same moves, but without the teacher. Every saved number must be what the
    game has at that moment. The last, because a game plays many fights in a row, and something may stay behind from the ones before."""
    jobs = [("replay", boss, *list(fight_files(boss, recipe, folder, batch).items())[-1]) for batch in range(recipe["rounds"] + 1)]
    if not headless.run_all(jobs, workers, quiet=True):
        raise SystemExit("FAILED, a fight isn't the same without the teacher, see above.")


def read_result(path: Path) -> dict:
    summary = read_episode(path).summary
    return {"won": summary["outcome"] == "victory", "moments": summary["total_steps"], "minutes": summary["duration_sec"] / 60, "hits": summary["hits"],
            "sha256": hashlib.sha256(path.read_bytes()).hexdigest()}


def train(folder: Path, checkpoint: Path, epochs: int) -> None:
    """Train a student on the whole folder with model/train_behavioral_cloning.py."""
    log = checkpoint.with_suffix(".log")
    with log.open("w") as stream:
        done = subprocess.run([sys.executable, str(ROOT / "model" / "train_behavioral_cloning.py"), "--recordings", str(folder),
                               "--all-fights", "--epochs", str(epochs), "--output", str(checkpoint)], stdout=stream, stderr=stream)
    if done.returncode:
        raise SystemExit(f"Training failed, see {log}:\n{log.read_text()[-1500:]}")


def generate(boss: str, recipe: dict, recordings: list[Path], folder: Path, workers: int) -> None:
    run = folder / "run"
    record_path, mark = run / "run.json", fingerprint(recipe)
    if folder.exists() and any(folder.iterdir()):
        old = json.loads(record_path.read_text())["fingerprint"] if record_path.exists() else None
        if old != mark:
            raise SystemExit(f"{folder} was made with another version of the code, the game or the world. Move it away or pick "
                             "another --output.")
        say(f"Going on with {folder}")
    run.mkdir(parents=True, exist_ok=True)
    record = {"boss": boss, "fingerprint": mark, "code": git_version(), "recipe": recipe,
              "recordings": [path.name for path in recordings], "batches": [], "finished": False}

    def save() -> None:
        partial = record_path.with_suffix(".partial")
        partial.write_text(json.dumps(record, indent=1))
        partial.replace(record_path)  # a run that is stopped here must still be able to go on

    save()

    def check_unchanged(made: Iterable[Path] = ()) -> None:
        """Every batch and training loads the code again, so an edit during the run would mix two versions. made: files from
        since the last check. They may come from the edited code, so they go, or the next run would keep them."""
        if fingerprint(recipe) != mark:
            for path in made:
                path.unlink()
            raise SystemExit("The code, the game or the world changed during the run. Undo the change and run the same command to "
                             "go on, or start again with another --output.")

    def play(batch: int, student: Path | None) -> None:
        check_unchanged()
        before = set(folder.glob("*.jsonl.gz"))
        record["batches"].append(make_batch(boss, recipe, folder, batch, student, workers))
        check_unchanged(set(folder.glob("*.jsonl.gz")) - before)
        save()

    say("1/3 The teacher plays")
    play(0, None)
    teacher = record["batches"][0]
    if teacher["wins"] < recipe["wins"] * teacher["fights"]:
        raise SystemExit(f"FAILED, the teacher won only {teacher['wins']} of {teacher['fights']} fights, so it can't teach a student to win. "
                         "Improve mod/Teacher/Teacher.cs.")

    say(f"2/3 {recipe['rounds']} rounds: a student trains, then plays")
    for batch in range(1, recipe["rounds"] + 1):
        checkpoint = run / f"student{batch}.pt"
        if not checkpoint.exists():
            check_unchanged()
            partial = checkpoint.with_suffix(".partial")
            train(folder, partial, recipe["epochs"])
            check_unchanged([partial])
            partial.replace(checkpoint)
        play(batch, checkpoint)

    say("3/3 Checking the dataset")
    if problems := check_dataset(folder, recordings, workers):
        raise SystemExit("FAILED:\n  " + "\n  ".join(problems[:20]))
    replay(boss, recipe, folder, workers)
    record["finished"] = True
    save()
    last = record["batches"][-1]
    say(f"Done. The teacher won {teacher['wins']} of {teacher['fights']} fights, the last student "
        f"{last['wins']} of {last['fights']}.")


def main() -> None:
    parser = argparse.ArgumentParser(description="Make the dataset a student learns from, for one boss.")
    parser.add_argument("boss", help="a boss with a loadout and an arena in the mod, e.g. eater-of-worlds")
    parser.add_argument("--output", type=Path, default=ROOT / "data-generated", help="the dataset goes into <output>/<boss>/")
    parser.add_argument("--quick", action="store_true", help="test every step in small, in a temporary folder")
    parser.add_argument("--workers", type=int, default=max(1, os.cpu_count() - 2))
    args = parser.parse_args()
    headless.claim()
    headless.make_world()
    recipe = {**RECIPE, "fights": FIGHTS.get(args.boss, RECIPE["fights"])}
    recordings = sorted((ROOT / "data" / args.boss).glob("*.jsonl.gz"))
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
