"""PPO: turns one round of fights into a slightly better model.

What learn() does
    1. The critic says how many points it expects from every moment on. It is a second network that only training uses.
    2. Credit: did a move lead to more or fewer points than expected?
    3. The critic learns from what really happened.
    4. The model learns: moves with more points than expected become more likely, the others less likely.
       Two things keep a step small: the ratio of new to old odds is cut off (CLIP), and playing differently from the
       BC student has a cost, set per boss in train.py. It is only a cost in here. Nothing limits the model's moves in a fight.
"""
from __future__ import annotations

import numpy as np
import torch
from torch.nn import functional as F

from bc_student import ROOT  # noqa: F401  first: it makes the files in model/ importable
from helpers.policy import batch_samples

FUTURE = 0.999         # points a second later count 2% less, 50 seconds later 63% less
TRACE = 0.97           # how far credit reaches back before it relies on the critic: about 1.5 seconds
CLIP = 0.2
BATCH = 1024
MODEL_PASSES, CRITIC_PASSES = 4, 2
MODEL_RATE, CRITIC_RATE = 1e-4, 3e-4
LARGEST_CHANGE = 0.02  # stop this round's passes when the odds have moved this far (KL divergence)
ENTROPY_BONUS = 0.002  # a small reward for not becoming too sure of one move


# ---- One round ---------------------------------------------------------

def pick_device() -> torch.device:
    """An NVIDIA GPU, a Mac's GPU, or the processor. PyTorch also finds NVIDIA GPUs that are too old for it, so this tries it out."""
    try:
        torch.ones(1, device="cuda") + 1
        return torch.device("cuda")
    except (AssertionError, RuntimeError):  # a PyTorch without GPU support, or no GPU that works
        return torch.device("mps" if torch.backends.mps.is_available() else "cpu")


def learn(model, critic, bc_student, optimizers, parts: list[dict], bc_cost: dict[str, float], only_critic: bool,
          device) -> dict[str, float]:
    """One round. parts: what each game played (play.py). bc_cost: per boss, what playing differently from the BC student costs.
    Returns numbers for the log."""
    samples = [sample for part in parts for sample in part["samples"]]
    bosses = [boss for part in parts for boss in part["boss"]]

    # 1. What the critic expects, also from the moment after each part's last one.
    expected = predict_all(critic, samples + [part["next"] for part in parts], device)[1].cpu().numpy()
    after = expected[len(samples):]

    # 2. Credit.
    credit, at = np.zeros(len(samples), dtype=np.float32), 0
    for part, value in zip(parts, after):
        size = len(part["samples"])
        credit[at:at + size] = give_credit(np.array(part["points"]), np.array(part["end"]), expected[at:at + size], value)
        at += size
    result = credit + expected[:len(samples)]

    # 3. The critic.
    model_optimizer, critic_optimizer = optimizers
    goal = torch.as_tensor(result, dtype=torch.float32, device=device)
    for _ in range(CRITIC_PASSES):
        for index in np.array_split(np.random.permutation(len(samples)), max(1, len(samples) // BATCH)):
            inputs, _ = batch_samples([samples[i] for i in index], device)
            take_step(critic, critic_optimizer, F.mse_loss(critic(**inputs)[1], goal[torch.as_tensor(index, device=device)]))
    log = {"critic_explains": float(1 - np.var(credit) / max(np.var(result), 1e-8)),
           "drawn": float(np.mean([drawn for part in parts for drawn in part["drawn"]]))}
    if only_critic:
        return log

    # 4. The model, from the moves it drew.
    chosen = np.flatnonzero([drawn for part in parts for drawn in part["drawn"]])
    drawn = [samples[i] for i in chosen]
    old, bc = (predict_all(network, drawn, device)[0] for network in (model, bc_student))
    moves = torch.as_tensor([sample["action"] for sample in drawn], device=device)
    better = torch.as_tensor((credit[chosen] - credit[chosen].mean()) / (credit[chosen].std() + 1e-8), device=device)
    cost = torch.as_tensor([bc_cost[bosses[i]] for i in chosen], dtype=torch.float32, device=device)
    changes = []
    for _ in range(MODEL_PASSES):
        for index in np.array_split(np.random.permutation(len(drawn)), max(1, len(drawn) // BATCH)):
            inputs, _ = batch_samples([drawn[i] for i in index], device)
            index = torch.as_tensor(index, device=device)
            new = model(**inputs)[0].log_softmax(-1)
            pick = moves[index, None]
            change = (new.gather(1, pick) - old[index].gather(1, pick)).squeeze(1)
            gain = torch.minimum(change.exp() * better[index], change.exp().clamp(1 - CLIP, 1 + CLIP) * better[index])
            away = (bc[index].exp() * (bc[index] - new)).sum(1)
            unsure = -(new.exp() * new).sum(1)
            take_step(model, model_optimizer, (cost[index] * away - gain - ENTROPY_BONUS * unsure).mean())
            changes.append((change.exp() - 1 - change).mean().item())
        if np.mean(changes[-max(1, len(drawn) // BATCH):]) > LARGEST_CHANGE:
            break
    now = predict_all(model, drawn, device)[0]
    return {**log, "change": changes[-1], "unsure": float(-(now.exp() * now).sum(1).mean()),
            "away_from_bc": float((bc.exp() * (bc - now)).sum(1).mean())}


# ---- Its parts ---------------------------------------------------------

def give_credit(points: np.ndarray, end: np.ndarray, expected: np.ndarray, after: float) -> np.ndarray:
    """How much better each decision turned out than the critic expected (generalized advantage estimation).
    end: 1 when the fight ended there. 2 when the game crashed: nothing can be said about what would have come."""
    credit, later = np.zeros(len(points), dtype=np.float32), 0.0
    for i in reversed(range(len(points))):
        following = {0: after if i + 1 == len(points) else expected[min(i + 1, len(points) - 1)], 1: 0.0, 2: expected[i]}[int(end[i])]
        later = points[i] + FUTURE * following - expected[i] + (FUTURE * TRACE * later if end[i] == 0 else 0.0)
        credit[i] = later
    return credit


@torch.no_grad()
def predict_all(network, samples: list[dict], device) -> tuple[torch.Tensor, torch.Tensor]:
    """The log odds of the 9 moves and the expected points for every sample, in order."""
    found = [network(**batch_samples(samples[start:start + 4 * BATCH], device)[0]) for start in range(0, len(samples), 4 * BATCH)]
    return torch.cat([scores.log_softmax(-1) for scores, _ in found]), torch.cat([values for _, values in found])


def take_step(network, optimizer, loss) -> None:
    optimizer.zero_grad(set_to_none=True)
    loss.backward()
    torch.nn.utils.clip_grad_norm_(network.parameters(), 0.5)
    optimizer.step()
