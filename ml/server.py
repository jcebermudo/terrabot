"""Step 3: play live. The mod sends game states, this server sends back actions.

Run from ml/:  python server.py   (then press the agent key in game)

How it fits with the other files:
    clean.py   made the dataset; this file reuses its mean/spread (eb_mean, eb_std)
    train.py   made the checkpoint this file loads
    model.py   the network: the policy picks attack, aim and heal, the world model plans movement
    The mod side is mod/TerrabotStateTracker/AgentClient.cs.

Protocol (TCP, little-endian float32, one request in flight):
  mod -> server: 59 floats (236 bytes), same order as the CSV state columns
  server -> mod: 7 floats (28 bytes): move_x, jump, dash, attack, aim_dx, aim_dy, heal
"""
import argparse
import socket
import struct
import time
from pathlib import Path

import numpy as np
import torch
import torch.nn.functional as F

from model import TerrariaACJEPA

HERE = Path(__file__).resolve().parent


# ── 1. Wire format ────────────────────────────────────────────────────────────

STATE_FMT, ACTION_FMT = "<59f", "<7f"
STATE_BYTES = struct.calcsize(STATE_FMT)  # 236
EB = 19    # player (10) + boss (9) floats; the rest are 8 threats x 5
B_HP = 14  # index of b_hp (boss HP ratio) in the 59-float state
IDLE = np.array([0, 0, 0, 0, 1, 0, 0], dtype=np.float32)  # no move, no buttons, aim right, no heal


def recv_exact(conn, n):
    """Read exactly n bytes. Returns None if the mod disconnects first."""
    buf = bytearray()
    while len(buf) < n:
        chunk = conn.recv(n - len(buf))
        if not chunk:
            return None
        buf.extend(chunk)
    return bytes(buf)


# ── 2. State -> model inputs ──────────────────────────────────────────────────

def preprocess(raw, eb_mean, eb_std):
    """Same steps as clean.py + train.py: z-score player+boss, sort threats nearest-first, presence mask.

    Returns numpy arrays with a batch dimension of 1: (1, 19), (1, 8, 5), (1, 8).
    """
    eb = (raw[:EB] - eb_mean) / eb_std
    threats = raw[EB:].reshape(8, 5)
    used = np.any(np.abs(threats[:, 1:]) > 1e-8, axis=-1)
    order = np.argsort(np.where(used, np.hypot(threats[:, 1], threats[:, 2]), np.inf))
    return eb[None], threats[order][None], used[order].astype(np.float32)[None]


# ── 3. Planner: policy for combat, world model for movement ───────────────────

class MovePlanner:
    """Policy for combat, world model for movement.

    1. Roll the policy forward H steps through the world model. That gives move and jump probabilities
       for each step, and the attack, aim and heal to use at each step.
    2. Sample N move + jump plans from those probabilities (attack, aim and heal fixed), imagine each with the
       world model, score it with the readout, keep the Q best and refit the probabilities. Repeat J times.
    3. Send the first step: planned move + jump, the policy's attack, aim and heal.

    With J = 0 (--rounds 0) step 2 is skipped and the policy's own moves are sent.
    """

    def __init__(self, model, H=8, N=128, J=3, Q=16, tau=0.05, w_boss=5.0, w_player=8.0, w_hit=3.0):
        self.model = model
        self.H, self.N, self.J, self.Q, self.tau = H, N, J, Q, tau
        self.w_boss, self.w_player, self.w_hit = w_boss, w_player, w_hit

    def _policy_prior(self, z0):
        """Step 1. Returns move probs (H, 3), jump probs (H,), combat actions (H, 5) = [dash, attack, aim_dx, aim_dy, heal]."""
        move, jump, combat = [], [], []
        z, h = z0, None
        for _ in range(self.H):
            mv_logits, btn_logits, aim = self.model.act(z)
            move_p, btn_p = F.softmax(mv_logits, -1)[0], torch.sigmoid(btn_logits)[0]   # btn_p: jump, dash, attack, heal
            fight = torch.cat([torch.zeros(1), (btn_p[2:3] > 0.5).float(), aim[0], (btn_p[3:4] > 0.5).float()])  # dash off, attack, aim, heal
            move.append(move_p)
            jump.append(btn_p[0])
            combat.append(fight)
            # Follow the policy's most likely action to get the next imagined state.
            a = torch.cat([(move_p.argmax() - 1).float().view(1), (btn_p[0:1] > 0.5).float(), fight])
            z, h = self.model.predict_next(z, a.unsqueeze(0), h)
        # Clamp so sampling still tries moves the policy thinks unlikely.
        move = torch.stack(move).clamp(0.05, 0.95)
        return move / move.sum(-1, keepdim=True), torch.stack(jump).clamp(0.05, 0.95), torch.stack(combat)

    def _imagine_costs(self, z_start, actions):
        """Imagine each of the N plans H steps ahead and add up its cost (lower = better)."""
        z, h = z_start, None
        costs = torch.zeros(self.N)
        for t in range(self.H):
            z, h = self.model.predict_next(z, actions[:, t], h)
            _, p_hp, imm_logit, dmg_logit, boss_hit_logit = self.model.readout(z)
            hurt = torch.sigmoid(dmg_logit) + 0.3 * torch.sigmoid(imm_logit)
            # Reward hitting the boss each step; boss HP itself changes too slowly to plan with.
            costs += -self.w_boss * torch.sigmoid(boss_hit_logit) - self.w_player * p_hp + self.w_hit * hurt
        return costs

    @torch.no_grad()
    def plan(self, z0, boss_hp):
        """Pick the action to send now. z0: (1, 64) latent of the current state."""
        if boss_hp <= 0.0:
            return IDLE.copy()

        move_probs, jump_probs, combat = self._policy_prior(z0)   # (H, 3), (H,), (H, 5)
        z_start = z0.expand(self.N, -1)
        fight = combat.expand(self.N, -1, -1)
        for _ in range(self.J):
            # Sample N move + jump plans; attack, aim and heal stay the policy's.
            move_idx = torch.multinomial(move_probs.repeat(self.N, 1), 1).view(self.N, self.H)
            jump = torch.bernoulli(jump_probs.expand(self.N, -1))
            actions = torch.cat([(move_idx.float() - 1).unsqueeze(-1), jump.unsqueeze(-1), fight], dim=-1)
            costs = self._imagine_costs(z_start, actions)

            # Refit the probabilities to the Q best plans, weighting better plans more.
            elite_costs, elite = torch.topk(costs, k=self.Q, largest=False)
            w = F.softmax(-elite_costs / self.tau, dim=0)
            move = (w[:, None, None] * F.one_hot(move_idx[elite], 3).float()).sum(0).clamp(0.05, 0.95)
            move_probs = move / move.sum(-1, keepdim=True)
            jump_probs = (w[:, None] * jump[elite]).sum(0).clamp(0.02, 0.98)

        a = np.empty(7, dtype=np.float32)
        a[0] = move_probs[0].argmax().item() - 1
        a[1] = float(jump_probs[0] > 0.5)
        a[2:] = combat[0].numpy()
        return a


# ── 4. Serving the mod ────────────────────────────────────────────────────────

def serve_connection(conn, model, planner, eb_mean, eb_std):
    """Answer one mod connection until it disconnects: state in, action out, every step."""
    steps, latencies_ms = 0, []
    while (raw := recv_exact(conn, STATE_BYTES)) is not None:
        t0 = time.perf_counter()
        state = np.frombuffer(raw, dtype="<f4").copy()
        eb, th, mask = (torch.from_numpy(x) for x in preprocess(state, eb_mean, eb_std))
        with torch.no_grad():
            z0 = model.encoder(eb, th, mask)
        action = planner.plan(z0, float(state[B_HP]))
        conn.sendall(struct.pack(ACTION_FMT, *action.tolist()))
        latencies_ms.append((time.perf_counter() - t0) * 1000)
        steps += 1
        if steps % 100 == 0:
            print(f"steps={steps} median_ms={np.median(latencies_ms[-100:]):.1f} last_action={np.round(action, 2)}")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=5555)
    parser.add_argument("--weights", default=HERE / "checkpoints/ac_jepa.pt")
    parser.add_argument("--npz", default=HERE / "data/processed/terraria_eoc_clean.npz")
    parser.add_argument("--H", type=int, default=8, help="planning: steps to look ahead (model was trained on 8)")
    parser.add_argument("--N", type=int, default=128, help="planning: action variations tried per round")
    parser.add_argument("--rounds", type=int, default=3, help="planning rounds; 0 = the policy's own moves")
    args = parser.parse_args()

    # The same z-score stats training used, so live inputs look like training inputs.
    data = np.load(args.npz)
    eb_mean, eb_std = data["eb_mean"].astype(np.float32), data["eb_std"].astype(np.float32)
    ckpt = torch.load(args.weights, map_location="cpu")
    model = TerrariaACJEPA().eval()
    model.load_state_dict(ckpt["model"])
    planner = MovePlanner(model, H=args.H, N=args.N, J=args.rounds)
    print(f"Loaded {args.weights} (epoch {ckpt['epoch']})")

    srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    srv.bind((args.host, args.port))
    srv.listen(1)
    print(f"Listening on {args.host}:{args.port} | policy: attack + aim, world model: movement "
          f"| {args.rounds} rounds, H={args.H}, N={args.N}")

    while True:
        conn, addr = srv.accept()
        conn.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)  # send each small reply at once
        print(f"Mod connected: {addr}")
        try:
            serve_connection(conn, model, planner, eb_mean, eb_std)
        except (ConnectionResetError, BrokenPipeError):
            pass
        finally:
            conn.close()
            print("Mod disconnected.")


if __name__ == "__main__":
    main()
