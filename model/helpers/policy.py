"""Terrabot's movement network: it looks at one encoded moment of a boss fight and scores the 9 moves.

What is here
    TerrabotPolicy                  one branch per encoded array, merged, then the actor scores the 9 moves
    batch_samples, predict_action   stack encoded steps into tensors and ask the network for a move

What the policy controls
    Only movement. Aiming, shooting and healing stay in the mod's own controller. The network also has a critic
    (value head) for later PPO fine-tuning; behavioral cloning trains only the actor.

The steps before this file, also in helpers/: recordings.py loads fights, encoder.py turns observations into arrays.
"""
from __future__ import annotations

from typing import Any

import numpy as np
import torch
from torch import nn
from torch.nn import functional as F

from .encoder import ENTITY_CATEGORIES, TERRAIN_CLASSES, TERRAIN_SIZE, ObservationEncoder


class TerrabotPolicy(nn.Module):
    """The whole network:

        fixed     [B, F]       -> self.fixed     (Linear)          -> [B, 128] -+
        entities  [B, E, ...]  -> self.entities  (DeepSetEncoder)  -> [B, 128] -+
                                                   + entity count  -> [B, 1]   -+-> concat [B, 353]
        terrain   [B, 1089]    -> self.terrain   (TerrainEncoder)  -> [B, 96]  -+         |
                                                                               self.fusion -> [B, 256]
                                                                   self.actor  -> [B, 9]  move scores (logits)
                                                                   self.critic -> [B]     value, for PPO later

    B = batch size, E = most entities in any step of the batch. Attribute names are the keys of the saved weights,
    so renaming them breaks old checkpoints."""

    def __init__(self, fixed_dim: int, entity_numeric_dim: int, category_sizes: dict[str, int], actions: int = 9):
        super().__init__()
        # Creation order sets the random starting weights for a given seed, so keep it as is.
        self.entities = DeepSetEncoder(entity_numeric_dim, category_sizes)
        self.terrain = TerrainEncoder()
        self.fixed = nn.Sequential(nn.Linear(fixed_dim, 128), nn.LayerNorm(128), nn.SiLU())
        self.fusion = nn.Sequential(nn.Linear(128 + 128 + 1 + 96, 256), nn.LayerNorm(256), nn.SiLU())
        self.actor = nn.Sequential(nn.Linear(256, 128), nn.SiLU(), nn.Linear(128, actions))
        self.critic = nn.Sequential(nn.Linear(256, 128), nn.SiLU(), nn.Linear(128, 1))

    def forward(self, fixed: torch.Tensor, entity_numeric: torch.Tensor, entity_mask: torch.Tensor,
                categories: dict[str, torch.Tensor], terrain: torch.Tensor) -> tuple[torch.Tensor, torch.Tensor]:
        """Returns (move scores [B, 9], value [B]). The arguments are what batch_samples builds."""
        entity_summary, entity_count = self.entities(entity_numeric, entity_mask, categories)
        hidden = self.fusion(torch.cat([self.fixed(fixed), entity_summary, entity_count, self.terrain(terrain)], dim=-1))
        return self.actor(hidden), self.critic(hidden).squeeze(-1)


class DeepSetEncoder(nn.Module):
    """Reads any number of entities, in any order.

    The same small network reads each entity on its own, then the results are added up. Adding makes the output
    size fixed (128) whether there is 1 entity or 40, and makes the order of the list irrelevant."""

    def __init__(self, numeric_dim: int, category_sizes: dict[str, int], output_dim: int = 128):
        super().__init__()
        # One embedding table per entity text field: row i = the learned numbers for label ID i.
        # Row 0 (unknown) is padding: it stays all zeros and is never trained.
        self.embeddings = nn.ModuleDict({key: nn.Embedding(category_sizes[key], row_size, padding_idx=0)
                                         for key, row_size in ENTITY_CATEGORIES.items()})
        input_dim = numeric_dim + sum(ENTITY_CATEGORIES.values())
        self.entity_mlp = nn.Sequential(
            nn.Linear(input_dim, output_dim), nn.LayerNorm(output_dim), nn.SiLU(),
            nn.Linear(output_dim, output_dim), nn.SiLU(),
        )
        self.pool_norm = nn.LayerNorm(output_dim)

    def forward(self, numeric: torch.Tensor, mask: torch.Tensor,
                categories: dict[str, torch.Tensor]) -> tuple[torch.Tensor, torch.Tensor]:
        # numeric [B, E, 2K]; mask [B, E] (1 = real entity, 0 = padding); categories[key] [B, E] label IDs.
        pieces = [numeric] + [table(categories[key]) for key, table in self.embeddings.items()]
        per_entity = self.entity_mlp(torch.cat(pieces, dim=-1)) * mask.unsqueeze(-1)  # [B, E, 128], padding zeroed
        pooled = self.pool_norm(per_entity.sum(dim=1))                                # [B, 128]
        count = torch.log1p(mask.sum(dim=1, keepdim=True))  # [B, 1]: how many entities, which the sum hides
        return pooled, count


class TerrainEncoder(nn.Module):
    """A small convolutional network over the 33x33 tile grid around the player.
    3x3 filters pick up local shapes such as a wall beside the player or a platform above."""

    def __init__(self, output_dim: int = 96):
        super().__init__()
        self.conv = nn.Sequential(
            nn.Conv2d(TERRAIN_CLASSES, 32, 3, padding=1), nn.SiLU(), nn.MaxPool2d(2),  # [B, 32, 16, 16]
            nn.Conv2d(32, 64, 3, padding=1), nn.SiLU(), nn.MaxPool2d(2),               # [B, 64, 8, 8]
            nn.Conv2d(64, 64, 3, padding=1), nn.SiLU(), nn.AdaptiveAvgPool2d((4, 4)),  # [B, 64, 4, 4]
            nn.Flatten(), nn.Linear(64 * 4 * 4, output_dim), nn.LayerNorm(output_dim), nn.SiLU(),  # [B, 96]
        )

    def forward(self, terrain: torch.Tensor) -> torch.Tensor:
        # [B, 1089] tile classes -> [B, 33, 33] grid -> [B, 6, 33, 33], one 0/1 channel per tile class.
        grid = terrain.long().view(-1, TERRAIN_SIZE, TERRAIN_SIZE)
        return self.conv(F.one_hot(grid, num_classes=TERRAIN_CLASSES).permute(0, 3, 1, 2).float())


def batch_samples(samples: list[dict[str, Any]], device: torch.device) -> tuple[dict[str, torch.Tensor], torch.Tensor]:
    """Stack encoded steps into the tensors TerrabotPolicy.forward takes, plus their action labels.

    Steps have different numbers of entities, so every step is padded to the batch's largest count;
    entity_mask marks which rows are real (1) and which are padding (0). Each entity's K numbers are followed by K
    flags (1 = the entity has that field), and a missing number becomes 0."""
    max_entities = max(1, max(len(sample["entity_numeric"]) for sample in samples))
    numeric = np.full((len(samples), max_entities, samples[0]["entity_numeric"].shape[-1]), np.nan, dtype=np.float32)
    mask = np.zeros((len(samples), max_entities), dtype=np.float32)
    categories = {key: np.zeros((len(samples), max_entities), dtype=np.int64) for key in ENTITY_CATEGORIES}
    for i, sample in enumerate(samples):
        n = len(sample["entity_numeric"])
        numeric[i, :n] = sample["entity_numeric"]
        mask[i, :n] = 1.0
        for key in categories:
            categories[key][i, :n] = sample[key]

    tensor = lambda array: torch.as_tensor(array, device=device)
    inputs = {
        "fixed": tensor(np.stack([sample["fixed"] for sample in samples])),
        "entity_numeric": tensor(np.concatenate([np.nan_to_num(numeric), ~np.isnan(numeric)], axis=-1, dtype=np.float32)),
        "entity_mask": tensor(mask),
        "categories": {key: tensor(ids) for key, ids in categories.items()},
        "terrain": tensor(np.stack([sample["terrain"] for sample in samples])),
    }
    return inputs, torch.as_tensor([sample["action"] for sample in samples], dtype=torch.long, device=device)


def predict_action(model: TerrabotPolicy, encoder: ObservationEncoder, observation: dict[str, Any],
                   device: torch.device | str = "cpu") -> tuple[int, np.ndarray]:
    """Pick a move for one observation. Returns (action ID, the 9 move probabilities)."""
    device = torch.device(device)
    sample = {**encoder.encode(observation), "action": 0}  # batch_samples expects a label; it is ignored here
    inputs, _ = batch_samples([sample], device)
    model.to(device).eval()
    with torch.no_grad():
        scores, _ = model(**inputs)
    probabilities = scores.softmax(dim=-1)[0].cpu().numpy()
    return int(probabilities.argmax()), probabilities
