"""Live AC-JEPA + MPPI controller for the TerrabotStateTracker mod.

Protocol (TCP, little-endian float32, one request in flight):
  mod -> server: 58 floats (232 bytes), same order as the CSV state columns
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
STATE_FMT, ACTION_FMT = "<58f", "<6f"
STATE_BYTES = struct.calcsize(STATE_FMT)  # 232
B_HP = 14  # index of b_hp in the 58-float state


def recv_exact(conn, n):
    buf = bytearray()
    while len(buf) < n:
        chunk = conn.recv(n - len(buf))
        if not chunk:
            return None
        buf.extend(chunk)
    return bytes(buf)


def preprocess(raw, eb_mean, eb_std):
    """Same steps as training: z-score ego+boss, sort threats by distance, presence mask."""
    eb = (raw[:18] - eb_mean) / eb_std
    th = raw[18:].reshape(8, 5)
    present = np.any(np.abs(th[:, 1:]) > 1e-8, axis=-1)
    order = np.argsort(np.where(present, np.hypot(th[:, 1], th[:, 2]), np.inf))
    return eb[None], th[order][None], present[order].astype(np.float32)[None]


class WarmStartHybridMPPI:
    def __init__(self, model, device, H=8, N=128, J=3, Q=16, tau=0.05,
                 w_boss=5.0, w_player=8.0, w_hit=3.0, aim_sigma=0.35):
        self.model, self.device = model, device
        self.H, self.N, self.J, self.Q, self.tau = H, N, J, Q, tau
        self.w_boss, self.w_player, self.w_hit = w_boss, w_player, w_hit
        self.aim_sigma = aim_sigma
        self.prev_boss_hp = 0.0
        self.reset()

    def _prior(self, rows):
        # [jump, dash, attack]; dash is off because the demos never dash
        return torch.tensor([0.15, 0.0, 0.80], device=self.device).repeat(rows, 1)

    def reset(self):
        self.move_probs = torch.full((self.H, 3), 1 / 3, device=self.device)
        self.btn_probs = self._prior(self.H)
        self.aim_theta = torch.zeros(self.H, device=self.device)

    def _warm_shift(self):
        # Reuse last plan shifted by one step; pad the end with the prior.
        self.move_probs = torch.cat([self.move_probs[1:], torch.full((1, 3), 1 / 3, device=self.device)])
        self.btn_probs = torch.cat([self.btn_probs[1:], self._prior(1)])
        self.aim_theta = torch.cat([self.aim_theta[1:], self.aim_theta[-1:]])

    @torch.no_grad()
    def plan(self, z0, boss_hp):
        if boss_hp <= 0.0 or boss_hp > self.prev_boss_hp + 0.25:  # no boss, or a new fight
            self.reset()
        else:
            self._warm_shift()
        self.prev_boss_hp = boss_hp
        if boss_hp <= 0.0:
            return np.array([0, 0, 0, 0, 1, 0], dtype=np.float32)  # idle

        z_start = z0.expand(self.N, -1)
        for _ in range(self.J):
            move_idx = torch.multinomial(
                self.move_probs.unsqueeze(0).expand(self.N, -1, -1).reshape(-1, 3), 1
            ).view(self.N, self.H)
            btns = torch.bernoulli(self.btn_probs.unsqueeze(0).expand(self.N, -1, -1))
            theta = self.aim_theta + self.aim_sigma * torch.randn(self.N, self.H, device=self.device)
            aim = torch.stack([torch.cos(theta), torch.sin(theta)], dim=-1)
            actions = torch.cat([(move_idx.float() - 1).unsqueeze(-1), btns, aim], dim=-1)

            z, h = z_start, None
            costs = torch.zeros(self.N, device=self.device)
            for t in range(self.H):
                z, h = self.model.predict_next(z, actions[:, t], h)
                b_hp, p_hp, imm_logit, dmg_logit = self.model.readout(z)
                hurt = torch.sigmoid(dmg_logit) + 0.3 * torch.sigmoid(imm_logit)
                costs += self.w_boss * b_hp - self.w_player * p_hp + self.w_hit * hurt

            elite_costs, elite = torch.topk(costs, k=self.Q, largest=False)
            w = F.softmax(-elite_costs / self.tau, dim=0)[:, None, None]
            move = (w * F.one_hot(move_idx[elite], 3).float()).sum(0).clamp(0.05, 0.90)
            self.move_probs = move / move.sum(-1, keepdim=True)
            self.btn_probs = (w * btns[elite]).sum(0).clamp(0.02, 0.98)
            self.btn_probs[:, 1] = 0.0
            mean_aim = (w * aim[elite]).sum(0)
            self.aim_theta = torch.atan2(mean_aim[:, 1], mean_aim[:, 0])

        a = np.empty(6, dtype=np.float32)
        a[0] = self.move_probs[0].argmax().item() - 1
        a[1:4] = (self.btn_probs[0] > 0.5).float().cpu().numpy()
        a[4], a[5] = np.cos(self.aim_theta[0].item()), np.sin(self.aim_theta[0].item())
        return a


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--host", default="127.0.0.1")
    p.add_argument("--port", type=int, default=5555)
    p.add_argument("--weights", default=HERE / "checkpoints/ac_jepa.pt")
    p.add_argument("--npz", default=HERE / "data/processed/terraria_eoc_clean.npz")
    p.add_argument("--device", default="cpu", choices=["cpu", "mps", "cuda"])
    p.add_argument("--H", type=int, default=8, help="planning horizon; model was trained on 8-step rollouts")
    p.add_argument("--N", type=int, default=128)
    p.add_argument("--J", type=int, default=3)
    args = p.parse_args()

    device = torch.device(args.device)
    data = np.load(args.npz)
    eb_mean, eb_std = data["eb_mean"].astype(np.float32), data["eb_std"].astype(np.float32)
    ckpt = torch.load(args.weights, map_location=device)
    model = TerrariaACJEPA().to(device).eval()
    model.load_state_dict(ckpt["model"])
    planner = WarmStartHybridMPPI(model, device, H=args.H, N=args.N, J=args.J)
    print(f"Loaded {args.weights} (epoch {ckpt['epoch']})")

    srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    srv.bind((args.host, args.port))
    srv.listen(1)
    print(f"Listening on {args.host}:{args.port} | device={device} H={args.H} N={args.N} J={args.J}")

    while True:
        conn, addr = srv.accept()
        conn.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        planner.reset()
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
