"""Terrabot's movement network: it looks at one encoded moment of a boss fight and scores the 9 moves.

What is here
    TerrabotPolicy                  the whole network
    NumberReader, MixedWaves        turn the game's numbers into inputs that a network can tell apart
    TerrainEncoder                  reads the tiles around the player
    batch_samples, predict_action   stack encoded moments into tensors and ask the network for a move

What the policy controls
    Only movement. Aiming, shooting and healing stay in the mod's own controller. The network also has a critic
    (value head) for reinforcement learning (rl/); behavioral cloning trains only the actor.

The steps before this file, also in helpers/: recordings.py loads fights, encoder.py turns observations into arrays.
"""
from __future__ import annotations

import math
from typing import Any

import numpy as np
import torch
from torch import nn
from torch.nn import functional as F

from .encoder import ENTITY_LABELS, ENTITY_NUMBERS, PLAYER_NUMBERS, TERRAIN_CLASSES, TERRAIN_SIZE, ObservationEncoder

MODEL_FORMAT = "terrabot_behavioral_cloning_v3"  # what a checkpoint of this network says. v1 and v2 were the networks before it
DROPOUT = 0.05  # only while train.py trains. load_policy turns it off, also for rl/


# ---- The network -----------------------------------------------------------

class TerrabotPolicy(nn.Module):
    """The whole network:

        player    [B, 16]    -> NumberReader [B, 65] -+
        terrain   [B, 1089]  -> self.terrain [B, 96] -+-> me [B, 161]      -> self.player -> [B, 512]  -+
        entities  [N, 17]    -> NumberReader, MixedWaves, labels, me of their player -> [N, 501]        |
                             -> self.entity  -> [N, 512]  -> sum and largest value        -> [B, 1024] -+-> concat [B, 1536]
                                                                                       self.body    -> [B, 2048]
                                                                      self.actor  -> [B, 9]  move scores (logits)
                                                                      self.critic -> [B]     value, for rl/

    B = batch size, N = entities of all moments in the batch together. The entities are a set (DeepSets): the same small
    network reads each one, so their number and order don't matter. Each is read together with the player's numbers and
    the terrain, because whether a shot hits depends on both, and on where the player can still go. The largest values are
    kept next to the sum, so that one deadly shot isn't lost among 30 harmless ones.
    Attribute names are the keys of the saved weights, so renaming them breaks old checkpoints."""

    def __init__(self, label_counts: dict[str, int], actions: int = 9):
        """label_counts: for each of the ENTITY_LABELS, how many labels the encoder knows, plus 1 for unknown."""
        super().__init__()
        self.player_numbers, self.entity_numbers = NumberReader(PLAYER_NUMBERS), NumberReader(ENTITY_NUMBERS)
        self.mixed_waves = MixedWaves()
        # One table per label field: row i = the learned numbers for label ID i. Row 0 (unknown) stays all zeros.
        self.labels = nn.ModuleDict({key: nn.Embedding(label_counts[key], size, padding_idx=0)
                                     for key, size in ENTITY_LABELS.items()})
        self.terrain = TerrainEncoder()
        me = self.player_numbers.size + 96  # with the terrain
        self.entity = nn.Sequential(
            nn.Linear(self.entity_numbers.size + self.mixed_waves.size + sum(ENTITY_LABELS.values()) + me, 1024),
            nn.LayerNorm(1024), nn.SiLU(), nn.Dropout(DROPOUT),
            nn.Linear(1024, 512), nn.SiLU(), nn.Linear(512, 512), nn.SiLU(),
        )
        self.player = nn.Sequential(nn.Linear(me, 512), nn.LayerNorm(512), nn.SiLU())
        self.body = nn.Sequential(
            nn.LayerNorm(512 + 512 + 512),
            nn.Linear(512 + 512 + 512, 2048), nn.SiLU(), nn.Dropout(DROPOUT),
            nn.Linear(2048, 2048), nn.SiLU(), nn.Dropout(DROPOUT),
        )
        self.actor, self.critic = nn.Linear(2048, actions), nn.Linear(2048, 1)

    def forward(self, player: torch.Tensor, entities: torch.Tensor, owner: torch.Tensor,
                labels: dict[str, torch.Tensor], terrain: torch.Tensor) -> tuple[torch.Tensor, torch.Tensor]:
        """Returns (move scores [B, 9], value [B]). The arguments are what batch_samples builds."""
        me = torch.cat([self.player_numbers(player), self.terrain(terrain)], dim=-1)
        each = self.entity(torch.cat([
            self.entity_numbers(entities), self.mixed_waves(entities, player[owner]),
            *(table(labels[key]) for key, table in self.labels.items()), me[owner]], dim=-1))  # [N, 512]
        empty = each.new_zeros(len(player), each.shape[-1])  # what a moment without entities gets
        total = empty.index_add(0, owner, each) / 5          # / 5: about the size of the largest values
        largest = empty.scatter_reduce(0, owner[:, None].expand_as(each), each, "amax", include_self=False)
        around = self.player(me)
        hidden = self.body(torch.cat([total, largest, around], dim=-1))
        return self.actor(hidden), self.critic(hidden).squeeze(-1)


# ---- Its parts -------------------------------------------------------------

class NumberReader(nn.Module):
    """Reads each number at its scales and wave lengths (PLAYER_NUMBERS and ENTITY_NUMBERS in encoder.py explain them).
    Nothing is learned here."""

    def __init__(self, numbers: dict[str, tuple[tuple, tuple]]):
        super().__init__()
        for part, name in enumerate(("scale", "wave")):
            pairs = [(column, size) for column, sizes in enumerate(numbers.values()) for size in sizes[part]]
            self.register_buffer(f"{name}_columns", torch.tensor([column for column, _ in pairs]))
            self.register_buffer(f"{name}s", torch.tensor([size for _, size in pairs], dtype=torch.float32))
        self.size = len(self.scales) + 2 * len(self.waves)

    def forward(self, values: torch.Tensor) -> torch.Tensor:
        angles = values[:, self.wave_columns] * (2 * math.pi / self.waves)
        return torch.cat([torch.asinh(values[:, self.scale_columns] / self.scales), angles.sin(), angles.cos()], dim=-1)


class MixedWaves(nn.Module):
    """Waves of learned mixtures of an entity's place, speed and timers with the player's speed and flight time. From
    these the network can learn what depends on several of them at once, such as where a shot will pass the player."""

    # What is mixed, and the size that each number is divided by first.
    ENTITY = {"rel_x": 15, "rel_y": 15, "vel_x": 0.7, "vel_y": 0.7, "attack_state_timer": 1.5, "remaining_lifetime": 4}
    PLAYER = {"vel_x": 0.4, "vel_y": 0.4, "flight_time_fraction": 0.5}

    def __init__(self, size: int = 192):
        super().__init__()
        self.size = size
        self.entity_columns = [list(ENTITY_NUMBERS).index(name) for name in self.ENTITY]
        self.player_columns = [list(PLAYER_NUMBERS).index(name) for name in self.PLAYER]
        self.register_buffer("sizes", torch.tensor([*self.ENTITY.values(), *self.PLAYER.values()], dtype=torch.float32))
        self.mix = nn.Linear(len(self.sizes), size)
        with torch.no_grad():  # start with everything from long waves to short ones
            self.mix.weight.normal_().mul_(torch.linspace(-2.5, 1, size).exp()[:, None])
            self.mix.bias.uniform_(-math.pi, math.pi)

    def forward(self, entities: torch.Tensor, players: torch.Tensor) -> torch.Tensor:
        """players: for each entity, the numbers of its player."""
        both = torch.cat([entities[:, self.entity_columns], players[:, self.player_columns]], dim=-1)
        return torch.sin(self.mix(both / self.sizes))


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


# ---- Using it --------------------------------------------------------------

def batch_samples(samples: list[dict[str, Any]], device: torch.device) -> tuple[dict[str, torch.Tensor], torch.Tensor]:
    """Stack encoded moments into the tensors TerrabotPolicy.forward takes, plus their action labels.

    Moments have different numbers of entities, so the entities of all moments go into one long table.
    owner says for each one which moment of the batch it belongs to."""
    tensor = lambda array: torch.as_tensor(array, device=device)
    inputs = {
        "player": tensor(np.stack([sample["player"] for sample in samples])),
        "entities": tensor(np.concatenate([sample["entities"] for sample in samples])),
        "owner": tensor(np.repeat(np.arange(len(samples)), [len(sample["entities"]) for sample in samples])),
        "labels": {key: tensor(np.concatenate([sample[key] for sample in samples]).astype(np.int64)) for key in ENTITY_LABELS},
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
