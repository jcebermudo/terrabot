"""Run the real game without a window: the teacher's fights, its checks and evaluations, from the shell. generate.py plays its fights here.

    python headless/headless.py fight eater-of-worlds --fights 8      the teacher plays; nothing is saved
    python headless/headless.py fight eater-of-worlds --mistakes      the same, with a random move for a quarter second about once per second
    python headless/headless.py check eater-of-worlds                 is the teacher right? Run it after a change in mod/Teacher/
    python headless/headless.py evaluate all --model NAME.pt          the mod's Evaluate button: 15 fights per boss (--fights), reports in evals/
    python headless/headless.py window all                            is a fight without a window the same as in the normal game? Opens one

It builds the mod and starts tModLoader's server mode, where mod/Teacher/Headless.cs takes over. Several games run at a
time, each with about 1 GB of memory, and each plays one fight after another. Everything lives in .headless/: your saves,
mods and worlds are never touched, and nothing is saved there either. Needs tModLoader, the .NET 8 runtime and
worlds/classic/. macOS only so far.
"""
from __future__ import annotations

import argparse
import fcntl
import filecmp
import json
import os
import shutil
import subprocess
import sys
import threading
from collections import deque
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "scripts"))
from create_world import MOD_NAME, find_sdk, find_tml  # noqa: E402

HOME = ROOT / ".headless"
WORLD = ROOT / "worlds" / "classic" / "terrabot_v1_seed001_classic.wld"
CHECKS = {"same": 40, "exact": 12, "leaks": 1, "grading": 1}
YOURS = Path.home() / "Library/Application Support/Terraria/tModLoader/config.json"  # only read: the video settings of your own game
START_LIMIT = 180  # seconds until the mod must have taken over the game; it takes about 10


def game(*arguments: str, play: bool = False) -> subprocess.Popen:
    """Start tModLoader without a window. Its own .NET is for Intel; the installed one runs it natively, about twice as fast."""
    folder = find_tml()
    environment = {**os.environ, "DYLD_LIBRARY_PATH": str(folder / "Libraries/Native/OSX"), "DOTNET_gcConcurrent": "0",
                   "TERRABOT_HEADLESS": "1" if play else ""}
    return subprocess.Popen([str(find_sdk()), "tModLoader.dll", "-server", *arguments, "-tmlsavedirectory", str(HOME)], cwd=folder,
                            env=environment, stdin=subprocess.PIPE if play else subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)


def play_with_window(fights: Path, normal_speed: bool) -> bool:
    """The normal game, as Steam starts it, plays the fights in a folder again (mod/Teacher/Tests/WindowCheck.cs). Steam must be running."""
    folder = find_tml()
    app_id = folder / "steam_appid.txt"  # the game writes it when Steam didn't start it
    remove = not app_id.exists()
    settings = json.loads(YOURS.read_text()) | {"VolumeSound": 0, "VolumeAmbient": 0, "VolumeMusic": 0}  # without music, there is no long intro
    (HOME / "config.json").write_text(json.dumps(settings))
    environment = {**os.environ, "DYLD_LIBRARY_PATH": str(folder / "Libraries/Native/OSX"), "TERRABOT_WINDOW": str(fights),
                   "TERRABOT_NORMAL_SPEED": "1" if normal_speed else ""}
    process = subprocess.Popen([str(folder / "dotnet/dotnet"), "tModLoader.dll", "-tmlsavedirectory", str(HOME), "-savedirectory", str(HOME)], cwd=folder,
                               env=environment, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    subprocess.Popen(["caffeinate", "-du", "-w", str(process.pid)])  # macOS draws nothing while the screen is off, and then the game doesn't start
    silent = threading.Timer(START_LIMIT, process.kill)  # so a window that hangs never stays open
    silent.start()
    try:
        with (HOME / "window.log").open("w", buffering=1) as log:
            for line in process.stdout:
                log.write(line)
                if line.startswith(("T ", "HEADLESS")):
                    print(f"[window] {line.partition(' ')[2].rstrip()}", flush=True)
                    silent.cancel()
                    silent = threading.Timer(START_LIMIT, process.kill)
                    silent.start()
                if line.startswith("HEADLESS"):
                    return line.startswith("HEADLESS DONE")
                if "Fatal Error" in line:  # it would show a message and wait for a click
                    break
        print(f"[window] FAILED: the game stopped. Is Steam running? See {log.name} and the newest client log in {folder / 'tModLoader-Logs'}", flush=True)
        return False
    finally:
        silent.cancel()
        process.kill()
        if remove:
            app_id.unlink(missing_ok=True)


def make_world() -> None:
    """Make the world with the arenas if there is none yet. The script checks it, and only puts it in place when it passes."""
    if WORLD.exists():
        return
    print(f"There is no world in {WORLD.parent} yet. Making it and checking it first, which takes about a minute.", flush=True)
    log = HOME / "world.log"
    with log.open("w") as out:
        made = subprocess.run([sys.executable, ROOT / "scripts/create_world.py", "--world-name", WORLD.stem, "--out-dir", WORLD.parent,
                               "--workspace", HOME / "world"], stdout=out, stderr=subprocess.STDOUT)
    if made.returncode or not WORLD.exists():
        raise SystemExit(f"The world couldn't be made, or it didn't pass its checks. See {log}")
    print("The world is ready and passed its checks.", flush=True)


def build() -> None:
    for name in ("Mods", "ModSources", "Worlds"):
        (HOME / name).mkdir(parents=True, exist_ok=True)
    source = HOME / "ModSources" / MOD_NAME
    if source.resolve() != (ROOT / "mod").resolve():  # not there yet, or from before the repo was copied or moved
        source.unlink(missing_ok=True)
        source.symlink_to(ROOT / "mod")  # the mod also finds the repo, for the student and the reports, through this link
    for file in (WORLD, WORLD.with_suffix(".twld")):
        copy = HOME / "Worlds" / file.name
        if not (copy.exists() and filecmp.cmp(file, copy)):  # also after the world was made again
            shutil.copy2(file, copy)
    process = game("-build", str(source))
    output = process.communicate()[0]
    if process.returncode:
        raise SystemExit("The mod didn't build:\n" + "\n".join(line for line in output.splitlines() if "error" in line.lower()))
    (HOME / "Mods" / "enabled.json").write_text(f'["{MOD_NAME}"]')


def run(jobs: deque[tuple], slot: int, quiet: bool = False) -> bool:
    """One game that takes jobs of mod/Teacher/HeadlessJobs.cs until none are left, and prints what they say. Starting a game
    takes longer than loading the world again between two jobs. False if one failed; then the other games take no new ones."""
    config = HOME / f"config{slot}.txt"
    config.write_text(f"world={HOME / 'Worlds' / WORLD.name}\nmaxplayers=1\nport={17777 + slot}\n")
    process, job = game("-nosteam", "-config", str(config), play=True), ()
    # A mod that doesn't load is switched off, and the game then waits for players forever.
    started, reason = False, f"the mod didn't start within {START_LIMIT} seconds"
    stop = threading.Timer(START_LIMIT, process.kill)
    stop.start()
    with (HOME / f"job{slot}.log").open("w", buffering=1) as log:
        for line in process.stdout:
            log.write(line)
            if line.startswith(("HEADLESS STARTED", "HEADLESS DONE")):
                stop.cancel()
                started, reason = True, "the game stopped"
                try:
                    job = jobs.popleft()
                    process.stdin.write("\t".join(map(str, job)) + "\n")
                    process.stdin.flush()
                except IndexError:
                    process.stdin.close()
            elif line.startswith("HEADLESS FAILED"):
                reason = line.partition(": ")[2].strip()
            elif line.startswith(("T ", "game: Evaluation")) and not quiet:
                print(f"[{slot}] {line.partition(' ')[2].rstrip()}", flush=True)
    good = process.wait() == 0 and started
    stop.cancel()
    if not good:
        jobs.clear()
        print(f"[{slot}] FAILED: {' '.join(map(str, job))}: {reason}. See {log.name}", flush=True)
    return good


def claim() -> None:
    """Only one command at a time, because they share HOME. Call this before anything is deleted there or in a dataset. The lock goes
    when this program ends, also after a crash."""
    global lock
    HOME.mkdir(parents=True, exist_ok=True)
    file = (HOME / "lock").open("w")
    try:
        fcntl.flock(file, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except BlockingIOError:
        raise SystemExit(f"Another command is still running and uses {HOME}. Wait for it, or stop it.") from None
    lock = file
    check_no_games()


def check_no_games() -> None:
    if games := subprocess.run(["pgrep", "-f", f"tModLoader.dll .*-tmlsavedirectory {HOME}"], capture_output=True, text=True).stdout.split():
        raise SystemExit(f"Another command is still running games in {HOME}. Wait for it, or stop its games: kill -9 {' '.join(games)}")


def run_all(jobs: list[tuple], at_once: int, quiet: bool = False) -> bool:
    """Build the mod and run the jobs. After one fails, no new ones start."""
    check_no_games()
    build()
    games, left = min(at_once, len(jobs)), deque(jobs)
    with ThreadPoolExecutor(games) as pool:
        return all(list(pool.map(lambda slot: run(left, slot, quiet), range(games))))


def main() -> None:
    parser = argparse.ArgumentParser(description="Run the real game without a window.")
    parser.add_argument("what", choices=["fight", "check", "evaluate", "window"])
    parser.add_argument("boss", nargs="+", help="e.g. eater-of-worlds, or all")
    parser.add_argument("--model", type=Path, help="evaluate: the student's .pt file")
    parser.add_argument("--fights", type=int, help="how many per boss. fight: 4 unless you say so, each with its own dice. evaluate: 15")
    parser.add_argument("--mistakes", action="store_true", help="fight: the teacher makes mistakes on purpose and has to get out of them")
    parser.add_argument("--at-once", type=int, default=min(8, max(1, os.cpu_count() - 2)), help="games running at the same time")
    parser.add_argument("--normal-speed", action="store_true", help="window: not as fast as it can")
    args = parser.parse_args()
    if args.what == "evaluate" and not (args.model and args.model.is_file()):
        parser.error("evaluate needs --model and the student's .pt file")
    if args.fights is None:
        args.fights = 15 if args.what == "evaluate" else 4
    if args.fights < 1:
        parser.error("--fights must be at least 1")
    claim()
    make_world()
    arenas = json.loads((WORLD.parent / "arenas_manifest.json").read_text())["arenas"]
    every = [name.lower().replace(" ", "-") for arena in arenas for name in arena["bosses"]]
    jobs = []
    for boss in every if args.boss == ["all"] else args.boss:
        if args.what == "check":
            jobs += [(check, boss, number) for check, number in CHECKS.items()]
        elif args.what == "window":
            jobs.append(("window", boss, 1, HOME / "window" / f"{boss}.fight"))
        elif args.what == "evaluate":
            jobs.append(("evaluate", boss, args.model.resolve(), args.fights))
        else:
            jobs += [("mistakes" if args.mistakes else "fight", boss, seed) for seed in range(1, args.fights + 1)]
    if args.what == "window":
        shutil.rmtree(HOME / "window", ignore_errors=True)
        (HOME / "window").mkdir(parents=True)
    if not run_all(jobs, args.at_once) or (args.what == "window" and not play_with_window(HOME / "window", args.normal_speed)):
        raise SystemExit(1)


if __name__ == "__main__":
    main()
