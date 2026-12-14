"""Live AC-JEPA controller for the TerrabotStateTracker mod: policy for combat, world model for movement.

Protocol (TCP, little-endian float32, one request in flight):
  mod -> server: 59 floats (236 bytes), same order as the CSV state columns
  server -> mod: 6 floats (24 bytes): move_x, jump, dash, attack, aim_dx, aim_dy

Run from ml/:  python server.py   (then press the agent key in game)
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
STATE_FMT, ACTION_FMT = "<59f", "<6f"
STATE_BYTES = struct.calcsize(STATE_FMT)  # 236
EB = 19  # player (10) + boss (9) floats; the rest are 8 threats x 5
B_HP = 14  # index of b_hp in the 59-float state


def recv_exact(conn, n):
    buf = bytearray()
    while len(buf) < n:
        chunk = conn.recv(n - len(buf))
        if not chunk:
            return None
        buf.extend(chunk)
    return bytes(buf)


def preprocess(raw, eb_mean, eb_std):
    """Same steps as training: z-score player+boss, sort threats by distance, presence mask."""
    eb = (raw[:EB] - eb_mean) / eb_std
    th = raw[EB:].reshape(8, 5)
    present = np.any(np.abs(th[:, 1:]) > 1e-8, axis=-1)
    order = np.argsort(np.where(present, np.hypot(th[:, 1], th[:, 2]), np.inf))
    return eb[None], th[order][None], present[order].astype(np.float32)[None]


class MovePlanner:
    """Policy for combat, world model for movement.

    1. Roll the policy forward H steps through the world model. That gives move and jump probabilities
       for each step, and the attack and aim to use at each step.
    2. Sample N move + jump plans from those probabilities (attack and aim fixed), imagine each with the
       world model, score it with the readout, keep the Q best and refit the probabilities. Repeat J times.
    3. Send the first step: planned move + jump, the policy's attack + aim.
    """

    def __init__(self, model, H=8, N=128, J=3, Q=16, tau=0.05, w_boss=5.0, w_player=8.0, w_hit=3.0):
        self.model = model
        self.H, self.N, self.J, self.Q, self.tau = H, N, J, Q, tau
        self.w_boss, self.w_player, self.w_hit = w_boss, w_player, w_hit

    def _policy_prior(self, z0):
        move, jump, combat = [], [], []
        z, h = z0, None
        for _ in range(self.H):
            mv_logits, btn_logits, aim = self.model.act(z)
            mp, bp = F.softmax(mv_logits, -1)[0], torch.sigmoid(btn_logits)[0]   # bp: jump, dash, attack
            fight = torch.cat([torch.zeros(1), (bp[2:3] > 0.5).float(), aim[0]])  # dash off, attack, aim
            move.append(mp)
            jump.append(bp[0])
            combat.append(fight)
            a = torch.cat([(mp.argmax() - 1).float().view(1), (bp[0:1] > 0.5).float(), fight])
            z, h = self.model.predict_next(z, a.unsqueeze(0), h)
        # Clamp so sampling still tries moves the policy thinks unlikely.
        move = torch.stack(move).clamp(0.05, 0.95)
        return move / move.sum(-1, keepdim=True), torch.stack(jump).clamp(0.05, 0.95), torch.stack(combat)

    @torch.no_grad()
    def plan(self, z0, boss_hp):
        if boss_hp <= 0.0:
            return np.array([0, 0, 0, 0, 1, 0], dtype=np.float32)  # no boss: idle

        move_probs, jump_probs, combat = self._policy_prior(z0)   # (H, 3), (H,), (H, 4)
        z_start = z0.expand(self.N, -1)
        fight = combat.expand(self.N, -1, -1)
        for _ in range(self.J):
            move_idx = torch.multinomial(move_probs.repeat(self.N, 1), 1).view(self.N, self.H)
            jump = torch.bernoulli(jump_probs.expand(self.N, -1))
            actions = torch.cat([(move_idx.float() - 1).unsqueeze(-1), jump.unsqueeze(-1), fight], dim=-1)

            z, h = z_start, None
            costs = torch.zeros(self.N)
            for t in range(self.H):
                z, h = self.model.predict_next(z, actions[:, t], h)
                _, p_hp, imm_logit, dmg_logit, boss_hit_logit = self.model.readout(z)
                hurt = torch.sigmoid(dmg_logit) + 0.3 * torch.sigmoid(imm_logit)
                # Reward hitting the boss each step; boss HP itself changes too slowly to plan with.
                costs += -self.w_boss * torch.sigmoid(boss_hit_logit) - self.w_player * p_hp + self.w_hit * hurt

            elite_costs, elite = torch.topk(costs, k=self.Q, largest=False)
            w = F.softmax(-elite_costs / self.tau, dim=0)
            move = (w[:, None, None] * F.one_hot(move_idx[elite], 3).float()).sum(0).clamp(0.05, 0.95)
            move_probs = move / move.sum(-1, keepdim=True)
            jump_probs = (w[:, None] * jump[elite]).sum(0).clamp(0.02, 0.98)

        a = np.empty(6, dtype=np.float32)
        a[0] = move_probs[0].argmax().item() - 1
        a[1] = float(jump_probs[0] > 0.5)
        a[2:] = combat[0].numpy()
        return a


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--host", default="127.0.0.1")
    p.add_argument("--port", type=int, default=5555)
    p.add_argument("--weights", default=HERE / "checkpoints/ac_jepa.pt")
    p.add_argument("--npz", default=HERE / "data/processed/terraria_eoc_clean.npz")
    p.add_argument("--H", type=int, default=8, help="planning: steps to look ahead (model was trained on 8)")
    p.add_argument("--N", type=int, default=128, help="planning: action variations tried per round")
    p.add_argument("--rounds", type=int, default=3, help="planning rounds; 0 = the policy's own moves")
    args = p.parse_args()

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
        conn.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        print(f"Mod connected: {addr}")
        steps, lat = 0, []
        try:
            while (raw := recv_exact(conn, STATE_BYTES)) is not None:
                t0 = time.perf_counter()
                state = np.frombuffer(raw, dtype="<f4").copy()
                eb, th, mask = (torch.from_numpy(x) for x in preprocess(state, eb_mean, eb_std))
                with torch.no_grad():
                    z0 = model.encoder(eb, th, mask)
                action = planner.plan(z0, float(state[B_HP]))
                conn.sendall(struct.pack(ACTION_FMT, *action.tolist()))
                lat.append((time.perf_counter() - t0) * 1000)
                steps += 1
                if steps % 100 == 0:
                    print(f"steps={steps} median_ms={np.median(lat[-100:]):.1f} last_action={np.round(action, 2)}")
        except (ConnectionResetError, BrokenPipeError):
            pass
        finally:
            conn.close()
            print("Mod disconnected.")


if __name__ == "__main__":
    main()
