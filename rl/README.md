# Phase 2: reinforcement learning

The BC student from Phase 1 copies the teacher. Here it fights the bosses itself and learns from how its own fights go (PPO). The goal is to win at least 90% of the fights against each of the 11 bosses. Fewer hits come second.

It only learns to move. The mod aims, shoots and heals.

The BC student must have today's network (`model/README.md`, "Model"). The commands below name `terrabot-all-test-001.pt`, which is from before it and doesn't load any more. Use one that was trained since.

This page first shows how to set it up on [Windows](#set-it-up-on-windows) or [macOS](#set-it-up-on-macos), then how to [train](#train) and [what to send back](#send-back-a-run). How it works comes after that.

## Set it up on Windows

You need a computer with at least 8 GB of memory. An NVIDIA GPU makes training faster, but it isn't needed.

1. Install Terraria and tModLoader from Steam. Open tModLoader once until you see its menu, then close it. It downloads a part that is needed later.

2. Open PowerShell and install Git, Python and .NET 8:

   ```powershell
   winget install Git.Git
   winget install Python.Python.3.13
   winget install Microsoft.DotNet.SDK.8
   ```

   Close PowerShell and open it again. Otherwise it doesn't find them.

3. Download this repo to your user folder. Don't put it in OneDrive (often that includes Desktop and Documents), because training writes many files.

   ```powershell
   cd ~
   git clone https://github.com/jcebermudo/terrabot
   cd terrabot
   ```

4. Place the BC student somewhere on your computer, preferably in `model\checkpoints\` (make that folder first). It isn't in the repo.

5. Run setup. `--bc-student` is the path to the BC student, so change it if yours has another place or name:

   ```powershell
   py rl\setup.py --bc-student model\checkpoints\terrabot-all-test-001.pt
   ```

It takes a few minutes. It checks what you installed, downloads the Python packages, makes the game world and plays one short fight. If something is missing, it says what to do. Then run the same command again. It ends with "Everything works" and the command that starts training.

## Set it up on macOS

1. Install Terraria and tModLoader from Steam. Open tModLoader once until you see its menu, then close it.
2. Install [Python 3.11 or newer](https://www.python.org/downloads/) and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
3. Download this repo:

   ```sh
   cd ~
   git clone https://github.com/jcebermudo/terrabot
   cd terrabot
   ```

4. Place the BC student somewhere on your computer, preferably in `model/checkpoints/` (make that folder first). It isn't in the repo.
5. Run setup, with the path to the BC student. It does the same as on Windows:

   ```sh
   python3 rl/setup.py --bc-student model/checkpoints/terrabot-all-test-001.pt
   ```

## Train

Always run the commands from the repo's folder (`cd ~/terrabot`). `rl-001` is the name of the run. You choose it.

### Start a new run

A new run always needs `--bc-student`, the model it starts from.

Windows:

```powershell
model\.venv\Scripts\python rl\train.py rl-001 --bc-student model\checkpoints\terrabot-all-test-001.pt
```

macOS:

```sh
model/.venv/bin/python rl/train.py rl-001 --bc-student model/checkpoints/terrabot-all-test-001.pt
```

It trains for 8 hours. Press Ctrl+C to stop it earlier. Try it for an hour first by adding `--minutes 60`, because the first 40 minutes only prepare.

### Continue a run

Use the same name, without `--bc-student`. The run keeps its own copy of the BC student.

Windows:

```powershell
model\.venv\Scripts\python rl\train.py rl-001
```

macOS:

```sh
model/.venv/bin/python rl/train.py rl-001
```

It goes on after the last finished round, for another 8 hours.

### While it trains

Every round prints one line with the wins against each boss, the weakest first. A round takes about 2.5 minutes on a Mac with 8 games. A new run knows no win rates. They come from its own fights, and "28% of 25" means that there are only 25 so far. Each boss's last 100 count.

The model doesn't change in the first 15 rounds, about 40 minutes. They prepare the critic and show how the BC student does: about 75 fights per boss. After them, the run decides which bosses are weak ([more](#staying-close-to-the-bc-student)).

The computer stays awake while it trains. Keep a laptop plugged in and open: closing it can still put it to sleep.

| Add this | What it does |
|---|---|
| `--minutes 15` | Trains for 15 minutes instead of 8 hours |
| `--games 4` | Plays 4 games at the same time. Without it, training chooses a number that fits the processor and the memory, at most 8. With fewer games, the computer stays usable and a round takes longer. It learns the same from it |

If something goes wrong:

| What you see | What to do |
|---|---|
| The computer is slow, or its memory is full | Stop it and continue with fewer games, for example `--games 3` |
| "PyTorch can't use the NVIDIA GPU" | Update the [NVIDIA driver](https://www.nvidia.com/drivers) and run setup again |
| "Another command is still running games" | Run the command that the message shows. It closes those games |
| "The world couldn't be made" | Send the owner `.headless/world.log` |
| "A game kept crashing" | Send the owner the files `.headless/rl*.log`, then start it again |

It can't run at the same time as an evaluation without a window or the generator, because they share `.headless/`.

## Send back a run

Send the owner the whole folder `rl/checkpoints/rl-001/`, as a zip file. The owner puts it in the same place and evaluates the model there, so that all models are compared in the same world. The run can also be continued on that computer.

| File | What it is |
|---|---|
| `best.pt` | The model that looked best during training |
| `latest.pt` | The model after the last round |
| `round-010.pt`, `round-020.pt`, ... | A copy of every 10th round's model |
| `log.jsonl` | The numbers of every round |
| `state.pt`, `bc-student.pt` | What it needs to continue |

The models have the same format as any other model. Evaluate without a window plays them. AI play in the normal game hasn't been tried with one yet.

`best.pt` can be wrong. The win rates come from each boss's last 100 fights. Early in a run there are fewer, so luck counts for more. Later they change slowly: the Eater of Worlds gets about one fight per round, so if a model becomes much worse against it, that shows only after about 20 rounds. Test a model before you trust it, and try the copies if it disappoints:

Windows:

```powershell
model\.venv\Scripts\python headless\headless.py evaluate all --model rl\checkpoints\rl-001\best.pt --fights 100
```

macOS:

```sh
model/.venv/bin/python headless/headless.py evaluate all --model rl/checkpoints/rl-001/best.pt --fights 100
```

## The files

You only start `setup.py` and `train.py`, and `tests/check.py` after a change. In the code, `from helpers...` means `model/helpers/`. The files in `rl/helpers/` are imported by their own name, such as `from ppo import learn`.

| File | What it does |
|---|---|
| `setup.py` | Prepares a computer and plays one short fight |
| `train.py` | The loop: play, learn, save. Also which boss gets how much time |
| `helpers/play.py` | Plays the fights, with the same rule for holding a move as AI play |
| `helpers/ppo.py` | Learns from a round of fights |
| `helpers/env.py` | One game as a Gymnasium environment, and the points |
| `helpers/bc_student.py` | Finds the BC student and keeps a copy of it in the run |
| `tests/check.py` | Tests the points, the credit and the learning. Run it after a change. It plays two short fights and needs no model and no dataset |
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

All 11 bosses are mixed in every round, so the model doesn't forget any. In the first 15 rounds each is equally likely to be next, so that all get about the same number of fights. After that, each gets at least 2% of the playing time, on average over many rounds: every game draws its next boss by chance. The rest goes to the bosses below 90%, and the further below, the more. Long fights would otherwise count for more, so this divides time and not fights.

## How much is a round

A round has about 131,000 decisions (1.8 hours of fighting), divided over the games. So the number of games changes how long a round takes, but not how much the model learns from it.

The games run on the processor. The GPU only does the learning, which is a little less than half of a round on a Mac. Learning on an NVIDIA GPU hasn't been tried yet.

## Every computer makes its own world

If there is no world, setup and training make it and check it. The five arenas are always the same. The terrain around them can differ between computers, and then a fight's dice fall differently. That didn't make fights clearly easier or harder: in a world that differed, the BC student won 141 of 160 fights without a window against 8 bosses, where about 145 were expected.

## Staying close to the BC student

Playing differently from the BC student costs a little while the model learns. For the bosses that the BC student already beats, this cost stays at 1, so the model keeps what works. For the weak ones it starts at 0.03 and gets 2% smaller every round until they reach 90%, but never smaller than 0.003. It never grows back.

Weak means below 90% in the first 15 rounds. That is decided once. With about 75 fights per boss, one that is really just above 90% can count as weak by chance. Nothing limits the model's moves in a fight.

## Kept apart from the rest

Nothing outside `rl/` and `mod/RL/` depends on them. Three older files know about them: `mod/Teacher/HeadlessJobs.cs` starts the `rl` job, `generator/generate.py` ignores `mod/RL/`, so a change there doesn't stop a dataset that is being made, and `model/pyproject.toml` lists Gymnasium.
