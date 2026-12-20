"""Checks for bc_model: left-right mirroring and bad-value detection. Run: .venv/bin/python test_bc_model.py"""
import math

from bc_model import (ACTION_LABELS, MIRROR_ACTION, TERRAIN_SIZE, ObservationEncoder, has_bad_value,
                      mirror_observation)

obs = {
    "player": {"vel_x": 0.25, "vel_y": -0.1, "frac_tile_x": 0.2, "hp_fraction": 0.9},
    "combat": {"selected_target_rel_x": -9.0, "selected_target_rel_y": 3.0},
    "entities": [{"rel_x": 5.0, "rel_y": -2.0, "vel_x": -0.1, "rotation": 0.5, "attack_state": "dash"}],
    "terrain_33x33": ("1" + "2" * (TERRAIN_SIZE - 1)) * TERRAIN_SIZE,  # every row starts with a '1' on the left
}
m = mirror_observation(obs)

# Horizontal fields flip, everything else is untouched.
assert m["player"] == {"vel_x": -0.25, "vel_y": -0.1, "frac_tile_x": 0.8, "hp_fraction": 0.9}
assert m["combat"] == {"selected_target_rel_x": 9.0, "selected_target_rel_y": 3.0}
assert m["entities"] == [{"rel_x": -5.0, "rel_y": -2.0, "vel_x": 0.1, "rotation": -0.5, "attack_state": "dash"}]
assert m["terrain_33x33"] == ("2" * (TERRAIN_SIZE - 1) + "1") * TERRAIN_SIZE  # the '1' is now on the right
assert obs["player"]["vel_x"] == 0.25, "the original must not change"

# Mirroring twice gives back the original (frac_tile_x up to float rounding).
twice = mirror_observation(m)
twice["player"]["frac_tile_x"] = round(twice["player"]["frac_tile_x"], 9)
assert twice == obs

# Left and Right swap in every action; Idle, Jump and Drop stay.
for action, mirrored in enumerate(MIRROR_ACTION):
    assert ACTION_LABELS[mirrored] == ACTION_LABELS[action].replace("Left", "<").replace("Right", "Left").replace("<", "Right")
# NaN and infinity, as the mod's strings or as floats, anywhere in an observation.
assert not has_bad_value(obs)
assert has_bad_value({"player": {"vel_x": "NaN"}})
assert has_bad_value({"entities": [{"rotation": "-Infinity"}]})
assert has_bad_value({"entities": [{"rel_x": float("inf")}]})
assert not has_bad_value({"encounter": {"boss_encounter_type": "plantera"}})
assert not has_bad_value({"entities": [{"raw_ai": ["NaN", 0.0]}], "player": {"abs_x": "Infinity"}})  # not inputs
# Rotation reaches the network as sine and cosine, not as the raw angle, so 3.1 and -3.1 rad look alike.
encoder = ObservationEncoder.fit([obs, m])
assert "rotation" not in encoder.entity_numeric_keys
assert {"rotation_sin", "rotation_cos"} <= set(encoder.entity_numeric_keys)
turned = lambda angle: {**obs, "entities": [{**obs["entities"][0], "rotation": angle}]}
circle = ObservationEncoder.fit([turned(-math.pi + k * math.pi / 8) for k in range(16)])  # rotations all round
gap = abs(circle.encode(turned(3.1))["entity_numeric"] - circle.encode(turned(-3.1))["entity_numeric"]).max()
assert gap < 0.5, f"angles either side of pi must encode almost the same (raw angles would differ by ~3.4), got {gap}"
# A field only some entities have is scaled over those entities: a typical beam encodes near 0, not clipped.
boss = {"rel_x": 1.0}
beams = [{"rel_x": 2.0, "beam_length": 48.0 + i} for i in range(5)]
sparse = ObservationEncoder.fit([{**obs, "entities": [boss] * 95 + beams}])
column = sparse.entity_numeric_keys.index("beam_length")
beam_in = sparse.encode({**obs, "entities": [{"rel_x": 0.0, "beam_length": 50.0}]})["entity_numeric"][0, column]
assert abs(beam_in) < 0.5, f"a typical beam_length must encode near 0, got {beam_in}"

# A label with no training example is "unknown" (ID 0), never an untrained embedding row.
labels = ObservationEncoder.fit([obs])
assert labels.encode({**obs, "entities": [{"attack_state": "p2_spin"}]})["attack_state"][0] == 0
assert labels.encode(obs)["attack_state"][0] != 0   # "dash" was in training
assert labels.encode({**obs, "entities": [{"collision_shape": "beam"}]})["collision_shape"][0] == 0
print("bc_model ok")
