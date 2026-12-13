"""AC-JEPA model classes, copied from notebooks/jepa.ipynb (cells 2-4).

Keep in sync with the notebook: a checkpoint only loads into the same architecture.
"""
import torch
import torch.nn as nn
import torch.nn.functional as F


class ThreatSetEncoder(nn.Module):
    """Permutation-invariant masked attention encoder over t0...t7."""
    def __init__(self, in_dim: int = 5, out_dim: int = 64):
        super().__init__()
        self.slot_mlp = nn.Sequential(
            nn.Linear(in_dim, out_dim),
            nn.LayerNorm(out_dim),
            nn.SiLU(),
            nn.Linear(out_dim, out_dim),
            nn.SiLU(),
        )
        self.attn_score = nn.Linear(out_dim, 1)

    def forward(self, threats, mask):
        h = self.slot_mlp(threats)                         # (..., 8, D)
        logits = self.attn_score(h).squeeze(-1)            # (..., 8)
        logits = logits.masked_fill(mask < 0.5, -1e9)
        weights = F.softmax(logits, dim=-1) * mask
        weights = weights / (weights.sum(dim=-1, keepdim=True) + 1e-6)
        return (h * weights.unsqueeze(-1)).sum(dim=-2)     # (..., D)


class StateEncoder(nn.Module):
    def __init__(self, ego_boss_dim: int = 18, threat_dim: int = 64, latent_dim: int = 64):
        super().__init__()
        self.eb_in = nn.Sequential(nn.Linear(ego_boss_dim, 128), nn.LayerNorm(128), nn.SiLU())
        self.eb_res = nn.Sequential(
            nn.Linear(128, 128), nn.LayerNorm(128), nn.SiLU(), nn.Linear(128, 128)
        )
        self.threat_enc = ThreatSetEncoder(in_dim=5, out_dim=threat_dim)
        self.fuse = nn.Sequential(
            nn.Linear(128 + threat_dim, 128), nn.LayerNorm(128), nn.SiLU(), nn.Linear(128, latent_dim)
        )
        
    def forward(self, ego_boss, threats, mask):
        h_eb = self.eb_in(ego_boss)
        h_eb = F.silu(h_eb + self.eb_res(h_eb))
        h_th = self.threat_enc(threats, mask)
        return self.fuse(torch.cat([h_eb, h_th], dim=-1))


class TerrariaACJEPA(nn.Module):
    def __init__(self, latent_dim: int = 64, action_emb_dim: int = 32, gru_hidden: int = 128):
        super().__init__()
        self.latent_dim = latent_dim
        self.encoder = StateEncoder(18, 64, latent_dim)
        self.action_encoder = nn.Sequential(
            nn.Linear(6, 64), nn.SiLU(), nn.Linear(64, action_emb_dim)
        )
        self.gru_cell = nn.GRUCell(latent_dim + action_emb_dim, gru_hidden)
        self.pred_head = nn.Linear(gru_hidden, latent_dim)
        self.init_h = nn.Linear(latent_dim, gru_hidden)

        # Hybrid IDM: move_x (3-class), [jump, dash, attack] (3 binary), aim (2D unit vec)
        self.idm_trunk = nn.Sequential(
            nn.Linear(latent_dim * 2, 128), nn.SiLU(), nn.Linear(128, 64), nn.SiLU()
        )
        self.idm_move = nn.Linear(64, 3)
        self.idm_btns = nn.Linear(64, 3)
        self.idm_aim = nn.Linear(64, 2)

        # Combat readout head from z_t: [b_hp, p_hp, p_immune_logit, dmg_logit, boss_hit_logit]
        self.combat_head = nn.Sequential(
            nn.Linear(latent_dim, 64), nn.SiLU(), nn.Linear(64, 5)
        )

        # Behavior-cloning policy from z_t: copies the human action (used as the planner's starting guess)
        self.policy = nn.Sequential(
            nn.Linear(latent_dim, 128), nn.SiLU(), nn.Linear(128, 64), nn.SiLU(), nn.Linear(64, 8)
        )

    def predict_next(self, z_t, a_t, h_t=None):
        u_t = self.action_encoder(a_t)
        if h_t is None:
            h_t = torch.tanh(self.init_h(z_t))
        h_next = self.gru_cell(torch.cat([z_t, u_t], dim=-1), h_t)
        z_next = z_t + self.pred_head(h_next)  # Residual delta stabilizes long rollouts
        return z_next, h_next

    def readout(self, z):
        out = self.combat_head(z)
        return torch.sigmoid(out[..., 0]), torch.sigmoid(out[..., 1]), out[..., 2], out[..., 3], out[..., 4]

    def act(self, z):
        """Policy: move logits (3: left/none/right), [jump, dash, attack] logits (3), unit aim vector (2)."""
        out = self.policy(z)
        return out[..., :3], out[..., 3:6], F.normalize(out[..., 6:8], dim=-1)
