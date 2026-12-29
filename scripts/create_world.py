#!/usr/bin/env python3
"""Builds the Terrabot benchmark world headlessly, with no GUI steps.

  1. builds the mod into an isolated tModLoader workspace (your own saves and mods are never touched)
  2. boots a tModLoader server that generates a Small Classic Corruption world; the mod carves the 5 arenas
  3. checks the world files and world_verify.json
  4. boots the server again on the saved world as a reload smoke test
  5. copies the verified world and metadata into --out-dir

    python3 scripts/create_world.py --seed terrabot_v1_seed001
"""
import argparse
import json
import os
import platform
import re
import shutil
import subprocess
import sys
import threading
import time
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
MOD_NAME = "TerrabotStateTracker"
PROGRESS = re.compile(r"^\s*[\d.]+% - ")  # world-gen progress ticks: kept in the log file, hidden on screen
READY = re.compile(r"Server started")
# Lines in the server output that mean something went wrong. Matched case-insensitively.
BAD_LINE = re.compile(r"\[(ERROR|FATAL)\]|exception|corrupt|failed to load|could not load|unable to load", re.I)


def fail(message):
    raise SystemExit(f"\nFAILED: {message}")


def say(message):
    print(f"\n==> {message}", flush=True)


# ---- Finding tools --------------------------------------------------------------------------

def find_tml():
    candidates = [os.environ.get("TML_DIR")]
    home = Path.home()
    if platform.system() == "Darwin":
        candidates.append(home / "Library/Application Support/Steam/steamapps/common/tModLoader")
    elif platform.system() == "Windows":
        steam = Path(r"C:\Program Files (x86)\Steam")
        libraries = steam / "steamapps/libraryfolders.vdf"  # where Steam writes down its game folders, also those on other drives
        folders = re.findall(r'"path"\s+"(.+)"', libraries.read_text(encoding="utf-8")) if libraries.exists() else []
        candidates += [Path(folder.replace("\\\\", "\\")) / "steamapps/common/tModLoader" for folder in [str(steam), *folders]]
    else:
        candidates += [home / ".steam/steam/steamapps/common/tModLoader", home / ".local/share/Steam/steamapps/common/tModLoader"]
    for c in candidates:
        if c and (Path(c) / "tModLoader.dll").exists():
            return Path(c)
    fail("tModLoader not found. Install it from Steam (it needs Terraria). If it is installed, set the environment variable TML_DIR to "
         "its folder, the one with tModLoader.dll.")


def find_own_dotnet(tml):
    """The .NET that tModLoader downloads for itself."""
    dotnet = tml / "dotnet" / ("dotnet.exe" if platform.system() == "Windows" else "dotnet")
    if not dotnet.exists():
        fail(f"tModLoader was never opened, so it has no .NET of its own yet. Open it once from Steam. Its folder is {tml}")
    return dotnet


def find_sdk():
    """A dotnet with an SDK (tModLoader's own has none) that can run the game, which needs version 8."""
    for c in [shutil.which("dotnet"), Path.home() / ".dotnet/dotnet", "/usr/local/share/dotnet/dotnet", "/usr/share/dotnet/dotnet",
              r"C:\Program Files\dotnet\dotnet.exe"]:
        if c and Path(c).exists():
            sdks, runtimes = (subprocess.run([str(c), what], capture_output=True, text=True).stdout for what in ("--list-sdks", "--list-runtimes"))
            if re.search(r"^(8|9|1\d)\.", sdks, re.M) and "Microsoft.NETCore.App 8." in runtimes:
                return Path(c)
    fail("The .NET 8 SDK wasn't found. Install it from https://dotnet.microsoft.com/download/dotnet/8.0, then open a new terminal.")


# ---- Build ----------------------------------------------------------------------------------

def build_mod(tml, sdk, workspace):
    """Copies the mod to <workspace>/ModSources/<ModName> and builds it with tModLoader itself, as headless/headless.py does."""
    stage = workspace / "ModSources" / MOD_NAME
    if stage.exists():
        shutil.rmtree(stage)
    shutil.copytree(REPO / "mod", stage, ignore=shutil.ignore_patterns("bin", "obj", ".vs", "*.user"))
    (workspace / "Mods").mkdir(parents=True, exist_ok=True)
    tmod = workspace / "Mods" / f"{MOD_NAME}.tmod"
    tmod.unlink(missing_ok=True)
    env = {**os.environ, "DYLD_LIBRARY_PATH": str(tml / "Libraries/Native/OSX")}  # only macOS reads it
    proc = subprocess.run([str(sdk), "tModLoader.dll", "-server", "-build", str(stage), "-tmlsavedirectory", str(workspace)], cwd=tml, env=env, capture_output=True,
                          text=True, encoding="utf-8", errors="replace")
    if proc.returncode != 0 or not tmod.exists():
        print(proc.stdout[-4000:], proc.stderr[-2000:])
        fail("mod build failed")
    (workspace / "Mods" / "enabled.json").write_text(json.dumps([MOD_NAME]))
    print(f"built {tmod.name} ({tmod.stat().st_size} bytes)")


# ---- Server ---------------------------------------------------------------------------------

def run_server(tml, workspace, config, out_dir, ready_timeout, label, difficulty=0, extra_env=None):
    """Starts the server, waits until it is listening, sends `exit`, and returns (all output lines, exit code)."""
    cmd = [str(find_own_dotnet(tml)), "tModLoader.dll", "-server", "-nosteam", "-tmlsavedirectory", str(workspace), "-config", str(config)]
    env = {**os.environ, "DOTNET_ROLL_FORWARD": "Disable", "TERRABOT_OUT_DIR": str(out_dir), "DOTNET_gcConcurrent": "0", "TERRABOT_GAMEMODE": str(difficulty), **(extra_env or {})}
    log_path = workspace / f"{label}.log"
    lines = []
    ready = threading.Event()

    proc = subprocess.Popen(cmd, cwd=tml, env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                            text=True, encoding="utf-8", errors="replace")

    def pump():
        with open(log_path, "w", encoding="utf-8") as log:
            for line in proc.stdout:
                line = line.rstrip("\n")
                lines.append(line)
                log.write(line + "\n")
                log.flush()
                if line.strip() and not PROGRESS.match(line):
                    print(f"  [{label}] {line}", flush=True)
                if READY.search(line):
                    ready.set()
        ready.set()  # the process ended

    reader = threading.Thread(target=pump, daemon=True)
    reader.start()

    start = time.time()
    while not ready.wait(timeout=1):
        if time.time() - start > ready_timeout:
            proc.kill()
            fail(f"{label}: server did not start listening within {ready_timeout}s (see {log_path})")
    if proc.poll() is not None:
        fail(f"{label}: server exited before it was listening (see {log_path})")

    try:
        send(proc, "exit")
    except OSError:
        pass
    try:
        proc.wait(timeout=180)
    except subprocess.TimeoutExpired:
        proc.kill()
        fail(f"{label}: server did not exit after `exit` (see {log_path})")
    reader.join(timeout=10)
    return lines, proc.returncode


def send(process, line):
    """Terraria reads its input as UTF-16 on Windows (Program.InitializeConsoleEncoding), and as UTF-8 elsewhere."""
    process.stdin.buffer.write((line + "\n").encode("utf-16-le" if platform.system() == "Windows" else "utf-8"))
    process.stdin.buffer.flush()


def write_config(path, lines):
    path.write_text("\n".join(lines) + "\n", encoding="utf-8")  # it holds paths, and Windows would use another encoding


def check_output(lines, label):
    bad = [l for l in lines if BAD_LINE.search(l)]
    if bad:
        print("\n".join("  !! " + l for l in bad[:20]))
        fail(f"{label}: the server printed error lines (above)")


# ---- Main -----------------------------------------------------------------------------------

def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--seed", default="terrabot_v1_seed001")
    ap.add_argument("--world-name", default=None, help="defaults to the seed")
    ap.add_argument("--out-dir", default=str(REPO / "worlds" / "master"))
    ap.add_argument("--workspace", default=str(REPO / ".benchmark-workspace"))
    ap.add_argument("--difficulty", type=int, default=0, choices=[0, 1, 2, 3], help="0 classic (default), 1 expert, 2 master, 3 journey")
    ap.add_argument("--port", type=int, default=7777)
    ap.add_argument("--timeout", type=int, default=900, help="seconds to wait for each server boot")
    args = ap.parse_args()

    world = args.world_name or args.seed
    workspace = Path(args.workspace).resolve()
    out_dir = Path(args.out_dir).resolve()
    gen_out = workspace / "out"
    for d in (workspace / "Worlds", gen_out):
        if d.exists() and d.name == "out":
            shutil.rmtree(d)
        d.mkdir(parents=True, exist_ok=True)

    tml, sdk = find_tml(), find_sdk()
    say(f"tModLoader: {tml}\n    SDK: {sdk}\n    workspace: {workspace}")

    say("Building the mod")
    build_mod(tml, sdk, workspace)

    wld = workspace / "Worlds" / f"{world}.wld"
    twld = wld.with_suffix(".twld")
    for f in (wld, twld, wld.with_suffix(".wld.bak"), twld.with_suffix(".twld.bak")):
        f.unlink(missing_ok=True)

    say("Boot 1: generating the world")
    cfg = workspace / "serverconfig.txt"
    write_config(cfg, [f"world={wld}", "autocreate=1", f"worldname={world}", f"seed={args.seed}", f"difficulty={args.difficulty}", "maxplayers=1", f"port={args.port}"])
    lines, code = run_server(tml, workspace, cfg, gen_out, args.timeout, "generate", args.difficulty)
    check_output(lines, "generate")

    say("Checking the generated files")
    for f in (wld, twld):
        if not f.exists() or f.stat().st_size == 0:
            fail(f"missing or empty: {f}")
        print(f"ok {f.name} ({f.stat().st_size} bytes)")
    verify_path = gen_out / "world_verify.json"
    if not verify_path.exists():
        fail("world_verify.json was not written. Did the mod's world generation run? (see generate.log)")
    verify = json.loads(verify_path.read_text())
    if not verify.get("passed"):
        for c in verify.get("checks", []):
            if not c["passed"]:
                print(f"  FAIL [{c['arena']}] {c['name']}: {c['detail']}")
        if "error" in verify:
            print(verify["error"])
        fail(f"world_verify.json: passed=false ({verify.get('checks_failed')} of {verify.get('checks_total')} checks failed)")
    print(f"world_verify.json: passed, {verify['checks_total']} checks")

    # Keep the world exactly as generated. The reload boot saves it again on exit, and we deliver the original.
    snapshot = workspace / "generated"
    shutil.rmtree(snapshot, ignore_errors=True)
    snapshot.mkdir()
    shutil.copy2(wld, snapshot / wld.name)
    shutil.copy2(twld, snapshot / twld.name)

    say("Boot 2: reload smoke test (re-runs the full audit on the world loaded from disk)")
    write_config(cfg, [f"world={wld}", "maxplayers=1", f"port={args.port}"])
    shutil.rmtree(gen_out / "reload", ignore_errors=True)
    reload_verify = gen_out / "reload" / "world_verify.json"
    lines, code = run_server(tml, workspace, cfg, gen_out / "reload", args.timeout, "reload", args.difficulty,
                             extra_env={"TERRABOT_REVERIFY": "1"})
    check_output(lines, "reload")
    if not reload_verify.exists():
        fail("reload: the audit never ran on the loaded world (see reload.log)")
    if not any("Loading world data" in l for l in lines):
        fail("reload: the server never reported loading the world")
    rv = json.loads(reload_verify.read_text())
    if not rv.get("passed"):
        for c in rv.get("checks", []):
            if not c["passed"]:
                print(f"  FAIL [{c['arena']}] {c['name']}: {c['detail']}")
        fail(f"reload: the audit failed on the reloaded world ({rv.get('checks_failed')} of {rv.get('checks_total')} checks, {rv.get('error', '')})")
    print(f"reload ok: {rv['checks_total']} checks passed on the world loaded from disk")

    say(f"Copying to {out_dir}")
    out_dir.mkdir(parents=True, exist_ok=True)
    for name in ("arenas_manifest.json", "world_verify.json"):
        shutil.copy2(gen_out / name, out_dir / name)
    shutil.rmtree(out_dir / "artifacts", ignore_errors=True)
    shutil.copytree(gen_out / "artifacts", out_dir / "artifacts")
    shutil.copy2(snapshot / twld.name, out_dir / twld.name)
    shutil.copy2(snapshot / wld.name, out_dir / wld.name)  # last: when it is there, everything is (headless/headless.py looks for it)
    for p in sorted(out_dir.rglob("*")):
        if p.is_file():
            print(f"  {p}")
    print("\nDONE")


if __name__ == "__main__":
    main()
