"""Step 1 of training the NEW model: turn the raw CSVs into tokens, rewards and returns (.npz).

Run from anywhere:  python ml/clean_v2.py

How it fits with the other files:
    clean_v2.py  (this file)  CSVs -> ml/data/processed/terrabot_v2.npz
    train_v2.py               .npz -> ml/checkpoints/terrabot_v2.pt
    server.py --v2            plays live; turns each live row into tokens with build_tokens() below
    model_v2.py               the network
    clean.py                  the current model's cleaning; this file reuses its fight cutting

A TOKEN is a small list of numbers describing ONE thing in the fight (see notes/ARCHITECTURE_V2.md):
    player (1), stats + weapon (1), buffs (up to 22), boss parts (up to 16), threats (up to 16),
    your own projectiles (up to 16),
    tile patches (16 squares of 4x4 blocks), context (1: boss + biome).
Empty slots get a mask of 0, so the model ignores them.

Per step it also computes:
    reward  how good the step was: damage dealt, damage taken, win, death, wasted potions
    term    1 if the fight ended right after this step
    ret     the "return": all rewards from here to the end of the fight, discounted (the value head's target)

Older recordings (326 columns, before the full state existed) are filled in from the 59 numbers they
do have (see backfill_old_format). Stats, buffs, biome and IDs are unknown there and stay 0.
"""
import argparse
import glob
from pathlib import Path

import numpy as np
import pandas as pd

import clean  # cut_to_fight, line_up_actions, to_arrays, read_csv: same as the current model

HERE = Path(__file__).resolve().parent


# ── 1. Raw column names (must match mod/TerrabotStateTracker/RawState.cs) ────

HOTBAR, BUFFS, BOSS_PARTS, THREATS, SHOTS, TILE_GRID = 10, 22, 16, 16, 16, 16
ITEM_COLS = ["id", "kind", "damage", "use_time", "shoot_speed", "knockback", "heal", "stack", "selected"]
BOSS_COLS = ["id", "dx", "dy", "vx", "vy", "hp", "hp_max", "damage", "ai0", "ai1", "ai2", "ai3", "immune", "visible"]
THREAT_COLS = ["is_proj", "id", "dx", "dy", "vx", "vy", "damage"]
SHOT_COLS = ["id", "dx", "dy", "vx", "vy", "damage"]  # your own projectiles
BIOMES = ["surface", "underground", "caverns", "underworld", "sky", "corrupt", "crimson", "jungle",
          "snow", "desert", "dungeon", "hallow", "beach", "graveyard"]
RAW_COLS = (
    ["pl_x", "pl_y", "pl_vx", "pl_vy", "pl_hp", "pl_hp_max", "pl_defense", "pl_dir", "pl_wing_time", "pl_wing_max",
     "pl_extra_jump", "pl_run_max", "pl_dash_type", "pl_life_regen", "pl_potion_delay"]
    + [f"hb{i}_{c}" for i in range(HOTBAR) for c in ITEM_COLS]
    + [f"bf{i}_{c}" for i in range(BUFFS) for c in ["id", "time"]]
    + [f"bp{i}_{c}" for i in range(BOSS_PARTS) for c in BOSS_COLS]
    + [f"th{i}_{c}" for i in range(THREATS) for c in THREAT_COLS]
    + [f"sh{i}_{c}" for i in range(SHOTS) for c in SHOT_COLS]
    + ["ctx_boss_id"] + [f"ctx_{b}" for b in BIOMES] + ["act_quick_heal", "act_slot"]
)
TILE_COLS = [f"tile_r{r}_c{c}" for r in range(TILE_GRID) for c in range(TILE_GRID)]

# ID embeddings in the model have a fixed size; bigger IDs (modded content) share the last slot.
BUFF_IDS, NPC_IDS, PROJ_IDS = 1024, 2048, 2048

# The arrays the model reads, in model_v2.TOKEN_KEYS order.
TOKEN_KEYS = ["player", "stats", "buff_id", "buff_feat", "buff_mask", "boss_id", "boss_feat", "boss_mask",
              "threat_id", "threat_feat", "threat_mask", "shot_id", "shot_feat", "shot_mask",
              "tiles", "ctx_id", "ctx_feat"]


# ── 2. Old recordings: fill the raw columns from the 59 numbers ───────────────

def inverse_signed_log(x):
    """Undo the mod's SignedLog (used for b_ai0 / b_ai1): sign(x) * (1001^|x| - 1)."""
    return np.sign(x) * np.expm1(np.abs(x) * np.log(1001.0))


def backfill_old_format(df):
    """Add the raw columns to a 326-column file, using what its 59 numbers say. Unknown = 0.

    ponytail: every old file is an Eye of Cthulhu fight, so the boss ID is hard-coded to 4.
    Drop old files from training once there are enough new recordings: their stats token is all 0.
    """
    raw = pd.DataFrame(0.0, index=df.index, columns=[c for c in RAW_COLS if c not in df.columns])
    df = pd.concat([df, raw], axis=1)
    hp_ratio = df["p_hp"].where(df["p_hp"] > 0)
    df["pl_vx"], df["pl_vy"] = df["p_vel_x"] * 15, df["p_vel_y"] * 15
    df["pl_hp"] = df["player_hp"]
    df["pl_hp_max"] = (df["player_hp"] / hp_ratio).round().ffill().bfill().fillna(100)
    boss = df["b_hp"] > 0
    df["ctx_boss_id"] = np.where(boss, 4, 0)
    df["bp0_id"] = df["ctx_boss_id"]
    df["bp0_dx"], df["bp0_dy"] = df["b_dx"] * 1000, df["b_dy"] * 1000
    df["bp0_vx"], df["bp0_vy"] = df["b_vx"] * 20, df["b_vy"] * 20
    df["bp0_hp"] = df["boss_hp"]
    df["bp0_hp_max"] = (df["boss_hp"] / df["b_hp"].where(boss)).fillna(0)
    df["bp0_ai0"], df["bp0_ai1"] = inverse_signed_log(df["b_ai0"]), inverse_signed_log(df["b_ai1"])
    df["bp0_visible"] = df["b_visible"]
    for i in range(clean.THREAT_SLOTS):
        df[f"th{i}_is_proj"] = df[f"t{i}_is_proj"]
        df[f"th{i}_dx"], df[f"th{i}_dy"] = df[f"t{i}_dx"] * 1000, df[f"t{i}_dy"] * 1000
        df[f"th{i}_vx"], df[f"th{i}_vy"] = df[f"t{i}_vx"] * 20, df[f"t{i}_vy"] * 20
    return df


# ── 3. Rows -> tokens (shared with server.py, so live = training) ─────────────

def cols(df, names):
    return df[names].to_numpy(dtype=np.float32)


def signed_log(x, top=1000.0):
    """Squash big numbers (timers, AI values) into -1..1 while keeping small ones distinct."""
    return np.clip(np.sign(x) * np.log1p(np.abs(x)) / np.log1p(top), -1, 1)


def player_tokens(df):
    """(T, 11) how you're doing right now. Mixes raw columns with the mod's ready-made flags."""
    hp_max = np.maximum(cols(df, ["pl_hp_max"])[:, 0], 1)
    wing_max = np.maximum(cols(df, ["pl_wing_max"])[:, 0], 1)
    return np.stack([
        df["pl_vx"] / 10, df["pl_vy"] / 10,
        df["pl_hp"] / hp_max,
        df["pl_wing_time"] / wing_max,
        df["pl_extra_jump"], df["p_grounded"], df["p_immune"], df["p_weapon_ready"], df["p_dash_delay"],
        df["pl_dir"],
        np.minimum(df["pl_potion_delay"] / 3600, 1),      # potion sickness, up to 60 s
    ], axis=-1).astype(np.float32)


def held_weapon(df):
    """(T, 8) the weapon: kind one-hot (melee, ranged, magic, summon), damage, use time, shot speed, knockback.

    The held slot if it's a weapon, else the first weapon in the hotbar (Quick Heal doesn't switch items,
    but the slot can briefly be a potion if the player picks one).
    """
    kind = cols(df, [f"hb{i}_kind" for i in range(HOTBAR)])
    selected = cols(df, [f"hb{i}_selected" for i in range(HOTBAR)])
    is_weapon = (kind >= 1) & (kind <= 4)
    pick = np.where((selected > 0.5) & is_weapon, 2, 0) + is_weapon          # held weapon > any weapon > none
    slot = pick.argmax(axis=1)
    rows = np.arange(len(df))
    has = is_weapon[rows, slot]

    def stat(name):
        return cols(df, [f"hb{i}_{name}" for i in range(HOTBAR)])[rows, slot] * has

    k = kind[rows, slot].astype(int) * has
    onehot = np.eye(5, dtype=np.float32)[k][:, 1:]
    return np.concatenate([onehot, np.stack([
        stat("damage") / 100, stat("use_time") / 60, stat("shoot_speed") / 20, stat("knockback") / 10,
    ], axis=-1)], axis=-1)


def stats_tokens(df):
    """(T, 14) your setup: max HP, defense, run speed, flight, dash, regen, then the weapon."""
    base = np.stack([
        df["pl_hp_max"] / 400, df["pl_defense"] / 50, df["pl_run_max"] / 10, df["pl_wing_max"] / 200,
        df["pl_dash_type"] / 5, df["pl_life_regen"] / 20,
    ], axis=-1).astype(np.float32)
    return np.concatenate([base, held_weapon(df)], axis=-1)


def slot_ids(df, prefix, n, vocab):
    ids = cols(df, [f"{prefix}{i}_id" for i in range(n)]).astype(np.int64)
    return np.clip(ids, 0, vocab - 1)


def build_tokens(df):
    """All token arrays for these rows. df must have the raw columns (backfill old files first)."""
    T = len(df)
    buff_id = slot_ids(df, "bf", BUFFS, BUFF_IDS)
    buff_feat = signed_log(cols(df, [f"bf{i}_time" for i in range(BUFFS)]), 36000)[..., None].astype(np.float32)  # up to 10 min

    boss = {c: cols(df, [f"bp{i}_{c}" for i in range(BOSS_PARTS)]) for c in BOSS_COLS}
    boss_id = slot_ids(df, "bp", BOSS_PARTS, NPC_IDS)
    boss_feat = np.stack([
        boss["dx"] / 1000, boss["dy"] / 1000, boss["vx"] / 20, boss["vy"] / 20,
        boss["hp"] / np.maximum(boss["hp_max"], 1), signed_log(boss["hp_max"], 1e5), boss["damage"] / 100,
        signed_log(boss["ai0"]), signed_log(boss["ai1"]), signed_log(boss["ai2"]), signed_log(boss["ai3"]),
        boss["immune"], boss["visible"],
    ], axis=-1).astype(np.float32)

    th = {c: cols(df, [f"th{i}_{c}" for i in range(THREATS)]) for c in THREAT_COLS}
    is_proj = th["is_proj"] > 0.5
    threat_id = np.clip(th["id"].astype(np.int64), 0, NPC_IDS - 1)
    threat_feat = np.stack([
        th["is_proj"], th["dx"] / 1000, th["dy"] / 1000, th["vx"] / 20, th["vy"] / 20, th["damage"] / 100,
    ], axis=-1).astype(np.float32)
    # Old files have no threat IDs, so a slot also counts as used if it has a position or speed.
    threat_used = (th["id"] != 0) | (np.abs(threat_feat[..., 1:5]).sum(-1) > 1e-8)

    sh = {c: cols(df, [f"sh{i}_{c}" for i in range(SHOTS)]) for c in SHOT_COLS}
    shot_id = np.clip(sh["id"].astype(np.int64), 0, PROJ_IDS - 1)

    return {
        "player": player_tokens(df),
        "stats": stats_tokens(df),
        "buff_id": buff_id, "buff_feat": buff_feat, "buff_mask": (buff_id > 0).astype(np.float32),
        "boss_id": boss_id, "boss_feat": boss_feat, "boss_mask": (boss_id > 0).astype(np.float32),
        # Projectile and NPC IDs overlap, so projectiles use a second table: IDs NPC_IDS and up.
        "threat_id": threat_id + NPC_IDS * is_proj, "threat_feat": threat_feat,
        "threat_mask": threat_used.astype(np.float32),
        "shot_id": shot_id + NPC_IDS, "shot_mask": (shot_id > 0).astype(np.float32),
        "shot_feat": np.stack([sh["dx"] / 1000, sh["dy"] / 1000, sh["vx"] / 20, sh["vy"] / 20, sh["damage"] / 100],
                              axis=-1).astype(np.float32),
        "tiles": cols(df, TILE_COLS).astype(np.int8).reshape(T, TILE_GRID, TILE_GRID),
        "ctx_id": np.clip(cols(df, ["ctx_boss_id"])[:, 0].astype(np.int64), 0, NPC_IDS - 1),
        "ctx_feat": cols(df, [f"ctx_{b}" for b in BIOMES]),
    }


# ── 4. Rewards: what "good" means, the same for every boss ────────────────────

REWARD = {"dealt": 10.0, "taken": 10.0, "win": 5.0, "death": 5.0, "wasted_potion": 0.5}
GAMMA = 0.99  # how much a reward one step later counts (0.99 ~ "looks about 7 seconds ahead")


def rewards(fight, actions):
    """Per step t: (reward, term, return). Step t's reward is what happened between row t and row t+1.

    The last row has no next row: reward 0, and its return is 0 (for a win or death, that's exact).
    """
    b, p = fight["b_hp"].to_numpy(np.float32), fight["p_hp"].to_numpy(np.float32)
    done = fight["done"].to_numpy()
    T = len(fight)
    reward, term = np.zeros(T, np.float32), np.zeros(T, np.float32)
    nxt = done[1:]
    drank = (actions[:-1, 6] > 0.5) & (fight["pl_potion_delay"].to_numpy()[:-1] == 0)
    reward[:-1] = (REWARD["dealt"] * np.clip(b[:-1] - b[1:], 0, None)       # share of the boss's max HP
                   - REWARD["taken"] * np.clip(p[:-1] - p[1:], 0, None)     # share of your max HP
                   + REWARD["win"] * (nxt == 1) - REWARD["death"] * (nxt == -1)
                   - REWARD["wasted_potion"] * (drank & (p[:-1] > 0.8)))
    term[:-1] = nxt != 0
    ret = np.zeros(T, np.float32)
    for t in range(T - 2, -1, -1):
        ret[t] = reward[t] + GAMMA * (1 - term[t]) * ret[t + 1]
    return reward, term, ret


# ── 5. Clean every fight and save ─────────────────────────────────────────────

def clean_fight(rows, target_boss_max_hp, min_active_steps):
    fight, boss_max_hp = clean.cut_to_fight(rows, target_boss_max_hp, min_active_steps)
    if fight is None:
        return None, boss_max_hp
    clean.line_up_actions(fight)
    v1 = clean.to_arrays(fight)                        # actions (aim made unit length) and readout labels
    arrays = build_tokens(fight)
    arrays["actions"], arrays["aux"] = v1["actions"], v1["aux"]
    arrays["reward"], arrays["term"], arrays["ret"] = rewards(fight, v1["actions"])
    return arrays, {"steps": len(fight), "outcome": int(fight["done"].iloc[-1]),
                    "return": round(float(arrays["ret"][0]), 2)}


def clean_all(csv_patterns, output_npz, target_boss_max_hp=2800, min_active_steps=100):
    files = sorted({f for pattern in csv_patterns for f in glob.glob(str(pattern))})
    if not files:
        raise SystemExit("No CSV files found in ml/data/raw/.")
    kept, ep_lengths, outcomes, table = {}, [], [], []
    for path in files:
        name = Path(path).name
        df = clean.read_csv(path)
        if df is None:
            table.append({"file": name, "status": "skipped_old_format"})
            continue
        old = "pl_hp_max" not in df.columns
        if old:
            df = backfill_old_format(df)
        for ep_id, rows in df.groupby("episode_id", sort=True):
            arrays, info = clean_fight(rows, target_boss_max_hp, min_active_steps)
            if arrays is None:
                if info:
                    table.append({"file": name, "ep": int(ep_id), "status": info})
                continue
            copy = name.startswith(("demo_", "tkover_")) and info["outcome"] == 1
            arrays["copy"] = np.full(info["steps"], float(copy), np.float32)
            for k, v in arrays.items():
                kept.setdefault(k, []).append(v)
            ep_lengths.append(info["steps"])
            outcomes.append(info["outcome"])
            table.append({"file": name, "ep": int(ep_id), "status": "kept", "format": "old" if old else "full",
                          "copy": int(copy), **info})
    print(pd.DataFrame(table).to_string(index=False))
    if not ep_lengths:
        raise SystemExit("No fights kept; see the table above for why.")

    output_npz = Path(output_npz)
    output_npz.parent.mkdir(parents=True, exist_ok=True)
    np.savez_compressed(output_npz, **{k: np.concatenate(v) for k, v in kept.items()},
                        ep_starts=np.cumsum([0] + ep_lengths[:-1], dtype=np.int64),
                        ep_lengths=np.array(ep_lengths, np.int64), outcomes=np.array(outcomes, np.int8))
    print(f"\nSaved {output_npz}: {len(ep_lengths)} fights, {sum(ep_lengths)} steps.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--raw", nargs="+", default=[HERE / "data/raw/*.csv"])
    parser.add_argument("--out", default=HERE / "data/processed/terrabot_v2.npz")
    parser.add_argument("--boss-hp", type=int, default=2800, help="keep only fights with this boss max HP; 0 = keep all")
    parser.add_argument("--min-steps", type=int, default=100)
    args = parser.parse_args()
    clean_all(args.raw, args.out, args.boss_hp or None, args.min_steps)
