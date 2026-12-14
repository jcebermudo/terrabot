"""The NEW Terrabot model: a transformer over tokens, a JEPA world model, and heads that judge.

How it fits with the other files:
    clean_v2.py   makes the token arrays this model reads
    train_v2.py   trains it (phase 1: recordings, phase 2: imagination)
    server.py     plays with it (--v2)
    model.py      the current model; this one reuses its world model, policy and readout

The design, taught step by step, is in notes/ARCHITECTURE_V2.md. In short:

    tokens ──transformer──► z ──┬── policy    what to do (move, jump, dash, attack, aim, heal)
                                ├── predictor what happens next          (JEPA, from model.py)
                                ├── reward    how good was this step     (z + action)
                                ├── value     how good is the rest of the fight from here
                                ├── done      does the fight end after this step (z + action)
                                └── readout   HP and hits (helper)

Parts of this file:
    1. TokenEncoder  every kind of token -> same size -> transformer -> z
    2. TerrabotV2    the full model
"""
import torch
import torch.nn as nn
import torch.nn.functional as F

from clean_v2 import BUFF_IDS, NPC_IDS, PROJ_IDS, TOKEN_KEYS, TILE_GRID
from model import TerrariaACJEPA

ACTION_SIZE = 7  # move_x, jump, dash, attack, aim_dx, aim_dy, heal
TILE_KINDS = 6   # 1 safe solid, 2 air, 3 platform, 4 water, 5 dangerous solid, 6 lava
PATCH = 4        # tile patches are 4x4 blocks, so the 16x16 grid gives 16 patches


# ── 1. Token encoder: all tokens -> z ─────────────────────────────────────────

class TokenEncoder(nn.Module):
    """Turns a moment's tokens into z (64 numbers).

    1. Each kind of token has its own small input layer, so they all become `width` numbers.
       Things with a game ID (buffs, boss parts, threats, your shots, the boss) also add a learned vector per ID.
    2. A "kind" vector is added, so the transformer knows a boss part from a buff.
    3. A summary token joins them. The transformer lets every token look at every other (attention);
       empty slots are hidden from it.
    4. The summary token's output becomes z.
    """

    def __init__(self, width=64, latent_dim=64, layers=2, heads=4):
        super().__init__()
        self.player_in = nn.Linear(11, width)
        self.stats_in = nn.Linear(14, width)
        self.buff_in = nn.Linear(1, width)
        self.boss_in = nn.Linear(13, width)
        self.threat_in = nn.Linear(6, width)
        self.shot_in = nn.Linear(5, width)
        self.tile_in = nn.Linear(PATCH * PATCH * TILE_KINDS, width)
        self.ctx_in = nn.Linear(14, width)

        self.buff_ids = nn.Embedding(BUFF_IDS, width)
        self.npc_ids = nn.Embedding(NPC_IDS + PROJ_IDS, width)  # NPCs, then projectiles
        self.kind = nn.Parameter(torch.randn(9, width) * 0.02)  # summary, player, stats, buff, boss, threat, tile, ctx, shot
        self.tile_pos = nn.Parameter(torch.randn((TILE_GRID // PATCH) ** 2, width) * 0.02)  # where each patch is
        self.summary = nn.Parameter(torch.zeros(1, 1, width))

        layer = nn.TransformerEncoderLayer(width, heads, dim_feedforward=2 * width, dropout=0.0,
                                           batch_first=True, norm_first=True)
        self.transformer = nn.TransformerEncoder(layer, layers, enable_nested_tensor=False)
        self.out = nn.Sequential(nn.LayerNorm(width), nn.Linear(width, latent_dim))

    def tile_patches(self, tiles):
        """(N, 16, 16) codes -> (N, 16 patches, 96): each patch's 16 blocks, one-hot over the 6 kinds."""
        n, g = tiles.shape[0], TILE_GRID // PATCH
        onehot = F.one_hot(tiles.long().clamp(0, TILE_KINDS), TILE_KINDS + 1)[..., 1:].float()
        return onehot.view(n, g, PATCH, g, PATCH, TILE_KINDS).permute(0, 1, 3, 2, 4, 5).reshape(n, g * g, -1)

    def forward(self, tok):
        lead = tok["player"].shape[:-1]                           # (B, T) or (B,)
        t = {k: v.reshape(-1, *v.shape[len(lead):]) for k, v in tok.items()}
        n = t["player"].shape[0]
        k = self.kind

        parts = [  # (tokens (N, S, width), used (N, S))
            (self.summary.expand(n, 1, -1) + k[0], None),
            (self.player_in(t["player"]).unsqueeze(1) + k[1], None),
            (self.stats_in(t["stats"]).unsqueeze(1) + k[2], None),
            (self.buff_in(t["buff_feat"]) + self.buff_ids(t["buff_id"]) + k[3], t["buff_mask"]),
            (self.boss_in(t["boss_feat"]) + self.npc_ids(t["boss_id"]) + k[4], t["boss_mask"]),
            (self.threat_in(t["threat_feat"]) + self.npc_ids(t["threat_id"]) + k[5], t["threat_mask"]),
            (self.tile_in(self.tile_patches(t["tiles"])) + self.tile_pos + k[6], None),
            (self.shot_in(t["shot_feat"]) + self.npc_ids(t["shot_id"]) + k[8], t["shot_mask"]),
            ((self.ctx_in(t["ctx_feat"]) + self.npc_ids(t["ctx_id"])).unsqueeze(1) + k[7], None),
        ]
        x = torch.cat([p for p, _ in parts], dim=1)
        used = torch.cat([torch.ones(n, p.shape[1], device=x.device) if m is None else m for p, m in parts], dim=1)
        x = self.transformer(x, src_key_padding_mask=used < 0.5)  # True = hidden
        return self.out(x[:, 0]).view(*lead, -1)


# ── 2. The full model ─────────────────────────────────────────────────────────

class TerrabotV2(TerrariaACJEPA):
    """Token encoder + the current model's world model, policy and readout + reward, value and done.

    Inherits predict_next, act and readout from TerrariaACJEPA (model.py) unchanged.
    The inverse model (IDM) is dropped: a test showed it didn't help (CONTEXT.md, "IDM test").
    """

    def __init__(self, latent_dim=64):
        super().__init__(latent_dim=latent_dim)
        del self.idm_trunk, self.idm_move, self.idm_btns, self.idm_aim
        self.encoder = TokenEncoder(latent_dim=latent_dim)
        za = latent_dim + ACTION_SIZE
        self.reward_head = nn.Sequential(nn.Linear(za, 128), nn.SiLU(), nn.Linear(128, 1))
        self.done_head = nn.Sequential(nn.Linear(za, 64), nn.SiLU(), nn.Linear(64, 1))
        self.value_head = nn.Sequential(nn.Linear(latent_dim, 128), nn.SiLU(), nn.Linear(128, 1))

    def reward(self, z, a):
        """How good taking action a in moment z is, this step alone."""
        return self.reward_head(torch.cat([z, a], -1)).squeeze(-1)

    def done_logit(self, z, a):
        """Score for "the fight ends right after this step" (sigmoid -> probability)."""
        return self.done_head(torch.cat([z, a], -1)).squeeze(-1)

    def value(self, z):
        """How good the rest of the fight looks from z: expected discounted reward until it ends."""
        return self.value_head(z).squeeze(-1)


def to_tensors(arrays, device="cpu"):
    """Token arrays (numpy) -> tensors the encoder takes."""
    return {k: torch.as_tensor(arrays[k], device=device) for k in TOKEN_KEYS}
