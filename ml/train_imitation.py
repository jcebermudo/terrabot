"""Train the movement policy from completed Terrabot .jsonl.gz fight recordings.

Example:
    python train_imitation.py --recordings "C:/Users/me/Documents/My Games/Terraria/tModLoader/TerrabotRecordings"
"""
from __future__ import annotations

import argparse
import random
from collections import Counter
from pathlib import Path

import numpy as np
import torch
from torch.nn import functional as F

from bc_model import ACTION_LABELS, Episode, ObservationEncoder, TerrabotPolicy, batch_samples, read_recordings


def split_episodes(episodes: list[Episode], val_fraction: float, seed: int):
    """Hold out whole fights when possible; with one fight, hold out its final time segment."""
    if len(episodes) >= 2:
        indices = list(range(len(episodes)))
        random.Random(seed).shuffle(indices)
        val_count = max(1, min(len(episodes) - 1, round(len(episodes) * val_fraction)))
        val_ids = set(indices[:val_count])
        train = [episode for i, episode in enumerate(episodes) if i not in val_ids]
        validation = [episode for i, episode in enumerate(episodes) if i in val_ids]
        return [(ep, step) for ep in train for step in ep.steps], [(ep, step) for ep in validation for step in ep.steps], False

    episode = episodes[0]
    cut = max(1, min(len(episode.steps) - 1, int(len(episode.steps) * (1.0 - val_fraction))))
    return ([(episode, step) for step in episode.steps[:cut]],
            [(episode, step) for step in episode.steps[cut:]], True)


def make_samples(rows, encoder: ObservationEncoder):
    result = []
    for episode, step in rows:
        encoded = encoder.encode(step["observation"])
        encoded["action"] = step["action_executed"]
        encoded["episode_id"] = episode.metadata["episode_id"]
        result.append(encoded)
    return result


def run_epoch(model, samples, optimizer, device, batch_size, training):
    model.train(training)
    indices = np.arange(len(samples))
    if training:
        np.random.shuffle(indices)
    loss_sum = 0.0
    correct = 0
    count = 0
    for start in range(0, len(indices), batch_size):
        batch = [samples[i] for i in indices[start:start + batch_size]]
        inputs, actions = batch_samples(batch, device)
        with torch.set_grad_enabled(training):
            logits, _ = model(**inputs)
            loss = F.cross_entropy(logits, actions)
            if training:
                optimizer.zero_grad(set_to_none=True)
                loss.backward()
                torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
                optimizer.step()
        n = len(batch)
        loss_sum += float(loss.detach()) * n
        correct += int((logits.argmax(-1) == actions).sum())
        count += n
    return loss_sum / max(count, 1), correct / max(count, 1)


def save_checkpoint(path: Path, model, encoder, model_config, epoch, val_loss, train_counts, train_ids, val_ids):
    path.parent.mkdir(parents=True, exist_ok=True)
    torch.save({
        "format": "terrabot_behavioral_cloning_v1",
        "training_stage": "behavioral_cloning",
        "value_head_trained": False,
        "epoch": epoch,
        "validation_loss": val_loss,
        "action_labels": list(ACTION_LABELS),
        "encoder": encoder.to_state(),
        "model_config": model_config,
        "model_state": model.state_dict(),
        "train_action_counts": {str(k): int(v) for k, v in train_counts.items()},
        "train_episode_ids": sorted(train_ids),
        "validation_episode_ids": sorted(val_ids),
    }, path)


def main():
    parser = argparse.ArgumentParser(description="Train Terrabot's 9-action movement policy from recorder episodes.")
    parser.add_argument("--recordings", type=Path, required=True, help="TerrabotRecordings folder or a folder containing .jsonl.gz episodes")
    parser.add_argument("--output", type=Path, default=Path("checkpoints/behavioral_cloning.pt"))
    parser.add_argument("--epochs", type=int, default=30)
    parser.add_argument("--batch-size", type=int, default=256)
    parser.add_argument("--learning-rate", type=float, default=3e-4)
    parser.add_argument("--validation-fraction", type=float, default=0.2)
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--device", default="auto", help="auto, cpu, or a PyTorch device such as cuda")
    parser.add_argument("--cpu-threads", type=int, default=4, help="PyTorch CPU threads; keeps convolution training responsive on desktops")
    args = parser.parse_args()
    if args.epochs < 1 or args.batch_size < 1 or not 0.0 < args.validation_fraction < 1.0:
        parser.error("epochs/batch-size must be positive and validation-fraction must be between 0 and 1")

    random.seed(args.seed)
    np.random.seed(args.seed)
    torch.manual_seed(args.seed)
    if args.device == "auto":
        device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    else:
        device = torch.device(args.device)
    if device.type == "cpu":
        torch.set_num_threads(max(1, args.cpu_threads))

    episodes, errors = read_recordings(args.recordings)
    for path, error in errors:
        print(f"SKIP {path}: {error}")
    if not episodes:
        raise SystemExit(f"No valid completed v1.0 recordings found under {args.recordings}")
    # Behavioral cloning copies the human only: steps the AI drove would teach the policy its own (lagged) choices.
    agent_steps = 0
    for episode in episodes:
        human = [step for step in episode.steps if step.get("action_source") == "human"]
        agent_steps += len(episode.steps) - len(human)
        episode.steps = human
    if agent_steps:
        print(f"Dropped {agent_steps} non-human steps (action_source != 'human')")
    if any(len(episode.steps) < 2 for episode in episodes):
        episodes = [episode for episode in episodes if len(episode.steps) >= 2]
    if not episodes:
        raise SystemExit("No recordings have enough human steps for a train/validation split")

    train_rows, val_rows, single_episode_split = split_episodes(episodes, args.validation_fraction, args.seed)
    if not train_rows or not val_rows:
        raise SystemExit("Need at least two steps for a non-empty train and validation split")
    all_obs = [step["observation"] for episode in episodes for step in episode.steps]
    train_obs = [step["observation"] for _, step in train_rows]
    encoder = ObservationEncoder.fit(all_obs, scale_observations=train_obs)
    train_samples = make_samples(train_rows, encoder)
    val_samples = make_samples(val_rows, encoder)
    train_counts = Counter(sample["action"] for sample in train_samples)
    absent = [f"{i}:{ACTION_LABELS[i]}" for i in range(len(ACTION_LABELS)) if train_counts[i] == 0]
    if absent:
        print("WARNING: no training examples for " + ", ".join(absent))
    if single_episode_split:
        print("WARNING: only one fight is available; validation is the final time segment of that same fight, not an independent episode.")

    category_sizes = {key: len(values) + 1 for key, values in encoder.entity_category_values.items()}
    model_config = {
        "fixed_dim": len(encoder.fixed_mean),
        "entity_numeric_dim": 2 * len(encoder.entity_numeric_keys),
        "category_sizes": category_sizes,
        "actions": len(ACTION_LABELS),
    }
    model = TerrabotPolicy(**model_config).to(device)
    optimizer = torch.optim.AdamW(model.parameters(), lr=args.learning_rate, weight_decay=1e-4)
    train_ids = {episode.metadata["episode_id"] for episode, _ in train_rows}
    val_ids = {episode.metadata["episode_id"] for episode, _ in val_rows}
    print(f"episodes={len(episodes)} train_steps={len(train_samples)} validation_steps={len(val_samples)} device={device}")
    print(f"fixed_features={model_config['fixed_dim']} entity_numeric_features={len(encoder.entity_numeric_keys)} entity_categories={category_sizes}")
    print("train_action_counts=" + str({f"{i}:{ACTION_LABELS[i]}": train_counts[i] for i in range(9) if train_counts[i]}))

    best_loss = float("inf")
    best_epoch = 0
    last_val_loss = float("inf")
    for epoch in range(1, args.epochs + 1):
        train_loss, train_acc = run_epoch(model, train_samples, optimizer, device, args.batch_size, True)
        val_loss, val_acc = run_epoch(model, val_samples, None, device, args.batch_size, False)
        last_val_loss = val_loss
        print(f"epoch={epoch:03d} train_loss={train_loss:.4f} train_acc={train_acc:.3f} val_loss={val_loss:.4f} val_acc={val_acc:.3f}")
        if val_loss < best_loss:
            best_loss, best_epoch = val_loss, epoch
            save_checkpoint(args.output, model, encoder, model_config, epoch, val_loss,
                            train_counts, train_ids, val_ids)

    last_path = args.output.with_name(f"{args.output.stem}_last{args.output.suffix or '.pt'}")
    save_checkpoint(last_path, model, encoder, model_config, args.epochs, last_val_loss,
                    train_counts, train_ids, val_ids)
    print(f"best_checkpoint={args.output} best_epoch={best_epoch} best_validation_loss={best_loss:.4f}")
    print(f"last_checkpoint={last_path}")


if __name__ == "__main__":
    main()
