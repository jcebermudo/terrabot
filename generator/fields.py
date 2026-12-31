"""Measures the fields of many observations: which ones there are, every label, and how much each number varies.
check.py uses it to find a field that is stuck, and to compare two sets of fights.

It looks at every field that is saved, except the ones only for checking (SKIPPED_FIELDS). The network reads fewer
(model/helpers/encoder.py).
"""
from __future__ import annotations

import sys
from itertools import islice
from pathlib import Path
from typing import Any

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "model"))
from helpers.common import SKIPPED_FIELDS, is_number  # noqa: E402
from helpers.encoder import with_angle_parts  # noqa: E402

SCALAR_SECTIONS = ("player", "combat", "encounter", "environment")
# Text fields in the four sections, and how they become 0/1 columns:
#   single: one label at a time  -> one column per known label, plus an "<unknown>" column
#   multi:  a list of labels     -> one column per known label, 1 for each label in the list
FIXED_CATEGORIES = {
    "encounter.boss_encounter_type": "single",
    "environment.world_depth_layer": "single",
    "environment.active_biome_flags": "multi",
}
# Labels that count as known even if the observations never show them.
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
ENTITY_CATEGORIES = ("entity_category", "entity_subtype", "collision_shape", "individual_phase", "attack_state")  # text fields


class Fields:
    """The columns of a set of observations, and the spread of each one.

        fixed_names, fixed_std             the columns of the four sections: every number, then 0/1 for each label
        entity_numeric_keys, entity_std    the columns of an entity: every number
        category_values                    {"encounter.boss_encounter_type": [labels], ...}
    A column that never varies has a spread of infinity."""

    def __init__(self, observations: list[dict[str, Any]]):
        self.numeric_paths, self.category_values, self.entity_numeric_keys = find_layout(observations)
        self.fixed_names = [".".join(path) for path in self.numeric_paths]
        for path, labels in self.category_values.items():
            self.fixed_names += [f"{path}={label}" for label in labels]
            if FIXED_CATEGORIES[path] == "single":
                self.fixed_names.append(f"{path}=<unknown>")
        fixed, entity = Spread(len(self.fixed_names)), Spread(len(self.entity_numeric_keys))
        rest = iter(observations)
        while piece := list(islice(rest, 1000)):
            fixed.add(np.stack([self.fixed_raw(observation) for observation in piece]))
            entity.add(np.concatenate([self.entity_rows_raw(observation.get("entities", [])) for observation in piece]))
        self.fixed_std, self.entity_std = fixed.result(), entity.result()

    def fixed_raw(self, observation: dict[str, Any]) -> np.ndarray:
        """One row: every numeric field in numeric_paths (missing -> 0), then the 0/1 columns of the text fields."""
        values = []
        for section, key in self.numeric_paths:
            value = observation.get(section, {}).get(key, 0.0)
            values.append(float(value) if is_number(value) else 0.0)
        for path, labels in self.category_values.items():
            section, key = path.split(".", 1)
            value = observation.get(section, {}).get(key)
            if FIXED_CATEGORIES[path] == "multi":
                active = {str(item) for item in value} if isinstance(value, list) else set()
                values += [float(label in active) for label in labels]
            else:
                values += [float(value == label) for label in labels]
                values.append(float(value not in labels))  # the "<unknown>" column
        return np.asarray(values, dtype=np.float32)

    def entity_rows_raw(self, entities: list[dict[str, Any]]) -> np.ndarray:
        """One row per entity, with NaN where it doesn't have the field (a projectile has no hp_fraction)."""
        rows = [[float(entity[key]) if is_number(entity.get(key)) else np.nan for key in self.entity_numeric_keys]
                for entity in map(with_angle_parts, entities)]
        return np.array(rows, dtype=np.float32).reshape(len(entities), len(self.entity_numeric_keys))  # 2D even without entities


def find_layout(observations: list[dict[str, Any]]) -> tuple[list[tuple[str, str]], dict[str, list[str]], list[str]]:
    """(numeric fields of the four sections, labels of their text fields, numeric fields of the entities), all sorted."""
    numeric_paths, entity_numeric_keys = set(), set()
    category_values = {path: set(FIXED_VOCABULARIES[path]) for path in FIXED_CATEGORIES}
    for observation in observations:
        for section in SCALAR_SECTIONS:
            for key, value in observation.get(section, {}).items():
                path = f"{section}.{key}"
                if key in SKIPPED_FIELDS:
                    continue
                if path in FIXED_CATEGORIES and isinstance(value, (str, list)):
                    category_values[path].update(map(str, value if isinstance(value, list) else [value]))
                elif is_number(value):
                    numeric_paths.add((section, key))
        for entity in observation.get("entities", []):
            # rotation counts as rotation_sin and rotation_cos, because an angle wraps
            entity_numeric_keys.update(key for key, value in with_angle_parts(entity).items()
                                       if key not in SKIPPED_FIELDS and key != "rotation" and is_number(value))
    return sorted(numeric_paths), {path: sorted(labels) for path, labels in category_values.items()}, sorted(entity_numeric_keys)


class Spread:
    """The standard deviation of each column, from rows that arrive in pieces. Summed in float64 so that a constant column
    comes out as constant. NaN marks a missing value, which is left out."""

    def __init__(self, columns: int):
        self.count, self.mean, self.squares = np.zeros((3, columns))  # squares: summed squared distances from the mean

    def add(self, rows: np.ndarray) -> None:
        rows = rows.astype(np.float64)
        present = ~np.isnan(rows)
        count = present.sum(axis=0)
        mean = np.where(present, rows, 0.0).sum(axis=0) / np.maximum(count, 1)
        squares = (np.where(present, rows - mean, 0.0) ** 2).sum(axis=0)
        # Join the piece with the rows before it (Chan's formula for two groups).
        total, shift = self.count + count, mean - self.mean
        self.squares += squares + shift ** 2 * self.count * count / np.maximum(total, 1)
        self.mean += shift * count / np.maximum(total, 1)
        self.count = total

    def result(self) -> np.ndarray:
        std = np.sqrt(self.squares / np.maximum(self.count, 1))
        return np.where((std < 1e-4) | (self.count == 0), np.inf, std)
