"""Step 1 of training: turn raw demo CSVs from the mod into one dataset file (.npz).

Run from anywhere:  python ml/clean.py

What goes in:   ml/data/raw/demo_*.csv    your recorded fights (one row per 15 Hz step)
                ml/data/raw/tkover_*.csv  take-overs: you rescuing the AI mid-fight
                ml/data/raw/ai_*.csv      the AI's own runs (and any other CSV in data/raw/)
                Every file trains the world model. Only WON demo_/tkover_ fights train the
                policy (the "copy" flag): it imitates, so it must only see good play.
What comes out: ml/data/processed/terraria_eoc_clean.npz

Each fight ("episode") is cut down to the part where the boss is alive, checked, split into
the pieces the model wants (player+boss numbers, threats, actions, extra labels), and all
fights are glued together into big arrays. The fight boundaries are saved so training never
mixes the end of one fight with the start of the next.

It prints one line per fight: "kept", or why it was skipped.
"""
import argparse
import glob
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).resolve().parent


# ──────────────────────────────────────────────────────────────────────────────
# 1. Column names (must match the CSV header the mod writes, see notes/DATA.md)
# ──────────────────────────────────────────────────────────────────────────────

# Player ("ego") features: 10 numbers.
EGO_COLS = [
    "p_pos_x", "p_pos_y", "p_vel_x", "p_vel_y", "p_hp",
    "p_wing", "p_dash_delay", "p_grounded", "p_immune", "p_weapon_ready",
]
# Boss features: 9 numbers. b_visible = 1 if there's a clear line from the player to the boss.
BOSS_COLS = ["b_dx", "b_dy", "b_vx", "b_vy", "b_hp", "b_ai0", "b_ai1", "b_dir", "b_visible"]

# Threats: 8 slots x 5 numbers, columns named t0_is_proj, t0_dx, ..., t7_vy.
THREAT_SLOTS = 8
THREAT_FEATS = ["is_proj", "dx", "dy", "vx", "vy"]
THREAT_COLS = [f"t{i}_{f}" for i in range(THREAT_SLOTS) for f in THREAT_FEATS]

# What the player did: 6 numbers.
ACTION_COLS = ["move_x", "jump", "dash", "attack", "aim_dx", "aim_dy"]


# ──────────────────────────────────────────────────────────────────────────────
# 2. Helpers
# ──────────────────────────────────────────────────────────────────────────────

def sort_threats_by_distance(threat_arr):
    """Sort each step's 8 threat slots nearest-first, and mark which slots are used.

    threat_arr: (T, 8, 5) array. An empty slot is all zeros.
    Returns (sorted threats (T, 8, 5), mask (T, 8) with 1 = used, 0 = empty).
    Empty slots get distance "infinity" so they always end up last.
    """
    present = np.any(np.abs(threat_arr[:, :, 1:]) > 1e-8, axis=-1)          # any non-zero dx/dy/vx/vy?
    dists = np.where(present, np.hypot(threat_arr[:, :, 1], threat_arr[:, :, 2]), np.inf)
    order = np.argsort(dists, axis=1)                                          # nearest first
    rows = np.arange(threat_arr.shape[0])[:, None]
    return threat_arr[rows, order], present[rows, order].astype(np.float32)


def hp_dropped(hp_column):
    """1 where HP went down compared to the previous row, else 0. The first row is always 0.

    Row t gets the damage that happened between row t-1 and row t. After the action shift
    (see clean_episode), that damage was caused by the action stored in row t-1.
    """
    out = np.zeros(len(hp_column), dtype=np.float32)
    out[1:] = np.diff(hp_column) < 0
    return out


# ──────────────────────────────────────────────────────────────────────────────
# 3. Clean one fight
# ──────────────────────────────────────────────────────────────────────────────

def clean_episode(g, target_boss_max_hp, min_active_steps):
    """Clean the rows of one fight. Returns (arrays dict, info dict), or (None, reason) if skipped."""
    g = g.sort_values("step").reset_index(drop=True)

    # --- Keep only the fight itself ---
    # Rows where the boss is alive. Too few of them = not a real fight (e.g. a death outside a fight).
    active_idx = g.index[g["boss_hp"] > 0]
    if len(active_idx) < min_active_steps:
        return None, None  # silently skipped: not worth a line in the table

    # Different boss max HP = different difficulty, which would confuse the model.
    # Max HP = HP / HP ratio (b_hp). This works even when recording started mid-fight (take-overs),
    # where the highest HP seen is below the max. Median, because b_hp is rounded to 4 decimals.
    alive = g.loc[active_idx]
    ratio_ok = alive["b_hp"] > 0.05
    boss_max_hp = int(round((alive["boss_hp"][ratio_ok] / alive["b_hp"][ratio_ok]).median()))
    if target_boss_max_hp is not None and abs(boss_max_hp - target_boss_max_hp) > 0.01 * target_boss_max_hp:
        return None, f"skipped_hp_{boss_max_hp}"

    # From the first to the last boss-alive row, plus the row where the boss dies (done == 1).
    start_i, end_i = int(active_idx[0]), int(active_idx[-1])
    if end_i + 1 < len(g) and g.loc[end_i + 1, "done"] == 1:
        end_i += 1
    ep = g.iloc[start_i : end_i + 1].reset_index(drop=True)

    # Steps must count up by exactly 1. A gap would make "next step" mean two different things.
    if not np.all(np.diff(ep["step"].values) == 1):
        return None, "skipped_step_gap"

    # --- Line actions up with the right state ---
    # The recorder writes the state at the END of a 4-tick window, together with the buttons
    # held DURING that window. So the buttons in row t were pressed BEFORE state t was seen.
    # The model needs "state t -> what the player did NEXT", which is the action in row t+1.
    # shift(-1) moves every action one row up; the last row keeps its own action (ffill).
    ep[ACTION_COLS] = ep[ACTION_COLS].shift(-1).ffill()

    # --- Split into model inputs ---
    ego_boss = ep[EGO_COLS + BOSS_COLS].to_numpy(dtype=np.float32)                         # (T, 19)
    threats = ep[THREAT_COLS].to_numpy(dtype=np.float32).reshape(-1, THREAT_SLOTS, len(THREAT_FEATS))
    threats, threat_mask = sort_threats_by_distance(threats)                                 # (T, 8, 5), (T, 8)

    actions = ep[ACTION_COLS].to_numpy(dtype=np.float32)                                     # (T, 6)
    # Make sure the aim is exactly length 1 (a pure direction). Skip rows with no aim (0, 0).
    aim_norm = np.hypot(actions[:, 4], actions[:, 5])
    ok = aim_norm > 1e-6
    actions[ok, 4:6] /= aim_norm[ok, None]

    # --- Extra labels for the readout head ---
    # [boss HP ratio, player HP ratio, player immune, player got hit, boss got hit]
    p_dmg = hp_dropped(ep["player_hp"].to_numpy())
    aux = np.stack([
        ep["b_hp"].to_numpy(dtype=np.float32),
        ep["p_hp"].to_numpy(dtype=np.float32),
        ep["p_immune"].to_numpy(dtype=np.float32),
        p_dmg,
        hp_dropped(ep["b_hp"].to_numpy()),
    ], axis=-1)                                                                              # (T, 5)

    arrays = {"ego_boss": ego_boss, "threats": threats, "threat_mask": threat_mask,
              "actions": actions, "aux": aux}
    info = {
        "steps": len(ep), "boss_max_hp": boss_max_hp,
        "min_p_hp": int(ep["player_hp"].min()), "hits_taken": int(p_dmg.sum()),
        "outcome": int(ep["done"].iloc[-1]),  # 1 = boss killed, -1 = player died, 0 = unfinished
    }
    return arrays, info


# ──────────────────────────────────────────────────────────────────────────────
# 4. Clean all files and save
# ──────────────────────────────────────────────────────────────────────────────

def clean(csv_patterns, output_npz, target_boss_max_hp=2800, min_active_steps=100):
    files = sorted({f for pattern in csv_patterns for f in glob.glob(str(pattern))})
    print(f"Found {len(files)} files matching {' '.join(map(str, csv_patterns))}")
    if not files:
        raise SystemExit("No CSV files found. Copy demo_*.csv / tkover_*.csv / ai_*.csv into ml/data/raw/ first.")

    kept = {"ego_boss": [], "threats": [], "threat_mask": [], "actions": [], "aux": [], "copy": []}
    ep_lengths, outcomes, manifest = [], [], []

    for f in files:
        name = Path(f).name
        df = pd.read_csv(f)

        # Files recorded before the line-of-sight input existed have 58 state numbers, not 59.
        if "b_visible" not in df.columns:
            manifest.append({"file": name, "ep": -1, "status": "skipped_old_format"})
            continue
        # Fill any blank cells (shouldn't happen) with the value above, or 0.
        if df.isna().any().any():
            df = df.ffill().fillna(0.0)

        # A file can hold several fights. Episode IDs restart when the game restarts, so they
        # are only unique WITHIN one file. That's fine: we handle one file at a time.
        for raw_ep_id, g in df.groupby("episode_id", sort=True):
            arrays, info = clean_episode(g, target_boss_max_hp, min_active_steps)
            if arrays is None:
                if info:  # a skip reason worth showing
                    manifest.append({"file": name, "ep": int(raw_ep_id), "status": info})
                continue
            # Copy flag: 1 = the policy may imitate these steps. Only your own fights that you won.
            copy = name.startswith(("demo_", "tkover_")) and info["outcome"] == 1
            arrays["copy"] = np.full(info["steps"], float(copy), dtype=np.float32)
            for k in kept:
                kept[k].append(arrays[k])
            ep_lengths.append(info["steps"])
            outcomes.append(info.pop("outcome"))
            manifest.append({"file": name, "ep": int(raw_ep_id), "status": "kept", "copy": int(copy), **info})

    print(pd.DataFrame(manifest).to_string(index=False))
    if not ep_lengths:
        raise SystemExit("No episodes kept; see the table above for why.")

    # --- Glue all fights together into big arrays ---
    merged = {k: np.concatenate(v) for k, v in kept.items()}

    # Mean and spread of each player+boss number. Training subtracts the mean and divides by
    # the spread ("z-scoring") so every input has a similar scale. The server must use the
    # SAME numbers on live data, so they're saved in the file too.
    eb_mean = merged["ego_boss"].mean(axis=0).astype(np.float32)
    eb_std = merged["ego_boss"].std(axis=0).astype(np.float32)
    eb_std = np.where(eb_std < 1e-5, 1.0, eb_std)  # a column that never changes: don't divide by ~0

    output_npz = Path(output_npz)
    output_npz.parent.mkdir(parents=True, exist_ok=True)
    np.savez_compressed(
        output_npz,
        **merged,
        # Where each fight starts and how long it is, so fights can be told apart again.
        ep_starts=np.cumsum([0] + ep_lengths[:-1], dtype=np.int64),
        ep_lengths=np.array(ep_lengths, dtype=np.int64),
        outcomes=np.array(outcomes, dtype=np.int8),
        eb_mean=eb_mean,
        eb_std=eb_std,
    )
    wins, deaths = outcomes.count(1), outcomes.count(-1)
    print(f"\nSaved {output_npz}: {len(ep_lengths)} episodes ({wins} wins, {deaths} deaths, "
          f"{len(outcomes) - wins - deaths} unfinished), {len(merged['ego_boss'])} steps, "
          f"{int(merged['copy'].sum())} of them copied by the policy.")


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--raw", nargs="+", default=[HERE / "data/raw/*.csv"],
                   help="one or more file patterns to read (default: every CSV in data/raw/)")
    p.add_argument("--out", default=HERE / "data/processed/terraria_eoc_clean.npz")
    p.add_argument("--boss-hp", type=int, default=2800, help="keep only fights with this boss max HP; 0 = keep all")
    p.add_argument("--min-steps", type=int, default=100, help="drop fights shorter than this many steps")
    a = p.parse_args()
    clean(a.raw, a.out, a.boss_hp or None, a.min_steps)
