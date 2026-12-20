"""Behavioral-cloning model and v1.0 recording reader for Terrabot.

The actor predicts one of the nine movement actions. Combat, aiming, and healing stay
in the deterministic tModLoader controller. The value head is included for later PPO
fine-tuning; behavioral cloning trains the actor with recorded action labels only.
"""
from __future__ import annotations

import gzip
import json
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Iterable

import numpy as np
import torch
from torch import nn
from torch.nn import functional as F


ACTION_LABELS = (
    "Idle", "Left", "Right", "Jump", "Left + Jump", "Right + Jump",
    "Drop", "Left + Drop", "Right + Drop",
)
SCALAR_SECTIONS = ("player", "combat", "encounter", "environment")
FIXED_CATEGORIES = {
    "encounter.boss_encounter_type": "single",
    "environment.world_depth_layer": "single",
    "environment.active_biome_flags": "multi",
}
# Recorded for checking recordings only; notes/DATA_PIPELINE.md says they are not model inputs.
DEBUG_FIELDS = {"abs_x", "abs_y", "raw_buff_ids", "raw_buff_times", "raw_ai", "entity_id", "name"}
FIXED_VOCABULARIES = {
    "encounter.boss_encounter_type": (
        "eye-of-cthulhu", "eater-of-worlds", "skeletron", "wall-of-flesh", "the-destroyer",
        "the-twins", "skeletron-prime", "plantera", "golem", "lunatic-cultist", "moon-lord", "none",
    ),
    "environment.world_depth_layer": ("space", "surface", "underground", "cavern", "underworld"),
    "environment.active_biome_flags": (
        "ZoneCorrupt", "ZoneJungle", "ZoneLihzhardTemple", "ZoneUnderworldHeight", "ZoneOverworldHeight",
    ),
}
ENTITY_FIXED_VOCABULARIES = {
    "entity_category": ("boss", "boss_part", "minion", "projectile", "hazard"),
    "collision_shape": ("rectangle", "beam"),
}
# Entity text fields the model sees, each with its embedding size. individual_phase and attack_state let the
# policy tell a boss winding up a dash from one hovering. Older checkpoints only have the first three.
ENTITY_CATEGORIES = {"entity_category": 8, "entity_subtype": 16, "collision_shape": 4,
                     "individual_phase": 8, "attack_state": 8}


@dataclass
class Episode:
    path: Path
    metadata: dict[str, Any]
    steps: list[dict[str, Any]]
    summary: dict[str, Any]


def read_episode(path: Path) -> Episode:
    """Read and validate one completed recorder file. Partial files are never training data."""
    with gzip.open(path, "rt", encoding="utf-8") as stream:
        rows = [json.loads(line) for line in stream if line.strip()]
    if len(rows) < 3 or rows[0].get("record_type") != "episode_meta" or rows[-1].get("record_type") != "episode_summary":
        raise ValueError("expected episode_meta, one or more steps, and episode_summary")
    if any(row.get("record_type") != "step" for row in rows[1:-1]):
        raise ValueError("unexpected record type between metadata and summary")
    meta, summary = rows[0], rows[-1]
    if meta.get("schema_version") != "v1.0":
        raise ValueError(f"unsupported schema_version: {meta.get('schema_version')!r}")
    if not isinstance(meta.get("boss"), str) or not isinstance(meta.get("episode_id"), str):
        raise ValueError("metadata is missing boss or episode_id")
    steps = rows[1:-1]
    if summary.get("total_steps") != len(steps):
        raise ValueError("summary total_steps does not match the number of step rows")
    cadence = meta.get("decision_cadence_ticks")
    previous_tick = None
    for index, step in enumerate(steps, 1):
        action = step.get("action_executed")
        if type(action) is not int or not 0 <= action < len(ACTION_LABELS):
            raise ValueError(f"step {index} has an invalid action_executed")
        if not isinstance(step.get("observation"), dict):
            raise ValueError(f"step {index} has no observation object")
        if type(step.get("tick")) is not int:
            raise ValueError(f"step {index} has no integer tick")
        if previous_tick is not None and step["tick"] <= previous_tick:
            raise ValueError(f"step ticks are not increasing at step {index}")
        if previous_tick is not None and type(cadence) is int and step["tick"] - previous_tick != cadence:
            raise ValueError(f"step {index} does not follow decision_cadence_ticks={cadence}")
        if index < len(steps) and (step.get("terminated") or step.get("truncated")):
            raise ValueError(f"step {index} ends before the episode summary")
        previous_tick = step["tick"]
    outcome = summary.get("outcome")
    should_terminate = outcome in ("victory", "player_death")
    final = steps[-1]
    if bool(final.get("terminated")) != should_terminate or bool(final.get("truncated")) == should_terminate:
        raise ValueError("final step termination flags do not match the episode outcome")
    return Episode(path, meta, steps, summary)


def read_recordings(root: Path) -> tuple[list[Episode], list[tuple[Path, str]]]:
    """Load completed .jsonl.gz files recursively and return malformed files separately."""
    files = sorted(root.rglob("*.jsonl.gz")) if root.exists() else []
    episodes, errors = [], []
    for path in files:
        try:
            episodes.append(read_episode(path))
        except Exception as error:
            errors.append((path, str(error)))
    return episodes, errors


def _numeric(value: Any) -> bool:
    return isinstance(value, (int, float, bool)) and not isinstance(value, complex)


def _scales(rows: np.ndarray) -> tuple[list[float], list[float]]:
    """Per-feature mean and std, summed in float64 so a constant feature's mean is exact.
    A feature that never varied in training has no learned meaning: dividing a play-time change by its ~0 std
    would slam it to the ±10 clip. An infinite std makes it encode as 0 in training and play alike."""
    std = rows.std(axis=0, dtype=np.float64)
    return rows.mean(axis=0, dtype=np.float64).tolist(), np.where(std < 1e-4, np.inf, std).tolist()


class ObservationEncoder:
    """Turns the recorder's structured JSON observation into model-ready tensors."""

    def __init__(self, state: dict[str, Any]):
        self.numeric_paths = [tuple(path) for path in state["numeric_paths"]]
        self.category_values = state["category_values"]
        self.entity_numeric_keys = state["entity_numeric_keys"]
        self.entity_category_values = state["entity_category_values"]
        self.fixed_mean = np.asarray(state["fixed_mean"], dtype=np.float32)
        self.fixed_std = np.asarray(state["fixed_std"], dtype=np.float32)
        self.entity_mean = np.asarray(state["entity_mean"], dtype=np.float32)
        self.entity_std = np.asarray(state["entity_std"], dtype=np.float32)

        self.fixed_names = [".".join(path) for path in self.numeric_paths]
        for path, values in self.category_values.items():
            mode = FIXED_CATEGORIES.get(path, "multi")  # older checkpoints also have player.raw_buff_ids
            self.fixed_names.extend(f"{path}={v}" for v in values)
            if mode == "single":
                self.fixed_names.append(f"{path}=<unknown>")
        self.fixed_names.extend(f"player.raw_buff_time[{buff_id}]" for buff_id in self.category_values.get("player.raw_buff_ids", []))
        self.entity_cat_maps = {
            key: {value: index + 1 for index, value in enumerate(values)}
            for key, values in self.entity_category_values.items()
        }

    @classmethod
    def fit(cls, observations: Iterable[dict[str, Any]],
            scale_observations: Iterable[dict[str, Any]] | None = None) -> "ObservationEncoder":
        observations = list(observations)
        if not observations:
            raise ValueError("no observations to fit the feature schema")
        scale_observations = list(scale_observations) if scale_observations is not None else observations
        if not scale_observations:
            raise ValueError("no training observations to fit feature scales")

        numeric_paths: set[tuple[str, str]] = set()
        category_values: dict[str, set[str]] = {
            key: set(FIXED_VOCABULARIES.get(key, ())) for key in FIXED_CATEGORIES
        }
        entity_numeric_keys: set[str] = set()
        entity_category_values: dict[str, set[str]] = {
            key: set(ENTITY_FIXED_VOCABULARIES.get(key, ())) for key in ENTITY_CATEGORIES
        }
        for obs in observations:
            for section in SCALAR_SECTIONS:
                values = obs.get(section, {})
                for key, value in values.items():
                    path = f"{section}.{key}"
                    if key in DEBUG_FIELDS:
                        continue
                    if path in FIXED_CATEGORIES and isinstance(value, (str, list)):
                        category_values[path].update(
                            str(v) for v in (value if isinstance(value, list) else [value])
                        )
                    elif _numeric(value):
                        numeric_paths.add((section, key))
            for entity in obs.get("entities", []):
                for key, value in entity.items():
                    if key in DEBUG_FIELDS:
                        continue
                    if key in ENTITY_CATEGORIES and isinstance(value, str):
                        entity_category_values[key].add(value)
                    elif _numeric(value):
                        entity_numeric_keys.add(key)

        state: dict[str, Any] = {
            "numeric_paths": [list(path) for path in sorted(numeric_paths)],
            "category_values": {key: sorted(values) for key, values in category_values.items()},
            "entity_numeric_keys": sorted(entity_numeric_keys),
            "entity_category_values": {key: sorted(values) for key, values in entity_category_values.items()},
        }
        # Temporary identity statistics let the schema build raw feature vectors before fitting scales.
        fixed_dim = (len(numeric_paths)
                     + sum(len(v) + int(FIXED_CATEGORIES[k] == "single") for k, v in category_values.items()))
        state["fixed_mean"] = [0.0] * fixed_dim
        state["fixed_std"] = [1.0] * len(state["fixed_mean"])
        state["entity_mean"] = [0.0] * len(entity_numeric_keys)
        state["entity_std"] = [1.0] * len(entity_numeric_keys)
        encoder = cls(state)

        fixed_rows = np.stack([encoder.fixed_raw(obs) for obs in scale_observations])
        if fixed_rows.shape[1]:
            state["fixed_mean"], state["fixed_std"] = _scales(fixed_rows)
        entity_rows: list[list[float]] = []
        for obs in scale_observations:
            for entity in obs.get("entities", []):
                entity_rows.append([float(entity.get(key, 0.0)) if _numeric(entity.get(key, 0.0)) else 0.0
                                    for key in encoder.entity_numeric_keys])
        if entity_rows and encoder.entity_numeric_keys:
            values = np.asarray(entity_rows, dtype=np.float32)
            state["entity_mean"], state["entity_std"] = _scales(values)
        return cls(state)

    def to_state(self) -> dict[str, Any]:
        return {
            "numeric_paths": [list(path) for path in self.numeric_paths],
            "category_values": self.category_values,
            "entity_numeric_keys": self.entity_numeric_keys,
            "entity_category_values": self.entity_category_values,
            "fixed_mean": self.fixed_mean.tolist(), "fixed_std": self.fixed_std.tolist(),
            "entity_mean": self.entity_mean.tolist(), "entity_std": self.entity_std.tolist(),
        }

    def fixed_raw(self, observation: dict[str, Any]) -> np.ndarray:
        values = []
        for section, key in self.numeric_paths:
            value = observation.get(section, {}).get(key, 0.0)
            values.append(float(value) if _numeric(value) else 0.0)
        for path, categories in self.category_values.items():
            section, key = path.split(".", 1)
            value = observation.get(section, {}).get(key)
            if FIXED_CATEGORIES.get(path, "multi") == "multi":
                active = set(str(item) for item in value) if isinstance(value, list) else set()
                values.extend(float(category in active) for category in categories)
            else:
                values.extend(float(value == category) for category in categories)
                values.append(float(value not in categories))
        # Buff timers only for older checkpoints that still list player.raw_buff_ids; new encoders have none.
        buff_ids = observation.get("player", {}).get("raw_buff_ids", [])
        buff_times = observation.get("player", {}).get("raw_buff_times", [])
        time_by_id = {str(buff_id): float(buff_times[i]) for i, buff_id in enumerate(buff_ids)
                      if i < len(buff_times) and _numeric(buff_times[i])}
        values.extend(time_by_id.get(buff_id, 0.0) for buff_id in self.category_values.get("player.raw_buff_ids", []))
        return np.asarray(values, dtype=np.float32)

    def encode(self, observation: dict[str, Any]) -> dict[str, np.ndarray]:
        fixed = self.fixed_raw(observation)
        if len(fixed):
            fixed = np.clip((fixed - self.fixed_mean) / self.fixed_std, -10.0, 10.0)

        entities = observation.get("entities", [])
        width = len(self.entity_numeric_keys)
        if entities:
            nums = np.zeros((len(entities), width), dtype=np.float32)
            present = np.zeros_like(nums)
            cat_ids = {key: np.zeros(len(entities), dtype=np.int64) for key in self.entity_cat_maps}
            for i, entity in enumerate(entities):
                for j, key in enumerate(self.entity_numeric_keys):
                    value = entity.get(key)
                    if _numeric(value):
                        nums[i, j] = float(value)
                        present[i, j] = 1.0
                for key, mapping in self.entity_cat_maps.items():
                    cat_ids[key][i] = mapping.get(str(entity.get(key, "")), 0)
            if width:
                nums = np.clip((nums - self.entity_mean) / self.entity_std, -10.0, 10.0) * present
            entity_numeric = np.concatenate([nums, present], axis=-1)
        else:
            entity_numeric = np.zeros((0, width * 2), dtype=np.float32)
            cat_ids = {key: np.zeros(0, dtype=np.int64) for key in self.entity_cat_maps}

        terrain_string = observation.get("terrain_33x33", "")
        if len(terrain_string) != 1089 or set(terrain_string) - set("123456"):
            raise ValueError("observation has invalid terrain_33x33")
        # uint8, not int64: every training step keeps its terrain in RAM. TerrainEncoder widens it to long.
        terrain = np.frombuffer(terrain_string.encode("ascii"), dtype=np.uint8) - ord("1")
        return {"fixed": fixed, "entity_numeric": entity_numeric, "terrain": terrain, **cat_ids}


class TerrainEncoder(nn.Module):
    """Convolutional encoder for the player's 33x33 six-class terrain window."""

    def __init__(self, output_dim: int = 96):
        super().__init__()
        self.conv = nn.Sequential(
            nn.Conv2d(6, 32, 3, padding=1), nn.SiLU(), nn.MaxPool2d(2),
            nn.Conv2d(32, 64, 3, padding=1), nn.SiLU(), nn.MaxPool2d(2),
            nn.Conv2d(64, 64, 3, padding=1), nn.SiLU(), nn.AdaptiveAvgPool2d((4, 4)),
            nn.Flatten(), nn.Linear(64 * 4 * 4, output_dim), nn.LayerNorm(output_dim), nn.SiLU(),
        )

    def forward(self, terrain: torch.Tensor) -> torch.Tensor:
        # terrain: [batch, 1089], integer IDs 0..5
        grid = terrain.long().view(-1, 33, 33)
        one_hot = F.one_hot(grid, num_classes=6).permute(0, 3, 1, 2).float()
        return self.conv(one_hot)


class DeepSetEncoder(nn.Module):
    """Shared per-entity MLP followed by a permutation-invariant sum pool."""

    def __init__(self, numeric_dim: int, category_sizes: dict[str, int], output_dim: int = 128):
        super().__init__()
        self.embeddings = nn.ModuleDict({
            key: nn.Embedding(max(category_sizes[key], 1), dim, padding_idx=0)
            for key, dim in ENTITY_CATEGORIES.items() if key in category_sizes
        })
        input_dim = numeric_dim + sum(embedding.embedding_dim for embedding in self.embeddings.values())
        self.entity_mlp = nn.Sequential(
            nn.Linear(input_dim, output_dim), nn.LayerNorm(output_dim), nn.SiLU(),
            nn.Linear(output_dim, output_dim), nn.SiLU(),
        )
        self.pool_norm = nn.LayerNorm(output_dim)

    def forward(self, numeric: torch.Tensor, mask: torch.Tensor, categories: dict[str, torch.Tensor]) -> tuple[torch.Tensor, torch.Tensor]:
        pieces = [numeric]
        for key, embedding in self.embeddings.items():
            pieces.append(embedding(categories[key]))
        encoded = self.entity_mlp(torch.cat(pieces, dim=-1)) * mask.unsqueeze(-1)
        pooled = self.pool_norm(encoded.sum(dim=1))
        count = torch.log1p(mask.sum(dim=1, keepdim=True))
        return pooled, count


class TerrabotPolicy(nn.Module):
    """Movement actor plus PPO-ready value critic, with structured DeepSets and terrain branches."""

    def __init__(self, fixed_dim: int, entity_numeric_dim: int, category_sizes: dict[str, int], actions: int = 9):
        super().__init__()
        self.entities = DeepSetEncoder(entity_numeric_dim, category_sizes)
        self.terrain = TerrainEncoder()
        self.fixed = nn.Sequential(nn.Linear(fixed_dim, 128), nn.LayerNorm(128), nn.SiLU())
        fused_dim = 128 + 128 + 1 + 96
        self.fusion = nn.Sequential(nn.Linear(fused_dim, 256), nn.LayerNorm(256), nn.SiLU())
        self.actor = nn.Sequential(nn.Linear(256, 128), nn.SiLU(), nn.Linear(128, actions))
        self.critic = nn.Sequential(nn.Linear(256, 128), nn.SiLU(), nn.Linear(128, 1))

    def forward(self, fixed: torch.Tensor, entity_numeric: torch.Tensor, entity_mask: torch.Tensor,
                categories: dict[str, torch.Tensor], terrain: torch.Tensor) -> tuple[torch.Tensor, torch.Tensor]:
        entity_embedding, entity_count = self.entities(entity_numeric, entity_mask, categories)
        hidden = self.fusion(torch.cat([self.fixed(fixed), entity_embedding, entity_count, self.terrain(terrain)], dim=-1))
        return self.actor(hidden), self.critic(hidden).squeeze(-1)


def batch_samples(samples: list[dict[str, Any]], device: torch.device) -> tuple[dict[str, torch.Tensor], torch.Tensor]:
    """Pad only within a minibatch; entity sets can have any size."""
    batch_size = len(samples)
    entity_count = max(1, max(len(sample["entity_numeric"]) for sample in samples))
    numeric_dim = samples[0]["entity_numeric"].shape[-1]
    numeric = np.zeros((batch_size, entity_count, numeric_dim), dtype=np.float32)
    mask = np.zeros((batch_size, entity_count), dtype=np.float32)
    category_keys = [key for key in ENTITY_CATEGORIES if key in samples[0]]
    categories = {key: np.zeros((batch_size, entity_count), dtype=np.int64) for key in category_keys}
    for i, sample in enumerate(samples):
        n = len(sample["entity_numeric"])
        if n:
            numeric[i, :n] = sample["entity_numeric"]
            mask[i, :n] = 1.0
            for key in category_keys:
                categories[key][i, :n] = sample[key]
    inputs = {
        "fixed": torch.as_tensor(np.stack([sample["fixed"] for sample in samples]), device=device),
        "entity_numeric": torch.as_tensor(numeric, device=device),
        "entity_mask": torch.as_tensor(mask, device=device),
        "categories": {key: torch.as_tensor(value, device=device) for key, value in categories.items()},
        "terrain": torch.as_tensor(np.stack([sample["terrain"] for sample in samples]), device=device),
    }
    actions = torch.as_tensor([sample["action"] for sample in samples], dtype=torch.long, device=device)
    return inputs, actions


def predict_action(model: TerrabotPolicy, encoder: ObservationEncoder, observation: dict[str, Any],
                   device: torch.device | str = "cpu") -> tuple[int, np.ndarray]:
    """Run the learned movement policy; return action ID and its nine probabilities."""
    device = torch.device(device)
    sample = encoder.encode(observation)
    sample["action"] = 0
    inputs, _ = batch_samples([sample], device)
    model.to(device).eval()
    with torch.no_grad():
        logits, _ = model(**inputs)
        probabilities = logits.softmax(dim=-1)[0].cpu().numpy()
    return int(probabilities.argmax()), probabilities
