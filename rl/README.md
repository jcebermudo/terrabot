# Phase 2: reinforcement learning

The BC model from Phase 1 copies the teacher. Here it fights the bosses itself and learns from how its own fights go (PPO). The goal is to win at least 90% of the fights against each of the 11 bosses. Fewer hits come second.

It only learns to move. The mod aims, shoots and heals.

## Use it

macOS or Windows, Python 3.11+, tModLoader and the .NET 8 SDK are required. Training starts from
`model/checkpoints/terrabot-all-test-001.pt`; put the Phase 1 checkpoint there first. The runner makes and checks the
benchmark world on its first run.

On Windows, from the repository root in PowerShell:

```powershell
py -3 -m venv model\.venv
model\.venv\Scripts\python.exe -m pip install -e "model[rl]"
model\.venv\Scripts\python.exe rl\train.py NAME --minutes 15
```

Use `model\.venv\Scripts\python.exe rl\train.py NAME` for the 8 hour default. On macOS, the equivalent commands are:

```sh
model/.venv/bin/python -m pip install -e "model[rl]"
model/.venv/bin/python rl/train.py NAME --minutes 15
caffeinate -i model/.venv/bin/python rl/train.py NAME
```

Ctrl+C stops it. The same command goes on after the last finished round, for another 8 hours or the `--minutes` you give. Every round prints the win rate against each boss, the weakest first.

In `rl/checkpoints/NAME/`, `best.pt` is the model that looked best during training, `latest.pt` the one after the last round, and `round-010.pt`, `round-020.pt` and so on are copies of every 10th round. They have the same format as any other model. Evaluate without a window plays them. AI play in the normal game hasn't been tried with one yet.

`best.pt` can be wrong. The win rates come from each boss's last 100 fights, which start as the BC model's own and are replaced one by one. The Eater of Worlds gets about one fight per round, so if a model becomes much worse against it, that shows only after about 20 rounds. Test a model before you trust it, and try the copies if it disappoints:

```
model/.venv/bin/python headless/headless.py evaluate all --model rl/checkpoints/NAME/best.pt --fights 100
```

It can't run at the same time as an evaluation without a window or the generator, because they share `.headless/`.

## The files

| File | What it does |
|---|---|
| `train.py` | The loop: play, learn, save. Also which boss gets how much time |
| `play.py` | Plays the fights, with the same rule for holding a move as AI play |
| `ppo.py` | Learns from a round of fights |
| `env.py` | One game as a Gymnasium environment, and the points |
| `check.py` | Tests all of this against saved fights. Run it after a change |
| `../mod/RL/RlFight.cs` | The game's side: plays one move, then waits for the next |

## The points

| What happens | Points |
|---|---|
| Win | +1 |
| Death, 6 minutes without a result, or the boss leaves | -1 |
| Boss health taken off | up to +1, spread over the fight |
| Health lost | -0.5 per full bar |

A death scores -0.5 at best. A win scores 2, minus 0.5 for every full bar of health lost on the way, so winning pays more unless it costs more than 5 bars. The hit that kills costs only the health that was left.

## Which boss when

All 11 bosses are mixed in every round, so the model doesn't forget any. Windows uses one game at a time because tModLoader locks the shared world while a server is open; other systems use eight. Each boss gets at least 5% of the playing time on average, and the rest goes to bosses below 90%, with more time for the weaker ones. Long fights would otherwise count for more, so this divides time and not fights.

## Staying close to the BC model

Playing differently from the BC model costs a little while the model learns. For the bosses that the BC model already beats, this cost stays at 1, so the model keeps what works. For the Moon Lord, The Destroyer and The Twins it starts at 0.3 and gets 2% smaller every round until they reach 90%. It never grows back. Nothing limits the model's moves in a fight.

## Kept apart from the rest

Nothing outside `rl/` and `mod/RL/` depends on them. Three older files know about them: `mod/Teacher/HeadlessJobs.cs` starts the `rl` job, `generator/generate.py` ignores `mod/RL/`, so a change there doesn't stop a dataset that is being made, and `model/pyproject.toml` lists Gymnasium.
