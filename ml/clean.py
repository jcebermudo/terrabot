"""Step 1 of training: turn the raw CSVs from the mod into one dataset file (.npz).

Run from anywhere:  python ml/clean.py

How it fits with the other files:
    clean.py  (this file)  CSVs -> ml/data/processed/terraria_eoc_clean.npz
    train.py               .npz -> ml/checkpoints/ac_jepa.pt
    server.py              uses the checkpoint (and the .npz's mean/spread) to play live
    model.py               the network itself, shared by train.py and server.py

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


# ── 1. Column names ───────────────────────────────────────────────────────────
# Must match the CSV header the mod writes (see notes/DATA.md).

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

# What the player did: 7 numbers. act_quick_heal = pressed Quick Heal (drinks a healing potion).
ACTION_COLS = ["move_x", "jump", "dash", "attack", "aim_dx", "aim_dy", "act_quick_heal"]

# The arrays saved for every step, in this order.
STEP_ARRAYS = ["ego_boss", "threats", "threat_mask", "actions", "aux", "copy"]


# ── 2. Small helpers ──────────────────────────────────────────────────────────

def sort_threats_by_distance(threats):
    """Sort each step's 8 threat slots nearest-first, and mark which slots are used.

    threats: (T, 8, 5) array. An empty slot is all zeros.
    Returns (sorted threats (T, 8, 5), mask (T, 8) with 1 = used, 0 = empty).
    server.py repeats this same sort on live data, so both must stay in step.
    """
    used = np.any(np.abs(threats[:, :, 1:]) > 1e-8, axis=-1)  # any non-zero dx/dy/vx/vy?
    # Empty slots get distance "infinity" so they always end up last.
    dists = np.where(used, np.hypot(threats[:, :, 1], threats[:, :, 2]), np.inf)
    order = np.argsort(dists, axis=1)
    rows = np.arange(threats.shape[0])[:, None]
    return threats[rows, order], used[rows, order].astype(np.float32)


def hp_dropped(hp):
    """1 where HP went down compared to the previous row, else 0. The first row is always 0.

    Row t gets the damage that happened between row t-1 and row t. After the action shift
    (see line_up_actions), that damage was caused by the action stored in row t-1.
    """
    out = np.zeros(len(hp), dtype=np.float32)
    out[1:] = np.diff(hp) < 0
    return out


# ── 3. Clean one fight ────────────────────────────────────────────────────────
# clean_episode runs these steps in order: cut_to_fight -> line_up_actions -> to_arrays.

def estimate_boss_max_hp(alive):
    """Boss max HP = HP / HP ratio (b_hp), over the rows where the boss is alive.

    This works even when recording started mid-fight (take-overs), where the highest HP
    seen is below the max. Median, because b_hp is rounded to 4 decimals. Rows with a
    tiny ratio are left out: there the rounding error is too big.
    """
    ratio_ok = alive["b_hp"] > 0.05
    return int(round((alive["boss_hp"][ratio_ok] / alive["b_hp"][ratio_ok]).median()))


def cut_to_fight(rows, target_boss_max_hp, min_active_steps):
    """Keep only the fight itself. Returns (fight rows, boss max HP), or (None, skip reason).

    The skip reason is None for fights too short to be worth a line in the table.
    """
    rows = rows.sort_values("step").reset_index(drop=True)

    # Too few boss-alive rows = not a real fight (e.g. a death outside a fight).
    alive_idx = rows.index[rows["boss_hp"] > 0]
    if len(alive_idx) < min_active_steps:
        return None, None

    # Different boss max HP = different difficulty, which would confuse the model.
    boss_max_hp = estimate_boss_max_hp(rows.loc[alive_idx])
    if target_boss_max_hp is not None and abs(boss_max_hp - target_boss_max_hp) > 0.01 * target_boss_max_hp:
        return None, f"skipped_hp_{boss_max_hp}"

    # From the first to the last boss-alive row, plus the row where the boss dies (done == 1).
    first, last = int(alive_idx[0]), int(alive_idx[-1])
    if last + 1 < len(rows) and rows.loc[last + 1, "done"] == 1:
        last += 1
    fight = rows.iloc[first : last + 1].reset_index(drop=True)

    # Steps must count up by exactly 1. A gap would make "next step" mean two different things.
    if not np.all(np.diff(fight["step"].values) == 1):
        return None, "skipped_step_gap"
    return fight, boss_max_hp


def line_up_actions(fight):
    """Pair each state with the action the player took NEXT (changes `fight` in place).

    The recorder writes the state at the END of a 4-tick window, together with the buttons
    held DURING that window. So the buttons in row t were pressed BEFORE state t was seen.
    The model needs "state t -> what the player did next", which is the action in row t+1.
    The last row has no next row, so it keeps its own action.
    """
    fight[ACTION_COLS] = fight[ACTION_COLS].shift(-1).ffill()


def to_arrays(fight):
    """Split the fight's table into the arrays the model wants (all float32, T = steps)."""
    ego_boss = fight[EGO_COLS + BOSS_COLS].to_numpy(dtype=np.float32)                        # (T, 19)
    threats = fight[THREAT_COLS].to_numpy(dtype=np.float32).reshape(-1, THREAT_SLOTS, len(THREAT_FEATS))
    threats, threat_mask = sort_threats_by_distance(threats)                                   # (T, 8, 5), (T, 8)

    actions = fight[ACTION_COLS].to_numpy(dtype=np.float32)                                    # (T, 7)
    # Make the aim exactly length 1 (a pure direction). Rows with no aim (0, 0) stay as they are.
    aim_len = np.hypot(actions[:, 4], actions[:, 5])
    has_aim = aim_len > 1e-6
    actions[has_aim, 4:6] /= aim_len[has_aim, None]

    # Extra labels for the readout head:
    # [boss HP ratio, player HP ratio, player immune, player got hit, boss got hit]
    aux = np.stack([
        fight["b_hp"].to_numpy(dtype=np.float32),
        fight["p_hp"].to_numpy(dtype=np.float32),
        fight["p_immune"].to_numpy(dtype=np.float32),
        hp_dropped(fight["player_hp"].to_numpy()),
        hp_dropped(fight["b_hp"].to_numpy()),
    ], axis=-1)                                                                                # (T, 5)

    return {"ego_boss": ego_boss, "threats": threats, "threat_mask": threat_mask,
            "actions": actions, "aux": aux}


def clean_episode(rows, target_boss_max_hp, min_active_steps):
    """Clean the rows of one fight. Returns (arrays dict, info dict), or (None, skip reason)."""
    fight, boss_max_hp = cut_to_fight(rows, target_boss_max_hp, min_active_steps)
    if fight is None:
        return None, boss_max_hp  # here boss_max_hp holds the skip reason
    line_up_actions(fight)
    arrays = to_arrays(fight)
    info = {
        "steps": len(fight), "boss_max_hp": boss_max_hp,
        "min_p_hp": int(fight["player_hp"].min()), "hits_taken": int(arrays["aux"][:, 3].sum()),
        "outcome": int(fight["done"].iloc[-1]),  # 1 = boss killed, -1 = player died, 0 = unfinished
    }
    return arrays, info


# ── 4. Read every file ────────────────────────────────────────────────────────

def read_csv(path):
    """Load one CSV. Returns None for files recorded in an older format."""
    df = pd.read_csv(path)
    # Files recorded before the line-of-sight input existed have 58 state numbers, not 59.
    if "b_visible" not in df.columns:
        return None
    # Files recorded before the heal input existed: nobody could heal, so it was never pressed.
    if "act_quick_heal" not in df.columns:
        df = pd.concat([df, pd.Series(0.0, index=df.index, name="act_quick_heal")], axis=1)
    # Blank cells shouldn't happen; if they do, use the value above, or 0.
    if df.isna().any().any():
        df = df.ffill().fillna(0.0)
    return df


def clean_all_files(files, target_boss_max_hp, min_active_steps):
    """Clean every fight in every file.

    Returns (per-step arrays as lists of pieces, fight lengths, fight outcomes, manifest table rows).
    """
    kept = {k: [] for k in STEP_ARRAYS}
    ep_lengths, outcomes, manifest = [], [], []

    for path in files:
        name = Path(path).name
        df = read_csv(path)
        if df is None:
            manifest.append({"file": name, "ep": -1, "status": "skipped_old_format"})
            continue

        # A file can hold several fights. Episode IDs restart when the game restarts, so they
        # are only unique WITHIN one file. That's fine: we handle one file at a time.
        for ep_id, rows in df.groupby("episode_id", sort=True):
            arrays, info = clean_episode(rows, target_boss_max_hp, min_active_steps)
            if arrays is None:
                if info:  # a skip reason worth showing
                    manifest.append({"file": name, "ep": int(ep_id), "status": info})
                continue
            # Copy flag: 1 = the policy may imitate these steps. Only your own fights that you won.
            copy = name.startswith(("demo_", "tkover_")) and info["outcome"] == 1
            arrays["copy"] = np.full(info["steps"], float(copy), dtype=np.float32)
            for k in kept:
                kept[k].append(arrays[k])
            ep_lengths.append(info["steps"])
            outcomes.append(info.pop("outcome"))
            manifest.append({"file": name, "ep": int(ep_id), "status": "kept", "copy": int(copy), **info})

    return kept, ep_lengths, outcomes, manifest


# ── 5. Glue the fights together and save ──────────────────────────────────────

def save_dataset(output_npz, kept, ep_lengths, outcomes):
    merged = {k: np.concatenate(v) for k, v in kept.items()}

    # Training z-scores each player+boss number (subtract the mean, divide by the spread) so
    # every input has a similar scale. The server must use the SAME numbers on live data,
    # so they're saved in the file too.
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


def clean(csv_patterns, output_npz, target_boss_max_hp=2800, min_active_steps=100):
    files = sorted({f for pattern in csv_patterns for f in glob.glob(str(pattern))})
    print(f"Found {len(files)} files matching {' '.join(map(str, csv_patterns))}")
    if not files:
        raise SystemExit("No CSV files found. Copy demo_*.csv / tkover_*.csv / ai_*.csv into ml/data/raw/ first.")

    kept, ep_lengths, outcomes, manifest = clean_all_files(files, target_boss_max_hp, min_active_steps)
    print(pd.DataFrame(manifest).to_string(index=False))
    if not ep_lengths:
        raise SystemExit("No episodes kept; see the table above for why.")
    save_dataset(output_npz, kept, ep_lengths, outcomes)


# ── 6. Command line ───────────────────────────────────────────────────────────

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--raw", nargs="+", default=[HERE / "data/raw/*.csv"],
                        help="one or more file patterns to read (default: every CSV in data/raw/)")
    parser.add_argument("--out", default=HERE / "data/processed/terraria_eoc_clean.npz")
    parser.add_argument("--boss-hp", type=int, default=2800, help="keep only fights with this boss max HP; 0 = keep all")
    parser.add_argument("--min-steps", type=int, default=100, help="drop fights shorter than this many steps")
    args = parser.parse_args()
    clean(args.raw, args.out, args.boss_hp or None, args.min_steps)
