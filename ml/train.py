"""Step 2 of training: teach the model from the dataset made by clean.py.

Run from anywhere:  python ml/train.py

How it fits with the other files:
    clean.py   made the dataset this file reads
    model.py   the network being trained
    server.py  loads the checkpoint this file saves, to play live

What goes in:   ml/data/processed/terraria_eoc_clean.npz
What comes out: ml/checkpoints/ac_jepa.pt  (the best epoch; overwritten each run)

The fights are cut into short overlapping 16-step clips. A few whole fights are held out
("validation") to check the model on fights it never trained on. After every pass over the
training clips (an "epoch") the model is scored on those held-out fights; the best one is
saved, and training stops early once the score stops improving.
"""
import argparse
import time
from pathlib import Path

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F
from torch.utils.data import DataLoader, Dataset, Subset

from model import TerrariaACJEPA

HERE = Path(__file__).resolve().parent


# ── 1. Dataset: the .npz file -> 16-step clips ────────────────────────────────

class TerrariaTrajectoryDataset(Dataset):
    """Serves overlapping 16-step clips that never cross from one fight into the next.

    A fight of 1,000 steps gives 985 clips: starting at step 0, 1, 2, ..., 984.
    Each clip is a tuple of 6 tensors, all with 16 rows (one per step):
      ego_boss (16, 19), threats (16, 8, 5), threat_mask (16, 8), actions (16, 7), aux (16, 5), copy (16,)
    """

    def __init__(self, npz_path, seq_len=16):
        data = np.load(npz_path)
        # Z-score player+boss numbers with the stats clean.py saved (server.py does the same live).
        self.ego_boss = (data["ego_boss"] - data["eb_mean"]) / data["eb_std"]
        self.threats = data["threats"]          # (N, 8, 5) already on a small scale, no z-score
        self.threat_mask = data["threat_mask"]  # (N, 8)    1 = slot used, 0 = empty
        self.actions = data["actions"]          # (N, 7)    [move_x, jump, dash, attack, aim_dx, aim_dy, heal]
        self.aux = data["aux"]                  # (N, 5)    [b_hp, p_hp, p_immune, player_hit, boss_hit]
        # (N,) 1 = policy may imitate this step (won human fights). Older files: copy everything.
        self.copy = data["copy"] if "copy" in data else np.ones(len(self.actions), np.float32)
        self.ep_starts = data["ep_starts"]      # row where each fight starts
        self.seq_len = seq_len

        # Every row a clip may start at, without running past the end of its fight.
        self.valid_starts = []
        for start, length in zip(data["ep_starts"], data["ep_lengths"]):
            if length >= seq_len:
                self.valid_starts.extend(range(int(start), int(start + length - seq_len + 1)))

    def __len__(self):
        return len(self.valid_starts)

    def __getitem__(self, idx):
        start = self.valid_starts[idx]
        end = start + self.seq_len
        return tuple(torch.from_numpy(x[start:end]) for x in
                     (self.ego_boss, self.threats, self.threat_mask, self.actions, self.aux, self.copy))


# ── 2. Losses: what "good" means for the model ────────────────────────────────
# Training adds up several losses (errors). Each pushes the model toward one skill.
# The weights (alpha, beta, ...) in compute_losses set how much each one counts.
# Shapes: B = clips in the batch, T = 16 steps per clip.

def move_classes(move_x):
    """Turn move_x {-1, 0, 1} into class numbers {0, 1, 2} (left, none, right)."""
    return (move_x.round().long() + 1).clamp(0, 2)


# Which action columns are on/off buttons: jump, dash, attack, heal (aim sits between attack and heal).
BUTTONS = [1, 2, 3, 6]


def prediction_loss(model, z, act, K):
    """World model: imagine K steps ahead with the real actions, compare with the real latents.

    Every step that still has K real steps after it is used as a starting point.
    """
    T = z.shape[1]
    max_start = T - K
    loss, h = 0.0, None
    z_hat = z[:, :max_start].reshape(-1, model.latent_dim)          # starting points
    for k in range(1, K + 1):
        a_step = act[:, k - 1 : max_start + k - 1].reshape(-1, act.shape[-1])   # the action taken at step k-1
        z_hat, h = model.predict_next(z_hat, a_step, h)              # imagine one more step
        # .detach() on the target = "don't change the target to match the guess". Without it, the
        # easiest fix would be to make all latents alike instead of predicting better.
        z_target = z[:, k : max_start + k].reshape(-1, model.latent_dim).detach()
        loss = loss + F.mse_loss(z_hat, z_target)
    return loss / K


def vicreg_loss(z_flat, gamma=1.0, eps=1e-4):
    """Stops the "collapse" shortcut, where the encoder outputs the same z for every state.

    That would make prediction trivially perfect ("next z = same z") but useless. So:
      - variance term:   every one of the 64 latent numbers must vary across states
                         (standard deviation of at least `gamma`),
      - covariance term: latent numbers shouldn't copy each other (no redundant dimensions).
    Returns (variance loss, covariance loss).
    """
    std = torch.sqrt(z_flat.var(dim=0, unbiased=False) + eps)
    l_var = F.relu(gamma - std).mean()        # only penalize dimensions with std below gamma
    zc = z_flat - z_flat.mean(dim=0, keepdim=True)
    n, d = zc.shape
    cov = (zc.T @ zc) / max(n - 1, 1)         # (64, 64) how much each pair moves together
    off_diag = cov - torch.diag(torch.diag(cov))
    return l_var, (off_diag ** 2).sum() / (d * (d - 1))


def inverse_model_loss(model, z, act):
    """From (z_t, z_t+1), guess the action taken in between: move, buttons, aim."""
    feats = model.idm_trunk(torch.cat([z[:, :-1], z[:, 1:]], dim=-1))
    real = act[:, :-1]
    return (
        F.cross_entropy(model.idm_move(feats).reshape(-1, 3), move_classes(real[..., 0]).reshape(-1))
        + F.binary_cross_entropy_with_logits(model.idm_btns(feats), real[..., BUTTONS])
        + F.mse_loss(F.normalize(model.idm_aim(feats), dim=-1), real[..., 4:6])
    )


def readout_loss(model, z, aux):
    """HP and hit events must be readable from z (the planner scores futures with them)."""
    b_hp, p_hp, p_imm_logit, dmg_logit, boss_hit_logit = model.readout(z)
    return (
        F.mse_loss(b_hp, aux[..., 0])                                       # boss HP
        + F.mse_loss(p_hp, aux[..., 1])                                     # player HP
        + F.binary_cross_entropy_with_logits(p_imm_logit, aux[..., 2])      # player immune
        + F.binary_cross_entropy_with_logits(dmg_logit, aux[..., 3])        # player got hit
        + F.binary_cross_entropy_with_logits(boss_hit_logit, aux[..., 4])   # boss got hit
    )


def imitation_loss(model, z, act, copy):
    """Policy: predict the human's next action from z_t ("behavior cloning", "bc").

    Only steps flagged "copy" (won human fights) count. AI runs and deaths still teach
    the other losses.
    """
    mv_logits, btn_logits, aim_pred = model.act(z)
    per_step = (
        F.cross_entropy(mv_logits.reshape(-1, 3), move_classes(act[..., 0]).reshape(-1), reduction="none")
        .reshape(copy.shape)
        + F.binary_cross_entropy_with_logits(btn_logits, act[..., BUTTONS], reduction="none").mean(-1)
        + F.mse_loss(aim_pred, act[..., 4:6], reduction="none").mean(-1)
    )
    return (per_step * copy).sum() / copy.sum().clamp(min=1.0)


def compute_losses(model, batch, K=8, alpha=16.0, beta=8.0, delta=12.0, omega=2.0, aux_w=5.0, bc_w=2.0):
    """All losses for one batch of clips. Returns (total loss to minimize, dict of parts for printing).

    K = how many steps ahead the world model must predict.
    """
    eb, th, mask, act, aux, copy = batch     # each has shape (B, T, ...)
    z = model.encoder(eb, th, mask)          # (B, T, 64): a latent for every step of every clip

    l_pred = prediction_loss(model, z, act, K)
    l_var, l_cov = vicreg_loss(z.reshape(-1, model.latent_dim))
    l_sim = F.mse_loss(z[:, :-1], z[:, 1:])  # neighboring steps should have similar latents
    l_idm = inverse_model_loss(model, z, act)
    l_aux = readout_loss(model, z, aux)
    l_bc = imitation_loss(model, z, act, copy)

    total = l_pred + alpha * l_var + beta * l_cov + delta * l_sim + omega * l_idm + aux_w * l_aux + bc_w * l_bc
    return total, {
        "total": total.item(), "pred": l_pred.item(), "var": l_var.item(), "cov": l_cov.item(),
        "sim": l_sim.item(), "idm": l_idm.item(), "aux": l_aux.item(), "bc": l_bc.item(),
    }


# ── 3. Train / validation split ───────────────────────────────────────────────

def split_by_fight(ds, n_val, seed):
    """Hold out `n_val` whole fights for validation. Returns (is_val per clip, held-out fight numbers).

    Clips overlap heavily, so a random clip split would put almost the same clip in both sets
    and make validation look better than it is. Holding out whole fights avoids that.
    """
    n_eps = len(ds.ep_starts)
    clip_fight = np.searchsorted(ds.ep_starts, ds.valid_starts, side="right") - 1  # fight number of each clip
    perm = np.random.default_rng(seed).permutation(n_eps)                         # same fights every run (seed)
    # Make sure at least one held-out fight trains the policy, or the policy's val score is always 0.
    copied = ds.copy[ds.ep_starts] > 0
    if copied.any() and not copied[perm[:n_val]].any():
        j = np.flatnonzero(copied[perm])[0]
        perm[[n_val - 1, j]] = perm[[j, n_val - 1]]
    val_fights = perm[:n_val]
    return np.isin(clip_fight, val_fights), val_fights


# ── 4. Training loop ──────────────────────────────────────────────────────────

def run_epoch(model, opt, dl, device, is_train):
    """One pass over a data loader. Trains if is_train, otherwise only measures. Returns average losses."""
    model.train(is_train)
    sums, n = {}, 0
    with torch.set_grad_enabled(is_train):           # no gradient bookkeeping when only measuring
        for b in dl:
            loss, parts = compute_losses(model, [t.to(device) for t in b])
            if is_train:
                opt.zero_grad()                       # clear the previous batch's gradients
                loss.backward()                       # work out how each weight affects the loss
                nn.utils.clip_grad_norm_(model.parameters(), 1.0)  # cap huge updates for stability
                opt.step()                            # nudge the weights to lower the loss
            for k, v in parts.items():
                sums[k] = sums.get(k, 0.0) + v
            n += 1
    return {k: v / n for k, v in sums.items()}


def train(npz, ckpt, epochs=20, batch=128, lr=1e-3, n_val=4, patience=4, seed=0):
    # Use the GPU if there is one (cuda on NVIDIA, mps on Apple), otherwise the CPU.
    device = "cuda" if torch.cuda.is_available() else "mps" if torch.backends.mps.is_available() else "cpu"
    torch.manual_seed(seed)

    ds = TerrariaTrajectoryDataset(npz)
    n_eps = len(ds.ep_starts)
    if n_eps <= n_val:
        raise SystemExit(f"Only {n_eps} fights in {npz}; need more than --val ({n_val}). Record more demos.")
    is_val, val_fights = split_by_fight(ds, n_val, seed)
    train_dl = DataLoader(Subset(ds, np.where(~is_val)[0]), batch_size=batch, shuffle=True, drop_last=True)
    val_dl = DataLoader(Subset(ds, np.where(is_val)[0]), batch_size=batch)
    print(f"device={device}  fights={n_eps}  train clips={(~is_val).sum()}  val clips={is_val.sum()}  "
          f"val fights={sorted(val_fights.tolist())}")

    model = TerrariaACJEPA().to(device)
    opt = torch.optim.AdamW(model.parameters(), lr=lr)   # the optimizer: adjusts the weights each batch
    Path(ckpt).parent.mkdir(parents=True, exist_ok=True)

    best, epochs_without_gain = float("inf"), 0
    for epoch in range(1, epochs + 1):
        t0 = time.time()
        tr = run_epoch(model, opt, train_dl, device, True)
        va = run_epoch(model, opt, val_dl, device, False)

        # Score = the losses that measure real skills on held-out fights. 'total' isn't used because
        # it's dominated by the VICReg terms, which behave differently on small validation batches.
        score = va["pred"] + va["idm"] + va["aux"] + va["bc"]
        saved = ""
        if score < best:
            best, epochs_without_gain = score, 0
            torch.save({"model": model.state_dict(), "epoch": epoch, "val": va}, ckpt)
            saved = " *saved*"
        else:
            epochs_without_gain += 1
        print(f"epoch {epoch:2d} | train {tr['total']:.3f} pred {tr['pred']:.3f} | "
              f"val {va['total']:.3f} pred {va['pred']:.3f} idm {va['idm']:.3f} aux {va['aux']:.3f} "
              f"bc {va['bc']:.3f} | score {score:.3f} | {time.time() - t0:.0f}s{saved}")

        # No improvement for `patience` epochs = the model has started memorizing the training
        # fights instead of learning general play ("overfitting"). Stop.
        if epochs_without_gain >= patience:
            print(f"early stop: no improvement for {patience} epochs")
            break
    print(f"Best score {best:.3f}, saved to {ckpt}")


# ── 5. Command line ───────────────────────────────────────────────────────────

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--npz", default=HERE / "data/processed/terraria_eoc_clean.npz")
    parser.add_argument("--ckpt", default=HERE / "checkpoints/ac_jepa.pt", help="where to save the best model (overwritten)")
    parser.add_argument("--epochs", type=int, default=20)
    parser.add_argument("--batch", type=int, default=128, help="clips per training step")
    parser.add_argument("--lr", type=float, default=1e-3, help="learning rate: how big each weight update is")
    parser.add_argument("--val", type=int, default=4, help="number of whole fights held out for validation")
    parser.add_argument("--patience", type=int, default=4, help="stop after this many epochs without improvement")
    parser.add_argument("--seed", type=int, default=0, help="fixes the random choices so runs are repeatable")
    args = parser.parse_args()
    train(args.npz, args.ckpt, args.epochs, args.batch, args.lr, args.val, args.patience, args.seed)
