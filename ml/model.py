"""The Terrabot model (AC-JEPA): the network itself, with no training or game code.

How it fits with the other files:
    clean.py   makes the dataset this model learns from
    train.py   trains this model and saves its weights to ml/checkpoints/ac_jepa.pt
    server.py  loads those weights into this model to play live

AC-JEPA = "Action-Conditioned Joint-Embedding Predictive Architecture". In plain words:

    1. An ENCODER squeezes one game state (59 numbers) into a short summary `z` (64 numbers),
       called the "latent". Think of it as the model's own notes about the situation.
    2. A PREDICTOR (the "world model") takes `z` and an action and guesses the NEXT `z`.
       Chaining it lets the model imagine the future: "if I do this, then this, what happens?"
    3. Small HEADS read things out of `z`:
         - policy head:   what would the human do here?          (used to play)
         - readout head:  boss HP, player HP, did anyone get hit? (used to score imagined futures)
         - inverse model: which action got us from z_t to z_t+1?  (only used in training, see below)

"JEPA" means the model never tries to redraw the raw game state. It only predicts the next
*summary*. That's easier, and it lets the model ignore details that don't matter.

Shapes used below:  B = batch size, T = time steps, D = latent size (64).
Changing anything here means retraining: a checkpoint only loads into the same architecture.
The attribute names (self.encoder, self.policy, ...) are the names stored in the checkpoint,
so renaming one also breaks loading.

Parts of this file:
    1. ThreatSetEncoder  8 threat slots -> one summary
    2. StateEncoder      whole game state -> z
    3. TerrariaACJEPA    encoder + world model + heads, and the methods train/server call
"""
import torch
import torch.nn as nn
import torch.nn.functional as F


# ── 1. Threat encoder: 8 threat slots -> one 64-number summary ────────────────

class ThreatSetEncoder(nn.Module):
    """Summarizes up to 8 threats (projectiles / minions) into one vector.

    Each threat slot has 5 numbers: [is_projectile, dx, dy, vx, vy].
    Two problems this solves:
      - Order shouldn't matter. "Fireball A then minion B" is the same situation as "B then A".
      - Some slots are empty (fewer than 8 threats nearby). Those must be ignored.

    How: run the SAME small network on every slot, give each slot an "importance" score,
    turn the scores into weights with softmax (empty slots get weight 0), and take the
    weighted average. This is called attention pooling.
    """

    def __init__(self, in_dim: int = 5, out_dim: int = 64):
        super().__init__()
        # Shared per-slot network: 5 numbers -> 64 features.
        self.slot_mlp = nn.Sequential(
            nn.Linear(in_dim, out_dim),
            nn.LayerNorm(out_dim),  # keeps values in a stable range
            nn.SiLU(),              # smooth non-linearity (like ReLU, but without a hard corner)
            nn.Linear(out_dim, out_dim),
            nn.SiLU(),
        )
        # One number per slot: "how important is this threat right now?"
        self.attn_score = nn.Linear(out_dim, 1)

    def forward(self, threats, mask):
        # threats: (..., 8, 5)   mask: (..., 8) with 1 = slot used, 0 = empty
        slot_feats = self.slot_mlp(threats)              # (..., 8, 64) features per slot
        scores = self.attn_score(slot_feats).squeeze(-1)  # (..., 8)     importance per slot

        # Empty slots get a huge negative score, so softmax gives them ~0 weight.
        scores = scores.masked_fill(mask < 0.5, -1e9)
        weights = F.softmax(scores, dim=-1) * mask
        # Re-normalize so the weights add up to 1. The +1e-6 avoids dividing by 0
        # when there are no threats at all (then the result is just zeros).
        weights = weights / (weights.sum(dim=-1, keepdim=True) + 1e-6)

        return (slot_feats * weights.unsqueeze(-1)).sum(dim=-2)  # (..., 64) weighted average


# ── 2. State encoder: whole game state -> latent z ────────────────────────────

class StateEncoder(nn.Module):
    """Turns one game state into the latent `z`.

    The state comes in two parts, handled separately and then fused:
      - ego_boss (19 numbers): player (10) + boss (9), already z-scored by the dataset
      - threats (8 x 5) + mask: handled by ThreatSetEncoder
    """

    def __init__(self, ego_boss_dim: int = 19, threat_dim: int = 64, latent_dim: int = 64):
        super().__init__()
        # Player + boss branch: 19 -> 128 features.
        self.eb_in = nn.Sequential(nn.Linear(ego_boss_dim, 128), nn.LayerNorm(128), nn.SiLU())
        # A "residual block": computes a correction that gets ADDED to its input (see forward).
        # This makes the network deeper without making it harder to train.
        self.eb_res = nn.Sequential(
            nn.Linear(128, 128), nn.LayerNorm(128), nn.SiLU(), nn.Linear(128, 128)
        )
        # Threat branch.
        self.threat_enc = ThreatSetEncoder(in_dim=5, out_dim=threat_dim)
        # Fuse both branches into the final 64-number latent.
        self.fuse = nn.Sequential(
            nn.Linear(128 + threat_dim, 128), nn.LayerNorm(128), nn.SiLU(), nn.Linear(128, latent_dim)
        )

    def forward(self, ego_boss, threats, mask):
        h_eb = self.eb_in(ego_boss)                      # (..., 128)
        h_eb = F.silu(h_eb + self.eb_res(h_eb))          # residual: input + correction
        h_th = self.threat_enc(threats, mask)            # (..., 64)
        return self.fuse(torch.cat([h_eb, h_th], dim=-1))  # (..., 64) = z


# ── 3. The full model ─────────────────────────────────────────────────────────

class TerrariaACJEPA(nn.Module):
    """Encoder + world model + heads. About 227k learned numbers (parameters) in total.

    Actions are always 7 numbers: [move_x, jump, dash, attack, aim_dx, aim_dy, heal]
      move_x is -1 (left), 0 (none) or 1 (right); jump/dash/attack/heal are 0 or 1;
      (aim_dx, aim_dy) is a unit vector pointing where the player aims. heal = press Quick Heal.
    """

    def __init__(self, latent_dim: int = 64, action_emb_dim: int = 32, gru_hidden: int = 128):
        super().__init__()
        self.latent_dim = latent_dim

        # --- Encoder: state -> z ---
        self.encoder = StateEncoder(19, 64, latent_dim)

        # --- World model: (z_t, action) -> z_t+1 ---
        # Turn the 7 action numbers into 32 features the predictor can use.
        self.action_encoder = nn.Sequential(
            nn.Linear(7, 64), nn.SiLU(), nn.Linear(64, action_emb_dim)
        )
        # A GRU is a small recurrent network: it keeps a "memory" (hidden state h) between
        # steps, so when imagining several steps ahead it can carry information forward
        # (e.g. "a bullet was just fired, it should hit in a few steps").
        self.gru_cell = nn.GRUCell(latent_dim + action_emb_dim, gru_hidden)
        self.pred_head = nn.Linear(gru_hidden, latent_dim)  # memory -> change in z
        self.init_h = nn.Linear(latent_dim, gru_hidden)     # starting memory, made from z

        # --- Inverse model (training only): (z_t, z_t+1) -> which action happened? ---
        # Forces z to keep the details that actions change. Without it, the encoder could
        # drop "where am I aiming" because nothing would ask for it.
        self.idm_trunk = nn.Sequential(
            nn.Linear(latent_dim * 2, 128), nn.SiLU(), nn.Linear(128, 64), nn.SiLU()
        )
        self.idm_move = nn.Linear(64, 3)  # left / none / right
        self.idm_btns = nn.Linear(64, 4)  # jump, dash, attack, heal
        self.idm_aim = nn.Linear(64, 2)   # aim direction

        # --- Readout head: z -> [boss HP, player HP, immune, player got hit, boss got hit] ---
        # The planner uses these to score imagined futures.
        self.combat_head = nn.Sequential(
            nn.Linear(latent_dim, 64), nn.SiLU(), nn.Linear(64, 5)
        )

        # --- Policy head: z -> what would the human do? (imitation / "behavior cloning") ---
        # Outputs 9 numbers: 3 move scores, 4 button scores (jump, dash, attack, heal), 2 aim numbers.
        self.policy = nn.Sequential(
            nn.Linear(latent_dim, 128), nn.SiLU(), nn.Linear(128, 64), nn.SiLU(), nn.Linear(64, 9)
        )

    def predict_next(self, z_t, a_t, h_t=None):
        """World model step: given z_t and action a_t, return (predicted z_t+1, new memory).

        Call it repeatedly, feeding the output back in, to imagine several steps ahead.
        Pass h_t=None on the first step; the memory is then built from z_t.
        """
        u_t = self.action_encoder(a_t)
        if h_t is None:
            h_t = torch.tanh(self.init_h(z_t))
        h_next = self.gru_cell(torch.cat([z_t, u_t], dim=-1), h_t)
        # Predict the CHANGE in z and add it, instead of predicting z from scratch.
        # Most of the state stays the same between steps, so this is easier and more
        # stable when chaining many steps.
        z_next = z_t + self.pred_head(h_next)
        return z_next, h_next

    def readout(self, z):
        """Read combat info out of z.

        Returns (boss_hp, player_hp, immune_logit, player_hit_logit, boss_hit_logit).
        HPs are 0..1 (sigmoid applied). The other three are "logits": raw scores where
        sigmoid(logit) gives the probability (e.g. probability the boss gets hit this step).
        """
        out = self.combat_head(z)
        return torch.sigmoid(out[..., 0]), torch.sigmoid(out[..., 1]), out[..., 2], out[..., 3], out[..., 4]

    def act(self, z):
        """Policy: what would the human do in this situation?

        Returns (move_logits (3: left/none/right), button_logits (4: jump/dash/attack/heal), aim (2)).
        softmax(move_logits) gives move probabilities, sigmoid(button_logits) gives press
        probabilities, and aim is scaled to length 1 so it's a pure direction.
        """
        out = self.policy(z)
        return out[..., :3], out[..., 3:7], F.normalize(out[..., 7:9], dim=-1)
