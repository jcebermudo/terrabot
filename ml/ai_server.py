"""Inference process for the trained Terrabot movement policy. AI play in the mod starts it.

Protocol, over this process's standard input and output, one line per decision:
    mod -> python   the observation as JSON (same shape as a recorded step's "observation")
    python -> mod   {"action": 0..8, "confidence": probability of that action}
                    or {"error": "..."}, after which the mod goes idle until the next reply
Standard output carries only those replies; log messages go to standard error, which the mod writes to its log.
Combat, aiming and healing stay in the mod; this only picks the move.
"""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

import torch

from policy import ObservationEncoder, TerrabotPolicy, has_bad_value, predict_action


HERE = Path(__file__).resolve().parent


def main():
    parser = argparse.ArgumentParser(description="Answer Terrabot observations on stdin with moves on stdout.")
    parser.add_argument("--checkpoint", type=Path, default=HERE / "checkpoints" / "behavioral_cloning.pt")
    parser.add_argument("--device", default="cpu", help="cpu or a PyTorch device such as cuda")
    args = parser.parse_args()

    # Rebuild the encoder and network exactly as train_behavioral_cloning.py saved them.
    device = torch.device(args.device)
    checkpoint = torch.load(args.checkpoint, map_location=device, weights_only=True)  # a checkpoint is data; never run code hidden in one
    if checkpoint.get("format") != "terrabot_behavioral_cloning_v1":
        raise SystemExit(f"Unsupported policy checkpoint: {args.checkpoint}")
    encoder = ObservationEncoder(checkpoint["encoder"])
    model = TerrabotPolicy(**checkpoint["model_config"]).to(device)
    model.load_state_dict(checkpoint["model_state"])
    model.eval()
    print(f"Terrabot AI ready; checkpoint={args.checkpoint}", file=sys.stderr, flush=True)

    for line in sys.stdin.buffer:  # bytes, so the UTF-8 the mod sends decodes the same on every OS
        if not line.strip():
            continue
        try:
            observation = json.loads(line)
            if has_bad_value(observation):  # training never saw these; the encoder would read them as 0
                raise ValueError("observation has NaN or infinite values")
            action, probabilities = predict_action(model, encoder, observation, device)
            reply = {"action": action, "confidence": float(probabilities[action])}
        except Exception as error:
            reply = {"error": str(error)}
        print(json.dumps(reply, separators=(",", ":")), flush=True)
    # stdin closed: the mod stopped AI play or exited.


if __name__ == "__main__":
    main()
