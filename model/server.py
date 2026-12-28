"""Inference process for the trained Terrabot movement policy. AI play in the mod starts it.

Protocol, over this process's standard input and output, one line per decision:
    mod -> python   the observation as JSON (same shape as a recorded step's "observation")
    mod -> python   {"seed": n} restarts the random choices from that seed; it gets no reply
    python -> mod   {"action": 0..8, "confidence": the model's probability of that action}
                    The action is the most likely move, or with --temperature above 0, a weighted random one that
                    is held for a while (hold_or_pick). With NaN or infinity in the observation, it keeps its move.
                    or {"error": "..."}, after which the mod goes idle until the next reply
Standard output carries only those replies; log messages go to standard error, which the mod writes to its log.
Combat, aiming and healing stay in the mod; this only picks the move.
"""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

import numpy as np
import torch

from helpers.common import has_bad_value
from helpers.encoder import ObservationEncoder
from helpers.policy import TerrabotPolicy, predict_action


HERE = Path(__file__).resolve().parent


def main():
    args = parse_args()
    device = torch.device(args.device)
    model, encoder = load_policy(args.checkpoint, device)
    print(f"Terrabot AI ready; checkpoint={args.checkpoint} temperature={args.temperature}", file=sys.stderr, flush=True)

    rng = np.random.default_rng()
    current = None  # the move being held, with temperature above 0
    for line in sys.stdin.buffer:  # bytes, so the UTF-8 the mod sends decodes the same on every OS
        if not line.strip():
            continue
        try:
            message = json.loads(line)
            if "seed" in message:  # repeat the same random choices from here, as in a dataset's fights. No reply.
                rng, current = np.random.default_rng(message["seed"]), None
                continue
            action, confidence = answer(message, model, encoder, device, args, current, rng)
            current = action
            reply = {"action": action, "confidence": confidence}
        except Exception as error:
            reply = {"error": str(error)}
        print(json.dumps(reply, separators=(",", ":")), flush=True)
    # stdin closed: the mod stopped AI play or exited.


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Answer Terrabot observations on stdin with moves on stdout.")
    parser.add_argument("--checkpoint", type=Path, default=HERE / "checkpoints" / "behavioral_cloning.pt")
    parser.add_argument("--device", default="cpu", help="cpu or a PyTorch device such as cuda")
    parser.add_argument("--temperature", type=float, default=0.0,
                        help="0: always the most likely move. Above 0: a random move, weighted by probability ** (1 / "
                             "temperature); 1 uses the model's odds as they are (the mod's 'Move Randomness' setting)")
    parser.add_argument("--redraw", type=float, default=0.125,
                        help="with temperature above 0: chance per decision of drawing a fresh move (1/8: about every 0.4 s)")
    parser.add_argument("--keep-ratio", type=float, default=0.4,
                        help="with temperature above 0: keep the current move while its probability is at least this "
                             "share of the top move's")
    args = parser.parse_args()
    if args.temperature < 0 or not 0 < args.redraw <= 1 or not 0 <= args.keep_ratio <= 1:
        parser.error("temperature must be 0 or more, redraw above 0 and at most 1, keep-ratio 0 to 1")
    return args


def load_policy(path: Path, device: torch.device) -> tuple[TerrabotPolicy, ObservationEncoder]:
    """Rebuild the network and encoder exactly as train.py saved them."""
    checkpoint = torch.load(path, map_location=device, weights_only=True)  # a checkpoint is data; never run code hidden in one
    if checkpoint.get("format") != "terrabot_behavioral_cloning_v1":
        raise SystemExit(f"Unsupported policy checkpoint: {path}")
    encoder = ObservationEncoder(checkpoint["encoder"])
    model = TerrabotPolicy(**checkpoint["model_config"]).to(device)
    model.load_state_dict(checkpoint["model_state"])
    model.eval()
    return model, encoder


def answer(observation: dict, model, encoder, device, args, current: int | None,
           rng: np.random.Generator) -> tuple[int, float]:
    """One observation -> (move, the model's probability of that move). The most likely move, or with temperature
    above 0, the held or freshly drawn move from hold_or_pick."""
    if has_bad_value(observation):  # the game itself broke a number. Training never saw these, and the encoder would read them as 0
        return current or 0, 0.0  # keep the move, so that the fight goes on. generate.py throws such a fight away
    action, probabilities = predict_action(model, encoder, observation, device)
    if args.temperature > 0:
        action = hold_or_pick(probabilities, current, args.temperature, args.redraw, args.keep_ratio, rng)
    return action, float(probabilities[action])


def hold_or_pick(probabilities: np.ndarray, current: int | None, temperature: float, redraw: float,
                 keep_ratio: float, rng: np.random.Generator) -> int:
    """Keep the current move, or draw a fresh one with pick_move. Drawing every decision (1/20 s) makes the player
    stutter: on the recorded Eye fights the move would change every 2.6 steps, against the human's 12. So a fresh
    move is drawn only with chance `redraw`, or at once when the current move becomes unlikely (below keep_ratio
    times the top move's probability), so a move the model now strongly prefers, such as a dodge, isn't delayed.
    With redraw 1/8 and keep_ratio 0.4, replayed on the recorded Eye fights: a change every 12.4 steps, and when
    the model gives one move 60% or more, a different move is held on 4% of steps."""
    if current is None or probabilities[current] < keep_ratio * probabilities.max() or rng.random() < redraw:
        return pick_move(probabilities, temperature, rng)
    return current


def pick_move(probabilities: np.ndarray, temperature: float, rng: np.random.Generator) -> int:
    """A random move, weighted by probability ** (1 / temperature). Always taking the most likely move drops the
    human's rarer choices: with "away" at 55% and "stop" or "turn back" at 45%, it runs away every time. Sampling
    keeps that mix. Temperatures below 1 favour the top move. Done in log space so a small temperature can't
    round every weight to 0."""
    log_weights = np.log(np.maximum(probabilities.astype(np.float64), 1e-12)) / temperature
    weights = np.exp(log_weights - log_weights.max())
    return int(rng.choice(len(weights), p=weights / weights.sum()))


if __name__ == "__main__":
    main()
