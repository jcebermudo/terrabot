"""Prepares this computer for Phase 2, and plays a short fight to see whether everything works. Run it again after fixing something.

    python3 rl/setup.py --bc-student FILE      macOS
    py rl\\setup.py --bc-student FILE           Windows

    1. Is everything there that it can't install itself? If not, it says what to do and changes nothing.
    2. The Python packages, in model/.venv/. With an NVIDIA GPU on Windows, the version of PyTorch that can use it.
    3. The world, the mod and one fight (helpers/play.py).
"""
from __future__ import annotations

import argparse
import os
import shutil
import subprocess
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent / "helpers"))
from bc_student import ROOT, find_bc_student  # first: it makes the files in headless/ importable

import headless  # noqa: F401  and this the files in scripts/
from create_world import find_own_dotnet, find_sdk, find_tml

VENV = ROOT / "model" / ".venv"
PYTHON = VENV / ("Scripts/python.exe" if os.name == "nt" else "bin/python")
GPU_PYTORCH = "https://download.pytorch.org/whl/cu132"  # PyTorch for NVIDIA GPUs on Windows. The normal one there can't use a GPU


def main() -> None:
    parser = argparse.ArgumentParser(description="Prepare this computer for Phase 2 and try one fight.")
    parser.add_argument("--bc-student", type=Path, metavar="FILE", required=True, help="the BC student's file")
    chosen = parser.parse_args().bc_student

    say("1/3 Checking this computer")
    model = check_computer(chosen)
    say("2/3 Installing the Python packages in model/.venv")
    install_packages()
    say("3/3 Playing one short fight")
    run(PYTHON, "rl/helpers/play.py", model)

    say(f'Everything works. Start training with:\n\n    {PYTHON.relative_to(ROOT)} {Path("rl/train.py")} rl-001 --bc-student "{chosen}"')


def say(text: str) -> None:
    print(f"\n{text}", flush=True)


def run(*command) -> None:
    if subprocess.run(list(map(str, command)), cwd=ROOT).returncode:
        raise SystemExit("\nThis step failed, see above. Run the same command again after fixing it.")


# ---- 1. What it can't install itself -----------------------------------

def check_computer(chosen: Path) -> Path:
    """Looks for everything before it complains, so that nobody fixes one thing per try. Returns the BC student's file."""
    found, missing = {}, []
    for name, look in (("Python", check_python), ("tModLoader", lambda: find_own_dotnet(find_tml()).parent.parent), (".NET", find_sdk),
                       ("BC student", lambda: find_bc_student(chosen).resolve())):
        try:
            found[name] = look()
            print(f"  found    {name}: {found[name]}", flush=True)
        except SystemExit as problem:
            missing.append(name)
            print(f"  MISSING  {name}: {str(problem).replace('FAILED: ', '').strip()}", flush=True)
    if missing:
        raise SystemExit(f"\nNothing was installed yet. Fix this first, then run the same command again: {', '.join(missing)}")
    return found["BC student"]


def check_python() -> str:
    if sys.version_info < (3, 11):
        raise SystemExit(f"this is {sys.version.split()[0]}, and it needs 3.11 or newer. Install it from https://www.python.org/downloads/")
    return sys.version.split()[0]


# ---- 2. The Python packages --------------------------------------------

def install_packages() -> None:
    if not answer("import pip; print('yes')"):  # also after a stop in the middle of this
        run(sys.executable, "-m", "venv", VENV)
    pip = (PYTHON, "-m", "pip", "install", "--disable-pip-version-check")
    gpu = os.name == "nt" and shutil.which("nvidia-smi")  # comes with NVIDIA's driver
    if gpu and not answer("import torch; print(torch.version.cuda or '')"):
        print("  This computer has an NVIDIA GPU. Downloading the PyTorch that can use it, about 600 MB", flush=True)
        run(*pip, "--force-reinstall", "--no-deps", "--index-url", GPU_PYTORCH, "torch")  # what it needs comes with the next line
    print("  Downloading what is missing. The first time takes a few minutes", flush=True)
    run(*pip, "--quiet", "-e", "model[rl]")
    if name := answer("import torch, ppo; print(torch.cuda.get_device_name() if ppo.pick_device().type == 'cuda' else '')"):
        print(f"  Training will learn on the {name}", flush=True)
    elif gpu:
        print("  PyTorch can't use the NVIDIA GPU. Update its driver (https://www.nvidia.com/drivers) and run this again. "
              "Training also works without it, only slower.", flush=True)


def answer(code: str) -> str:
    """What the Python in model/.venv prints. Nothing if that fails, for example because a package isn't there yet."""
    if not PYTHON.exists():
        return ""
    return subprocess.run([str(PYTHON), "-c", code], cwd=ROOT / "rl" / "helpers", capture_output=True, text=True).stdout.strip()


if __name__ == "__main__":
    main()
