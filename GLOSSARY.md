# Terrabot

Terrabot trains a model to move and position itself well while it fights Terraria's bosses.

## Phases

**Phase 1**:
Supervised learning: a model copies the **Teacher** (behavioral cloning). It gives the model a head start before **Phase 2**.
_Avoid_: imitation phase

**Phase 2**:
Reinforcement learning: the model fights bosses itself and learns from how its own fights go. It starts from a **BC model** and makes it win more.
_Avoid_: Phase 3, fine-tuning

**Run**:
One training of an **RL model**, with its own name, such as `rl-001`. It can be stopped and continued.
_Avoid_: session, experiment

## Who plays

**Teacher**:
The planner that tries moves ahead in the game and grades them. It doesn't learn.
_Avoid_: planner, expert

**BC model**:
The model that comes out of **Phase 1**. BC stands for behavioral cloning.
_Avoid_: starting model, final student

**Student**:
One of the 4 helper models that play fights while a dataset is made, so the **Teacher** can grade their mistakes. It isn't the **BC model**.
_Avoid_: clone, agent

**RL model**:
A model that comes out of **Phase 2**.
_Avoid_: PPO model, agent
