"""The BC student that a run starts from: its file, which --bc-student gives, and how it does in fights. It isn't in the repo.

setup.py uses this before any package is installed, so it needs only Python's own library.
"""
from __future__ import annotations

import filecmp
import hashlib
import shutil
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path[:0] = [str(ROOT / "model"), str(ROOT / "headless")]  # so that the files in rl/ can import those

SHA256 = "bb280b969ca411bc83dea69e1582380a67182a76c82472fcd3f47c11a3ccdd5e"  # of terrabot-all-test-001.pt
# Its wins in 100 fights without a window, and how long they took, in seconds (2026-12-29). Every boss's last 100 fights start as these.
BC_RESULTS = {
    "eye-of-cthulhu": (92, 81), "eater-of-worlds": (100, 235), "skeletron": (100, 78), "wall-of-flesh": (100, 58),
    "the-twins": (74, 126), "the-destroyer": (68, 138), "skeletron-prime": (98, 175), "plantera": (100, 119),
    "golem": (100, 96), "lunatic-cultist": (92, 88), "moon-lord": (4, 94),
}


def find_bc_student(file: Path) -> Path:
    if not file.is_file():
        raise SystemExit(f"There is no BC student at {file}. Check the path after --bc-student, or ask the owner for the file.")
    if hashlib.sha256(file.read_bytes()).hexdigest() != SHA256:
        print(f"Careful: {file.name} isn't the model that BC_RESULTS in rl/bc_student.py belongs to. The win rates start as that other "
              "model's, and they decide which bosses get more time. Evaluate yours over 100 fights and change BC_RESULTS first.", flush=True)
    return file


def keep_bc_student(folder: Path, chosen: Path | None) -> None:
    """Copies the BC student into the run's folder at the first start. The whole run is compared with it, so it must stay the same."""
    copy = folder / "bc-student.pt"
    if not copy.exists():
        if not chosen:
            raise SystemExit(f"{folder.name} is a new run. Say which BC student it starts from: --bc-student FILE")
        source = find_bc_student(chosen)
        folder.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, copy)
    elif chosen and chosen.is_file() and not filecmp.cmp(chosen, copy, shallow=False):
        raise SystemExit(f"{folder.name} started from another BC student than {chosen}. Leave out --bc-student to go on, or choose a new name.")
