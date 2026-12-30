# terrabot

An AI that learns to move and position itself well while it fights Terraria's bosses. It fights 11 of them, from the Eye of Cthulhu to the Moon Lord.

It learns in two phases. In Phase 1, a model copies the teacher, a planner that tries moves ahead in the game. In Phase 2, that model fights the bosses itself and learns from its own fights.

To train a model in Phase 2 on your own computer, follow the guide in [rl/README.md](rl/README.md). It has steps for Windows and macOS.

| Folder | What it does |
|---|---|
| [mod/](mod/README.md) | The tModLoader mod: arenas, bosses, aiming and healing, AI play and evaluations |
| [generator/](generator/README.md) | Makes the datasets for Phase 1 from the teacher's fights |
| [model/](model/README.md) | Trains the BC student, and runs a model for the mod |
| [rl/](rl/README.md) | Phase 2: reinforcement learning |
| `headless/` | Runs the game without a window. The generator, evaluations and Phase 2 use it |
| `scripts/` | Makes the game world |

The words used here are explained in [GLOSSARY.md](GLOSSARY.md). The first version of this project is in the git history, at commit `9d03a8f`.
