# Takeover notes

Phase 2 (corrective takeover) uses the same recording format as the demos in `DATA_PIPELINE.md`. Each `step` line already records the executed action (`action_executed`) and who chose it (`action_source`, `"human"` or `"agent"`), and preprocessing trains only on the `"human"` steps (`is_human`). Demo fights and takeover fights share the same files, folders and fields.

Two fields should be added when the agent controller is built. Neither changes the existing format, and recordings made without them stay valid.

## Model version in `episode_meta`

A takeover fight depends on which trained model was playing. Recording that model's version in `episode_meta` (for example `policy_version`) shows later which corrections were made against which model.

## The agent's own choice on human steps

When the human takes over, the step records the human's action. Adding the action the agent would have chosen on that step (for example `agent_action`, `0` to `8`) shows how often and in which situations the model disagrees with the human. Training does not need it.
