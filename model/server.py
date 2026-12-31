"""Picks the player's moves during AI play. The mod starts it and talks to it over standard input and output.

Every message is one line of JSON:
    mod sends       an observation, for every decision
    server replies  {"action": 0 to 8}
                    or {"error": "..."}, and the player stands still until the next good reply
    mod sends       {"seed": n} to restart the random choices. This gets no reply.

What main() does
    1. Load the model.
    2. Pick a move for every observation, until the mod closes the input.

Log messages go to standard error, because standard output is only for replies.
Aiming, attacking and healing stay in the mod.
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
from helpers.policy import MODEL_FORMAT, TerrabotPolicy, predict_action

HERE = Path(__file__).resolve().parent

# How long a move is held, with temperature above 0 (hold_or_pick).
REDRAW = 0.125    # chance per decision of drawing a new move (1/8: about every 0.4 s)
KEEP_RATIO = 0.4  # draw at once when the current move is less than this many times as likely as the top one


def main():
    args = parse_args()

    # 1. Load the model.
    model, encoder = load_policy(args.checkpoint)
    print(f"Terrabot AI ready; checkpoint={args.checkpoint} temperature={args.temperature}", file=sys.stderr, flush=True)

    # 2. Pick a move for every observation.
    rng = np.random.default_rng()
    current = None  # the move being held, with temperature above 0
    for line in sys.stdin.buffer:  # bytes, so the UTF-8 the mod sends decodes the same on every OS
        try:
            message = json.loads(line)
            if "seed" in message:  # repeat the same random choices from here, as in a dataset's fights. No reply.
                rng, current = np.random.default_rng(message["seed"]), None
                continue
            current = answer(message, model, encoder, args.temperature, current, rng)
            reply = {"action": current}
        except Exception as error:
            reply = {"error": str(error)}
        print(json.dumps(reply), flush=True)
    # stdin closed: the mod stopped AI play or exited.


# ---- Settings --------------------------------------------------------------

def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Answer Terrabot observations on stdin with moves on stdout.")
    parser.add_argument("--checkpoint", type=Path, default=HERE / "checkpoints" / "behavioral_cloning.pt")
    parser.add_argument("--temperature", type=float, default=0.0,
                        help="0: always the most likely move. Above 0: a random move, weighted by probability ** (1 / "
                             "temperature); 1 uses the model's odds as they are (the mod's 'Move Randomness' setting)")
    return parser.parse_args()


# ---- 1. Load the model -----------------------------------------------------

def load_policy(path: Path) -> tuple[TerrabotPolicy, ObservationEncoder]:
    """Rebuild the network and the encoder that train.py saved."""
    checkpoint = torch.load(path, map_location="cpu", weights_only=True)  # a checkpoint is data; never run code hidden in one
    if checkpoint.get("format") != MODEL_FORMAT:
        raise SystemExit(f"Unsupported policy checkpoint: {path}. It is {checkpoint.get('format')}, and this code reads {MODEL_FORMAT}. "
                         "A model of another network only works with the code it was trained with.")
    encoder = ObservationEncoder(checkpoint["encoder"])
    model = TerrabotPolicy(**checkpoint["model_config"])
    model.load_state_dict(checkpoint["model_state"])
    return model.eval(), encoder  # without dropout


# ---- 2. Pick a move --------------------------------------------------------

def answer(observation: dict, model, encoder, temperature: float, current: int | None, rng: np.random.Generator) -> int:
    """Returns the move for one observation.
    Temperature 0 takes the most likely move. Above 0, hold_or_pick decides."""
    if has_bad_value(observation):  # the game itself broke a number. Training never saw these, and the encoder would read them as 0
        return current or 0  # keep the move, so that the fight goes on. generate.py throws such a fight away
    action, probabilities = predict_action(model, encoder, observation)
    if temperature > 0:
        action = hold_or_pick(probabilities, current, temperature, rng)
    return action


def hold_or_pick(probabilities: np.ndarray, current: int | None, temperature: float, rng: np.random.Generator) -> int:
    """Keep the current move, or draw a new one. Drawing at every decision would make the player stutter.
    A new move is drawn:
        by chance    at a share of the decisions (REDRAW)
        right away   when the current move is far less likely than the top one (KEEP_RATIO), so a dodge isn't late
    A move lasts about 12 decisions, like a human's."""
    if current is None or probabilities[current] < KEEP_RATIO * probabilities.max() or rng.random() < REDRAW:
        return pick_move(probabilities, temperature, rng)
    return current


def pick_move(probabilities: np.ndarray, temperature: float, rng: np.random.Generator) -> int:
    """Draw a random move. Likely moves are drawn more often, and a lower temperature favours them more.
    Always taking the top move would never play the others, even when they are almost as good.
    Dividing by the top probability keeps a small temperature from rounding every weight to 0."""
    weights = (probabilities / probabilities.max()).astype(np.float64) ** (1 / temperature)
    return int(rng.choice(len(weights), p=weights / weights.sum()))


if __name__ == "__main__":
    main()
