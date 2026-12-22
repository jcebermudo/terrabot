# Takeover notes

Phase 2 (corrective takeover) uses the same recording format as the demos in `DATA_PIPELINE.md`. Each `step` line records the executed action (`action_executed`) and who chose it (`action_source`, `"human"` or `"agent"`). Training learns only from the `"human"` steps. Demo fights and takeover fights share the same files, folders and fields.

## How a takeover works

With AI play on, the mod reads the movement keys (Left, Right, Jump, Down) on every tick (`ActionTracker.DecideWithPolicy`). On a decision tick (every 3 ticks):

- If any movement key counts for that decision (held now, or newly pressed since the last decision), the human's move is pressed and recorded as `"human"`.
- Otherwise the policy's latest move is pressed and recorded as `"agent"`.

Control goes back to the policy on the first decision with no movement key. There is no grace period, so every `"human"` step is a move the human pressed, never a pause while letting go. A consequence is that the human can't stand still on purpose during a takeover.

The policy keeps getting observations and choosing moves while the human is in control, so its move is current when control comes back. The control panel shows "AI play (you're in control)", green and checked, while the last decision was the human's.

To record takeover fights, turn AI play on, then press the boss button.

## Fields

Neither changes the existing format, and recordings made without them stay valid.

- `episode_meta`: `ai_play`, and when it is true `policy_checkpoint`, `policy_sha256` and `policy_temperature`, so each correction can be traced to the model it corrected.
- Takeover steps: `agent_action`, the move the policy wanted on that step (`0` to `8`). It shows how often and in which situations the model disagrees with the human. Training doesn't use it.

## Training on takeover fights

Run `train_behavioral_cloning.py` on the old demos plus the takeover fights in the same folder, from scratch (`context/ml.md`, "Later phases"). It learns only from human steps, but works out each step's labels over the whole fight:

- The first step of a takeover counts as a move change when the human's move differs from the AI's before it, so it gets the change weight.
- Soft labels next to a change never borrow from an AI step, which is the move being corrected.
- A hit during AI steps still marks the human steps before it as "hit soon".

The log prints how many takeover fights and correction steps a run used, and the checkpoint lists them as `takeover_episode_ids`. If corrections turn out too few to matter, weighting them in the loss is the next step.
