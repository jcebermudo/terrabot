# Model architecture (v1.0)

Terrabot splits the job in two. A learned policy handles 2D boss-dodging movement. Hardcoded logic handles aiming, firing and healing. This note covers each module, the order of events in one timestep, and how training uses the network in each phase.

## 1. System overview

Three branches run in parallel at 20 Hz (one decision held for 3 game ticks at 60 FPS).

1. **Actor ($\pi_\theta$).** Reads the structured observation and outputs a probability distribution over 9 discrete movement actions. It is used in behavioral cloning, corrective takeover, PPO and deployment.
2. **Critic ($V_\phi$).** Reads the same observation through its own encoders and outputs a scalar state value $V(s)$. It runs only during PPO training and is dropped at inference.
3. **Combat and survival controller (not trained).** Two parallel paths: predictive aiming and auto-firing at the selected target, and auto-healing based on HP thresholds and the Potion Sickness cooldown.

### Why the Actor and Critic share no weights

Sharing CNN or DeepSets weights between the policy and value heads often causes gradient interference in PPO. The value loss can disturb the movement features that behavioral cloning built. Separate encoders keep policy updates stable.

## 2. Data flow for one timestep $t$

Every 3-tick decision runs in this order, which keeps the causal chain $s_t \rightarrow a_t \rightarrow s_{t+1}$ intact and the target data fresh.

1. **Select the target.** Before the observation is finalized, the combat controller scans active hostile NPCs (`npc.CanBeChasedBy()`) and picks the current target.
2. **Extract the observation.** The tModLoader C# extractor builds $s_t$ from three streams and includes the new target (`selected_target_rel_x/y`, `has_valid_target`, `line_of_sight`, and per-entity `is_selected_target`):
   - Fixed features `[B, F]`: player physics, survivability and buffs, combat context, encounter progress, environment.
   - Variable entities (ragged set): active bosses, boss parts, hostile minions and hostile projectiles.
   - Spatial terrain `[B, 6, 33, 33]`: a player-centered window of 33 × 33 tiles (radius 16), one-hot encoded into 6 danger classes.
3. **Run the branches in parallel.**
   - Actor: encodes entities and terrain, concatenates them with the fixed features, runs the Actor MLP and samples a movement action $a_t \in \{0..8\}$.
   - Critic (PPO only): runs its own encoders and MLP to get $V(s_t)$, which feeds GAE advantage estimation.
   - Combat controller, combat path: leads the selected target with the projectile and fires.
   - Combat controller, survival path: checks the HP threshold and Potion Sickness cooldown and heals. It does not depend on combat, so the agent still heals when the boss is untargetable or off-screen.
4. **Merge controls and simulate.** `ModPlayer.SetControls()` merges the movement action with the combat and healing commands and applies them for the next 3 ticks. Terraria advances to $s_{t+1}$ and emits raw, unweighted reward events.

## 3. Network internals

The Actor and Critic use the same blueprint (encoders, concatenation, MLP). Only the output head differs.

### A. Entity encoder (nested DeepSets)

Boss fights have a variable number of entities, from 1 boss to 80+ segments and projectiles, in arbitrary order. The entities also differ in which features apply: bosses have `hp_fraction`, projectiles have `remaining_lifetime`, beams have `beam_length`. Nested DeepSets handles both problems. It encodes each entity as a set of `(feature_id, value)` tokens, then encodes the set of entities, and returns one fixed-size vector $z_{\text{ent}}$ (for example `[B, 64]`).

**Inner DeepSets: tokens to one entity vector**

$$h_i = \rho_{\text{in}}\!\left(\sum_{k=1}^{K_i} m_{ik} \cdot \phi_{\text{in}}\big([\text{emb}(f_{ik}),\ v_{ik}]\big)\right)$$

- Entity $i$ has $K_i$ tokens, one for each feature that applies to it. A token is a feature ID $f_{ik}$ and a value $v_{ik}$.
- $\text{emb}$ is a learned embedding of the feature ID. It is concatenated with the value and passed through the shared token MLP $\phi_{\text{in}}$.
- Inputs are padded to `(B, N_max, K_max)`. The `feat_mask` $m_{ik}$ is applied after $\phi_{\text{in}}$ and before the sum, so the bias terms can't add junk from padded tokens.
- The post-pooling MLP $\rho_{\text{in}}$ gives one vector $h_i$ per entity: `(B, N_max, H)`.

**Outer DeepSets: entity vectors to one embedding**

$$z_{\text{ent}} = \rho_{\text{out}}\!\left(\sum_{i=1}^{N} m_i \cdot \phi_{\text{out}}(h_i)\right)$$

- A padded entity has no real tokens, but $\rho_{\text{in}}$ still turns an all-zero sum into a nonzero $h_i$. So the `entity_mask` $m_i$ is required. Apply it after $\phi_{\text{out}}$ and before the sum.
- Sum over the entity axis (`dim=1`) for permutation invariance, then apply $\rho_{\text{out}}$ to get `[B, 64]`.
- A frame with 0 entities gives a zero vector.

Why nested: a missing feature is simply a missing token, so there are no placeholder values or per-feature applicability flags. New entity types can bring new features without changing the encoder.

### B. Terrain encoder (CNN)

- Input: `[B, 6, 33, 33]`, a one-hot tile grid centered on the player.
- A small 2D CNN (for example 2 to 3 conv layers with ReLU, then flatten and a linear projection) extracts local geometry: platforms overhead, drop shafts, walls and lava floors.
- Output: a fixed terrain embedding $z_{\text{map}}$, for example `[B, 64]`.

### C. Concatenation and MLP

Concatenation has no learnable weights. It joins the three vectors end to end:

$$x_{\text{combined}} = \text{concat}\!\left(x_{\text{fixed}},\ z_{\text{ent}},\ z_{\text{map}}\right) \quad \text{Shape: } [B,\ F + 128]$$

- Forward pass: every neuron in the first hidden layer sees all $F + 128$ inputs, so the network can combine player physics, incoming entity trajectories and local platform layout.
- Backward pass: gradients split cleanly at the concatenation. Entity gradients go to the nested DeepSets and terrain gradients go to the CNN, so all three modules learn together without separate labels.

### D. Output heads

- **Actor head:** one linear layer with 9 logits, giving `Categorical(9)`. IDs: `0` Idle, `1` Left, `2` Right, `3` Jump, `4` Left+Jump, `5` Right+Jump, `6` Drop, `7` Left+Drop, `8` Right+Drop.
  - Why one flat head instead of factorized heads: it removes the invalid `Jump + Drop` pair that three separate heads allow. It also keeps coupled diagonal dodges (`Left+Drop` versus `Right+Jump`) that independent heads blur together.
- **Critic head:** one linear layer with a single scalar `[B, 1]`, the expected discounted return $V(s_t)$.

## 4. Tensor shapes (batch size $B$)

| Component | Input | Output | Notes |
| --- | --- | --- | --- |
| Fixed features | `(B, F)` | `(B, F)` | Skips the encoders and goes straight to `torch.cat` |
| Nested DeepSets encoder | tokens `(B, N_max, K_max)` (feature IDs and values) with `feat_mask` `(B, N_max, K_max)` and `entity_mask` `(B, N_max)` | `(B, 64)` | Each mask applied after its $\phi$, before its sum |
| Terrain CNN | `(B, 6, 33, 33)` | `(B, 64)` | One-hot encoded on the fly from `uint8` |
| Concatenation | `(B, F)`, `(B, 64)`, `(B, 64)` | `(B, F + 128)` | Along `dim=-1` |
| Actor MLP and head | `(B, F + 128)` | `(B, 9)` logits | `Categorical(9)` movement distribution |
| Critic MLP and head | `(B, F + 128)` | `(B, 1)` | $V(s_t)$, PPO only |

## 5. Training phases

| Phase | Active networks | Loss | Data |
| --- | --- | --- | --- |
| 1. Behavioral cloning | Actor | `CrossEntropyLoss` on the 9 logits | Human demonstrations $(s_t, a_t)$ |
| 2. Corrective takeover | Actor | `CrossEntropyLoss` on the 9 logits | Only frames with `action_source == "human"` |
| 3. PPO fine-tuning | Actor and Critic | Clipped PPO policy loss, value loss and entropy bonus, with GAE | Online rollouts, with rewards computed in Python from raw C# events |
| Deployment and evaluation | Actor and combat controller | None | Critic is not loaded |

The reward function is deliberately not designed until Phase 3. Until then the C# side logs only raw, unweighted combat events.
