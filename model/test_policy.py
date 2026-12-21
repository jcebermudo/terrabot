"""Checks for policy and the training labels: mirroring, bad values, encoding, soft targets and hits.
Run: .venv/bin/python test_policy.py"""
import math

import numpy as np

from encoder import TERRAIN_SIZE, ObservationEncoder, has_bad_value, mirror_observation
from recordings import ACTION_LABELS, MIRROR_ACTION, Episode
from ai_server import hold_or_pick, pick_move
from train_behavioral_cloning import encode, find_hits, hit_soon, keep_human_steps, soft_targets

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

# Training labels (train_behavioral_cloning.py). Left -> Right at step 2: steps 1 and 2 share 30% with each other.
t = soft_targets([1, 1, 2, 2], 0.3)
assert np.allclose(t.sum(1), 1) and t[0, 1] == 1 and t[3, 2] == 1
assert np.isclose(t[1, 1], 0.7) and np.isclose(t[1, 2], 0.3) and np.isclose(t[2, 2], 0.7) and np.isclose(t[2, 1], 0.3)
tap = soft_targets([0, 3, 0], 0.3)[1]  # a one-step jump tap keeps 70% Jump
assert np.isclose(tap[3], 0.7) and np.isclose(tap[0], 0.3)
# A hit is a jump in immunity; "hit soon" is the window before it, not the hit step itself.
steps = [{"observation": {"player": {"immunity_time_remaining": v}}} for v in (0, 0.63, 0.6, 0.58, 0, 1.3)]
assert find_hits(steps) == [1, 5]
assert hit_soon(steps, 2).tolist() == [True, False, False, True, True, False]
# Mirrored samples swap Left and Right in the soft target too.
fight = Episode(None, {}, [{"observation": {**obs, "player": {**obs["player"], "immunity_time_remaining": v}},
                             "action_executed": a} for v, a in zip((0, 0.63, 0.6), (1, 1, 2))], {})
samples = encode([fight], labels, hit_window=2, mirror=True, softness=0.3)  # step, mirror, step, mirror, ...
assert [s["hit_soon"] for s in samples] == [True, True, False, False, False, False]
original, flipped = samples[2], samples[3]  # step 1 (Left, 30% Right), then its mirror
assert original["action"] == 1 and flipped["action"] == 2
assert np.isclose(flipped["target"][2], 0.7) and np.isclose(flipped["target"][1], 0.3)

# A takeover fight: the AI runs Left, the human takes over with Right for 2 steps, the AI is hit right after.
moves = [("agent", 1, 0), ("agent", 1, 0), ("human", 2, 0), ("human", 2, 0), ("agent", 1, 0.63)]
takeover = Episode(None, {"auto_combat": True}, [
    {"observation": {**obs, "player": {**obs["player"], "immunity_time_remaining": imm}},
     "action_executed": a, "action_source": src, "auto_combat": True} for src, a, imm in moves], {})
keep_human_steps([takeover])
assert [s["train"] for s in takeover.steps] == [False, False, True, True, False]
samples = encode([takeover], labels, hit_window=2, softness=0.3)
assert [s["step"] for s in samples] == [2, 3], "only the human steps become samples"
assert samples[0]["action_changed"], "taking over from the AI's Left with Right is a change"
assert samples[0]["target"][2] == 1, "the correction doesn't borrow from the AI's move it corrects"
assert [s["hit_soon"] for s in samples] == [True, True], "a hit during AI steps still counts"

# Move picking in play (ai_server.py).
rng = np.random.default_rng(0)
p = np.array([0.1, 0.6, 0.3, 0, 0, 0, 0, 0, 0])
draws = np.bincount([pick_move(p, 1.0, rng) for _ in range(20000)], minlength=9) / 20000
assert np.abs(draws - p).max() < 0.02, "temperature 1 must follow the model's odds"
assert pick_move(p, 1e-3, rng) == 1, "a tiny temperature picks the top move"
assert hold_or_pick(p, 2, 1.0, 0.0, 0.4, rng) == 2, "keeps a move at least 0.4x as likely as the top one"
assert hold_or_pick(p, 0, 1e-3, 0.0, 0.4, rng) == 1, "drops a move that became unlikely"
print("policy ok")
