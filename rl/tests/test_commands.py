"""The commands of rl/README.md on a fresh clone, as a new person runs them. Takes 10 to 30 minutes, and downloads PyTorch.

    python rl/tests/test_commands.py

Run it in a fresh clone, with a Python that has numpy and torch (for the stand-in below). .github/workflows/windows.yml does that on a Windows machine.
The BC model isn't in the repo, so a stand-in that was never trained takes its place. It loses nearly every fight, which is fine here.
"""
from __future__ import annotations

import hashlib
import json
import os
import re
import signal
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.stdout.reconfigure(encoding="utf-8")  # so that it can print whatever the commands say
sys.path[:0] = [str(ROOT / "model"), str(ROOT / "headless")]
import headless  # noqa: E402

PYTHON = ROOT / "model/.venv" / ("Scripts/python.exe" if os.name == "nt" else "bin/python")
STAND_IN = ROOT / "somewhere else" / "stand-in.pt"  # not in the recommended place, and with a space
RUN = ROOT / "rl/checkpoints/rl-001"
TRAIN = [PYTHON, "rl/train.py", "rl-001"]
# The world of the owner's Mac without its ID and date, which are new every time. Another one is fine too, if it passed its checks.
MAC_WORLD = "b9fd7ed18f465167"


# ---- Tools -------------------------------------------------------------

def say(text: str) -> None:
    print(f"\n{time.strftime('%H:%M:%S')} ==== {text}", flush=True)


def run(*command) -> tuple[int, str]:
    """Runs a command to its end. Returns its exit code and all it printed."""
    terminal = {**os.environ, "PYTHONIOENCODING": "utf-8"}  # as in a terminal, which shows every character. Windows' files don't
    done = subprocess.run(list(map(str, command)), cwd=ROOT, env=terminal, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          text=True, encoding="utf-8", errors="replace")
    print(done.stdout, flush=True)
    return done.returncode, done.stdout


def start_training(**options) -> subprocess.Popen:
    """Starts training with another number of games than before, and waits until they play."""
    process = subprocess.Popen(list(map(str, [*TRAIN, "--games", 2])), cwd=ROOT, **options)
    wait_for(lambda: len(headless.running_games()) == 2 or process.poll() is not None, 240)
    assert process.poll() is None, "training stopped by itself"
    time.sleep(20)  # in the middle of a fight
    return process


def wait_for(done, seconds: float) -> float:
    started = time.time()
    while not done():
        assert time.time() - started < seconds, f"still waiting after {seconds} seconds"
        time.sleep(0.5)
    return time.time() - started


def make_stand_in() -> None:
    """A file like the BC model's: the same kind of network with random numbers. Its encoder only knows the example in the generator's README."""
    import torch
    from helpers.encoder import TERRAIN_SIZE, ObservationEncoder
    from helpers.policy import TerrabotPolicy
    from train import ACTION_LABELS, save_checkpoint
    example = json.loads(re.findall(r"```json\n(.*?)```", (ROOT / "generator/README.md").read_text(encoding="utf-8"), re.S)[1])["observation"]
    encoder = ObservationEncoder.fit([{**example, "terrain_33x33": "1" * TERRAIN_SIZE ** 2}])
    config = {"fixed_dim": len(encoder.fixed_mean), "entity_numeric_dim": 2 * len(encoder.entity_numeric_keys),
              "category_sizes": {key: len(labels) + 1 for key, labels in encoder.entity_category_values.items()}, "actions": len(ACTION_LABELS)}
    torch.manual_seed(1)
    save_checkpoint(STAND_IN, TerrabotPolicy(**config), encoder, config, 0, {})


# ---- The commands ------------------------------------------------------

def test_missing() -> None:
    say("Setup without the BC model says what is missing, and changes nothing")
    code, text = run(sys.executable, "rl/setup.py")
    assert code != 0 and "MISSING  BC model" in text and str(Path("model/checkpoints/terrabot-all-test-001.pt")) in text
    assert "found    tModLoader" in text and "found    .NET" in text, "this computer lacks more than the BC model, see above"
    assert not PYTHON.exists() and not headless.WORLD.exists()


def test_setup() -> None:
    say("Setup")
    code, text = run(sys.executable, "rl/setup.py", "--bc-model", STAND_IN)
    assert code == 0 and "Played a whole fight" in text and f'rl-001 --bc-model "{STAND_IN}"' in text
    code, text = run(sys.executable, "rl/setup.py", "--bc-model", STAND_IN)
    assert code == 0 and "Making it" not in text, "the second time, the world was made again"
    world = bytearray(headless.WORLD.read_bytes())
    del world[271:277], world[215:231]  # its date and its ID
    print("This world is", "the same as" if hashlib.sha256(world).hexdigest()[:16] == MAC_WORLD else "different from", "the one made on a Mac")


def test_round() -> None:
    say("One round of training")
    code, text = run(*TRAIN, "--bc-model", STAND_IN, "--minutes", 0.1)
    assert code == 0 and "round   1" in text, "the round didn't finish"
    assert int(re.search(r"(\d+) games at once", text)[1]) > 1, "only one game played"
    assert {"latest.pt", "state.pt", "log.jsonl", "bc-model.pt"} <= {file.name for file in RUN.iterdir()}
    line = json.loads((RUN / "log.jsonl").read_text().splitlines()[0])
    print(f"{line['fights']} fights, {line['play_seconds']:.0f} s playing, {line['learn_seconds']:.0f} s learning")
    assert line["fights"] > 0 and headless.running_games() == [], "games are left"


def test_kill() -> None:
    say("Training goes on without the BC model's file, and is killed")
    STAND_IN.unlink()
    process = start_training()
    _, awake = run("powercfg", "/requests") if os.name == "nt" else run("pmset", "-g", "assertions")
    assert ("python" if os.name == "nt" else f"on behalf of Process ID {process.pid}") in awake, "the computer may fall asleep"
    process.kill()
    print(f"its games closed after {wait_for(lambda: not headless.running_games(), 30):.0f} s")


def test_ctrl_c() -> None:
    say("Training goes on, and Ctrl+C stops it")
    # Every program in a terminal gets the Ctrl+C, so training needs one of its own.
    if os.name == "nt":
        process = start_training(creationflags=subprocess.CREATE_NEW_CONSOLE)
        press = f"import ctypes; k = ctypes.windll.kernel32; k.FreeConsole(); assert k.AttachConsole({process.pid}); k.SetConsoleCtrlHandler(None, True); assert k.GenerateConsoleCtrlEvent(0, 0)"
        subprocess.run([sys.executable, "-c", press], check=True)
    else:
        process = start_training(start_new_session=True)
        os.killpg(process.pid, signal.SIGINT)
    assert process.wait(60) == 0
    print(f"its games closed after {wait_for(lambda: not headless.running_games(), 30):.0f} s")


def test_go_on() -> None:
    say("Training goes on with a second round")
    code, text = run(*TRAIN, "--minutes", 0.1)
    assert code == 0 and "Going on after round 1" in text and "round   2" in text
    assert [json.loads(line)["round"] for line in (RUN / "log.jsonl").read_text().splitlines()] == [1, 2]


def test_evaluate() -> None:
    say("Evaluating the RL model")
    code, _ = run(PYTHON, "headless/headless.py", "evaluate", "wall-of-flesh", "--model", RUN / "latest.pt", "--fights", 2)
    report = json.loads(next((ROOT / "evals").glob("*.json")).read_text(encoding="utf-8"))
    assert code == 0 and report["summary"]["fights"] == 2 and report["incomplete_because"] is None


if __name__ == "__main__":
    if any((ROOT / made).exists() for made in ("model/.venv", "worlds", "rl/checkpoints")):
        raise SystemExit("Run this in a fresh clone: it checks what the commands make, and starts a run named rl-001.")
    test_missing()
    make_stand_in()
    test_setup()
    test_round()
    test_kill()
    test_ctrl_c()
    test_go_on()
    test_evaluate()
    say("Everything works")
