"""Local inference server for the trained Terrabot movement policy.

The mod sends one JSON observation per decision over loopback TCP. The server replies
with one action ID in [0, 8]; combat, aiming, and healing remain in the mod.
"""
from __future__ import annotations

import argparse
import json
import socketserver
from pathlib import Path

import torch

from bc_model import ObservationEncoder, TerrabotPolicy, predict_action


HERE = Path(__file__).resolve().parent


class Handler(socketserver.StreamRequestHandler):
    def handle(self):
        line = self.rfile.readline(2_000_000)
        if not line:
            return
        try:
            observation = json.loads(line.decode("utf-8"))
            action, probabilities = predict_action(
                self.server.model, self.server.encoder, observation, self.server.device
            )
            response = {"action": action, "confidence": float(probabilities[action])}
        except Exception as error:
            response = {"error": str(error)}
        self.wfile.write((json.dumps(response, separators=(",", ":")) + "\n").encode("utf-8"))


class Server(socketserver.ThreadingTCPServer):
    allow_reuse_address = True
    daemon_threads = True


def main():
    parser = argparse.ArgumentParser(description="Serve Terrabot's trained movement policy on localhost.")
    parser.add_argument("--checkpoint", type=Path, default=HERE / "checkpoints" / "behavioral_cloning.pt")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=5556)
    parser.add_argument("--device", default="cpu", help="cpu or a PyTorch device such as cuda")
    args = parser.parse_args()
    if args.host not in ("127.0.0.1", "localhost", "::1"):
        parser.error("the inference server must bind to loopback only")
    device = torch.device(args.device)
    checkpoint = torch.load(args.checkpoint, map_location=device, weights_only=True)  # a checkpoint is data; never run code hidden in one
    if checkpoint.get("format") != "terrabot_behavioral_cloning_v1":
        raise SystemExit(f"Unsupported policy checkpoint: {args.checkpoint}")
    encoder = ObservationEncoder(checkpoint["encoder"])
    model = TerrabotPolicy(**checkpoint["model_config"]).to(device)
    model.load_state_dict(checkpoint["model_state"])
    model.eval()

    with Server((args.host, args.port), Handler) as server:
        server.model = model
        server.encoder = encoder
        server.device = device
        print(f"Terrabot AI ready at {args.host}:{args.port}; checkpoint={args.checkpoint}", flush=True)
        server.serve_forever()


if __name__ == "__main__":
    main()
