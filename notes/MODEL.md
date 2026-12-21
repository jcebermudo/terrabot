# Model architecture

A learned policy moves the player to dodge bosses. Hardcoded logic aims, fires and heals.

## 1. System overview

The Actor and Critic decide at 20 Hz: one decision is held for 3 game ticks, and the game runs at 60 ticks per second. The combat controller runs on every tick.

1. **Actor ($\pi_\theta$).** Reads the observation and outputs probabilities for the 9 movement actions. Used in every phase and in deployment.
2. **Critic ($V_\phi$).** Reads the same observation through its own encoders and outputs a state value $V(s)$. Used only in PPO training.
3. **Combat controller (not trained).** Picks the target, aims, fires and heals. Rules are in `COMBAT_CONTROLLER.md`.

### Why the Actor and Critic share no weights

In PPO, the value loss can disturb shared encoder weights and undo the movement features that behavioral cloning built. Separate encoders avoid that.

## 2. Data flow for one decision $t$

Decisions happen every 3rd tick. For decision tick $t$:

1. **Pick the target (in `PostUpdate` of tick $t - 1$).** The combat controller picks the nearest threat that is inside a fixed view box around the player and in line of sight.
2. **Capture the observation (same `PostUpdate`).** The C# extractor builds $s_t$ from three streams and includes the new target (`selected_target_rel_x/y`, `has_valid_target`, `line_of_sight_to_target`, and each entity's `is_selected_target`). At that point every stat has its final value (see `DATA_PIPELINE.md`).
   - Fixed features `[B, F]`: player physics, survivability and buffs, combat context, encounter progress, environment.
   - Entities: active bosses, boss parts, hostile minions and hostile projectiles.
   - Terrain `[B, 6, 33, 33]`: a player-centered window of 33 × 33 tiles, one-hot encoded into 6 classes.
3. **Choose the action.**
   - Actor: encodes entities and terrain, concatenates them with the fixed features, runs the Actor MLP and samples $a_t \in \{0..8\}$.
   - Critic (PPO only): runs its own encoders and MLP to get $V(s_t)$ for GAE.
4. **Act (in `SetControls` on ticks $t$, $t+1$ and $t+2$).** The movement action is held for 3 ticks. The combat controller runs on every tick: it moves the cursor onto the target, presses Use, and heals when HP is low. Terraria advances to $s_{t+1}$. During PPO the mod also reports the raw combat events the reward is computed from.

## 3. Network internals

The Actor and Critic have the same layout (encoders, concatenation, MLP) and differ only in the output head.

### A. Entity encoder (nested DeepSets)

Boss fights have a variable number of entities, from 1 boss to 80+ segments and projectiles, in arbitrary order. The entities also differ in which features apply: bosses have `hp_fraction`, projectiles have `remaining_lifetime`, beams have `beam_length`. Nested DeepSets handles both. It encodes each entity from its tokens (one per feature that applies), then encodes the set of entities into one fixed-size vector $z_{\text{ent}}$ (for example `[B, 64]`).

**Inner DeepSets: tokens to one entity vector**

$$h_i = \rho_{\text{in}}\!\left(\sum_{k=1}^{K_i} m_{ik} \cdot \phi_{\text{in}}(x_{ik})\right)$$

- Entity $i$ has $K_i$ tokens, one for each feature that applies to it. Each token has a feature ID $f_{ik}$.
- A number token carries a value $v_{ik}$. Its input is $x_{ik} = [\text{emb}(f_{ik}),\ v_{ik},\ \mathbf{0}]$.
- A category token carries a class index $c_{ik}$. Its input is $x_{ik} = [\text{emb}(f_{ik}),\ 0,\ \text{emb}_{f_{ik}}(c_{ik})]$, where $\text{emb}_f$ is a learned class table for that feature. This keeps class indices from being read as numbers.
- $\text{emb}$ is a learned embedding of the feature ID. All tokens go through the same token MLP $\phi_{\text{in}}$.
- Inputs are padded to `(B, N_max, K_max)`. The `feat_mask` $m_{ik}$ is applied after $\phi_{\text{in}}$ and before the sum, so the bias terms can't add junk from padded tokens.
- The post-pooling MLP $\rho_{\text{in}}$ gives one vector $h_i$ per entity: `(B, N_max, H)`.

**Outer DeepSets: entity vectors to one embedding**

$$z_{\text{ent}} = \rho_{\text{out}}\!\left(\sum_{i=1}^{N} m_i \cdot \phi_{\text{out}}(h_i)\right)$$

- A padded entity has no real tokens, but $\rho_{\text{in}}$ still turns an all-zero sum into a nonzero $h_i$. So the `entity_mask` $m_i$ is required. Apply it after $\phi_{\text{out}}$ and before the sum.
- Sum over the entity axis (`dim=1`) for permutation invariance, then apply $\rho_{\text{out}}$ to get `[B, 64]`.
- A frame with 0 entities makes the sum zero, so $z_{\text{ent}}$ is a constant vector ($\rho_{\text{out}}$ applied to zero), not a zero vector.

Features that don't apply to an entity are left out, so there are no placeholder values, and new entity types can add features without changing the encoder.

### B. Terrain encoder (CNN)

- Input: `[B, 6, 33, 33]`, a one-hot tile grid centered on the player.
- A small 2D CNN (for example 2 to 3 conv layers with ReLU, then flatten and a linear projection) extracts local geometry: platforms overhead, drop shafts, walls and lava floors.
- Output: a fixed terrain embedding $z_{\text{map}}$, for example `[B, 64]`.

### C. Concatenation and MLP

The three vectors are joined end to end (no learnable weights):

$$x_{\text{combined}} = \text{concat}\!\left(x_{\text{fixed}},\ z_{\text{ent}},\ z_{\text{map}}\right) \quad \text{Shape: } [B,\ F + 128]$$

The MLP sees all $F + 128$ inputs at once, and gradients flow back through the concatenation, so the encoders and the MLP train together.

### D. Output heads

- **Actor head:** one linear layer with 9 logits, giving `Categorical(9)`. IDs: `0` Idle, `1` Left, `2` Right, `3` Jump, `4` Left+Jump, `5` Right+Jump, `6` Drop, `7` Left+Drop, `8` Right+Drop.
  - One joint head (instead of separate horizontal and vertical heads) rules out `Jump + Drop` and keeps diagonal moves like `Left+Drop` as single choices.
- **Critic head:** one linear layer with a single scalar `[B, 1]`, the expected discounted return $V(s_t)$.

## 4. Tensor shapes (batch size $B$)

| Component | Input | Output | Notes |
| --- | --- | --- | --- |
| Fixed features | `(B, F)` | `(B, F)` | Skips the encoders and goes straight to `torch.cat` |
| Nested DeepSets encoder | `feature_ids`, `token_values`, `token_classes` and `feat_mask`, each `(B, N_max, K_max)`, plus `entity_mask` `(B, N_max)` | `(B, 64)` | Each mask applied after its $\phi$, before its sum |
| Terrain CNN | `(B, 6, 33, 33)` | `(B, 64)` | One-hot encoded on the fly from `uint8` |
| Concatenation | `(B, F)`, `(B, 64)`, `(B, 64)` | `(B, F + 128)` | Along `dim=-1` |
| Actor MLP and head | `(B, F + 128)` | `(B, 9)` logits | `Categorical(9)` movement distribution |
| Critic MLP and head | `(B, F + 128)` | `(B, 1)` | $V(s_t)$, PPO only |

## 5. Training phases

| Phase | Active networks | Loss | Data |
| --- | --- | --- | --- |
| 1. Behavioral cloning | Actor, and the critic output as a "hit within 1 s" predictor | `CrossEntropyLoss` on the 9 logits (soft labels next to move changes, steps before a hit weighted down), plus binary cross-entropy on the hit prediction | Human demonstrations $(s_t, a_t)$ |
| 2. Corrective takeover | Actor | `CrossEntropyLoss` on the 9 logits | Phase 1 demos plus the new correction frames (`action_source == "human"` only) |
| 3. PPO fine-tuning | Actor and Critic | Clipped PPO policy loss, value loss and entropy bonus, with GAE | Online rollouts, with rewards computed in Python from raw C# events |
| Deployment and evaluation | Actor and combat controller | None | Critic is not loaded |

The reward function is designed in Phase 3. Recordings carry no reward events; Phase 3 adds the combat events it needs to its own online rollouts.

### Moving from cloning to PPO

The Critic starts untrained, and early PPO updates can wreck a cloned policy. To prevent that:

- **Critic warm-up.** Collect rollouts with the frozen Actor and train only the Critic until its value loss settles. Then start policy updates.
- **Stay near the cloned policy.** Add a KL penalty between the current Actor and the frozen Phase 2 Actor to the PPO loss, and lower its weight over training.

## 6. Running the model in the game

Phases 2 and 3 and deployment need the Actor to play live. The Actor runs in Python, the game in C#, and the mod starts Python as a child process and talks to it over its standard input and output:

1. On each decision tick the mod sends the `step` observation, in the same JSON format as the logs.
2. Python normalizes it with the preprocessor's code, runs the Actor, and replies with an action ID.
3. The mod applies the action for the next 3 ticks.

In training, the game waits for each reply before advancing, so a slow reply can't shift the timing. In deployment, a late reply means the mod repeats the last action, and after 1 s without one it stops moving.

Logs and live play share the JSON format and the normalization code, so the model gets the same inputs in both.
