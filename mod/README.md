# Terrabot State Tracker (mod)

A tModLoader mod for the Terrabot project. It adds these things to Terraria:

| Feature | What it does | Folder |
|---|---|---|
| Auto-combat | Aims at the nearest valid enemy and attacks it for you | `AutoCombat/` |
| AI play | Runs the trained PyTorch movement policy; auto-combat still handles aiming, attacks and healing | `AutoCombat/AiPlay.cs` |
| Evaluation | Has the AI fight one boss 15 times, faster than normal, and saves a report | `Evaluation/` |
| Enemy filter | A switch that removes hostile NPCs and stops spawns, except during boss fights | `Enemies/` |
| Arenas | Saved spawn points with teleport buttons, and a command that builds the five boss arenas | `Arenas/` |
| Benchmark world | A script that generates a whole test world with the arenas inside it, then checks it | `Benchmark/` |
| Boss loadouts | A button per boss on the panel equips boss-specific gear, applies the preset health cap, adds a Zenith backup, and spawns that boss | `BossLoadouts.cs`, `BossLoadoutPlayer.cs` |
| State viewer | Shows the game's current state live in its own panel, using the observation feature names | `State/`, `UI/StatePanel.cs` |
| Recorder | Records a boss fight to a file, one step (state and movement action) every 3 ticks, for imitation learning | `Recording/` |

One panel (`UI/`) controls the first three and the boss loadouts. It starts in the top-left corner. Drag its title bar to move it, and click it to collapse or expand it. The eye at its right end is open while the panel is expanded and crossed out while collapsed. The state viewer panel works the same way. The panel stays on screen wherever you drop it, and it returns to the corner when you restart the game. The last line shows the window size and has a button that sets it to 1920 x 1080, the area auto-combat targets.

The Lunatic Cultist spawner does not start the Lunar Apocalypse when the Cultist dies. The Cultist can still be defeated normally.


## Setup

1. Install tModLoader (Steam) and launch it once.
2. Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
3. Link this folder into ModSources. Keep the link name `TerrabotStateTracker`.

   **macOS** (from `mod/`):
   ```sh
   ln -sfn "$(pwd)" ~/Library/Application\ Support/Terraria/tModLoader/ModSources/TerrabotStateTracker
   ```

   **Windows** (cmd, from `mod\`):
   ```bat
   mklink /J "%USERPROFILE%\Documents\My Games\Terraria\tModLoader\ModSources\TerrabotStateTracker" "%cd%"
   ```
   If Documents is redirected (for example to OneDrive), use that path.

4. In tModLoader, go to Workshop, then Develop Mods, then Build + Reload.

When you change code, raise `version` in `build.txt`. The Mods menu shows it, so you can tell at a glance whether the game loaded your newest build.

## How the code is organized

The mod uses four standard tModLoader building blocks:

| Building block | What it is for | Our classes |
|---|---|---|
| `ModPlayer` | Code that runs every tick for the local player | `AutoCombatPlayer` |
| `ModSystem` | World-level code: drawing UI, saving data, generating worlds | `ControlPanel`, `ArenaSystem`, `BenchmarkWorld` |
| `ModCommand` | Chat commands | `ArenaCommand` |
| `GlobalNPC` | Code that runs for every NPC in the game | `EnemyFilter` |

```
mod/
├── TerrabotStateTracker.cs     empty Mod class (tModLoader requires one)
├── BossLoop.cs                 the Loop button: starts the same boss again when a fight ends
├── BossRespawn.cs              respawn at the arena right after dying to a boss
├── AutoCombat/
│   ├── AutoCombatPlayer.cs     the hook: calls AutoCombat.Tick every tick
│   ├── AutoCombat.cs           the loop: look, aim lock, attack decision
│   └── TargetPicker.cs         chooses the target and knows what a boss part is
├── Enemies/
│   ├── EnemyFilter.cs          blocks spawns and removes hostile NPCs
│   └── NoLunarEvent.cs         stops the lunar event after the Lunatic Cultist
├── Arenas/
│   ├── Arena.cs                one saved arena: a name and a floor tile
│   ├── ArenaSystem.cs          the arena list, saving it with the world, teleporting
│   ├── ArenaCommand.cs         /arena build, save, remove, list
│   ├── ArenaBuilder.cs         picks a recipe, runs it, registers the arena
│   ├── ArenaCanvas.cs          drawing helpers: fill, clear, walls, liquid, torches, furniture
│   ├── NoBiomeSpread.cs        stops Corruption, Crimson and Hallow from spreading
│   ├── NoHardmode.cs           killing the Wall of Flesh doesn't change the world
│   └── Recipes/                one file per arena, plus ArenaParts.cs with shared pieces
├── Benchmark/
│   ├── BenchmarkWorld.cs       world generation hooks, output files, save data, reload check
│   ├── BenchmarkArenas.cs      where each arena goes and how it is built
│   ├── BenchmarkVerifier.cs    the audit: 115 pass or fail checks, or only one arena's (RunArena)
│   ├── ArenaRecord.cs          everything known about one built arena
│   └── ArenaAscii.cs           draws an arena as a text map
├── State/
│   ├── Fields.cs               a section's feature names and values, and the unit constants
│   ├── EncounterTracker.cs     follows the boss fight every tick: which boss, start time, health left
│   ├── ActionTracker.cs        snaps the player's keys to one of the 9 movement actions every 3 ticks, and presses it while recording
│   ├── MoveActions.cs          the 9 actions: keys to action and action to keys
│   ├── Bosses/                 turns a boss's raw ai[] numbers into phase, attack and attack timer
│   │   ├── BossDecoder.cs          picks the boss file by NPC type and holds the shared helpers
│   │   ├── BossStateTracker.cs     decodes every boss NPC each tick and times how long its attack has lasted
│   │   └── <Boss>State.cs          one file per boss, with its rules from notes/BOSS_AI.md
│   └── Features/               one file per section of notes/OBSERVATION_SPACE.md
│       ├── 1_MovementFeatures.cs       player physics and movement (spec A.1)
│       ├── 2_SurvivabilityFeatures.cs  survivability, buffs and debuffs (A.2)
│       ├── 3_CombatFeatures.cs         combat context (A.3)
│       ├── 4_EncounterFeatures.cs      boss and encounter context (A.4)
│       ├── 5_EnvironmentFeatures.cs    environment context (A.5)
│       ├── 6_EntityFeatures.cs         entities (B)
│       ├── 7_TerrainFeatures.cs        terrain (C)
│       └── 8_DebugFeatures.cs          player values that are not model inputs
├── Recording/
│   ├── Recorder.cs             the flow: toggle, start, capture each tick, end
│   ├── StartChecks.cs          what must be true before a fight is recorded, including the arena audit
│   ├── Episode.cs              one fight: pairs each state with its action and writes the lines
│   ├── FightOutcome.cs         the outcomes and the check for whether the fight ended
│   ├── RecorderChat.cs         the green, orange and red chat messages
│   ├── RecorderConfig.cs       the recording path and player_id (Settings > Mod Configuration)
│   ├── Observation.cs          one step's state, built from the same readers as the state viewer
│   ├── EpisodeFile.cs          the .jsonl.gz file: writing, the .partial name, renaming when done
│   └── BossKills.cs            which NPCs must die for each fight to count as won
└── UI/
    ├── PanelKit.cs             shared drawing (rounded fills, icons, mouse) and the draggable title bar
    ├── ControlPanel.cs         the main panel
    ├── StatePanel.cs           the state viewer (drawing only)
    └── Logo.png                the Terrabot wordmark in the main panel's title bar
```

## Auto-combat

### The idea

Auto-combat does what a player does with a mouse: point at an enemy, then hold the attack button. It does this on every game tick (60 times per second) and only when there is something worth attacking. If there is nothing to attack, it keeps the attack button released, so the held item cannot fire by accident. While enabled, it also uses healing potions when the player's health is low, even if there is no target.

Turn it on with the Auto-combat button on the panel. It starts off. While it is on, a `Target:` line on the panel shows what it is doing: the target's name, `no target`, or `<name> (hold a weapon)`.

### AI play

Train the movement policy using `model/train_behavioral_cloning.py`. The AI play panel button starts `model/ai_server.py` as a child Python process, talks to it over its standard input and output, and applies its nine-way movement action every three ticks. It also turns auto-combat on, so targeting, firing and healing keep running independently. To use custom paths or a different Python installation, edit `AI Play Config` under Settings → Mod Configuration. Press the button again to stop AI movement and restore the previous auto-combat setting.

The `AI model` button below it shows which `.pt` file AI play loads (by default `model/checkpoints/behavioral_cloning.pt`). Click it to choose another one in the system file picker (Finder on a Mac). The choice is saved to `AI Play Config`. If AI play is running, turn it off and on to load the new model.

`Move Randomness` in `AI Play Config` sets how the move is picked: 0 always takes the model's most likely move, 1 (the default) picks at random in proportion to the model's odds and holds it for a while so the player doesn't stutter (`model/ai_server.py`, `hold_or_pick`).

Takeover (Phase 2): while AI play is on, pressing a movement key (Left, Right, Jump, Down) gives you control for that decision, and the AI gets it back on the first decision where you press none. The panel shows "AI play (you're in control)", green and checked, while you steer. To record takeover fights, turn AI play on before pressing the boss button. Your moves are saved as `"human"` steps and become training data; the AI's are saved as `"agent"` and aren't learned from. Details in `notes/TAKEOVER_NOTES.md`.

### Automatic healing

Each tick, auto-combat compares current health with maximum health and checks the player's main inventory. When health is missing by at least the listed amount, it tries the matching potion in this priority order:

| Health missing | Potion |
|---:|---|
| 150 or more | Greater Healing Potion |
| 100 or more | Healing Potion |
| 50 or more | Lesser Healing Potion |

If the highest eligible potion is unavailable, it tries the next eligible potion. Terraria's normal quick-heal behavior consumes the potion and applies potion sickness, so another potion is not used during the cooldown. Potions stored in banks or the Void Vault are not considered.

### Where it runs

`AutoCombatPlayer` overrides `ModPlayer.SetControls`. The game calls that hook once per tick, after it has read your mouse and keyboard and before it uses the item in your hand. That timing matters. Anything we change there is treated as if the player did it.

### The loop, step by step

Every tick, `AutoCombat.Tick` runs these three steps in order.

1. **Look.** Every 3rd tick, pick a target (20 times per second). On the other ticks, reuse the last one. Picking is the expensive part, and a target rarely changes in 1/60 of a second.
2. **Aim lock.** Move the cursor onto the target. This happens every tick, because the game resets the cursor every tick and a single missed tick would let it drift.
3. **Attack decision.** Press the attack button only if two things are true: there is a locked target, and the item in your hand is a weapon.

```
                 every tick
                     |
                     v
        +-----------------------------+
        | tick number divisible by 3? |
        +-----------------------------+
            | yes                | no
            v                    |
   pick a new target             | keep the last target
            |                    |
            +----------+---------+
                       v
              is there a target?
               | no            | yes
               v               v
      release attack      move the cursor onto the target
      status: no target          |
                                 v
                       is the held item a weapon?
                        | no              | yes
                        v                 v
               release attack      does it hold or repeat on its own?
               status: hold        | yes                | no
               a weapon            v                    v
                              hold attack        press attack every other tick
```

### The same logic as code

This is a shortened version of `AutoCombat.Tick`, with the names kept so you can find each line in the real file.

```csharp
// 1. LOOK
if (Main.GameUpdateCount % 3 == 0)
    target = TargetPicker.Pick(player);
if (target == null || !target.active)
    return Hold(player, press: false, "no target");

// 2. AIM LOCK
Vector2 aim = TargetPicker.AimPoint(player, target);
Main.mouseX = (int)(aim.X - Main.screenPosition.X);   // world position to screen position
Main.mouseY = (int)(aim.Y - Main.screenPosition.Y);

// 3. ATTACK DECISION
Item item = player.HeldItem;
if (!IsWeapon(item))
    return Hold(player, press: false, target.FullName + " (hold a weapon)");

bool holdDown = item.autoReuse || item.channel;
Hold(player, press: holdDown || Main.GameUpdateCount % 2 == 0, target.FullName);
```

### How the target is chosen

`TargetPicker.Pick` looks at every active NPC and applies these rules in order.

1. Keep only threats. A threat is a boss or a part of a boss (worm segments, Moon Lord's eyes and hands), or a hostile NPC that can damage the player. Critters and town NPCs are never threats.
2. Keep only what you could actually shoot. The NPC's center must be inside a fixed box around you, the area a 1920 × 1080 screen shows at zoom 1, and there must be a clear line between you and it. A boss tunneling underground fails the second test, so you do not waste shots on it.
3. Take the nearest one that is left.
4. Exception: Moon Lord. If any part of it is shootable, it wins over everything else, in this order: the forehead eye if it is open, then the core if it is vulnerable, then the nearest open hand, then any hand. Terraria marks a closed eye or a protected core with `dontTakeDamage`, which is how the code tells them apart.

### How the aim point is chosen

The aim point is the target's center. Arrow weapons are the one exception: arrows fall as they fly, so the cursor is placed a little above the target. The offset grows with distance (it is the estimated drop over the arrow's flight time) and is capped at 48 pixels.

### How the attack decision works

A held item counts as a weapon when it does damage and is not a tool or a block. In code: damage above 0, a use animation, and no pickaxe, axe, hammer, tile or wall placement. This is why a torch or a pickaxe in your hand never gets "fired".

Once the item is a weapon, the question is how to press the button. Terraria only starts a new use when it sees a fresh press, so the right pattern depends on the weapon:

| Weapon type | What auto-combat does | Why |
|---|---|---|
| Auto-reuse weapons (Zenith, most guns) | Holds the button down | The game repeats the use by itself while the button is held |
| Channeled weapons (Last Prism, Vortex Beater) | Holds the button down | They only work while held |
| Everything else (many swords and bows) | Presses on one tick, releases on the next | Each use needs a fresh press, and holding the button would fire once and stop |

### Examples

| Situation | Panel shows | What happens |
|---|---|---|
| Auto-combat on, nothing hostile on screen | `Target: no target` | Cursor is left alone, attack stays released |
| Zombie on screen, Zenith in hand | `Target: Zombie` | Cursor locks on, attack is held, Zenith fires |
| Zombie on screen, torch in hand | `Target: Zombie (hold a weapon)` | Cursor locks on, nothing is pressed |
| Zombie behind a wall | `Target: no target` | Fails the line-of-sight test |
| Eater of Worlds on screen | `Target: Eater of Worlds` (nearest segment) | Every segment counts as a boss part |
| Moon Lord with its eye closed, core protected | `Target: Moon Lord` (a hand) | Falls through the priority list to a hand |

### A trap this code avoids

While your real mouse is over a UI panel, the game sets a flag called `delayUseItem` on every tick. That flag blocks item use, and the game only clears it when the attack button is released. Auto-combat holds the button down, so it never releases it, and the flag stays set forever. That is exactly what happens after you click the Auto-combat button, since your mouse is still on the panel.

So `AutoCombat.Hold` clears both `mouseInterface` and `delayUseItem` every time it presses the button. Without those two lines, auto-attack stops working as soon as you click the toggle.

### Limits

Auto-combat aims and attacks. It does not walk. A sword only connects if the enemy is already within reach.

## State viewer

Click Show state on the panel to open a second draggable panel. It shows the game's current state in raw game units, with the feature names from `notes/OBSERVATION_SPACE.md`. The values are read every frame while the panel is open. Nothing is stored or recorded.

Each section of the spec has its own file in `State/Features/`. The files are numbered in the order the panel shows them, which is the spec's order except that entities come before terrain. The panel titles leave out the spec's letters (A.1, B, C). To check a section by hand, open its file next to the spec table. The `Read` method at the top lists the features in the spec's order, one line each, with the unit in a comment. Longer calculations are in named helpers below it.

- First column: player physics and movement, then survivability, buffs and debuffs.
- Second column: combat, boss and encounter, then environment.
- Third column: the 8 nearest entities with all their fields. The rest are counted.
- Fourth column: the 33 by 33 terrain window (the player's tile is outlined) with its color key, then the debug values that are not model inputs (`abs_x`, `abs_y`, `knockback`, `raw_buff_ids`, `raw_buff_times`).

`EncounterTracker` runs every tick, even while the viewer is closed, so the fight's start time and health are right when the viewer opens.

### Boss phase, attack and timer

Every boss and boss part in the entity list also shows `individual_phase`, `attack_state` and `attack_state_timer`, next to `raw_ai`. `State/Bosses/` makes them:

- Each boss has its own file with a short `switch` from its `ai[]` numbers to names. The rules and line references are in `notes/BOSS_AI.md`, Classic mode only.
- A part reports its boss's phase. Worm segments, Destroyer segments and clones report the head's or the real boss's attack.
- A value the notes don't cover (an Expert-only state, for example) shows as `unknown`.
- `attack_state_timer` is the seconds since `attack_state` last changed. `BossStateTracker` counts it every tick, because many attacks end on a position check and no `ai[]` slot counts their time.
- Not decoded: the Eater of Worlds' despawn dive, the Wall of Flesh's 30% and 20% leech tiers and Plantera's one-tick tentacle spawn.
- None of it has been checked in-game yet.

## Boss loop and respawn

A boss button first takes you to the spawn point of the arena that boss is fought in (`ArenaSystem.GoToArenaOf`). If you are already inside that arena, you stay where you are. In a world without the benchmark arenas, the boss spawns where you stand, and you come back to that spot after the fight. Then everything an earlier fight left behind is cleared: any boss still alive, minions, hostile NPCs, shots, buffs, Potion Sickness and respawn immunity. So only one boss fight runs at a time.

If you die in a boss fight, the "You were slain" screen is skipped: on the next tick you are back at the spawn point of the last arena you teleported to or fought in, and the boss is gone (`BossRespawn`). With no teleport since the world loaded, it is the closest arena. The chat still says how you died, and still announces a defeated boss. No tombstone drops, because one in the arena would fail the recorder's arena check. This also covers the 5 seconds after a fight, when a leftover shot can still kill you. Other deaths are unchanged.

To repeat a boss (`BossLoop`), press Loop beside "Spawn boss", then a boss button. When the fight ends, by a win, a death or the boss leaving, you go back to the arena's spawn point. After a 2 second pause, in which you can move, the same boss starts again. The button is green with a checkmark while the loop is on. Turning it on during a fight repeats that fight. Turning it off lets the current fight finish and starts no more.

With Record during fight on, each fight is its own file, because the loop starts fights the same way the boss button does. If the recorder refuses a fight or the boss doesn't appear, the loop stops and the chat says why.

## Evaluation

Measures how well the AI model does against one boss.

1. Pick the model with the `AI model` button. Turn Record during fight off.
2. Press `Evaluate (15 fights)`, then a boss button. AI play and the loop turn on by themselves.
3. Keep the game's window in front. The game pauses when it isn't, and carries on when you come back.

The panel shows the fight number, the wins and the speed. Your keys are ignored while it runs, except the one that opens the inventory and menu. The boss, teleport, Enemies and recording buttons are locked until it ends. Press the button again to stop early. The report goes to `evals/` in the repo, as `.json` (everything) and `.md` (to read), and is saved after every fight. A fight still going after 6 minutes of game time counts as a `timeout`. Nothing is recorded to the recording folder, and recording can't be turned on until the evaluation ends.

Every fight starts at the arena's spawn point with the boss's loadout.

### From the shell

The same evaluation without the game's window, always at full speed (macOS only so far):

```
model/.venv/bin/python generator/headless.py evaluate wall-of-flesh golem --model model/checkpoints/NAME.pt
model/.venv/bin/python generator/headless.py evaluate all --model model/checkpoints/NAME.pt
```

`all` is the 11 bosses, several at a time (`--at-once`). It runs the code of the button and writes the same reports to `evals/`. It also checks the start of every fight, and stops if the player isn't at the spawn point or doesn't have the loadout. Your own worlds, players and settings aren't used, so Move Randomness is 1, its default.

`Fast` (on by default) removes the game's limit of 60 updates per second and draws only about 20 frames per second. It only works during an evaluation. Each update still moves the game by exactly one tick, so a fight is the same, just sooner. What needed care (`Evaluation/FastForward.cs`):

- The AI's reply takes real time. During an evaluation the game waits for each reply, at both speeds. `late_moves` in the report counts replies to an older observation and should be 0.
- Drawing refreshes a few things the fight depends on: the camera position used for aiming, and the scan for biomes, campfires and heart lanterns. Fast mode refreshes these itself, as often as at normal speed.
- The game lowers its graphics quality when it draws few frames, and that also slows liquids. Fast mode holds it at the 60 fps value.

`model/compare_evals.py` compares two reports, for example of two models.

### Checking fast mode

`Check fast mode` plays the same fights at normal and at fast speed and compares every tick: the player, the enemies, the projectiles and the AI's moves. The game's and the AI's random choices come from a seed, so the same seed should give the same fight. It uses 3 seeds each for the Eye of Cthulhu and the Eater of Worlds. For each seed:

1. Two fast fights, which must be identical. If not, fights can't be repeated and the check stops.
2. A fast fight that doesn't wait for the AI's replies. It must differ, which shows that the check notices a real fault.
3. A normal-speed fight, which must be identical to the fast one. If it isn't, a second normal fight shows whether fights repeat at normal speed.

The report goes to `evals/<time>_fast-mode-check.md` and `.json`, with the first tick and value that differ. It won't start with the game's Frame Skip setting on On. Keep the game's window in front, and the mouse still and off the panel. The check doesn't cover four things, because it holds them equal at both speeds: graphics quality, the exact tick on which the game notices a new biome or campfire, wind and rain, which stay as they were, and falling stars, which are off. It says nothing about bosses it doesn't fight.

## Recorder

Records boss fights for imitation learning. The format is in `notes/DATA_PIPELINE.md` and the start and end rules are in `notes/COMBAT_CONTROLLER.md`.

To record a fight:

1. Set the recording path and your `player_id` in Settings > Mod Configuration. Point the path at `data/recordings/` in your clone of the repo. An empty path means `TerrabotRecordings` in tModLoader's save folder.
2. Load the benchmark world and turn on Record during fight in the panel.
3. Click the boss's button. The recorder checks the boss's arena, then you are taken there if you aren't in it. If the world has no benchmark arenas or the arena fails its audit, nothing spawns, you aren't moved, and the chat says why.
4. Fight. The fight is saved when the boss dies, you die, the boss leaves, or you turn recording off.

Each fight is one file, `<recording path>/<boss>/<boss>_<player_id>_<UTC time>_<4 hex digits>.jsonl.gz`. It is named `.partial` until the fight ends.

The chat says when the path is set, when recording turns on or off, when a recording starts, when it is saved (with the outcome, time and number of steps), and when the arena check or a file write fails.

How it works:

- At the end of each update where the game's tick counter is a multiple of 3, `Recorder` captures the state with `Observation.Read`. The next `SetControls` sees the same counter, and `ActionTracker` picks the action there and hands it to `Recorder.OnDecision`, which writes the step. So each step is (s_t, a_t), exactly 3 ticks after the last. A gap that isn't 3 is counted in `timing_errors` and reported once in chat.
- While recording, `ActionTracker` presses the chosen action for all 3 ticks it covers, in place of your raw keys (the snapping rules in `notes/DATA_PIPELINE.md`). So each state only shows actions already recorded, and each recorded action is exactly what the game did. You may notice up to 2 ticks (about 33 ms) of input delay while recording. A key counts for a step if it is held on the decision tick or was newly pressed since the last one. If you press Jump again while the current action still holds it (a fast double jump), that step releases Jump and the next one presses it, because the game only fires a double jump after it sees Jump released. That second jump comes 3 ticks (50 ms) later.
- The newest step is held back one decision, so the last one can be marked `terminated` or `truncated`.
- `BossKills` lists the NPCs that must die for each fight and notes each real kill. A fight is won when all of them are gone and one was killed in the last 2 ticks. Dying on the same tick is still a win, with `player_died: true`.

Not built yet: resetting world flags, a time limit and blocking world saves. None of the recorder has been tested in-game yet.

## Enemy filter

The Enemies button on the panel (`EnemyFilter.EnemiesOn`). It starts unchecked, which means no enemies. While it is unchecked:

- `EditSpawnPool` empties the spawn pool, so nothing spawns on its own.
- `PreAI` removes hostile NPCs that already exist.
- Nothing is removed while a boss is alive. The check is whether any boss or boss part exists (`TargetPicker.IsBossPart`), and it runs once per tick, not once per NPC. That keeps the boss, every part of it, and its minions.
- Town NPCs, critters and target dummies are never touched.

Whatever the switch says, town NPC shots (the Guide's arrows and the like) are removed in their first update while a boss is alive (`TownNpcShots`). The Guide still plays his bow animation, but no arrow comes out. Otherwise the Guide damages the boss and kills its minions, which changes the fight's length and the HP the recording sees. Town NPCs that attack by swinging aren't covered; the benchmark world has none.

Also whatever the switch says, bosses drop nothing (`NoBossLoot`): no items, boss bags, coins, healing potions or hearts from the boss or its parts, or from anything killed while a boss is alive. Hearts from minions would otherwise heal you mid-fight, so your HP in a recording would depend on lucky drops. The boss still dies normally, so wins are still detected.

The switch works in singleplayer only. It is not synced to a server.

### No lunar event

In vanilla, killing the Lunatic Cultist starts the lunar event: four Celestial Pillars spawn, and killing all four starts a countdown that summons Moon Lord. `NoLunarEvent` replaces the call that starts it (`WorldGen.TriggerLunarApocalypse`) with one that does nothing, so the Cultist fight ends with the Cultist. If a world already has the event running, it is ended on load and the pillars are removed. Moon Lord can still be spawned from the panel.

## Arenas

Corruption, Crimson and Hallow don't spread in any world while the mod is loaded (`NoBiomeSpread`), so an arena stays the same from one fight to the next. Tiles that are already corrupted stay that way. For the same reason, killing the Wall of Flesh doesn't turn a world to Hardmode and leaves no box of bricks (`NoHardmode`). That holds for every world you play with the mod on; turn the mod off to reach Hardmode.

An arena is a name plus the tile you stand on. `ArenaSystem.Arenas` holds the list. It saves the list with the world (`SaveWorldData` and `LoadWorldData`) and empties it when a world unloads (`ClearWorld`), so one world's arenas never leak into another. Every arena becomes a teleport button on the panel, and teleporting also sets your respawn point. The five built arenas (Surface, Corruption, Underworld, Jungle, Temple) get their own button color and an item icon (`ArenaLooks` in `UI/ControlPanel.cs`); an arena saved under any other name keeps the plain button.

Chat commands (`ArenaCommand`):

- `/arena build <name>` builds that arena around where you stand, saves it, teleports you in, and makes it your respawn point and the world spawn. Singleplayer only. The names are `surface`, `corruption`, `underworld`, `jungle` and `temple`, in any capitalization.
- `/arena save <name>` saves the spot under your feet. Reusing a name replaces it.
- `/arena remove <name>` and `/arena list`.

How a build works:

1. `ArenaBuilder` takes the tile under your feet as the origin and finds the recipe for that name in `Recipes/`.
2. The recipe draws on an `ArenaCanvas`. The canvas uses coordinates relative to the origin. `dx` is columns to the right. `up` is rows above the floor row: 0 is the floor row itself, 1 is the first row of air, and negative numbers are below the floor. A rectangle's `(dx, up)` is its bottom-left corner, and it grows right and up.
3. `canvas.Finish()` asks Terraria to fix tile shapes and frames, and then the arena is registered and you are teleported.

| Arena | What it is | Stand |
|---|---|---|
| `surface` | 400 tiles wide, open sky, 4 platforms | on the surface |
| `corruption` | 140 by 50 room in an Ebonstone shell, 4 platforms | inside rock |
| `underworld` | 1,500 tile ash bridge over lava, built to the right | at the bridge start |
| `jungle` | 120 by 100 room, mud shell with a jungle grass coat, 3 platforms | inside rock |
| `temple` | 60 by 40 Lihzahrd room with an altar, 2 platforms | inside rock |

The sizes come from `World Specs.md`. The in-game builder uses thin shells (4 or 8 tiles). The benchmark world uses thick ones, so the biome tile counts stay high enough.

## Benchmark world

One command builds a Small Corruption world with the five arenas inside, checks it, and reloads it to check again:

```sh
python3 scripts/generate_benchmark_world.py --seed terrabot_v1_seed001
```

Options: `--world-name` (defaults to the seed), `--difficulty` (0 is Classic and the default, 3 is Journey), `--out-dir` (default `worlds/master`), `--workspace`, `--port` and `--timeout`.

The script runs without any GUI:

1. It copies the mod into its own workspace (`.benchmark-workspace/`) and builds it there. Your saves and mods are never touched.
2. First boot: it starts a tModLoader server that creates the world. The mod forces Corruption (`PreWorldGen`). After all the normal world generation steps, it carves the arenas and audits them (`PostWorldGen`).
3. It checks that the `.wld`, the `.twld` and `world_verify.json` exist and that the audit passed.
4. Second boot: it loads the saved world and runs the whole audit again while the server saves on exit. This proves the arenas survive a save and a load.
5. It copies the original generated world and the results to `--out-dir`.

The generator only runs when the script sets the `TERRABOT_OUT_DIR` environment variable. Worlds you create by hand with the mod enabled are left alone.

Files written to `--out-dir`:

- `<name>.wld` and `<name>.twld`: the world, and the mod's data for it.
- `arenas_manifest.json`: arena coordinates for other tools. Its `arena_id` is the letter A to E.
- `world_verify.json`: every check with pass or fail and a detail line. Read this first when a run fails.
- `artifacts/arena_*.txt`: a text map of each arena.

Where everything goes (x grows to the right, y grows downward):

| Arena | Letter | Location | Player spawn |
|---|---|---|---|
| Surface | A | centered, on the natural surface | center, on the floor |
| Corruption | B | Cavern layer, x = 900 | center, on the floor |
| Underworld | C | Underworld, x = 2400 to 3899 | 30 tiles from the right end |
| Jungle | D | Cavern layer, x = 2100 | center of the lowest platform |
| Temple | E | Cavern layer, x = 3300 | 10 tiles from the left wall |

A spawn tile is the bottom-left tile of the player's 2 by 3 hitbox, so the floor is the row just below it. The generated arenas are also added to the panel's teleport list under their names.

## Good to know

- Tile coordinates have y growing downward, so "up" in `ArenaCanvas` means a smaller y.
- Placing a tile erases the wall behind it (`ResetToType` does this). Draw walls last.
- The game resets the mouse every tick. That is why the aim lock runs every tick.
- Panel clicks read the real mouse (`PlayerInput.MouseX` and `MouseY`), because auto-combat overwrites `Main.mouseX` and `Main.mouseY`.
- On Apple Silicon, tModLoader can crash while it unloads the old mod during Build + Reload. Setting `"System.GC.Concurrent": false` in `tModLoader.runtimeconfig.json` (in the tModLoader folder) fixes it. A tModLoader update may overwrite that file.
- `Localization/` is generated by tModLoader. Leave it as it is.
