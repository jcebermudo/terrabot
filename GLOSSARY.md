# Terrabot

Terrabot trains a model to move and position itself well while it fights Terraria's bosses.

## Phases

**Phase 1**:
Supervised learning: a model copies the **Teacher** (behavioral cloning). It gives the model a head start before **Phase 2**.
_Avoid_: imitation phase

**Phase 2**:
Reinforcement learning: the model fights bosses itself and learns from how its own fights go. It starts from a **BC student** and makes it win more.
_Avoid_: Phase 3, fine-tuning

**Run**:
One training of an **RL student**, with its own name, such as `rl-001`. It can be stopped and continued.
_Avoid_: session, experiment

**Inference**:
A trained model plays the real game by itself. It picks every move, it doesn't learn, and the **Teacher** isn't there.
_Avoid_: AI play, except for the mod's button with that name

## Who plays

**Teacher**:
The planner that tries moves ahead in the game and grades them. It doesn't learn.
_Avoid_: planner, expert

**BC student**:
The model that comes out of **Phase 1**. BC stands for behavioral cloning.
_Avoid_: BC model, starting model, final student

**Sub-student**:
One of the 4 helper models that play fights while a synthetic dataset is made, so the **Teacher** can grade their mistakes. It isn't the **BC student**.
_Avoid_: student on its own, clone, agent

**RL student**:
A model that comes out of **Phase 2**. It learns from its own fights, not from the **Teacher**.
_Avoid_: RL model, PPO model, agent
