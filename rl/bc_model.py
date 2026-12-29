"""The BC model that a run starts from: where its file is, and how it does in fights. It isn't in the repo.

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

BC_MODEL = ROOT / "model" / "checkpoints" / "terrabot-all-test-001.pt"  # the recommended place. --bc-model takes another
SHA256 = "bb280b969ca411bc83dea69e1582380a67182a76c82472fcd3f47c11a3ccdd5e"
# Its wins in 100 fights without a window, and how long they took, in seconds (2026-12-29). Every boss's last 100 fights start as these.
BC_RESULTS = {
    "eye-of-cthulhu": (92, 81), "eater-of-worlds": (100, 235), "skeletron": (100, 78), "wall-of-flesh": (100, 58),
    "the-twins": (74, 126), "the-destroyer": (68, 138), "skeletron-prime": (98, 175), "plantera": (100, 119),
    "golem": (100, 96), "lunatic-cultist": (92, 88), "moon-lord": (4, 94),
}


def find_bc_model(chosen: Path | None) -> Path:
    """chosen: what --bc-model says, if anything."""
    file = chosen or BC_MODEL
    if not file.is_file():
        raise SystemExit(f"There is no BC model at {file}. Ask the owner for the file and put it there, or say where it is: --bc-model FILE")
    if hashlib.sha256(file.read_bytes()).hexdigest() != SHA256:
        print(f"Careful: {file.name} isn't the model that BC_RESULTS in rl/bc_model.py belongs to. The win rates start as that other "
              "model's, and they decide which bosses get more time. Evaluate yours over 100 fights and change BC_RESULTS first.", flush=True)
    return file


def keep_bc_model(folder: Path, chosen: Path | None) -> None:
    """Copies the BC model into the run's folder at the first start. The whole run is compared with it, so it must stay the same."""
    copy = folder / "bc-model.pt"
    if not copy.exists():
        source = find_bc_model(chosen)
        folder.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, copy)
    elif chosen and chosen.is_file() and not filecmp.cmp(chosen, copy, shallow=False):
        raise SystemExit(f"{folder.name} started from another BC model than {chosen}. Leave out --bc-model to go on, or choose a new name.")
