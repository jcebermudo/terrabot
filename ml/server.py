"""Live AC-JEPA + MPPI controller for the TerrabotStateTracker mod.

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


class PolicyPriorMPPI:
    """MPPI that starts from the imitation policy instead of random actions.

    1. Roll the policy forward through the world model for H steps: that is the starting plan.
    2. Sample N variations around it, imagine each with the model, keep the Q cheapest, refit. Repeat J times.
    With J=0 it just plays the imitation policy.
    """

    def __init__(self, model, device, H=8, N=128, J=3, Q=16, tau=0.05,
                 w_boss=5.0, w_player=8.0, w_hit=3.0, aim_sigma=0.35, move_only=False):
        self.move_only = move_only  # plan move + jump only; attack and aim stay the policy's
        self.model, self.device = model, device
        self.H, self.N, self.J, self.Q, self.tau = H, N, J, Q, tau
        self.w_boss, self.w_player, self.w_hit = w_boss, w_player, w_hit
        self.aim_sigma = aim_sigma

    def _policy_prior(self, z0):
        move, btn, theta = [], [], []
        z, h = z0, None
        for _ in range(self.H):
            mv_logits, btn_logits, aim = self.model.act(z)
            mp, bp = F.softmax(mv_logits, -1)[0], torch.sigmoid(btn_logits)[0]
            move.append(mp)
            btn.append(bp)
            theta.append(torch.atan2(aim[0, 1], aim[0, 0]))
            a = torch.cat([(mp.argmax() - 1).float().view(1), (bp > 0.5).float(), aim[0]])
            z, h = self.model.predict_next(z, a.unsqueeze(0), h)
        # Clamp so sampling still explores a little around the policy.
        move = torch.stack(move).clamp(0.05, 0.95)
        btn = torch.stack(btn).clamp(0.05, 0.95)
        btn[:, 1] = 0.0  # dash off: the demos never dash
        if self.move_only:
            btn[:, 2] = (btn[:, 2] > 0.5).float()  # attack: no sampling, policy decides
        return move / move.sum(-1, keepdim=True), btn, torch.stack(theta)

    @torch.no_grad()
    def plan(self, z0, boss_hp):
        if boss_hp <= 0.0:
            return np.array([0, 0, 0, 0, 1, 0], dtype=np.float32)  # no boss: idle

        move_probs, btn_probs, aim_theta = self._policy_prior(z0)
        z_start = z0.expand(self.N, -1)
        for _ in range(self.J):
            move_idx = torch.multinomial(
                move_probs.unsqueeze(0).expand(self.N, -1, -1).reshape(-1, 3), 1
            ).view(self.N, self.H)
            btns = torch.bernoulli(btn_probs.unsqueeze(0).expand(self.N, -1, -1))
            theta = aim_theta + (0.0 if self.move_only else self.aim_sigma) * torch.randn(self.N, self.H, device=self.device)
            aim = torch.stack([torch.cos(theta), torch.sin(theta)], dim=-1)
            actions = torch.cat([(move_idx.float() - 1).unsqueeze(-1), btns, aim], dim=-1)

            z, h = z_start, None
            costs = torch.zeros(self.N, device=self.device)
            for t in range(self.H):
                z, h = self.model.predict_next(z, actions[:, t], h)
                _, p_hp, imm_logit, dmg_logit, boss_hit_logit = self.model.readout(z)
                hurt = torch.sigmoid(dmg_logit) + 0.3 * torch.sigmoid(imm_logit)
                # Reward hitting the boss each step; boss HP itself changes too slowly to plan with.
                costs += -self.w_boss * torch.sigmoid(boss_hit_logit) - self.w_player * p_hp + self.w_hit * hurt

            elite_costs, elite = torch.topk(costs, k=self.Q, largest=False)
            w = F.softmax(-elite_costs / self.tau, dim=0)[:, None, None]
            move = (w * F.one_hot(move_idx[elite], 3).float()).sum(0).clamp(0.05, 0.95)
            move_probs = move / move.sum(-1, keepdim=True)
            btn_probs = (w * btns[elite]).sum(0).clamp(0.02, 0.98)
            btn_probs[:, 1] = 0.0
            if self.move_only:
                btn_probs[:, 2] = btns[0, :, 2]  # keep the policy's attack
                continue  # keep the policy's aim
            mean_aim = (w * aim[elite]).sum(0)
            aim_theta = torch.atan2(mean_aim[:, 1], mean_aim[:, 0])

        a = np.empty(6, dtype=np.float32)
        a[0] = move_probs[0].argmax().item() - 1
        a[1:4] = (btn_probs[0] > 0.5).float().cpu().numpy()
        a[4], a[5] = np.cos(aim_theta[0].item()), np.sin(aim_theta[0].item())
        return a


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--host", default="127.0.0.1")
    p.add_argument("--port", type=int, default=5555)
    p.add_argument("--weights", default=HERE / "checkpoints/ac_jepa.pt")
    p.add_argument("--npz", default=HERE / "data/processed/terraria_eoc_clean.npz")
    p.add_argument("--device", default="cpu", choices=["cpu", "mps", "cuda"])
    p.add_argument("--H", type=int, default=8, help="planning: steps to look ahead (model was trained on 8)")
    p.add_argument("--N", type=int, default=128, help="planning: action variations tried per round")
    p.add_argument("--leash", type=float, default=0.45,
                   help="if |p_pos_x| goes past this, walk back toward the arena center (demos stayed within about 0.45); 0 = off")
    p.add_argument("--mode", default="split", choices=["split", "policy", "full"],
                   help="split: policy attacks and aims, world model plans movement and jumping. "
                        "policy: imitation policy only. full: world model plans every action")
    p.add_argument("--rounds", type=int, default=3, help="planning rounds (split and full modes)")
    args = p.parse_args()

    device = torch.device(args.device)
    data = np.load(args.npz)
    eb_mean, eb_std = data["eb_mean"].astype(np.float32), data["eb_std"].astype(np.float32)
    ckpt = torch.load(args.weights, map_location=device)
    model = TerrariaACJEPA().to(device).eval()
    model.load_state_dict(ckpt["model"])
    planner = PolicyPriorMPPI(model, device, H=args.H, N=args.N, J=0 if args.mode == "policy" else args.rounds,
                              move_only=args.mode == "split")
    print(f"Loaded {args.weights} (epoch {ckpt['epoch']})")

    srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    srv.bind((args.host, args.port))
    srv.listen(1)
    mode = {"split": "split (policy: attack + aim, world model: movement)", "policy": "policy only",
            "full": "full planning"}[args.mode]
    if args.mode != "policy":
        mode += f" | {args.rounds} rounds, H={args.H}, N={args.N}"
    print(f"Listening on {args.host}:{args.port} | device={device} | {mode}")

    while True:
        conn, addr = srv.accept()
        conn.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        print(f"Mod connected: {addr}")
        steps, lat = 0, []
        try:
            while (raw := recv_exact(conn, STATE_BYTES)) is not None:
                t0 = time.perf_counter()
                state = np.frombuffer(raw, dtype="<f4").copy()
                eb, th, mask = (torch.from_numpy(x).to(device) for x in preprocess(state, eb_mean, eb_std))
                with torch.no_grad():
                    z0 = model.encoder(eb, th, mask)
                action = planner.plan(z0, float(state[B_HP]))
                # ponytail: hard rule, not learned. The model never saw states outside the demo range, so it can't
                # find its way back once it leaves; remove when demos/AI runs cover the whole arena.
                if args.leash and abs(state[0]) > args.leash:
                    action[0] = -np.sign(state[0])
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
