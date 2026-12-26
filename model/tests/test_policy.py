"""Checks for policy and the training: flipping, bad values, encoding, soft targets, hits, and from fight files to a student.
Run: .venv/bin/python tests/test_policy.py"""
import contextlib
import gzip
import io
import json
import math
import sys
import tempfile
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

import numpy as np
import torch

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from encoder import TERRAIN_SIZE, ObservationEncoder, has_bad_value
from policy import batch_samples
from recordings import ACTION_LABELS, MIRROR_ACTION, Episode
from ai_server import answer, hold_or_pick, pick_move
from train_behavioral_cloning import (WithFlipped, encode, find_hits, hit_soon, keep_human_steps, load_fights, main, run_epoch,
                                      soft_targets, split_fights, with_steps)

obs = {
    "player": {"vel_x": 0.25, "vel_y": -0.1, "frac_tile_x": 0.2, "hp_fraction": 0.9},
    "combat": {"selected_target_rel_x": -9.0, "selected_target_rel_y": 3.0},
    "entities": [{"rel_x": 5.0, "rel_y": -2.0, "vel_x": -0.1, "rotation": 0.5, "attack_state": "dash"}],
    "terrain_33x33": ("1" + "2" * (TERRAIN_SIZE - 1)) * TERRAIN_SIZE,  # every row starts with a '1' on the left
}
# The same moment flipped left to right, written out by hand: horizontal fields flip, everything else stays.
m = {
    "player": {"vel_x": -0.25, "vel_y": -0.1, "frac_tile_x": 0.8, "hp_fraction": 0.9},
    "combat": {"selected_target_rel_x": 9.0, "selected_target_rel_y": 3.0},
    "entities": [{"rel_x": -5.0, "rel_y": -2.0, "vel_x": 0.1, "rotation": -0.5, "attack_state": "dash"}],
    "terrain_33x33": ("2" * (TERRAIN_SIZE - 1) + "1") * TERRAIN_SIZE,  # the '1' is now on the right
}
# A second moment, so that every number varies and none of them is encoded as 0.
other = {"player": {"vel_x": 0.1, "vel_y": 0.4, "frac_tile_x": 0.7, "hp_fraction": 0.5},
         "combat": {"selected_target_rel_x": 4.0, "selected_target_rel_y": 1.0},
         "entities": [{"rel_x": 2.0, "rel_y": 3.0, "vel_x": 0.3, "rotation": 1.5}, {"rel_x": 1.0}], "terrain_33x33": obs["terrain_33x33"]}
flipping = ObservationEncoder.fit([obs, other], mirror=True)
before, flipped, by_hand = flipping.encode(obs), flipping.flip(flipping.encode(obs)), flipping.encode(m)
for key in by_hand:
    assert np.allclose(flipped[key], by_hand[key], atol=1e-6), key
    assert np.array_equal(before[key], flipping.encode(obs)[key]), "the original must not change"
    assert np.array_equal(flipping.flip(flipped)[key], before[key]), "flipping twice gives back the original"
assert (before["fixed"] != flipped["fixed"]).sum() == 3 and (before["entity_numeric"] != flipped["entity_numeric"]).sum() == 3
# Its scales are those of the moments and their flipped copies together, also when they are read in pieces of 1000.
once = ObservationEncoder.fit([obs] * 1500 + [other] * 700, mirror=True)
rows = np.array([once.fixed_raw(o) for o in [obs, m] * 1500 + [other] * 700], dtype=np.float64)
rows = np.concatenate([rows, [once.fixed_raw({**other, "player": {**other["player"], "vel_x": -0.1, "frac_tile_x": 0.3},
                                              "combat": {**other["combat"], "selected_target_rel_x": -4.0}})] * 700])
varies = np.isfinite(once.fixed_std)
assert varies.sum() == 6 and np.allclose(once.fixed_mean, rows.mean(0)) and np.allclose(once.fixed_std[varies], rows.std(0)[varies])
rel_y = once.entity_numeric_keys.index("rel_y")  # -2 1500 times, 3 700 times, and 700 entities without it
assert np.isclose(once.entity_mean[rel_y], np.mean([-2] * 1500 + [3] * 700)) and np.isclose(once.entity_std[rel_y], np.std([-2] * 1500 + [3] * 700))
# In a batch each number gets a flag, 1 if the entity has it, and a missing number and the padding are 0.
batch = batch_samples([{**flipping.encode(o), "action": 0} for o in (obs, other)], "cpu")[0]
numbers, flags = batch["entity_numeric"].numpy().reshape(2, 2, 2, -1).transpose(2, 0, 1, 3)
has = [key in ("rel_x",) for key in flipping.entity_numeric_keys]
assert batch["entity_mask"].tolist() == [[1, 0], [1, 1]]
assert flags[0, 0].all() and not flags[0, 1].any() and flags[1, 0].all() and flags[1, 1].tolist() == has
assert not numbers[flags == 0].any() and np.array_equal(numbers[0, 0], before["entity_numeric"][0])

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
samples = WithFlipped(encode([fight], labels, hit_window=2, softness=0.3), labels)  # step, mirror, step, mirror, ...
assert [s["hit_soon"] for s in samples] == [True, True, False, False, False, False]
original, flipped = samples[2], samples[3]  # step 1 (Left, 30% Right), then its mirror
assert original["action"] == 1 and flipped["action"] == 2
assert np.isclose(flipped["target"][2], 0.7) and np.isclose(flipped["target"][1], 0.3)

# A takeover fight: the AI runs Left, the human takes over with Right for 2 steps, the AI is hit right after.
moves = [("agent", 1, 0), ("agent", 1, 0), ("human", 2, 0), ("human", 2, 0), ("agent", 1, 0.63)]
takeover = Episode(None, {"auto_combat": True}, [
    {"observation": {**obs, "player": {**obs["player"], "immunity_time_remaining": imm}},
     "action_executed": a, "action_source": src, "auto_combat": True} for src, a, imm in moves], {})
counts = keep_human_steps(takeover)
assert counts == {"kept": 2, "ai": 3, "takeovers": 1, "corrections": 2, "bad": 0}
assert [s["train"] for s in takeover.steps] == [False, False, True, True, False]
samples = encode([takeover], labels, hit_window=2, softness=0.3)
assert [s["step"] for s in samples] == [2, 3], "only the human steps become samples"
assert samples[0]["action_changed"], "taking over from the AI's Left with Right is a change"
assert samples[0]["target"][2] == 1, "the correction doesn't borrow from the AI's move it corrects"
assert [s["hit_soon"] for s in samples] == [True, True], "a hit during AI steps still counts"

# A fight from generator/: the student learns the teacher's grades, and not the move that was played (a mistake here).
odds = np.exp(-np.array([5, 0, 0.05, 5, 0.1, 0.25, 5, 5, 5]) / 0.25)  # how much worse than the best move each one is, in points
odds = [round(float(share), 4) for share in odds / odds.sum()]
graded = Episode(None, {"auto_combat": True}, [
    {"observation": obs, "action_executed": 8, "action_source": "student", "auto_combat": True, "move_odds": odds}], {})
keep_human_steps(graded)
samples = WithFlipped(encode([graded], labels, hit_window=2, softness=0.3), labels)
assert len(samples) == 2 and all(s["taught"] for s in samples), "a graded step is learned from, whoever played it"
assert samples[0]["action"] == 1 and np.allclose(samples[0]["target"], odds)
assert samples[1]["action"] == 2 and np.allclose(samples[1]["target"], np.array(odds)[list(MIRROR_ACTION)])


class OnlyScores(torch.nn.Module):
    """The simplest student: the same 9 scores for every moment."""
    def __init__(self):
        super().__init__()
        self.scores = torch.nn.Parameter(torch.zeros(9))

    def forward(self, **inputs):
        return self.scores.expand(len(inputs["fixed"]), 9), torch.zeros(len(inputs["fixed"]))


student = OnlyScores()
args = SimpleNamespace(batch_size=1, change_weight=8.0, hit_weight=3.0, motion_dropout=0.0, hit_loss=0.0)
optimizer = torch.optim.Adam(student.parameters(), lr=0.1)
for _ in range(1500):
    run_epoch(student, [samples[0]], args, "cpu", [], optimizer)
learned = torch.softmax(student.scores, 0).detach().numpy()
# The table in generator/README.md, "What happens to one moment".
assert np.allclose(learned[[2, 4, 5]] / learned[1], [0.20, 0.04, 0.0003], atol=0.005), learned[[2, 4, 5]] / learned[1]

# From files to a student. Two graded fights of 10 steps, the first with a broken number in step 3, and a file that can't be read.
with tempfile.TemporaryDirectory() as folder, contextlib.redirect_stdout(io.StringIO()) as said:
    for name in ("a", "b"):
        steps = [{"record_type": "step", "tick": 3 * i, "action_executed": 8, "action_source": "student", "move_odds": odds,
                  "terminated": i == 9, "observation": {**(obs if i % 2 else other), "encounter": {"i": "NaN" if name == "a" and i == 3 else i}}}
                 for i in range(10)]
        rows = [{"record_type": "episode_meta", "schema_version": "v1.0", "boss": "golem", "episode_id": name, "decision_cadence_ticks": 3},
                *steps, {"record_type": "episode_summary", "total_steps": 10, "outcome": "victory"}]
        with gzip.open(f"{folder}/{name}.jsonl.gz", "wt") as stream:
            stream.write("\n".join(map(json.dumps, rows)))
    Path(folder, "c.jsonl.gz").write_bytes(b"broken")

    fights = load_fights([Path(folder)], None, False)
    assert [len(fight.steps) for fight in fights] == [0, 0], "the steps must not stay in memory"
    clock = lambda some: [[step["observation"]["encounter"]["i"] for step in fight.steps] for fight in with_steps(some)]
    assert clock(fights) == [[0, 1, 2, 4, 5, 6, 7, 8, 9], list(range(10))]
    start, end = split_fights(fights[1:], 0.2)  # one fight only: its end is held out
    assert clock(start) == [list(range(8))] and clock(end) == [[8, 9]]

    # Called as generator/generate.py calls it.
    with patch.object(sys, "argv", ["train", "--recordings", folder, "--all-fights", "--epochs", "1", "--output", f"{folder}/s.pt", "--device", "cpu"]):
        main()
    saved = torch.load(f"{folder}/s.pt", weights_only=False)
assert saved["train_episode_ids"] == ["a", "b"] and saved["train_action_counts"] == {"1": 19, "2": 19}, "every step and its flipped copy"
assert "c.jsonl.gz" in said.getvalue() and "Dropped 1 steps" in said.getvalue() and "train_steps=38" in said.getvalue()

# Move picking in play (ai_server.py).
rng = np.random.default_rng(0)
p = np.array([0.1, 0.6, 0.3, 0, 0, 0, 0, 0, 0])
draws = np.bincount([pick_move(p, 1.0, rng) for _ in range(20000)], minlength=9) / 20000
assert np.abs(draws - p).max() < 0.02, "temperature 1 must follow the model's odds"
assert pick_move(p, 1e-3, rng) == 1, "a tiny temperature picks the top move"
assert hold_or_pick(p, 2, 1.0, 0.0, 0.4, rng) == 2, "keeps a move at least 0.4x as likely as the top one"
assert hold_or_pick(p, 0, 1e-3, 0.0, 0.4, rng) == 1, "drops a move that became unlikely"
nan = {"player": {"vel_x": "NaN"}}
assert answer(nan, None, None, None, None, 5, rng) == (5, 0.0), "a broken number in the game: keeps its move"
assert answer(nan, None, None, None, None, None, rng) == (0, 0.0), "and stands still if it had none"
print("policy ok")
