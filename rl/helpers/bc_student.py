"""The BC student that a run starts from: finds the file that --bc-student gives, and keeps a copy in the run. It isn't in the repo.

setup.py uses this before any package is installed, so it needs only Python's own library.
"""
from __future__ import annotations

import filecmp
import shutil
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "model"), str(ROOT / "headless")]  # so that the files in rl/ can import those. "helpers" is then model/helpers/


def find_bc_student(file: Path) -> Path:
    if not file.is_file():
        raise SystemExit(f"There is no BC student at {file}. Check the path after --bc-student, or ask the owner for the file.")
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
