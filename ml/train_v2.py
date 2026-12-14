"""Step 2 for the NEW model: train it, in two phases.

Run from anywhere:
    python ml/train_v2.py              phase 1: learn from recordings  -> checkpoints/terrabot_v2.pt
    python ml/train_v2.py --phase 2    phase 2: practice in imagination -> checkpoints/terrabot_v2_rl.pt

How it fits with the other files:
    clean_v2.py   made the dataset (data/processed/terrabot_v2.npz)
    model_v2.py   the network being trained
    train.py      the current model's training; this file reuses its losses and fight split
    server.py     plays with the result:  python server.py --v2 [--weights checkpoints/terrabot_v2_rl.pt]

Phase 1 trains every part on recorded 16-step clips (notes/ARCHITECTURE_V2.md, Lesson 5):
    predictor (JEPA) + VICReg   all fights
    readout, reward, done       all fights
    value                       all fights: learns the real return-to-go that clean_v2.py computed
    policy                      only won human fights (the copy flag)

Phase 2 freezes everything but the policy. From real moments, the policy plays inside the world model
for a few steps; the imagined fight is scored with the reward, done and value heads; the policy is nudged
toward higher scores. A brake keeps it close to the phase-1 policy, so it doesn't wander into play the
world model has never seen.
"""
import argparse
import copy
import time
from pathlib import Path

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F
from torch.utils.data import DataLoader, Dataset, Subset

import train  # prediction_loss, vicreg_loss, readout_loss, imitation_loss, split_by_fight
from clean_v2 import GAMMA, TOKEN_KEYS
from model_v2 import TerrabotV2

HERE = Path(__file__).resolve().parent
STEP_KEYS = TOKEN_KEYS + ["actions", "aux", "reward", "term", "ret", "copy"]


# ── 1. Dataset: 16-step clips that never cross fights ─────────────────────────

class ClipDataset(Dataset):
    def __init__(self, npz_path, seq_len=16):
        data = np.load(npz_path)
        self.arrays = {k: data[k] for k in STEP_KEYS}
        self.copy = self.arrays["copy"]
        self.ep_starts = data["ep_starts"]
        self.valid_starts = [s for start, length in zip(data["ep_starts"], data["ep_lengths"])
                             for s in range(int(start), int(start + length - seq_len + 1))]
        self.seq_len = seq_len

    def __len__(self):
        return len(self.valid_starts)

    def __getitem__(self, idx):
        s = self.valid_starts[idx]
        return {k: torch.from_numpy(v[s:s + self.seq_len]) for k, v in self.arrays.items()}


# ── 2. Phase 1 losses ─────────────────────────────────────────────────────────

WEIGHTS = {"pred": 1.0, "var": 16.0, "cov": 8.0, "sim": 12.0, "aux": 5.0, "bc": 2.0,
           "reward": 5.0, "done": 1.0, "value": 0.2}


def phase1_losses(model, b, K=8):
    z = model.encoder({k: b[k] for k in TOKEN_KEYS})                # (B, T, 64)
    act = b["actions"]
    z_now, a_now = z[:, :-1], act[:, :-1]                            # the last step has no "next"
    parts = {
        "pred": train.prediction_loss(model, z, act, K),
        **dict(zip(["var", "cov"], train.vicreg_loss(z.reshape(-1, model.latent_dim)))),
        "sim": F.mse_loss(z[:, :-1], z[:, 1:]),
        "aux": train.readout_loss(model, z, b["aux"]),
        "bc": train.imitation_loss(model, z, act, b["copy"]),
        "reward": F.mse_loss(model.reward(z_now, a_now), b["reward"][:, :-1]),
        "done": F.binary_cross_entropy_with_logits(model.done_logit(z_now, a_now), b["term"][:, :-1]),
        # ponytail: Monte Carlo return as the target (exact, since recordings hold whole fights).
        # Switch to TD (reward + GAMMA * next value) once imagined fights train the value too.
        "value": F.mse_loss(model.value(z), b["ret"]),
    }
    total = sum(WEIGHTS[k] * v for k, v in parts.items())
    return total, {"total": total.item(), **{k: v.item() for k, v in parts.items()}}


# ── 3. Phase 2: practice in imagination ───────────────────────────────────────

def soft_action(model, z):
    """The policy's action, with a gradient: hard choices going forward, probabilities going back.

    This trick ("straight-through") lets the score flow back into the policy through its choices.
    Dash stays 0, like in live play.
    """
    mv_logits, btn_logits, aim = model.act(z)
    mv = F.softmax(mv_logits, -1)
    mv = F.one_hot(mv.argmax(-1), 3).float() + mv - mv.detach()
    btn = torch.sigmoid(btn_logits)
    btn = (btn > 0.5).float() + btn - btn.detach()
    move_x = mv[..., 2:3] - mv[..., 0:1]
    return torch.cat([move_x, btn[..., 0:1], torch.zeros_like(move_x), btn[..., 2:3], aim, btn[..., 3:4]], -1)


def imagine(model, z, H):
    """Play H imagined steps from z. Returns each start's score: rewards (while alive) + value at the end."""
    score, alive, disc, h = 0.0, torch.ones(z.shape[0], device=z.device), 1.0, None
    zs = []
    for _ in range(H):
        zs.append(z)
        a = soft_action(model, z)
        score = score + disc * alive * model.reward(z, a)
        alive = alive * (1 - torch.sigmoid(model.done_logit(z, a)))
        z, h = model.predict_next(z, a, h)
        disc *= GAMMA
    return score + disc * alive * model.value(z), torch.cat(zs)


def brake(model, prior, z):
    """How far the policy has moved from the phase-1 policy, at these moments."""
    mv, btn, aim = model.act(z)
    with torch.no_grad():
        mv0, btn0, aim0 = prior.act(z)
    return (F.kl_div(F.log_softmax(mv, -1), F.softmax(mv0, -1), reduction="batchmean")
            + F.binary_cross_entropy_with_logits(btn, torch.sigmoid(btn0))
            - F.binary_cross_entropy_with_logits(btn0, torch.sigmoid(btn0))   # = 0 when equal
            + F.mse_loss(aim, aim0))


def phase2(model, train_dl, val_dl, device, ckpt_out, epochs, lr, H, brake_w):
    prior = copy.deepcopy(model).eval()
    for p in model.parameters():
        p.requires_grad_(False)
    for p in model.policy.parameters():
        p.requires_grad_(True)
    opt = torch.optim.AdamW(model.policy.parameters(), lr=lr)

    def starts(b):
        with torch.no_grad():
            return model.encoder({k: b[k].to(device) for k in TOKEN_KEYS}).reshape(-1, model.latent_dim)

    def val_score(m):
        with torch.no_grad():
            return float(np.mean([imagine(m, starts(b), H)[0].mean().item() for b in val_dl]))

    print(f"imagined score on held-out moments: phase-1 policy {val_score(prior):.3f}")
    for epoch in range(1, epochs + 1):
        t0 = time.time()
        for b in train_dl:
            score, visited = imagine(model, starts(b), H)
            loss = -score.mean() + brake_w * brake(model, prior, visited.detach())
            opt.zero_grad()
            loss.backward()
            nn.utils.clip_grad_norm_(model.policy.parameters(), 1.0)
            opt.step()
        with torch.no_grad():
            drift = float(np.mean([brake(model, prior, starts(b)).item() for b in val_dl]))
        print(f"epoch {epoch:2d} | imagined score {val_score(model):.3f} | drift from phase 1 {drift:.3f} "
              f"| {time.time() - t0:.0f}s")
    torch.save({"model": model.state_dict(), "epoch": epochs, "phase": 2}, ckpt_out)
    print(f"Saved {ckpt_out}. Compare live: python server.py --v2 --weights {ckpt_out}")


# ── 4. Training loop ──────────────────────────────────────────────────────────

def run_epoch(model, opt, dl, device, is_train):
    model.train(is_train)
    sums, n = {}, 0
    with torch.set_grad_enabled(is_train):
        for b in dl:
            loss, parts = phase1_losses(model, {k: v.to(device) for k, v in b.items()})
            if is_train:
                opt.zero_grad()
                loss.backward()
                nn.utils.clip_grad_norm_(model.parameters(), 1.0)
                opt.step()
            for k, v in parts.items():
                sums[k] = sums.get(k, 0.0) + v
            n += 1
    return {k: v / n for k, v in sums.items()}


def main(args):
    device = "cuda" if torch.cuda.is_available() else "mps" if torch.backends.mps.is_available() else "cpu"
    torch.manual_seed(args.seed)
    ds = ClipDataset(args.npz)
    if len(ds.ep_starts) <= args.val:
        raise SystemExit(f"Only {len(ds.ep_starts)} fights; need more than --val ({args.val}).")
    is_val, val_fights = train.split_by_fight(ds, args.val, args.seed)
    train_dl = DataLoader(Subset(ds, np.where(~is_val)[0]), batch_size=args.batch, shuffle=True, drop_last=True)
    val_dl = DataLoader(Subset(ds, np.where(is_val)[0]), batch_size=args.batch)
    print(f"device={device}  fights={len(ds.ep_starts)}  val fights={sorted(val_fights.tolist())}")

    model = TerrabotV2().to(device)
    if args.phase == 2:
        model.load_state_dict(torch.load(args.ckpt, map_location=device)["model"])
        return phase2(model, train_dl, val_dl, device, args.rl_ckpt, args.epochs, args.lr / 3, args.H, args.brake)

    opt = torch.optim.AdamW(model.parameters(), lr=args.lr)
    Path(args.ckpt).parent.mkdir(parents=True, exist_ok=True)
    best, stale = float("inf"), 0
    for epoch in range(1, args.epochs + 1):
        t0 = time.time()
        tr = run_epoch(model, opt, train_dl, device, True)
        va = run_epoch(model, opt, val_dl, device, False)
        # Skills on held-out fights (VICReg terms left out: they behave differently on small batches).
        score = sum(va[k] for k in ["pred", "aux", "bc", "reward", "done"]) + 0.1 * va["value"]
        saved = ""
        if score < best:
            best, stale, saved = score, 0, " *saved*"
            torch.save({"model": model.state_dict(), "epoch": epoch, "val": va, "phase": 1}, args.ckpt)
        else:
            stale += 1
        print(f"epoch {epoch:2d} | train {tr['total']:.3f} | val pred {va['pred']:.3f} aux {va['aux']:.3f} "
              f"bc {va['bc']:.3f} reward {va['reward']:.4f} done {va['done']:.4f} value {va['value']:.3f} "
              f"| score {score:.3f} | {time.time() - t0:.0f}s{saved}")
        if stale >= args.patience:
            print(f"early stop: no improvement for {args.patience} epochs")
            break
    print(f"Best score {best:.3f}, saved to {args.ckpt}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--phase", type=int, default=1, choices=[1, 2])
    parser.add_argument("--npz", default=HERE / "data/processed/terrabot_v2.npz")
    parser.add_argument("--ckpt", default=HERE / "checkpoints/terrabot_v2.pt", help="phase 1 output, phase 2 input")
    parser.add_argument("--rl-ckpt", default=HERE / "checkpoints/terrabot_v2_rl.pt", help="phase 2 output")
    parser.add_argument("--epochs", type=int, default=20)
    parser.add_argument("--batch", type=int, default=128)
    parser.add_argument("--lr", type=float, default=1e-3)
    parser.add_argument("--val", type=int, default=4, help="whole fights held out for validation")
    parser.add_argument("--patience", type=int, default=4)
    parser.add_argument("--seed", type=int, default=0)
    parser.add_argument("--H", type=int, default=8, help="phase 2: imagined steps per practice run")
    parser.add_argument("--brake", type=float, default=1.0, help="phase 2: how strongly to stay close to phase 1")
    main(parser.parse_args())
