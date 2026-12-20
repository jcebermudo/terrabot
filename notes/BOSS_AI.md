# Boss AI in Classic mode

How the 11 bosses behave in Classic difficulty, read from the game's decompiled code. It is the source for the `individual_phase`, `attack_state` and `attack_state_timer` decoders in `OBSERVATION_SPACE.md`. Expert, Master, For the Worthy and other special-seed paths are left out. Nothing here has been checked in-game yet.

`L` line numbers point into `Terraria.NPC` and `P` line numbers into `Terraria.Projectile`, decompiled from tModLoader 2026.10.3.1. The decompiled code is not in the repo. To get it again:

```
dotnet tool install ilspycmd --tool-path ./ilspy
./ilspy/ilspycmd -t Terraria.NPC -o <folder> "<tModLoader folder>/tModLoader.dll"
./ilspy/ilspycmd -t Terraria.Projectile -o <folder> "<tModLoader folder>/tModLoader.dll"
```

On this Mac, prefix the `ilspycmd` lines with `DOTNET_ROOT=$HOME/.dotnet DOTNET_ROLL_FORWARD=Major`.

## Notes for the decoders

- Each boss uses its four `ai[]` slots in its own way. Most keep the phase in one slot and the attack in another, but the Eater of Worlds, the Destroyer, Plantera and the Wall of Flesh's eyes keep their state in `localAI`. Those `localAI` values only update in singleplayer or on the server, which is how the bot runs.
- A slot can mean different things in different states. For example, the Eye of Cthulhu's `ai[2]` is a timer while it hovers and a spin speed while it transforms.
- Several attacks end on a position check, not a timer (Skeletron's and Skeletron Prime's arms, for example). No slot counts their time.
- Because of the two points above, the proposal (not yet decided) is to compute `attack_state_timer` as seconds since `attack_state` last changed, counted by the mod. `OBSERVATION_SPACE.md` currently says to read it from `ai[]` timer slots.
- Destroyed Moon Lord hands and the head refill `life` to `lifeMax` and set `ai[0] = -2`; the dying core sets `ai[0] = 2`. Health tracking must count those parts as 0, which `EncounterTracker` and the entity `hp_fraction` do not do yet.
- Expert-only attacks that never happen in Classic: the Eye of Cthulhu's phase-2 rapid dashes, the Eater of Worlds' Vile Spit and the Lunatic Cultist's Ancient Doom.
- Projectile damage values are the raw argument each AI passes to `NewProjectile`. In Classic, `GetAttackDamage_ForProjectiles(normal, expert)` returns `normal` (L1957-1965). Not checked: whether damage to the player is scaled elsewhere.
- Mechdusa (`IsMechQueenUp`) branches in the Twins, the Destroyer and Skeletron Prime are left out. Mechdusa only spawns when `remixWorld || getGoodWorld` (L14831). Not checked: every other place `mechQueen` could be set (L28310 sets it from an NPC with `ai[3] != 0`, the Mechdusa spawn path at L92274).

## Eye of Cthulhu (NPC 4)

The eye hovers above the player and spawns Servants of Cthulhu, then makes 3 dashes, and repeats. Below 50% life it spins in place for 200 ticks (3.33 s) and enters phase 2. Phase 2 has a shorter hover with no servants and faster dashes. At day, or when the target is dead, it flies up and despawns.

### Parts
| Part | NPC ID | aiStyle | Code (line range) |
|---|---|---|---|
| Eye | 4 | 4 | L20425-21331 |

Minion: Servant of Cthulhu (NPC 5) has its own AI and is not covered here.

### Slots
`SetDefaults` zeroes every `ai[]` and `localAI[]` slot (L3655-3662). No phase or attack info is in `localAI`.

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| `ai[0]` | Phase | 0 = phase 1, 1 = transform spin-up, 2 = transform spin-down, 3 = phase 2 | none |
| `ai[1]` | Sub-state in phases 0 and 3 | 0 = hover, 1 = dash windup (1 tick), 2 = dashing. 3, 4, 5 exist but are Expert-only | Timer in `ai[0]` = 1 and 2: counts 0 to 100 (L20792) |
| `ai[2]` | Timer in hover and dash | hover: 0 to 600 (P1) or 0 to 200 (P2). dash: 0 to 150 (P1) or 0 to 130 (P2) | In `ai[0]` = 1 and 2 it is spin speed, not a timer: +0.005/tick up to 0.5, then -0.005/tick down to 0 (L20775-20791) |
| `ai[3]` | P1 hover: servant-spawn counter. Dash: index of the current dash | hover P1: 0 to 110. dash: 0, 1, 2 | 0 in `ai[0]` = 1 and 2 in Classic (only For the Worthy sets it to 1, L21262) |

### Phases
| individual_phase | Read from | Starts when |
|---|---|---|
| `phase_1` | `ai[0]` == 0 | Spawn (all ai = 0). |
| `transform` | `ai[0]` in {1, 2} | From phase 1 when `life < lifeMax * 0.5` (Expert uses 0.65) (L20754-20770). Checked every tick at the end of the phase-1 block, in any sub-state. Sets `ai[1..3]` = 0. |
| `phase_2` | `ai[0]` == 3 | `ai[0]` = 2 and `ai[1]` reaches 100 → `ai[0]` = 3, `ai[1]` = 0, `ai[2]` = 0 (L20842-20856). |

Phase 2 sets `defense = 0` every tick (L20899) and contact damage to 23 (L20900, L20914). 23 is the Classic value: `GetAttackDamage_LerpBetweenFinalValues(normal, expert)` returns `normal` in Classic (L1947-1955).

### Attacks
Before all state code: if `Main.IsItDay()` or the target is dead, the eye does `velocity.Y -= 0.04`, `EncourageDespawn(10)`, and returns (L20541-20546). `ai[]` is frozen while this happens. `EncourageDespawn(n)` only caps `timeLeft` at n and sets `despawnEncouraged` (L2273-2280).

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `flee` | Not in `ai[]`: day, or target dead | Flies up and despawns (see above). | until removed | none | none |
| `p1_hover` | `ai[0]`=0, `ai[1]`=0 | Flies toward a point 200 px above the player, max speed 5, accel 0.04 (L20551-20602). | 600 ticks (10 s), `ai[2]` 0 to 600 (L20603-20616) | → `ai[1]`=1, `ai[2]`=0, `ai[3]`=0, retarget | Servant of Cthulhu (NPC 5). `ai[3]` +1 per tick only while the eye's bottom is above the player's top and the eye is < 500 px from its hover point (L20617-20621). At `ai[3]` >= 110 (110 ticks, 1.83 s, of such ticks) spawns one servant aimed at the player at speed 5, `ai[3]` = 0 (L20632-20662). Up to 5 per hover (ticks 110, 220, ... 550) if the condition holds the whole time. |
| `p1_dash_windup` | `ai[0]`=0, `ai[1]`=1 | Faces the player, sets velocity straight at the player at speed 6 (L20675-20699). | 1 tick | → `ai[1]`=2 | none |
| `p1_dash` | `ai[0]`=0, `ai[1]`=2 | Flies on that velocity. From `ai[2]` >= 40 it slows x0.98/tick (L20701-20727). | 150 ticks (2.5 s), `ai[2]` 0 to 150 (L20728-20737) | `ai[3]`++, `ai[2]`=0. If `ai[3]` >= 3 → `ai[1]`=0, `ai[3]`=0 (hover); else → `ai[1]`=1 (next dash) (L20739-20751) | none |
| `transform_spin_up` | `ai[0]`=1 | Spin speed `ai[2]` rises 0.005/tick to 0.5. Velocity x0.98/tick, no attacks (L20773-20897). | 100 ticks (1.67 s), `ai[1]` 0 to 100 | → `ai[0]`=2, `ai[1]`=0. Gore (eye pieces) and roar (L20851-20876) | none in Classic (servant spawns here are Expert-only, L20802) |
| `transform_spin_down` | `ai[0]`=2 | Spin speed `ai[2]` falls 0.005/tick to 0 (`ai[3]` is 0 in Classic). Velocity x0.98/tick, no attacks. | 100 ticks (1.67 s), `ai[1]` 0 to 100 | → `ai[0]`=3 (phase 2) | none in Classic |
| `p2_hover` | `ai[0]`=3, `ai[1]`=0 | Flies toward a point 120 px above the player, max speed 6, accel 0.07 (L20920-20982). | 200 ticks (3.33 s), `ai[2]` 0 to 200 (L20983-20995) | → `ai[1]`=1, `ai[2]`=0, `ai[3]`=0, retarget | none |
| `p2_dash_windup` | `ai[0]`=3, `ai[1]`=1 | Roar, velocity at the player at speed 6.8 (L21005-21034). | 1 tick | → `ai[1]`=2 | none |
| `p2_dash` | `ai[0]`=3, `ai[1]`=2 | Flies on that velocity. From `ai[2]` >= 40 it slows x0.97/tick (L21036-21063). | 130 ticks (2.17 s), `ai[2]` 0 to 130 (L21064-21069) | `ai[3]`++, `ai[2]`=0. If `ai[3]` >= 3 → `ai[1]`=0, `ai[3]`=0; else → `ai[1]`=1 (L21071-21093) | none |

Full cycles: phase 1 is 600 + 3 x (1 + 150) = 1053 ticks (about 17.6 s). Phase 2 is 200 + 3 x (1 + 130) = 593 ticks (about 9.9 s). Whole transform is 200 ticks (3.33 s).

Unreachable in Classic, but map them to `unknown` so the decoder does not crash:
- `ai[1]` = 3 (aimed fast dash), 4 (fast dash), 5 (drop below player). Every way in is Expert-only (L20916-20918, L20989-20992, L20996-21003, L21079-21083). `ai[1]` = 4 is only reached from 3 (L21206).
- Return to `ai[0]` = 2 from phase 2 is For the Worthy only (L21256-21264).

### Timer
- `p1_hover`: `ai[2]` counts up to 600. Reset to 0 entering the dash (L20612) and after the last dash (L20740).
- `p1_dash`: `ai[2]` counts up to 150. Reset to 0 at the end of each dash (L20740).
- `p2_hover`: `ai[2]` counts up to 200. Reset to 0 entering the dash (L20987) and on entering phase 2 (L20855).
- `p2_dash`: `ai[2]` counts up to 130. Reset to 0 at the end of each dash (L21072).
- `transform` (`ai[0]` = 1 or 2): `ai[1]` counts up to 100. Reset to 0 when `ai[0]` changes (L20852).
- Dash windups: no timer (1 tick).
- Not a timer: `ai[2]` in transform (spin speed). `ai[3]` in P1 hover (servant counter, only counts while the "above player and near" condition holds, not reset when it fails).
- Normalized timer: `ai[2] / end`, or `ai[1] / 100` in transform.

### Open questions
- `Main.IsItDay()` is defined in `Main`, which is not in the decompiled files. Guess: it is `Main.dayTime` (possibly flipped in special seeds). It controls fleeing (L20541).
- What removes the eye after `EncourageDespawn` (the `timeLeft` countdown) is outside this AI code. Not traced.
- Phase-1 contact damage and defense are not set in this block; they come from `SetDefaults`. Phase-2 values (defense 0, damage 23 before strength scaling) are from L20899-20915.

## Eater of Worlds (NPC 13, 14, 15)

A worm of 67 segments (Classic) that burrows toward the player, leaves the ground, falls in an arc and dives back. Every segment has its own life. Killing a body segment splits the worm into two worms. In Classic it only moves and deals contact damage.

### Parts
| Part | NPC ID | aiStyle | Code (line range) |
|---|---|---|---|
| Head | 13 | 6 | `AI_006_Worms()` L54231-55743 (shared worm AI) |
| Body | 14 | 6 | same |
| Tail | 15 | 6 | same |

Each segment has its own life: `realLife = -1` for types 13-15 (L54554-54557), and `ai[3]` is never set for them (L54730, L54785). The boss is defeated when the last segment of type 13/14/15 dies: `checkDead` calls `DropEoWLoot` (L84318), which drops loot only when no other type 13/14/15 is active (L84535-84549).

Segment count: the head (`ai[2]` = 65) spawns bodies with `ai[2]` = 64 down to 0 (65 bodies), and the body with `ai[2]` = 0 spawns the tail (L54775-54784). That gives 1 head + 65 bodies + 1 tail = 67 NPCs at spawn.

### Slots
All three types share one AI.

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| `ai[0]` | NPC index (`whoAmI`) of the next segment toward the tail (L54772, L54777, L54782) | 0-199; 0 for a tail | "Rest of the worm not spawned yet" flag: the spawn block runs when `ai[0]` == 0 (L54726) |
| `ai[1]` | NPC index of the previous segment toward the head (L54790) | 0-199; 0 for the original head and for a head made by a split | Body and tail follow it (L55318) |
| `ai[2]` | Body segments still to spawn behind this one, used only at spawn (L54742, L54775, L54791) | head: 65 in Classic (`GetEaterOfWorldsSegmentsCount`, L54178-54185); each next body one less; tail ends at -1; 0 for a head made by a split | Not a timer; static after spawn |
| `ai[3]` | unused | 0 | none |
| `localAI[0]` | Heads only: 1 = burrowing (can steer), 0 = in open air (falling) (L55672-55689) | 0 or 1 | Set from `flag2` each tick |

### Phases
No phase: there is no HP-based phase and no phase variable, and behavior never changes with HP in Classic. Output one constant phase and expose the worm's structure instead:
- `num_heads`: count of active NPCs of type 13 (each is an independent worm).
- `num_segments`: count of active NPCs of types 13, 14, 15.
- Per segment: its role (`type` 13/14/15) and its worm, found by walking `ai[1]` up to a type 13.

Splitting runs every tick, server or singleplayer (L54904-54961):
- Any segment dies if both neighbors (`npc[ai[1]]` and `npc[ai[0]]`) are inactive (L54906-54914).
- A head dies if the segment behind it (`npc[ai[0]]`) is inactive (L54915-54923).
- A tail dies if the segment ahead of it (`npc[ai[1]]`) is inactive (L54924-54932).
- A body whose leader (`npc[ai[1]]`) is inactive or not a worm becomes a head (type 13): `SetDefaultsKeepPlayerInteraction(13)`, life = new `lifeMax` x old life fraction, keeps `ai[0]`, everything else zeroed (so `ai[1]` = 0, `ai[2]` = 0), retargets (L54933-54946).
- A body whose follower (`npc[ai[0]]`) is inactive or not a worm becomes a tail (type 15), same life-fraction rule, keeps `ai[1]` (L54947-54960).
- So killing body segment X turns X's follower into a new head and X's leader into a new tail: two worms. The new head does not respawn segments because its `ai[0]` != 0 (L54726).

### Attacks
No attack states in `ai[]`. Vile Spit (NPC 666) from head and bodies is Expert-only (L54498-54534). For the Worthy adds spit from Eaters of Souls (L54093-54107). Neither applies in Classic.

Only heads steer. Bodies and tails snap to stay `width*scale` px behind their leader with velocity 0 (L55318-55365); use the state of their worm's head. Head speed is 10, accel 0.07 in Classic (L55130-55138). `flag2` (can steer) is true if the head overlaps a solid tile, a top-solid tile with frameY 0, or a tile with liquid > 64 (L55008-55031), or if no active player is within a 1000-px box (L55032-55053).

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `burrow_chase` | head `localAI[0]` == 1 | Steers toward the player through tiles; dig sound every 10-20 ticks (L55451-55669). | not fixed | `flag2` turns false (head leaves tiles) | none |
| `airborne` | head `localAI[0]` == 0 | Cannot steer: gravity +0.11/tick up to 10, keeps horizontal momentum (L55402-55450). Falls in an arc, then dives back. The most predictable moment. | not fixed | `flag2` turns true (head touches tiles) | none |
| `despawn_dive` | Not in `ai[]`: head type 13 and the target is not in Corruption/Crimson or is dead, and no living player is `ZoneCorrupt` (L55474-55497) | Aims straight down (`num53` = 0, `num54` = 10, L55518-55519). | until removed | Below `(rockLayer + maxTilesY)/2` tiles it deletes itself and the whole chain behind it (L55498-55516) | none |

Also: if the target is dead, `EncourageDespawn(300)` (L54566-54568).

### Timer
- No slot counts time. Output 0, or ticks since head `localAI[0]` last changed, counted by our own code.
- `ai[2]` is a spawn count, not a timer.

### Open questions
- The 67-segment total is derived from the spawn chain (L54726-54792), not a constant in the code.
- Not checked: whether head `localAI[0]` is synced to multiplayer clients. It triggers `netUpdate`, but `localAI` is normally not sent. Reliable in singleplayer.
- Not checked in-game: body and tail follow their leader only if `ai[1]` > 0 (L55318), so a segment whose leader is NPC index 0 would act like a free head. The "both neighbors dead" check on a head reads `npc[0]` because a head's `ai[1]` is 0 (L54906).

## Skeletron (NPC 35, 36)

The head hovers above the player for 800 ticks, then spins at the player for 400 ticks, and repeats. Two hands each loop through a slam and a swipe, out of step by 150 ticks. Only the head must die; hands are optional. At day the head enrages for good (damage 1000, defense 9999).

### Parts
| Part | NPC ID | aiStyle | Code (line range) |
|---|---|---|---|
| Head | 35 | 11 | L22324-22663 (type 68, Dungeon Guardian, shares it; ignored) |
| Hand x2 | 36 | 12 | L22664-22943 |

On its first tick the head spawns two hands (L22328-22345):
- Hand A: `ai[0]` = -1, `ai[1]` = head index, `ai[3]` = 0.
- Hand B: `ai[0]` = +1, `ai[1]` = head index, `ai[3]` = 150 (starts half-way, so the hands attack out of step).

### Slots
Head:

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| `ai[0]` | Init flag | 0 on the first tick only, then 1 forever (L22331) | none |
| `ai[1]` | State | 0 = hover, 1 = spin, 2 = enraged (day), 3 = despawn | none |
| `ai[2]` | Timer | 0 to 800 in state 0, 0 to 400 in state 1 | Frozen in states 2 and 3 |
| `ai[3]` | unused | 0 | none |
| `localAI[0]` | Spawn-sound flag (clients or Dungeon Guardian only, L22347-22351) | 0 or 1 | not useful |

Hand:

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| `ai[0]` | Side | -1 or +1. Idle spot is `head.centerX - 200*ai[0]`, so -1 = right of head, +1 = left of head (L22773-22846, L22848) | Constant |
| `ai[1]` | Head's NPC index (parent `whoAmI`) | 0-199 | Constant |
| `ai[2]` | State | 0 idle, 1 slam windup, 2 slam, 3 idle, 4 swipe windup, 5 swipe | When the head is gone: +10 per tick until > 50, then the hand dies (L22667-22676). In singleplayer it dies the same tick. |
| `ai[3]` | Idle timer | 0 to 300 | Counts only in states 0 and 3, and only while head `ai[1]` == 0 |

### Phases
No HP-based phase in Classic. Everything that depends on how many hands are alive (extra head defense, head skull shots, faster spin) is Expert-only (L22365-22420, L22553-22605), so the head acts the same with 0, 1 or 2 hands.

| individual_phase | Read from | Starts when |
|---|---|---|
| `normal` | head `ai[1]` in {0, 1} | Spawn |
| `enraged` | head `ai[1]` == 2 | `Main.IsItDay()` and head `ai[1]` is not 2 or 3 → `ai[1]` = 2, roar (L22360-22364). Checked every tick. Never cleared. |

Also output `hands_alive`: count of active type 36 with `ai[1]` == head index (0, 1, 2). Informative only in Classic.

### Attacks
Head:

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `hover` | head `ai[1]` == 0 | Normal contact damage. Floats toward a point 250 px above the player: vertical accel 0.02 (max 2), horizontal accel 0.05 (max 8) (L22421-22498). | 800 ticks (13.33 s), `ai[2]` 0 to 800 (L22424-22431) | → `ai[1]`=1, `ai[2]`=0, retarget | none in Classic |
| `spin` | head `ai[1]` == 1 | Spins, defense -10 (L22535), contact damage = `defDamage` in Classic (L22552). Velocity set every tick straight at the player at speed 1.5 (L22546-22612). Sound on `ai[2]` == 2. | 400 ticks (6.67 s), `ai[2]` 0 to 400 (L22536-22545) | → `ai[1]`=0, `ai[2]`=0 | none in Classic |
| `enraged` | head `ai[1]` == 2 | Day. Damage 1000, defense 9999, spins and homes on the player at speed 8 (L22614-22626). Effectively unkillable. | until it kills or despawns | never (sticky) | none |
| `despawn` | head `ai[1]` == 3 | Entered when the target is dead or more than 2000 px away on X or Y, and still so after a retarget (L22352-22359). Falls (vy +0.1), slows X x0.95, `EncourageDespawn(50)` (L22627-22636). | until removed | never (sticky) | none |

Cycle: hover 800 + spin 400 = 1200 ticks (20 s).

Hand ("head busy" means head `ai[1]` != 0):

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `idle` (next: slam) | hand `ai[2]` == 0 | If head `ai[1]` == 0: hovers at head + (-200*`ai[0]`, +230), accel 0.04 y / 0.07 x, `ai[3]` counts up (L22734-22846). If head busy: hovers above the head at head + (-120*`ai[0]`, -100), accel 0.07 y / 0.1 x, `ai[3]` does not count (L22683-22733). If head `ai[1]` == 3: `EncourageDespawn(10)` (L22679-22682). | 300 ticks (5 s) of head-hover time, `ai[3]` 0 to 300 (L22736-22746) | → `ai[2]`=1, `ai[3]`=0 | none |
| `slam_windup` | hand `ai[2]` == 1 | Rises: vy -0.1/tick (cap -8), vx x0.95 (L22853-22873). Runs whatever the head is doing. | Guess: about 90-95 ticks (about 1.5 s) if the head stays still (430 px at 0.1 accel, cap 8) | Hand top < head top - 200 (L22874) → `ai[2]`=2, velocity at the player at speed 18 (L22876-22885) | none |
| `slam` | hand `ai[2]` == 2 | Flies on that velocity unchanged. | About dist/18 ticks | Hand top > player top, or vy < 0 (L22890-22893) → `ai[2]`=3 | none |
| `idle` (next: swipe) | hand `ai[2]` == 3 | Same code as state 0 (L22677). | 300 ticks (5 s) of head-hover time, `ai[3]` 0 to 300 | → `ai[2]`=4, `ai[3]`=0 | none |
| `swipe_windup` | hand `ai[2]` == 4 | Moves outward: vx += 0.1 x (-`ai[0]`) per tick (cap 8 either way), vy x0.95 (L22895-22923). | Guess: about 75-80 ticks (about 1.3 s) if the head stays still (300 px from the 200-px idle spot) | Hand centerX more than 500 px left or right of head centerX (L22924) → `ai[2]`=5, velocity at the player at speed 17 (L22926-22935) | none |
| `swipe` | hand `ai[2]` == 5 | Flies on that velocity unchanged. | About horizontal dist / abs(vx) | Hand passes the player horizontally in its X direction (L22938-22941) → `ai[2]`=0 | none |

Order per hand: 0, 1, 2, 3, 4, 5, then 0 again. Hand B leaves idle after 150 ticks (2.5 s), hand A after 300. States 0 and 3 can share the name `idle`; keeping them apart tells the agent the next attack.

### Timer
- Head `hover`: `ai[2]` counts up to 800. Reset to 0 at the switch to spin (L22427).
- Head `spin`: `ai[2]` counts up to 400. Reset to 0 at the switch to hover (L22543).
- Head `enraged` and `despawn`: no timer. `ai[2]` keeps its old value; ignore it.
- Hand `idle` (`ai[2]` 0 or 3): `ai[3]` counts up to 300. Reset to 0 when leaving idle (L22744). Pauses while the head is busy.
- Hand states 1, 2, 4, 5: no timer; they end on position checks and `ai[3]` stays 0. Our code must count ticks itself if a timer is wanted.

### Open questions
- Same `Main.IsItDay()` guess as Eye of Cthulhu; it controls the enrage (L22360).
- Hand durations for states 1, 2, 4, 5 are guesses: they end on position checks and the head keeps moving.
- `swipe` ends only when the hand passes the player in its X direction; if vx were exactly 0 it would never end. Not seen as a real case.
- Head `ai[1]` = 2 and 3 look permanent: no code sets them back to 0. If the player comes back after the head went to 3, it still despawns.
- What removes the head after `EncourageDespawn` (the `timeLeft` countdown) is outside this AI code. Not traced.

## Wall of Flesh (NPC 113, 114, 115)

The mouth walks sideways across the world and speeds up as its life drops. Two eyes fire EyeLaser bursts, 11 Hungries bite on leashes, and the mouth spits Leeches in bursts. Every change is driven by the mouth's life; there is no phase state machine and no daytime enrage (no `IsItDay` check in aiStyle 27/28/29). The wall is removed (`active = false`) if it gets within 160 px of the world edge (L26255-26258).

### Parts
| Part | NPC ID | aiStyle | Code (line range) |
|---|---|---|---|
| Mouth (main body, owns life) | 113 `WallofFlesh` | 27 | L26253-26674 |
| Eye (x2) | 114 `WallofFleshEye` | 28 | L26675-26832 |
| The Hungry (x11 at start) | 115 `TheHungry` | 29 | L26833-27030 |
| Hungry II (detached) | 116 `TheHungryII` | 2 | not covered; spawned when a 115 dies (L105051-105053) |
| Leech (head/body/tail) | 117/118/119 | 6 (`AI_006_Worms` L54231) | not covered |

Stats: mouth life 8000, damage 50, defense 12 (L5459-5467). Eye has lifeMax 8000 but shares the mouth's life through `realLife` (L26682-26686). Hungry life 240, damage 30, defense 10 (L5495-5502). Leech head 117 life 60, damage 26 (L5522-5530).

Eyes and Hungries hold no parent index in a slot. Every life % check in their code reads the mouth's life through `Main.npc[Main.wofNPCIndex].life`.

Part spawn (mouth, once, L26661-26673): when `localAI[0] == 1` the mouth sets `localAI[0] = 2` and spawns the upper eye with `ai[0] = 1` (L26665), the lower eye with `ai[0] = -1` (L26667), and 11 Hungries with `ai[0] = j*0.1 - 0.05` for j = 0..10, giving -0.05, 0.05, ..., 0.95 (L26669-26672).

### Slots
Mouth (113):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0] | unused | 0 | none |
| ai[1] | Leech timer. +1 every tick (L26297). While `ai[2]==0`, +1 extra if life < 50% and +1 extra if life < 20% (L26298-26307). | cooldown: 0 to >2700; burst: 0 to >60 | Same slot on two scales (cooldown and burst) |
| ai[2] | Leech burst step. 0 = cooldown, non-zero = in a burst. | 0, 2, 3, 4 (4 only if life < 30%) between ticks; 1 exists only inside one tick | none |
| ai[3] | unused | 0 | none |
| localAI[0] | Init flag: 0 to 1 (L26259-26264), then 2 after parts spawn (L26663) | 0, 1, 2 | none |
| localAI[1] | Despawn fade while the target is dead: +1/180 per tick; at 1.0 (180 ticks, 3 s) the WoF vanishes (L26556-26574) | 0..1 | none |
| localAI[3] | Roar sound timer, cosmetic (L26333-26338) | none | none |

Eye (114):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0] | Which eye. `> 0` = upper eye (between wall middle and top), else lower eye (L26692) | +1 or -1, set at spawn (L26665/L26667) | none |
| ai[1..3] | unused | 0 | none |
| localAI[1] | Laser timer, counts up at rate `r` (L26749-26769) | 0 to >600 (charge) or 0 to >45 (burst) | Same slot on two scales |
| localAI[2] | Laser burst step. 0 = charging, >= 1 = in burst | 0..(`num453`-1) | none |

Eye rate `r` of `localAI[1]` per tick: 1, +1 if mouth life < 75%, +1 if < 50%, +1 if < 25%, +2 if < 10%, so r = 1, 2, 3, 4, 6 (L26748-26769). Burst size `num453`: 4, +1 (< 75%), +1 (< 50%), +2 (< 25%), +3 (< 10%), so 4, 5, 6, 8, 11 (same lines). Each eye has its own localAI, so the two eyes run independent timers.

The Hungry (115):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0] | Anchor height on the wall, as a fraction of draw-area height (L26906-26907) | -0.05..0.95, fixed at spawn | none |
| ai[1] | Hit-stun timer: set to 10 when hit (L26835-26838), -1 per tick (L27011-27014). While > 0 it does not steer and keeps its knockback velocity. | 0..10 | none |
| ai[2] | Reach cycle: +1 per tick; when > 100 the leash length is x1.3; reset after > 200 (L26908-26916) | 0..200 | none |
| ai[3] | unused | 0 | none |

### Phases
| individual_phase | Read from | Starts when |
|---|---|---|
| 0 | `life / lifeMax` of NPC 113 | life >= 75% |
| 1 | same | life < 75% |
| 2 | same | life < 50% |
| 3 | same | life < 30% |
| 4 | same | life < 25% |
| 5 | same | life < 20% |
| 6 | same | life < 10% |

What changes at each threshold (Classic):
- 75%: wall speed +0.25, from 1.5 (L26471) to 1.75 px/tick (L26472-26475); eye fires faster; Hungry stronger.
- 50%: wall speed +0.4 to 2.15 (L26476-26479); leech cooldown halves (L26300-26303); eyes and Hungry stronger.
- 30%: leech bursts give 4 leeches instead of 3 (L26316-26320).
- 25%: wall speed +0.5 to 2.65 (L26480-26483); eyes stronger.
- 20%: leech cooldown to 1/3 (L26304-26307).
- 10%: wall speed +0.6 to 3.25 (L26484-26487); eyes strongest.

The 75/50/25/10 tiers are shared by mouth speed and eyes. The 30% and 20% tiers only change leeches and can be dropped if not needed.

### Attacks
Mouth (113). It always walks horizontally toward its direction (L26518-26551) with Y locked to the middle of the draw area (L26460-26470). Contact damage only. The leech cycle is its only state.

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `leech_cooldown` | `ai[2] == 0` | Walks, no leeches | Until `ai[1] > 2700`. Rate 1 (life >= 50%): 2701 ticks (45.0 s). Rate 2 (20-50%): 1351 ticks (22.5 s). Rate 3 (< 20%): 901 ticks (15.0 s) | `ai[1] > 2700`: ai[2]=1 (L26308-26311) | none |
| `leech_burst` | `ai[2] > 0` | One leech per step. On the tick `ai[2]` becomes 1 the step check at L26314 already passes (`ai[1]` is still > 2700), so leech 1 spawns at once and `ai[2]=2, ai[1]=0`. Then one step every 61 ticks (`ai[1] > 60`). | 3 leeches over 122 ticks (2.0 s); 4 leeches over 183 ticks (3.05 s) when life < 30% | `ai[2] > num414` (3, or 4 if life < 30%): ai[2]=0 (L26323-26326). That step still spawns a leech, so a burst gives `num414` leeches. | Leech head (NPC 117) from the mouth with `velocity.X = direction*8` (L26327-26331), only if fewer than 10 leech heads exist |

Leeches use the worm AI (aiStyle 6, `AI_006_Worms` L54231) and get a speed and acceleration bonus when the WoF is below 50% life (L55183-55190). Not decoded further.

Eye (114):

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `laser_charge` | `localAI[2] == 0` | No firing | Until `localAI[1] > 600`: r=1 601 ticks (10.0 s); r=2 301 (5.0 s); r=3 201 (3.35 s); r=4 151 (2.5 s); r=6 101 (1.7 s) | localAI[2]=1, localAI[1]=0 (L26780-26786) | none |
| `laser_burst` | `localAI[2] >= 1` | Each step needs `localAI[1] > 45` and line of sight to the player (`Collision.CanHit`); then reset `localAI[1]`, `localAI[2]++`, fire one laser (L26790-26830). Blocked line of sight pauses the burst while the timer keeps growing. | Step every `floor(45/r)+1` ticks with line of sight: r=1 46 (0.77 s), r=2 23, r=3 16, r=4 12, r=6 8. Shots per burst = `num453 - 1` = 3, 4, 5, 7, 10 | `localAI[2] >= num453`: localAI[2]=0 (L26796-26799), back to `laser_charge`. That step still fires. | EyeLaser (83) at the player, only if the player is in front of the wall (`flag27`, L26722-26743). Speed 9/10/11/13 and damage 11/12/13/15 for mouth life >= 50% / < 50% / < 25% / < 10% (L26802-26819) |

The Hungry (115), optional states. Stun and reach cycle run independently.

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `hungry_stunned` | `ai[1] > 0` | No steering, keeps knockback velocity | 10 ticks after each hit | `ai[1]` reaches 0 | none |
| `hungry_short_reach` | `ai[2] <= 100` | Leash at base length | 101 ticks | `ai[2] > 100` | none |
| `hungry_long_reach` | `ai[2] > 100` | Leash x1.3 | 100 ticks; full cycle 201 ticks (3.35 s) | `ai[2] > 200`: ai[2]=0 | none |

Hungry scaling by mouth life (Classic, L26845-26874): leash length `num459` 300 px (>= 75%), 500 (< 75%), 700 (< 50%). Contact damage 30, 45 (< 75%), 60 (< 50%). Defense 10, 20, 30. Damage goes through `GetAttackDamage_ScaledByStrength` (L1932-1935), which returns `normal x EnemyDamageMultiplier x strengthMultiplier`. Max speed 4 px/tick (L26961).

### Timer
- Mouth: `ai[1]` counts up. Reset to 0 at each leech step (L26322) and nowhere else. In cooldown it grows by 1, 2 or 3 per tick, so normalize by 2700, not by tick count. In a burst it grows by exactly 1 per tick (the extra increments only run when `ai[2]==0`); normalize by 60.
- Eye: `localAI[1]` counts up, reset to 0 at charge end (L26785) and at each burst shot (L26794). Rate 1 to 6 per tick; normalize by 600 (charge) or 45 (burst).
- Hungry: `ai[2]` counts up 0 to 200 and wraps (L26908-26915). `ai[1]` counts down 10 to 0 after a hit.

### Open questions
- Eye laser timers (`localAI[1]`, `localAI[2]`) only advance on the server or in singleplayer; the eye AI returns at L26744 when `netMode == 1`. A multiplayer client reads 0 or stale values.
- Not checked in-game: mouth `ai[2]==1` is set and moved on within the same tick (L26310, then L26314-26321), so it should never be observed. Based on statement order.
- Leech count per burst (3, or 4 below 30% life) is derived from the step logic. The `CountNPCS(117) < 10` cap can make fewer appear.
- Guess: Hungry damage scaling assumes `EnemyDamageMultiplier` and `strengthMultiplier` are both 1 in Classic (not checked in `GameModeInfo`).
- Leech AI (aiStyle 6) and Hungry II AI (aiStyle 2) are not decoded.

## The Twins (NPC 125, 126)

Retinazer and Spazmatism fight at the same time, each with its own life and its own phase. In phase 1 each hovers and shoots, then does a dash series. Below 40% life a twin spins in place for 200 ticks and enters phase 2 with new attacks. Nothing in aiStyle 30/31 reacts to the other twin dying. In daytime (`Main.IsItDay()`) or with a dead target, the twin flies upward (`velocity.Y -= 0.04`), calls `EncourageDespawn(10)` and skips the rest of its AI (Ret L27121-27126, Spaz L27761-27766); `ai[]` keeps its last values. This is a despawn, not an enrage.

### Parts
| Part | NPC ID | aiStyle | Code (line range) |
|---|---|---|---|
| Retinazer | 125 | 30 | L27031-27666 |
| Spazmatism | 126 | 31 | L27667-28303 |

Stats: Retinazer life 20000, damage 45, defense 10 (L5645-5652). Spazmatism life 23000, damage 50, defense 10 (L5663-5670). No parent; each twin is independent.

### Slots
Both twins use the same layout:

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0] | Phase | 0 = phase 1, 1 = transform part A (spin up), 2 = transform part B (spin down, mouth shown), 3 = phase 2 | none |
| ai[1] | Sub-state in phase 1 and 2 | 0 = hover/shoot, 1 = start dash (1 tick), 2 = dashing | Transform timer, 0 to 100, when `ai[0]` is 1 or 2 |
| ai[2] | Sub-state timer in phase 1 and 2 | 0 to 600/70/300/180 (Ret), 600/42/400/80 (Spaz) | Spin speed in transform: 0 to 0.5 to 0 radians per tick |
| ai[3] | Phase 1 hover: shot cooldown | 0..60 | Dash counter in dashes (Ret 0..3, Spaz P1 0..9, Spaz P2 0..5); Ret phase 2: unused (0) |
| localAI[1] | Phase 2 shot timer, rate depends on life | Ret: >180 / >60; Spaz: >8 | Not reset on sub-state change |
| localAI[2] | Spaz phase 2 flamethrower sound timer, cosmetic | none | none |

### Phases
| individual_phase | Read from | Starts when |
|---|---|---|
| `phase1` | `ai[0] == 0` | Spawn |
| `transform` | `ai[0] == 1` or `ai[0] == 2` | In phase 1, `life < 0.4 * lifeMax`, checked every tick at the end of the phase-1 block in any sub-state; sets `ai[0]=1`, `ai[1..3]=0` (Ret L27339-27346, Spaz L27979-27986) |
| `phase2` | `ai[0] == 3` | After 200 transform ticks |

Transform (Ret L27349-27421, Spaz L27989-28061):
- `ai[0]==1`: `ai[2] += 0.005` per tick, capped at 0.5; `rotation += ai[2]` (spins up). `ai[1]` counts up.
- At `ai[1] >= 100`: `ai[0]++`, `ai[1]=0`. The 1 to 2 step plays a sound and spawns gore (eye breaks, mouth shows) (L27382-27401 / L28022-28041).
- `ai[0]==2`: `ai[2] -= 0.005` per tick, floor 0 (spins down). At `ai[1] >= 100`: `ai[0]=3`, `ai[2]=0`.
- Total 100 + 100 = 200 ticks (3.33 s). Velocity x0.98 per tick (drifts to a stop). No attacks.

Phase 2 stats: damage = `defDamage * 1.5` (Ret L27422, Spaz L28063); defense = `defDefense + 10` for Ret (L27423), `+ 18` for Spaz (L28064).

### Attacks
Retinazer (125):

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `ret_hover_laser` | `ai[0]==0`, `ai[1]==0` | Flies to a point 300 px to the side of and 300 px above the player (max speed 7, accel 0.1) (L27131-27210) | 600 ticks (10 s), `ai[2]` 0 to 600 (L27211, L27218-27226) | `ai[2] >= 600`: ai[1]=1, ai[2]=0, ai[3]=0 | EyeLaser (83), speed 9 plus small random spread, damage 20 (L27261-27276). `ai[3]` +1 per tick only while Ret is above the player (`position.Y+height < player.Y`) and within 400 px of its hover point (L27227-27231); fires at `ai[3] >= 60`, every 60 ticks (1 s) while that holds (L27253-27255) |
| `ret_dash_windup` | `ai[0]==0`, `ai[1]==1` | Sets velocity 12 px/tick straight at the player (L27281-27300) | 1 tick | ai[1]=2 | none |
| `ret_dash` | `ai[0]==0`, `ai[1]==2` | Flies straight; from `ai[2]>=25` slows x0.96 per tick (L27302-27321) | 70 ticks (1.17 s) per dash; 4 dashes x 71 ticks (with windup) = 284 ticks (4.7 s) | `ai[2] >= 70`: `ai[3]++`, ai[2]=0; if `ai[3] >= 4` then ai[1]=0, ai[3]=0, else ai[1]=1 (L27322-27337) | none |
| `ret_hover_deathlaser` | `ai[0]==3`, `ai[1]==0` | Flies to 300 px straight above the player (max speed 8, accel 0.15), faces player (L27425-27499) | 300 ticks (5 s), `ai[2]` 0 to 300 (L27500-27513) | `ai[2] >= 300`: ai[1]=1, ai[2]=0, ai[3]=0 | DeathLaser (100), speed 8.5, damage 25 (L27539-27556). `localAI[1]` rate 1, +1 (< 75%), +1 (< 50%), +1 (< 25%), +2 (< 10%); fires when `> 180` with line of sight. Life is already < 40%, so rate 3 gives a shot every 61 ticks (1.0 s), rate 4 (< 25%) every 46, rate 6 (< 10%) every 31 |
| `ret_side_rapidfire` | `ai[0]==3`, `ai[1] != 0` (only 1 is ever set) | Flies to 340 px to the side of the player at the same height (max speed 8, accel 0.2), faces player (L27559-27614) | 180 ticks (3 s), `ai[2]` 0 to 180 (L27657-27665) | `ai[2] >= 180`: ai[1]=0, ai[2]=0, ai[3]=0 | DeathLaser (100), speed 9, damage 18 (L27642-27655). `localAI[1]` rate 1, +0.5 (< 75%), +0.75 (< 50%), +1 (< 25%), +1.5 (< 10%); fires when `> 60` with line of sight. Rate 2.25 gives every 27 ticks (0.45 s); < 25%: 3.25, every 19; < 10%: 4.75, every 13 |

Retinazer has no dash in phase 2.

Spazmatism (126):

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `spaz_hover_fireball` | `ai[0]==0`, `ai[1]==0` | Flies to a point 400 px to the side of the player at the same height (max speed 12, accel 0.4) (L27769-27845) | 600 ticks (10 s), `ai[2]` 0 to 600 (L27846-27859) | `ai[2] >= 600`: ai[1]=1, ai[2]=0, ai[3]=0 | CursedFlameHostile (96), speed 12 plus random spread, damage 25 (L27880-27898). `ai[3]` +1 per tick with no position or line-of-sight check, only "target not dead" (L27862-27864); fires at `ai[3] >= 60`, every 60 ticks (1 s) (L27874-27876) |
| `spaz_dash_windup` | `ai[0]==0`, `ai[1]==1` | Velocity 13 px/tick at the player (L27902-27940) | 1 tick | ai[1]=2 | none |
| `spaz_dash` | `ai[0]==0`, `ai[1]==2` | Flies straight; from `ai[2]>=8` slows x0.9 per tick (L27942-27961) | 42 ticks (0.7 s) per dash; 10 dashes x 43 ticks = 430 ticks (7.2 s) | `ai[2] >= 42`: `ai[3]++`; if `ai[3] >= 10` then ai[1]=0, ai[3]=0, else ai[1]=1 (L27962-27977) | none |
| `spaz_flamethrower` | `ai[0]==3`, `ai[1]==0` | Chases a point 180 px to the side of the player (max speed 4, accel 0.1) (L28065-28147) | 400 ticks (6.67 s), `ai[2]` 0 to 400 (L28148-28161) | `ai[2] >= 400`: ai[1]=1, ai[2]=0, ai[3]=0 | EyeFire (101), speed 6 plus half of Spaz velocity, damage 30 (L28189-28216), only with line of sight (L28162). `localAI[1]` rate 1, +1 (< 75%), +1 (< 50%), +1 (< 25%), +2 (< 10%); fires when `> 8`. Rate 3 or 4 gives every 3 ticks; < 10%, rate 6, every 2 ticks |
| `spaz_dash_windup` | `ai[0]==3`, `ai[1]==1` | Plays roar, velocity 14 px/tick at the player (L28240-28257) | 1 tick | ai[1]=2 | none |
| `spaz_dash` | `ai[0]==3`, `ai[1]==2` | Flies straight; from `ai[2]>=50` slows x0.93 per tick (L28264-28285) | 80 ticks (1.33 s) per dash; 6 dashes x 81 ticks = 486 ticks (8.1 s) | `ai[2] >= 80`: `ai[3]++`; if `ai[3] >= 6` then ai[1]=0, ai[3]=0, else ai[1]=1 (L28286-28301) | none |

### Timer
- Phase 1 and 2: `ai[2]` counts up, reset to 0 on every sub-state change (see Ends when). Max per state: Ret 600 / 70 / 300 / 180; Spaz 600 / 42 / 400 / 80. In `*_dash_windup` it is 0 (1-tick state).
- Transform: `ai[1]` counts up 0 to 100 in `ai[0]==1` and again in `ai[0]==2`. `ai[2]` is spin speed there, not a timer.
- `ai[3]` is not a state timer: shot cooldown (0 to 60) in phase 1 hover, dash index in dashes. Usable as an extra "dash number" feature.
- Phase 2 shot timers live in `localAI[1]` and are not reset on sub-state change, so the first shot after a switch comes at a variable time.

### Open questions
- Phase 2 shot timers are server-only (L27518, L27619, L28170). A multiplayer client reads 0 or stale values.
- Phase 2 fire intervals assume the life tier stays constant through the wait.
- Guess: Ret phase 1 laser only counts while Ret is above the player and near its hover point (L27227), so the real period is longer than 60 ticks when that fails. Real rate not measured.

## The Destroyer (NPC 134, 135, 136)

A long worm that digs through tiles toward the player and arcs through the air when out of tiles. Each body segment fires DeathLasers at random times and can release one Probe when hit. There are no phases and no life-threshold changes. In daytime or with a dead target, `flag2` is forced false (L53067), it falls faster (`velocity.Y++`, and again below the surface with max fall speed 32), and once below `Main.rockLayer` every aiStyle-37 NPC is deactivated (L53065-53083). No enrage.

### Parts
| Part | NPC ID | aiStyle | Code (line range) |
|---|---|---|---|
| Head | 134 | 37 | `AI_037_Destroyer()` L52807-53352 (called at L29669-29672) |
| Body (80 segments) | 135 | 37 | same |
| Tail (1) | 136 | 37 | same |
| Probe | 139 | 5 (`AI_005_EaterOfSouls` L53354) | type-139 parts at L53724-53780, L53830-53860, L54062-54079 |

Stats: head life 80000 (shared), damage 70, defense 0 (L5784-5792). Body damage 55, defense 30 (L5805-5813). Tail damage 40, defense 35 (L5825-5833). Probe life 200, damage 50, defense 20 (L5845-5853).

`GetDestroyerSegmentsCount()` returns 80 in Classic (100 only for getGoodWorld) (L54209-54216). The spawn loop runs j = 0..80: j < 80 gives body 135, j == 80 gives tail 136 (L52940-52955). So 80 bodies and 1 tail. All segments share the head's life (`realLife = ai[3]` = head index, L52885-52888, L52949-52950). A segment kills itself if the segment in front (`ai[1]`) is gone or dead (L52914-52931).

### Slots
No `ai[]` slot holds a phase or attack state. All are segment links, plus the body probe flag.

Head (134):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0] | Index of the first body segment (L52952) | 0 on the first tick only, which triggers segment spawn (L52934) | none |
| ai[1] | No segment in front; this makes it use head movement (L53102) | 0 | none |
| ai[2] | unused | 0 | none |
| ai[3] | Own index (L52936) | whoAmI | none |
| localAI[0] | Movement mode (L53315-53332) | 1 = digging/chasing, 0 = falling | none |
| localAI[1] | Not inside tiles/liquid (L53033, L53062) | 1 = outside, 0 = inside | none |

Body (135):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0] | Index of next segment toward the tail (L52952) | NPC index | none |
| ai[1] | Index of segment in front (L52951) | NPC index | none |
| ai[2] | Probe released flag (L107011-107019) | 0 = still has its probe, 1 = released | none |
| ai[3] | Head index (parent whoAmI) (L52949) | NPC index | none |
| localAI[0] | Laser charge counter (L52959-52983) | 0 up to a random threshold | none |
| localAI[1] | Not inside tiles/liquid (L53033, L53062) | 1 = outside, 0 = inside | none |

Tail (136):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0] | never set | 0 | none |
| ai[1] | Index of segment in front | NPC index | none |
| ai[2] | unused | 0 | none |
| ai[3] | Head index (parent whoAmI) | NPC index | none |
| localAI[1] | Not inside tiles/liquid (L53033, L53062) | 1 = outside, 0 = inside | none |

Probe (139):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[3] | Mechdusa branch only (L53724-53776) | 0 in Classic | none |
| localAI[0] | Shot timer (L53830-53859) | 0 to 120 | none |

### Phases
None in Classic: `AI_037_Destroyer` has no life-threshold change. Output a constant phase. Optional derived signal (guess, not a game phase): probes released fraction = count of bodies with `ai[2]==1` / 80.

### Attacks
Head movement mode is decided every tick by `flag2`:
- `flag2 = true` if any tile under the head's hitbox is solid (or a top-solid platform with frameY 0) or has liquid > 64 (L53006-53026).
- If not in tiles, `flag2` is also true when the head is below the player (`position.Y > player.Y`) and no active player is within a 2000x2000 px box around it (L53034-53057). This lets it fly back up when far below.
- Forced false in daytime or with a dead target (L53067).

Head (134):

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `destroyer_chase` | head `localAI[0] == 1` | Steers toward the player like a digging worm at up to 16 px/tick (accel 0.1, plus 0.15 when already heading the right way); plays dig sound (L53187-53313) | No fixed time | Head leaves tiles (`flag2` false) | none |
| `destroyer_fall` | head `localAI[0] == 0` | Out of tiles: gravity 0.15 per tick, max fall 16, small sideways steering (L53145-53186). The arc in the air before diving back | No fixed time | Head enters tiles (`flag2` true) | none |

Body lasers (each body segment on its own, server/singleplayer only, L52957-52984):
- `localAI[0] += rand(0..3)` per tick (average 1.5). Each tick it fires if `localAI[0] >= rand(1400..25999)` (threshold re-rolled every tick). On a fire attempt `localAI[0]` resets to 0; the laser only spawns with line of sight to the player.
- Projectile: DeathLaser (100), speed 8 plus spread, damage 22, `timeLeft = 300` (L52966-52981).
- No fixed period. With 80 segments, lasers come often but irregularly. Still fires after the probe is released (no `ai[2]` check).

Probe release (in `VanillaHitEffect` L93365, code at L107004-107021): each time a body segment (135) is hit and survives (life > 0) with `ai[2] == 0`, there is a 1 in 25 chance (Classic, not Mechdusa) to spawn one Probe (139) at the segment and set `ai[2] = 1`. Each body segment releases at most one probe.

Probe (139), aiStyle 5 flying chaser:
- Shooting (L53830-53859): `localAI[0]` +1 per tick, reset to 0 when hit (`justHit`). At `>= 120` (2 s) it resets and, if it can see the target, fires a PinkLaser (84), damage 25.
- Bounces off walls (L53382-53412); speeds up when moving toward the target (L54062-54079).

### Timer
- No `ai[]` slot is a state timer; every slot is an index or a flag.
- Compute on our side: ticks since head `localAI[0]` last changed.
- Body `localAI[0]` is a laser charge counter with a random threshold, so it is a poor timer.
- Probe `localAI[0]` counts up 0 to 120, reset on fire and on hit.

### Open questions
- Body laser counters are server-only (L52932). A multiplayer client reads 0 or stale values.
- Expected Destroyer laser interval not computed (threshold re-rolled each tick, L52960).
- Not checked in-game: the `flag2` override (L53034-53057) uses `Rectangle.Intersects` with the head's hitbox; read as "no player within about 1000 px in x and y".

## Skeletron Prime (NPC 127, 128, 129, 130, 131)

The head spawns four arms on its first tick, then alternates between hovering above the player for 10 s and spinning at the player for 6.67 s. The saw and vice cycle through rises, dashes, lunges and swipes; the cannon and laser hover near the head and fire bombs and lasers. While the head is not hovering, the arms switch to chase or faster-fire variants. At day the head enrages (damage 1000) and stays enraged until it despawns.

### Parts

| Part | NPC ID | aiStyle | Code (line range) |
|---|---|---|---|
| SkeletronPrime (head) | 127 | 32 | L28304-28612. SetDefaults L5681 (lifeMax 28000, dmg 47, def 24) |
| PrimeCannon | 128 | 35 | L29198-29433. SetDefaults L5698 (7000 HP) |
| PrimeSaw | 129 | 33 | L28613-28917. SetDefaults L5713 (9000 HP) |
| PrimeVice | 130 | 34 | L28918-29197. SetDefaults L5728 (9000 HP) |
| PrimeLaser | 131 | 36 | L29434-29668. SetDefaults L5743 (6000 HP) |

- The head spawns the arms on its first tick (L28313-28338). Starting slot values are in the slot tables below.
- When the head is gone or is no longer aiStyle 32, an arm adds 10 to its `ai[2]` per tick. It dies when `ai[2] > 50` or when `netMode != 2`, so in SP it dies at once (L28631-28640, L28936-28945, L29201-29210, L29437-29446).

### Slots

Head (127):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0] | Spawn flag (L28313-28316) | 0 arms not spawned; 1 after spawning them | none |
| ai[1] | Mode and attack state (L28353, L28441, L28533, L28565) | 0 hover, 1 spin, 2 day enrage, 3 despawn | Phase |
| ai[2] | Timer in modes 0 and 1, counts up (L28355, L28445) | 0-600 | Not changed in modes 2 and 3; keeps its old value |
| ai[3] | Mechdusa marker (L28308) | Always 0 in Classic | none |

PrimeSaw (129):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0] | Side sign. Rest point is `head.X - 200·ai[0]`, `head.Y + 230` (L28616-28617) | 1, constant (L28323) | none |
| ai[1] | Parent head whoAmI (L28324) | head index | none |
| ai[2] | State | 0, 1, 2, 3, 4, 99 (return to head) | +10 per tick while dying (L28633) |
| ai[3] | Timer in states 0, 3 and 4, counts up | Counts up | Keeps its value in states 1, 2 and 99 |

PrimeVice (130):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0] | Side sign | -1, constant (L28328) | none |
| ai[1] | Parent head whoAmI (L28329) | head index | none |
| ai[2] | State | 0, 1, 2, 3, 4, 5, 99 | +10 per tick while dying |
| ai[3] | Timer in states 0 and 3, counts up to 600 | Starts at 150 (L28331) | Lunge/swipe counter 0-4 in states 1, 2, 4 and 5 (L29145-29154, L29186-29195) |

PrimeCannon (128):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0] | Side sign | -1 (L28318) | none |
| ai[1] | Parent head whoAmI (L28319) | head index | none |
| ai[2] | State (L29211, L29355) | 0, 1. No 99 state | +10 per tick while dying |
| ai[3] | Timer, counts up | Starts at 0 | none |
| localAI[0] | Shot cooldown, counts up | See Fires column | none |

PrimeLaser (131):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0] | Side sign | 1 (L28334) | none |
| ai[1] | Parent head whoAmI (L28335) | head index | none |
| ai[2] | State | 0, 1. State 3 shares code with state 0 (L29447) but nothing sets it. No 99 state | +10 per tick while dying |
| ai[3] | Timer, counts up | Starts at 150 (L28338) | none |
| localAI[0] | Shot cooldown, counts up | See Fires column | none |

### Phases

| individual_phase | Read from | Starts when |
|---|---|---|
| `normal` | head `ai[1]` is 0 or 1 | Fight start |
| `day_enraged` | head `ai[1]==2` | `Main.IsItDay()` and `ai[1]` is not 2 or 3 (L28348-28352). Never goes back to 0 or 1, only on to 3 |
| `despawning` | head `ai[1]==3` | Target dead, or more than 6000 px away on X or Y after a retarget (L28340-28347). Terminal |

The head has no life-based phases in Classic: no branch reads `life`. Arms take the head's phase through `ai[1]` (head whoAmI).

### Attacks

Head (127):

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `hover` | ai[1]==0 | Floats above the player: Y between player.Y-500 and player.Y-200, X within ±100 px. Accel 0.1, max X speed 8, max Y speed 2 (L28371-28439) | 600 ticks (10 s) (L28355-28362) | ai[2] ≥ 600 → ai[1]=1, ai[2]=0 | none |
| `spin` | ai[1]==1 | Spins and moves straight at the player at speed 2 (L28467, L28517-28519). Defense ×2 and contact damage ×2 (L28443-28444). Sound at ai[2]==2 (L28446) | 400 ticks (6.67 s) (L28450-28454) | ai[2] ≥ 400 → ai[1]=0, ai[2]=0 | none |
| `day_enrage` | ai[1]==2 | Damage 1000, defense 9999 (L28535-28536). Spins toward the player at speed `clamp(10 + dist/100, 8, 32)` (L28549-28561) | Until despawn | Despawn condition → ai[1]=3 | none |
| `despawn` | ai[1]==3 | Falls, slows down, `EncourageDespawn(500)` (L28603-28609) | none | none (terminal) | none |

Every arm calls `EncourageDespawn(10)` when `head.ai[1] == 3` (L28694, L28999, L29213, L29449). The "spin variant" rows below apply while `head.ai[1] != 0` (spin, day or despawn).

PrimeSaw (129). Normal cycle: 0, 1, 2, 3, 4, then 0. No projectiles.

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `saw_hover` | ai[2]==0 | Hovers below the head: Y between head+260 and head+320, X between head-250 and head (L28769-28816) | 300 ticks (5 s) | ai[3] ≥ 300 → ai[2]=1, ai[3]=0 (L28762-28768) | none |
| `saw_rise` | ai[2]==1 | Rises: vY -= 0.1, capped at -8 (L28831-28836) | Depends on distance | Y < head.Y-200: dashes at the player at speed 22 → ai[2]=2 (L28837-28849) | none |
| `saw_dash` | ai[2]==2 | Flies in a straight line, no velocity changes | Depends on distance | saw.Y > player.Y, or vY < 0 → ai[2]=3 (L28853-28856) | none |
| `saw_hover2` | ai[2]==3 | Same code as state 0 (L28692) | 300 ticks (5 s) | ai[3] ≥ 300 → ai[2]=4, ai[3]=0 | none |
| `saw_chase` | ai[2]==4 | Steers toward the player: target speed 7, accel 0.05, ×0.97 braking (L28860-28899) | 600 ticks (10 s) | ai[3] ≥ 600 → ai[2]=0, ai[3]=0 (L28900-28906) | none |
| `saw_return` | ai[2]==99 | Entered when more than 800 px from the rest point (L28619-28625). Flies back to the head, accel 0.5, max 12 / 8 (L28641-28691) | Depends on distance | Under 400 px from the rest point → ai[2]=0 (L28626-28629). ai[3] is not reset | none |
| spin variant | ai[2] 0 or 3, and head.ai[1] != 0 | Chases the player directly: target speed 7, accel 0.05 (L28698-28759) | none | ai[3] ≥ 600 → ai[2]=0, ai[3]=0 (L28752-28758) | none |

PrimeVice (130). Normal cycle: 0, then 5 lunges (1, 2), 3, then 5 swipes (4, 5), then 0. No projectiles.

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `vice_hover` | ai[2]==0 | Hovers near the head: Y between head+230 and head+300, X between head and head+250 (L29054-29101) | 600 ticks (10 s). First time 450 ticks (7.5 s), since ai[3] starts at 150 | ai[3] ≥ 600 → ai[2]=1, ai[3]=0 (L29047-29053) | none |
| `vice_rise` | ai[2]==1 | Rises (vY -= 0.5, capped at -9) and drifts right (vX += 0.5) (L29111-29126) | Depends on distance | Y < head.Y-280: lunges at the player at speed 20 → ai[2]=2 (L29127-29139) | none |
| `vice_lunge_down` | ai[2]==2 | Flies straight | Depends on distance | vice.Y > player.Y, or vY < 0. If ai[3] ≥ 4 → ai[2]=3, ai[3]=0; else → ai[2]=1, ai[3]++ (L29143-29155) | none |
| `vice_hover2` | ai[2]==3 | Same code as state 0 | 600 ticks (10 s) | ai[3] ≥ 600 → ai[2]=4, ai[3]=0 | none |
| `vice_windup_side` | ai[2]==4 | Accelerates right (vX += 0.5, max 12) and follows the head's vY (L29164-29169) | Depends on distance | More than 500 px from head.X: dashes at the player at speed 17 → ai[2]=5 (L29170-29182) | none |
| `vice_swipe` | ai[2]==5 | Flies straight | Depends on distance | vice.X < player.X-100. If ai[3] ≥ 4 → ai[2]=0, ai[3]=0; else → ai[2]=4, ai[3]++ (L29184-29196) | none |
| `vice_return` | ai[2]==99 | Same as the saw's (L28925-28935, L28946-28996) | Depends on distance | Same as the saw's | none |
| spin variant | ai[2] 0 or 3, and head.ai[1] != 0 | Lunges at the player at speed 12 each time its speed drops below 2; ×0.97 decay per tick (L29003-29044, L29017-29035) | none | ai[3] ≥ 600 → ai[2]=0 (L29036-29042) | none |

PrimeCannon (128). Bomb is proj 102 `BombSkeletronPrime` with damage argument 0 (L29349).

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `cannon_lob` | ai[2]==0 | Hovers about 150 px above the head and 160-200 px to its right (L29279-29326) | 1100 ticks (18.33 s) | ai[3] ≥ 1100 → ai[2]=1, ai[3]=0, localAI[0]=0 (L29271-29278) | Bomb when localAI[0] > 140, every 141 ticks (2.35 s). Speed 12, ±0.4 random spread, aimed away from the rest point (head.X+200, head.Y+230), so mostly up and outward (L29333-29350) |
| `cannon_aimed` | ai[2]==1 | Moves toward head.X and player.Y-80 at speed 6 (L29368-29406) | 300 ticks (5 s) | ai[3] ≥ 300 → ai[2]=0, ai[3]=0, localAI[0]=0 (L29359-29366) | Bomb aimed at the player, speed 10, ±0.4 spread, every 41 ticks (localAI[0] > 40) (L29413-29430) |
| spin variant | ai[2]==0 and head.ai[1] != 0 | Hovers 100 px above the head at `head.X - 120·ai[0]` (L29217-29268). ai[3] does not advance | As long as head.ai[1] != 0 | head.ai[1] back to 0 | Bomb every 47 ticks: localAI[0] gains 3 per tick (L29219 plus L29335) |

PrimeLaser (131):

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `laser_snipe` | ai[2]==0 | Hovers 100 px above the head at `head.X - 180·ai[0]` (L29514-29561). Always aims at the player | 800 ticks (13.33 s). First time 650 ticks, since ai[3] starts at 150 | ai[3] ≥ 800 → ai[2]=1, ai[3]=0 (L29507-29513) | proj 100 `DeathLaser`, dmg 25, speed 8, ±2 spread, when localAI[0] > 200: every 201 ticks (3.35 s) (L29569-29586) |
| `laser_barrage` | ai[2]==1 | Moves to player.X-350, player.Y-20 at speed 7 (L29603-29641) | 200 ticks (3.33 s) | ai[3] ≥ 200 → ai[2]=0, ai[3]=0, localAI[0]=0 (L29595-29602) | DeathLaser, dmg 25, speed 10, every 81 ticks (localAI[0] > 80) (L29648-29665) |
| spin variant | ai[2] 0 or 3, and head.ai[1] != 0 | Hovers near the head at `-120·ai[0]` (L29453-29504). ai[3] does not advance | As long as head.ai[1] != 0 | head.ai[1] back to 0 | DeathLaser every 51 ticks: localAI[0] gains 4 per tick (L29455 plus L29571) |

### Timer

- Head: `ai[2]` counts up in states 0 and 1 and resets to 0 at each switch between them (L28357, L28452). Remaining time is `600 - ai[2]` in `hover` and `400 - ai[2]` in `spin`. Not a timer in states 2 and 3.
- Saw: `ai[3]` counts up in states 0, 3 and 4 (and the spin variant). Reset to 0 when leaving 0, 3 and 4. Not reset by state 99.
- Vice: `ai[3]` is a timer only in states 0 and 3. In states 1, 2, 4 and 5 it is the lunge/swipe counter 0-4.
- Cannon and laser: `ai[3]` counts up, reset at each state change, frozen during the spin variant. `localAI[0]` is the shot cooldown, reset at each state change.

### Open questions

- No life-based phase found in aiStyle 32 or anywhere that checks `type == 127` (L5681, L13072, L54224, L107170). Classic spin speed reads as a flat 2 (L28467), which looks slow. Not checked in-game.
- Bomb damage and arc: the damage argument is 0 (L29349). The damage and gravity `BombSkeletronPrime` (102) gives itself were not traced. "Mostly up and outward" is read from the aim vector (away from the rest point below the head).
- Dead code: saw `ai[2]==5` (L28913) and laser `ai[2]==3` (L29447) are never set by any code found.
- Vice swipe can stall: state 5 ends only when the vice is left of player.X-100 (L29184). If that never happens, the 99 return (more than 800 px from the rest point) is the only way out.
- Guess: `Main.IsItDay()` equals `Main.dayTime` in a normal world. Its body is not in this file.

## Plantera (NPC 262, 263, 264)

Plantera moves toward the average position of its three hooks, which keep re-grabbing tiles near the player. Above 50% life it fires seeds, poison seeds and thorn balls. At 50% it spawns 8 tentacles and switches to releasing spores, and it gets faster below 50% and 25%. It enrages when the player leaves the underground jungle.

### Parts

| Part | NPC ID | aiStyle | Code (line range) |
|---|---|---|---|
| Plantera | 262 | 51 | L32522-32886. SetDefaults L7507 (30000 HP) |
| PlanterasHook | 263 | 52 | L32887-33054. SetDefaults L7524 (`dontTakeDamage`) |
| PlanterasTentacle | 264 | 53 | L33055-33185. SetDefaults L7538 (1000 HP) |
| Spore (minion, projectile-like NPC) | 265 | 50 | Not covered. SetDefaults L7551 |

- IDs checked against `NPCID` and SetDefaults (L7524-7550).
- The parent link is the static `NPC.plantBoss`, set every tick by Plantera (L32540). No `ai` slot holds it. A hook or tentacle dies when `plantBoss < 0` (L32891-32896, L33068-33073).
- Plantera keeps all its state in `localAI[]`, which is not synced in multiplayer and only updates when `netMode != 1` (L32685-32688, L32843-32846). Read it on the server or in SP.

### Slots

Plantera (262):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0..3] | Not used by aiStyle 51 | none | none |
| localAI[0] | Spawn progress | 0 nothing spawned; 1 three hooks spawned (L32541-32547); 2 phase-2 tentacles spawned (L32793-32804) | none |
| localAI[1] | Attack cooldown, counts up | Can go negative: -30 after a poison seed, -120 after a thorn ball (L32759, L32765) | Seed shots in phase 1, spores in phase 2. Not reset at the phase change |
| localAI[2] | Phase 2 entered | 0, then 1 once when the phase-2 petal gore plays (L32836-32842) | none |
| localAI[3] | Expert only | none | none |

PlanterasHook (263):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0], ai[1] | Target tile X and Y the hook flies to and grips (L32986-32987). Moves to `(ai[0]·16-8, ai[1]·16-8)` (L33027-33028) | 0 means not set yet | none |
| ai[2], ai[3] | Not used | none | none |
| localAI[0] | Countdown to the next re-grab | Set to `rand(300, 600)` on each re-grab (L32948) | none |

PlanterasTentacle (264):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0], ai[1] | Random offset direction | Each -100 to 100, rerolled every `rand(120, 480)` ticks (L33079-33089) | none |
| ai[3] | Expert parent hook index + 1 | Always 0 in Classic, so the anchor is Plantera (L33074-33078) | none |
| localAI[0] | Reroll countdown | 120-480 | none |

### Phases

| individual_phase | Read from | Starts when |
|---|---|---|
| `phase1` | `life`, or localAI[2]==0 | `life > lifeMax/2` (L32675). Defense 36, contact damage 50 (L32677-32684) |
| `phase2` | `life`, or localAI[2]==1 | `life <= lifeMax/2`. Defense 10, damage 70 (L32783-32790). No way back to phase 1 |

- Enrage (`flag39`): the player is not in `ZoneJungle`, or is above `worldSurface`, or is below the `UnderworldLayer` (L32579-32584). Effects: speed +8 and accel 0.15; leash 850 instead of 500 (L32607-32611); defense ×2 in phase 1 and ×4 in phase 2, contact damage ×2 (L32679-32683, L32785-32789); seed rate +3 per tick (L32706-32709); projectile damage ×2 (L32768-32771); hooks move ×2 faster and re-grab much faster.
- Player dead (`flag40`): Plantera flees away from the player at speed +8 (L32527-32531, L32600-32605).
- Movement in both phases: toward the average hook position, shifted toward the player by at most 500 px (850 enraged) (L32548-32638). Speed uses strict `<` (L32568-32578): base speed 2.5, accel 0.025; below 50% life speed 5, accel 0.05; below 25% life speed 7. There is no dash attack; the charge feel comes from these speeds and the enrage.

### Attacks

Plantera (262):

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `seed_volley` | phase 1; cooldown localAI[1] | Each tick localAI[1] gains `r = 1 + [life<90%] + [<80%] + [<70%] + [<60%] (+3 if enraged)` (L32689-32709). When localAI[1] > 80 it resets to 0 and, with line of sight (`Collision.CanHit`), fires one projectile at the player at speed 15 (L32722-32779). Without line of sight nothing fires but the timer still resets | Interval `floor(80/r)+1` ticks: r=1 81 ticks (1.35 s); r=2 41; r=3 27; r=4 21; r=5 17. Extra delay after a poison seed +30/r ticks, after a thorn ball +120/r ticks | Phase 2 starts | Below 80% life only: 1 in 4 `PoisonSeedPlantera` (276, dmg 27), sets localAI[1]=-30; else 1 in 8 `ThornBall` (277, dmg 31), sets localAI[1]=-120. Otherwise `SeedPlantera` (275, dmg 22) (L32747-32767). Seed and poison seed timeLeft 300 (L32776-32779) |
| `tentacle_spawn` | phase 2 first tick, localAI[0] 1 → 2 | Spawns tentacles (L32796-32804). In Classic they are never respawned; the respawn at L32820 is Expert only | 1 tick | Once | 8 × NPC 264 |
| `spore_release` | phase 2; cooldown localAI[1] | Each tick localAI[1] gains `r = 1 + [<40%] + [<30%] + [<20%] + [<10%]` (L32847-32863). Enrage does not change this. At ≥ 350 it spawns a spore and resets to 0 (L32864-32885) | r=1 350 ticks (5.83 s); r=2 175; r=3 117; r=4 88; r=5 70 | Plantera dies | NPC 265 (Spore) aimed at the player at speed 8, small upward bias |

PlanterasHook (263) has no attack states. Speed is 6, 8 below 50% of Plantera's life, 10 below 25%; ×2 when enraged and ×2 when the player is dead (L33001-33025). When its countdown hits ≤ 0:
- If another hook is still moving, it waits `rand(60, 300)` more (L32936-32945). In practice about one hook moves at a time.
- Otherwise it picks a new solid tile within 20+ tiles of the player (L32950-32994). Below 50% life it may pick a background wall, and can grab the player's own wall tile with a 1 in 6 chance (L32970-32983).

PlanterasTentacle (264) has no attack states. It orbits Plantera at radius 200, +100 below 25% of Plantera's life and another +100 below 10% (L33091-33100). Accel 0.2, max speed 8 (L33127-33174).

### Timer

- Plantera: `localAI[1]`, counting up. Not a state timer; Plantera has no discrete attack states. Ticks to the next event are about `threshold / r`: phase 1 `(81 - localAI[1]) / r`, phase 2 `(350 - localAI[1]) / r`.
- Hook: `localAI[0]` counts down. Per tick it drops by 1 always (L32923); 2 more below 50% of Plantera's life (L32924-32927); 2 more below 25% (L32928-32931); with the player out of the jungle or dead, 4 more (L32901-32905) plus 6 more (L32932-32935).
- Tentacle: `localAI[0]` counts down to the offset reroll.
- Also useful: the number of hooks currently moving (velocity != 0).

### Open questions

- Seed type, hook re-grab times and tentacle rerolls are random. Only ranges or expected values can be given.
- A multiplayer client reads stale `localAI` values for Plantera.
- Spore (265, aiStyle 50) AI was not covered.

## Golem (NPC 245, 246, 247, 248, 249)

The body sits and charges, then jumps at the player, while two fists punch out from its shoulders and the attached head fires fireballs (and eye beams below half its own life). The body cannot be damaged while head 246 lives. When 246 dies it becomes the free head 249, which flies above the player firing fireballs and eye beams and cannot be damaged; the fight ends when the body dies. Charge and punch rates rise as parts die and the body loses life.

### Parts

| Part | NPC ID | aiStyle | Code (line range) |
|---|---|---|---|
| Golem (body) | 245 | 45 | `AI_045_Golem` L14473-14813 (called at L31911-31914). SetDefaults L7291 (15000 HP) |
| GolemHead (attached) | 246 | 46 | L31915-32137. SetDefaults L7307 (25000 HP) |
| GolemFistLeft / GolemFistRight | 247 / 248 | 47 | `AI_047_GolemFist` L14124-14471 (called at L32138-32141). SetDefaults L7321 (10000 HP each) |
| GolemHeadFree | 249 | 48 | L32142-32390. SetDefaults L7335 (16000 HP, `dontTakeDamage = true`, L7347) |

- The body spawns both fists and the head on its first tick, with `localAI[0]` as the flag (L14554-14560). When head 246 dies, its HitEffect spawns 249 (L102629-102634).
- The parent link is the static `NPC.golemBoss`, set by the body each tick (L14544). No `ai` slot holds it. A part dies if `golemBoss < 0` (L14209-14213, L31927-31931, L32163-32167).
- `num = GetMyBalance()` (L13285) is 1 in SP (L13287-13290). Enrage doubles it to 2. Each part checks its own target: `(!ZoneLihzhardTemple && !ZoneJungle) || player above worldSurface` (L14550-14553, L14205-14208, L31922-31925, L32150-32153). Jungle outside the temple does not enrage.

### Slots

Body (245):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0] | Ground or air | 0 on the ground; 1 in the air during a jump | none |
| ai[1] | Jump charge, only meaningful when ai[0]==0 | > 0 charge rising toward 300. Set to 0 at takeoff (L14731) and stays 0 in the air. Forced to 0 during the spawn fade-in (`alpha > 0`, about 26 ticks) (L14569-14577) | Crouch windup, -20 to -1 |
| ai[2], ai[3] | Not used | none | none |
| localAI[0] | Spawn flag | 0, 1 | none |

Fists (247, 248):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0] | State | 0, 1, 2. State 3 exists (L14418-14470) but no Golem code sets it | none |
| ai[1] | Timer, counts up | Forced to 0 during fade-in (L14214-14222) | Flight tick count in state 2 |
| ai[2], ai[3] | Not used | none | none |

Attached head (246). It stays 57 px above the body (L31932-31951).

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0] | Own phase, written at the end of each tick (L32129-32136) | 0 if own `life >= lifeMax/2`; 1 if `life < lifeMax/2` | Attack selector |
| ai[1] | Fireball timer, counts up to 300 | Set to 30 during fade-in (L31952-31960) | none |
| ai[2] | Eye-laser accumulator | Only when ai[0]==1; never touched in 0 | none |
| localAI[0] | Telegraph flag: just fired or about to fire (L31965-31974, L32024-32031) | 1 when ai[1] < 20 or ai[1] > 280 | none |
| localAI[1] | Player side (L31999-32012) | -1 left, 0 below, 1 right | none |

Free head (249):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| ai[0], ai[3] | Not used | none | none |
| ai[1] | Fireball timer, counts up to 300 | Forced to 20 every tick without line of sight (L32237-32240), so no fireballs then | none |
| ai[2] | Eye-laser accumulator | Random trigger | none |
| localAI[0] | Telegraph flag, same as the attached head (L32229-32236) | 0, 1 | none |

### Phases

| individual_phase | Read from | Starts when |
|---|---|---|
| `phase1_head_attached` | NPC 246 active, or `body.dontTakeDamage` | Fight start. While a 246 exists the body has `dontTakeDamage = true` (L14581-14597) |
| `phase2_head_free` | No NPC 246, or `!body.dontTakeDamage` | Head 246 dies. The body becomes damageable and NPC 249 should exist |

- Despawn: if the body is more than 3000 px from the player (Manhattan distance) after retargeting, it sets `active = false` (L14804-14811).
- Optional extra phase inputs: fist alive flags and `life/lifeMax` steps.

### Attacks

Body (245). Attack is read from `(ai[0], sign(ai[1]))`.

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `idle_charge` | ai[0]==0 and ai[1] ≥ 0 | Stands still (vX ×0.8). ai[1] rises only while vY == 0. The first step is always +1 (at ai[1]==0 the bonus does not apply). After that each tick adds `r = (1 + 2·[left fist dead] + 2·[right fist dead] + 2·[head 246 gone] + [life<lifeMax] + 4·[<1/2] + 8·[<1/3]) · num` (L14674-14707) | SP, all parts alive, full life: 300 ticks (5 s). Phase 2 with the body damaged: r=4, 75 ticks | ai[1] ≥ 300 → ai[1]=-20 (L14708-14712) | none |
| `jump_windup` | ai[0]==0 and -20 ≤ ai[1] < 0 | Crouch animation. ai[1] +1 per tick | 19 ticks | At ai[1]==-1 it jumps → ai[0]=1, ai[1]=0 (L14713-14732) | none |
| `jump` | ai[0]==1 | Takeoff vX = 4·direction, vY = -12.1; when damaged vY = -12.1·(num+9)/10, capped at -19.1 (L14717-14729). In the air it steers toward the player with max vX `(3 + [life<max] + [<1/2] + [<1/4]) · (num+1)/2`. Directly over the player it brakes vX and falls faster (L14756-14797). Passes through tiles until below the player's top (L14658-14668) | Air time not counted | Lands (vY == 0) → ai[0]=0; ai[1] is already 0. Landing plays a sound and dust (L14737-14753) | none (landing spawns no projectile) |

Fists (247, 248). Anchor (shoulder) is `body.Center + body.velocity + (-84 or +78, -9)·scale` (L14225-14226). The punch itself is the attack; no projectiles.

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `fist_return_ready` | ai[0]==0 | Flies back to the anchor at speed `(14 + 3·[own life<1/2] + 3·[<1/4] + 8·[body damaged]) · (num+3)/4`, capped at 32 (L14231-14249). While docked, ai[1] gains `num·(1 + [own<1/2] + [own<1/4] + 10·[body.life < body.lifeMax])` per tick (L14258-14271) | SP: 60 ticks (1 s) while the body is undamaged (phase 1); 30 / 20 ticks at the fist's own <50% / <25% life; about 6 ticks once the body has taken damage (phase 2) | At ai[1] ≥ 60 it checks the player's side: left fist needs `fist.X + 100 > player.X`, right fist needs `fist.X - 100 < player.X`. True → ai[0]=1, ai[1]=0; false → ai[1]=0 and waits again (L14272-14284) | none |
| `fist_windup` | ai[0]==1 | Locked to the anchor, charging (dust in the first 15 ticks). ai[1]++ (L14298-14320) | 30 ticks (0.5 s) | Launches at the player with speed `(12 + 4·[own<1/2] + 4·[own<1/4] + 10·[body damaged]) · (num+3)/4`, capped at 48 → ai[0]=2, ai[1]=0 (L14321-14358) | none |
| `fist_punch` | ai[0]==2 | Flies straight. ai[1]++ counts flight ticks; sound at tick 1 (L14379-14383). Tile collision turns on only after the fist passes the player (L14390-14411) | Depends on distance | More than 700 px from the anchor, or hits a tile → ai[0]=0 (L14412-14416). ai[1] is not reset | none |

Attached head (246). Percentages are of the head's own life.

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `head_fireball` | ai[0]==0 | ai[1] gains 1 per tick, plus `2(num-1)/3` in the edge windows or `(num-1)/2` in the middle; the extra is 0 in SP when not enraged (L31963-31974) | 300 ticks (5 s). First shot after 270 ticks, since ai[1] starts at 30 | Own life < lifeMax/2 → ai[0]=1 | At ai[1] ≥ 300: proj 258 `Fireball`, dmg 18, speed 8, at the player (L31975-31993) |
| `head_fireball_laser` | ai[0]==1 | Fireballs: ai[1] gains `k·(1 + [<40%] + [<20%])`, `k = (num+3)/4`, 1 in SP (L32013-32049). Eye beams: ai[2] gains `k·(1 + [<1/3] + [<1/4] + [<1/5])`, plus 4 per tick without line of sight (L32050-32066). A beam fires when `ai[2] > 60 + rand(600)`, redrawn every tick (L32067) | Fireball every 300 / 150 / 100 ticks. Eye beam random, at most `660/rate` ticks after the last one | Head dies (249 spawns) | Fireball (258, dmg 24) from the side eye at ai[1] ≥ 300. Proj 259 `EyeBeam` (dmg 28, timeLeft 300): 2 beams at speed 11 when the player is below, or 1 beam at speed 12 from the near eye (L32068-32126) |

Free head (249). Steers toward a point 300 px above the player, target speed 7, accel 0.05 (L32169-32209). Phases through walls when it has no line of sight (L32154-32162). Both attacks run at the same time. Percentages are of the body's life.

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `free_head_fireball` | ai[1] | ai[1] gains `k·(1 + [body<80%] + [<60%] + [<20%] + [<10%])`, `k = (num+4)/5`, 1 in SP (L32210-32227) | 300 / 150 / 100 / 75 / 60 ticks | ai[1] ≥ 300 fires | Fireball (258), dmg 20, speed 8 (L32241-32259) |
| `free_head_laser` | ai[2] | ai[2] gains `num·(1 + [body<80%] + [<66.7%] + [<50%] + [<33%] + [<25%] + [<20%] + [<16.7%])` per tick, ×11 when the body has no line of sight to the player (L32260-32298). Fires when `ai[2] > 100 + rand(4800)`, redrawn each tick | Random | Trigger fires | 2 EyeBeams (259). Damage 24, +1 per 10% of body life lost below 50%; speed 11 (+0.25 per step) (L32299-32364). Without line of sight: damage ×1.5, speed ×2.5, and it leads the player's movement (L32344-32350) |

### Timer

- Body: `ai[1]` in state 0 only. Charge counts up to 300 at a variable rate (ticks about `300 / r`); windup counts -20 to -1. It is 0 in the air; air time is not counted.
- Fists: `ai[1]` counts up in every state. Reset to 0 when entering windup, when the side check fails, and at launch. Not reset when a punch ends, so the flight ticks carry into the next state-0 charge (L14412-14416).
- Heads: `ai[1]` is the fireball timer (attached head starts at 30; free head held at 20 without line of sight). `ai[2]` is a laser accumulator with a random trigger, not a timer. `localAI[0]` is the telegraph flag.

### Open questions

- Fist `ai[0]==3` (L14418) is never set by any code found. Treated as dead code.
- Eye-beam timing is random. Only ranges or expected values can be given.
- Not checked in-game: the next fist charge starts above 0 because of the carried flight ticks.

## Lunatic Cultist (NPC 439, 440)

The CultistTablet (437) watches 2 Cultist Devotees (438) and 2 Cultist Archers (379); when all four are gone it spawns the cultist 439 (L39664-39699). The cultist alternates a 40-tick wait with one action from a fixed spell sequence. Each sequence ends with a ritual that adds clones (440) and, unless the real cultist is hit in time, spawns a Phantasm Dragon (454) or an Ancient Cultist Squidhead (521). At or below half HP it uses a longer sequence with Ancient Light. There is no death animation: at 0 life it dies.

### Parts

| Part | NPC ID | aiStyle | Code (line range) |
|---|---|---|---|
| CultistTablet (pre-fight) | 437 | 83 | L39615+, spawns 439 at L39664-39699 |
| CultistBoss (real) | 439 | 84 | `aiStyle == 84` L39785-39788 calls `AI_084_LunaticCultist()` L69339-70783 |
| CultistBossClone | 440 | 84 | Same method. `flag2 = type == 439` (L69779) separates real from clone. |

### Slots

Real cultist (439):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| `ai[0]` | State | -1, 0, 1, 2, 3, 4, 5, 6, 7 (8 is Expert only) | none |
| `ai[1]` | State timer | Counts up from 0, except state 1 where it counts down | Reset to 0 at every state change |
| `ai[2]` | Index of ritual projectile 490 in `Main.projectile` | Set at L70463 | Valid only in state 5, stale afterwards |
| `ai[3]` | Spell-sequence index (next step of the cycle) | 0-11 above half HP, 0-13 at or below; -1 during the ritual and the pause after it | `++` at the end of every state (L70171, L70242, L70322, L70382, L70601, L70614, L70698, L70772; L69824 when the ritual is broken) |
| `localAI[0]` | Init flag | 0, then 1 from the first tick (L69899-69910) | none |
| `localAI[1]` | Ritual count | `++` at L70405 | Copied to new clones (L70453) |
| `localAI[2]` | Animation pose | 0, 1 intro, 10 idle, 11 casting forward, 12 casting up, 13 laugh | Cosmetic, usable as a sanity check |

Clone (440):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| `ai[0]`, `ai[1]` | Copied from the parent every tick (L69795-69796) | Decode as the parent | none |
| `ai[2]` | Unused | 0 | none |
| `ai[3]` | Parent whoAmI | Set at spawn L70451, restored every tick L70779 | Clone dies if the parent is gone or not type 439 (L69788-69794) |
| `localAI[1]` | Ritual number it was created in | L70453 | none |

### Phases

| individual_phase | Read from | Starts when |
|---|---|---|
| `spawn_intro` | `ai[0] == -1` | First tick (set at L69907); lasts 420 ticks |
| `phase1` | `life`, `lifeMax` | `life > lifeMax / 2`. `flag = life <= lifeMax / 2` (L69736) picks the sequence at L70021-70063. |
| `phase2` | `life`, `lifeMax` | `life <= lifeMax / 2`. Sequence at L69969-70017. Defense drops to 65% (L69782-69785). |
| `ritual` | `ai[0] == 5`, or `ai[0] == 6` (pause after a clone is hit) | `ai[3] == -1` during both |

Despawn: if the target player is dead, inactive or more than 5600 px (350 tiles) away, the cultist and all clones are removed at once (L69866-69897).

### Attacks

Every action follows state 0. At `ai[1] == 40` in state 0 the next action is picked from `ai[3]` (L69964). `num13` to `ai[0]`: 0 to 1 (move), 1 to 3, 2 to 2, 3 to 4, 4 to 5, 5 to 7, 6 to 8 (L70115, L70126-70154).

Sequence above half HP, `ai[3]` index: state (L70021-70063): 0 move, 1 fireballs, 2 move, 3 ice mist, 4 move, 5 lightning, 6 move, 7 fireballs, 8 move, 9 ice mist, 10 move, 11 ritual (sets `ai[3] = -1`).

Sequence at or below half HP (L69969-70017): 0 move, 1 fireballs, 2 move, 3 ancient light, 4 move, 5 lightning, 6 move, 7 ancient light, 8 move, 9 ice mist, 10 move, 11 lightning, 12 move, 13 ritual (sets `ai[3] = -1`).

After the ritual or the pause, `ai[3]++` gives 0 and the cycle restarts. The `default:` branch (`ai[3] = -1`, then move) is not reached in normal play.

Classic constants (L69737-69778): `num`=120 (ice mist period), `num2`=18 / `num3`=3 (fireball period/count), `num4`=80 (lightning), `num5`=20 / `num6`=2 (ancient light), `num7`=20 / `num8`=3 (ancient doom, unused in Classic). Damage args below are the Classic (first) argument of `GetAttackDamage_ForProjectiles` (L1957-1965); the clone fireball's 18 is hard-coded.

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `spawn_intro` | `ai[0] == -1` | Fades in (alpha -5/tick). Ticks 300-360 floats up 1 px/tick, 360-420 slows (L69911-69949). Invulnerable (`flag3`, L69947). | 420 ticks (7 s) | `ai[1] >= 420` → `ai[0]=0` (L69919-69924) | none |
| `idle` | `ai[0] == 0` | Faces the player and waits. Retargets at `ai[1] == 0` (L69953-69956). Vulnerable. | 40 ticks (0.67 s) | `ai[1] >= 40`, next action from `ai[3]` (L69964) | none |
| `teleport_move` | `ai[0] == 1` | Cultist and all clones glide to an arc 300x200 px around a point above the player (L70080-70124), one velocity step every 2 ticks (L70162-70165). Invulnerable (`flag3`, L70160). | `2 * ceil(dist / 50)` ticks, `dist` = cultist to (player center - 100 px up) (L70081, L70116); typically 0.5-2 s | `ai[1]` counts down to 0 → `ai[0]=0`, `ai[3]++` (L70166-70174) | none |
| `ice_mist` | `ai[0] == 2` | Fires one Ice Mist at the player's predicted position (velocity x 20 lead) (L70222-70235). Vulnerable. | 124 ticks (2.07 s) = 4 + 120 | `ai[1] >= 124` → `ai[0]=0`, `ai[3]++` (L70238-70245) | 1x proj 464 `CultistBossIceMist` (damage 30) at `ai[1] == 4`. aiStyle 86 (P5709-5713), passed `ai[1] = 1`, so it is the big mist that throws more 464 shards every 30 ticks for 150 ticks (P36468-36498). Each clone: 1x proj 468 `CultistBossFireBallClone` (damage 18) at `ai[1] == 4` (L70184-70220). |
| `fireballs` | `ai[0] == 3` | Fires 3 fireballs at the player, spread ±15° (L70301-70315). Vulnerable. | 58 ticks (0.97 s) = 4 + 18x3 | `ai[1] >= 58` → `ai[0]=0`, `ai[3]++` (L70318-70325) | Proj 467 `CultistBossFireBall` (damage 35) at `ai[1]` = 4, 22, 40. Each clone: 1x proj 468 only at `ai[1] == 40` (L70257-70295). |
| `lightning_orb` | `ai[0] == 4` | Summons one lightning orb 100 px above itself (L70372-70375). Vulnerable. | 100 ticks (1.67 s) = 20 + 80 | `ai[1] >= 100` → `ai[0]=0`, `ai[3]++` (L70378-70385) | 1x proj 465 `CultistBossLightningOrb` (damage 45) at `ai[1] == 20`. Each clone: 1x proj 468 at `ai[1] == 20` (L70337-70371). |
| `ritual` | `ai[0] == 5` | See ritual steps below. Vulnerable only at `ai[1]` 120-419. | 420 ticks (7 s) | `ai[1] >= 420` → `ai[0]=0`, `ai[3]++` (L70595-70604), or broken early (below) | Clones (NPC 440), proj 490 `CultistRitual`; 490 later spawns NPC 454 or 521 |
| `ritual_failed_pause` | `ai[0] == 6` | Laughs (pose 13), does nothing. Entered when a clone is hit during the ritual (L69797-69812). Vulnerable. | 120 ticks (2 s) | `ai[1] >= 120` → `ai[0]=0`, `ai[3]++` (L70606-70618) | none. Proj 490 keeps going and still spawns the dragon. |
| `ancient_light` | `ai[0] == 7` | Throws a fan of 5 Ancient Light NPCs, twice (L70670-70692). Vulnerable. | 44 ticks (0.73 s) = 4 + 20x2 | `ai[1] >= 44` → `ai[0]=0`, `ai[3]++` (L70695-70702) | 5x NPC 522 `AncientLight` at `ai[1] == 4` and 5x at `ai[1] == 24` (10 total). The clone volley is coded at `ai[1] == 44` (L70629), never reached, so clones fire nothing. |
| `ancient_doom` | `ai[0] == 8` | Expert only (`expertMode & flag`, L70074). Never happens in Classic. | none | none | NPC 523 `AncientDoom` |

Ritual steps (`ai[0] == 5`, timer `ai[1]`):

| `ai[1]` | What happens | Line |
|---|---|---|
| 0-29 | Fades out (alpha 0 to 255). Invulnerable. | L70394-70400 |
| 30 | Spawns `min(2, 6 - clones)` new clones (NPC 440). Places the cultist, old clones and new clones evenly on a 180 px ring; the real cultist takes the slot opposite the slot nearest the player. Spawns proj 490 at the ring center and stores its index in `ai[2]`. | L70403-70469 |
| 30-89 | Invisible, invulnerable. | L70471-70473 |
| 90-119 | Fades in, invulnerable. | L70529-70535 |
| 120-419 | Visible; real cultist and clones are vulnerable. | L70536-70594 |

How the ritual ends:
- Real cultist hit at `120 <= ai[1] < 420`: `ai[0] = 0`, `ai[1] = 0`, `ai[3]++` (-1 to 0). Up to 10 clones are killed (Classic `num9 = 10`, L69835-69839), in practice all of them. Proj 490 gets `ai[1] = -1` and fades out without spawning anything (L69820-69863, P36942-36944, P37045-37050).
- Clone hit in state 5: that clone dies and the parent goes to state 6 (L69797-69812). Clones take damage only at ticks 120-419 because `flag3` is set before 120 (L70396, L70471, L70531).
- Not hit: times out at 420.

Ritual projectile 490 (aiStyle 89, P36940-37068; timeLeft 600, P6013-6024): its `ai[0]` counts up each tick. At `ai[0] == 300`, unless cancelled, it spawns NPC 454 (Phantasm Dragon, `CultistDragonHead`) if none exists, else NPC 521 (`AncientCultistSquidhead`) (P37028-37037). It dies at `ai[0] == 320` (P37039-37042). It is created at cultist `ai[1] == 30`, so the spawn lands at about cultist `ai[1]` 330. To stop the spawn, the real cultist must be hit at about `ai[1]` 120-329.

Clones never cast on their own: every clone volley is fired by the real cultist's code (gated on `flag2`). Clones are invulnerable outside the ritual (L69814-69818). Clones survive a ritual that timed out or failed (only the hit clone dies), so they build up: new clones per ritual = `min(2, 6 - existing)` (L70415-70419), at most 6.

### Timer

- `ai[1]` on the real cultist; clones mirror it.
- Counts up from 0 in states -1, 0, 2, 3, 4, 5, 6, 7.
- Counts down in state 1 from `2*ceil(dist/50)` to 0 (L70116, L70166). The start value is not stored, so report `-ai[1]` or ticks remaining for state 1.
- Reset to 0 on every state change: all transitions above, plus L69822-69823 when the ritual is broken and L69810 for the parent when a clone is hit.
- Inside the ritual, use the `ai[1]` bands in the ritual steps table.

### Open questions

- Not checked in-game: the dragon spawn at cultist `ai[1]` about 330 may be off by one tick depending on update order.
- If the real cultist is hit after proj 490 has died (cultist `ai[1]` about 350-419), L69862 writes `ai[1] = -1` into whatever projectile now holds that index. Looks like a latent game bug; does not affect state decoding.

## Moon Lord (NPC 396, 397, 398, 400)

The core spawns two hands and a head, then stays shielded while they attack on fixed timetables. A hand or head that reaches 0 HP is not killed: it is marked destroyed and spawns a True Eye of Cthulhu. When all three are destroyed the core is exposed. At 0 HP the core plays a 600-tick death animation, then dies.

### Parts

| Part | NPC ID | aiStyle | Code (line range) |
|---|---|---|---|
| Core (`MoonLordCore`) | 398 | 77 | L37538-37978 |
| Hand x2 (`MoonLordHand`) | 397 | 78 | L37979-38491 |
| Head (`MoonLordHead`) | 396 | 79 | L38492-38917 |
| True Eye (`MoonLordFreeEye`) | 400 | 81 | L39014-39473 |

Projectiles and minions: 452 `PhantasmalEye`, 454 `PhantasmalSphere`, 455 `PhantasmalDeathray`, 456 `MoonLeech` (tongue), 462 `PhantasmalBolt`, NPC 401 `MoonLordLeechBlob`. BuffID 145 `MoonLeech`.

### Slots

Core (398):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| `ai[0]` | State | -1 intro, 0 shielded, 1 exposed, -2 catch-up teleport, 2 dying, 3 despawn | none |
| `ai[1]` | Timer | Counts up in states -1, -2, 2, 3; stays 0 in 0 and 1 | none |
| `ai[2]` | Attack-table set | Always 0: randomized, then overwritten with 0 (L37568-37569, L37592-37593) | none |
| `ai[3]` | Unused | none | none |
| `localAI[0]`, `localAI[1]`, `localAI[2]` | whoAmI of left hand, right hand, head (L37611-37614) | NPC indices | none |
| `localAI[3]` | Init flag | 0 before the first AI tick | none |

Hand (397):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| `ai[0]` | Attack id | 0 idle, 1 eye spray, 2 spheres, 3 bolts; -2 destroyed | none |
| `ai[1]` | Cycle timer | 0-599, wraps (L38004, L38018-38024) | In -2: 0-31 animation loop (L38037-38045), not a timer |
| `ai[2]` | Side | 0 left, 1 right (L37600; `flag79 = ai[2] == 0`, L37988) | none |
| `ai[3]` | Parent core whoAmI (L37609) | NPC index | Hand dies silently if the core is gone (L37982-37987) |
| `localAI[0]`, `localAI[1]` | Pupil angle, pupil distance | Aim of the eye | none |

Head (396), always at core center + (0, -400 px) (L38506):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| `ai[0]` | Attack id | 0 idle, 1 deathray, 2 leech (tongue), 3 bolts; -2 destroyed (empty socket); -3 core dying | none |
| `ai[1]` | Cycle timer | 0-1199 (L38515, L38529-38535) | In -2 and -3: 0-31 animation loop (L38548-38556, L38571-38579) |
| `ai[2]` | Scratch | none | Deathray: signed beam angle (L38702, L38719). In -2: tongue cycle timer 0-554 (L38580-38584). Otherwise stale. |
| `ai[3]` | Parent core whoAmI (L37609) | NPC index | Head dies silently if the core is gone (L38494-38499) |
| `localAI[0]`, `localAI[1]` | Pupil angle, pupil distance | none | Deathray start point is attached here |
| `localAI[2]` | Mouth-open animation | 0-14 | none |
| `localAI[3]` | Eye-closed animation | 0-15; `>= 15` means invulnerable (L38504) | none |

True Eye (400):

| Slot | Meaning | Values | Also used for |
|---|---|---|---|
| `ai[0]` | Attack id from `MoonLordAttacksArray2` | 0 hover, 1 bolts, 2 sphere dash, 3 spin + phantasmal eyes, 4 deathray | `ai[0] == -1` code at L39055-39092 is dead: the table never yields -1 |
| `ai[1]` | Cycle timer | 0-1394, wraps (L39030, L39042-39048) | none |
| `ai[2]` | Scratch | none | Aim angle in 2 (L39277), spin rate in 3 (L39335, L39340), signed beam angle in 4 (L39445, L39462) |
| `ai[3]` | Parent core whoAmI | Copied from the dead part (L84162) | Eye dies if the core is gone (L39021-39026) |

### Phases

Whole fight, read from the core:

| individual_phase | Read from | Starts when |
|---|---|---|
| pre-spawn countdown | `NPC.MoonLordCountdown` | Max 3600 ticks (60 s) (L435-437). The code that counts it down and spawns the core is not in the sources. |
| `spawn_intro` | core `ai[0] == -1` | First AI tick (`localAI[3] == 0`, L37544-37549). Lasts 60 ticks (1 s), invulnerable. Hands and head are spawned at `ai[1] == 60` (L37586-37615), then state 0. |
| `parts_fight` | core `ai[0] == 0` | After the intro. Lasts until all three parts (`localAI[0..2]`) have `ai[0] == -2` (L37655-37673). |
| `core_exposed` | core `ai[0] == 1` | Left hand, right hand and head all have `ai[0] == -2` (L37668-37673). Core is vulnerable only here (L37678). Lasts until core HP hits 0. |
| `catch_up_teleport` | core `ai[0] == -2` | Core in state 0 or 1 and target more than 2400 px (150 tiles) away (L37938-37943). Core, hands, head and all True Eyes move so the core sits 150 px above the player (L37944-37977). Lasts 60 ticks (1 s), invulnerable, then `ai[0] = 0` (L37550-37573); if all parts are destroyed, the next state-0 tick returns to 1. Parts keep attacking. |
| `death_animation` | core `ai[0] == 2` | Core HP reaches 0 (`checkDead`, L84168-84175). Lasts 600 ticks (10 s), invulnerable. At `ai[1] == 60` it kills all 452/454/455/456/462 projectiles and all True Eyes (L37699-37718). Real death and loot at `ai[1] >= 600` (L37832-37837). Head goes to -3 (L38564-38567). |
| `despawn` | core `ai[0] == 3` | No living player anywhere (L37912-37937). Lasts 60 ticks (1 s): projectiles and eyes removed at 40, everything at 60 (L37840-37911). |

Parts never die. At 0 HP, `checkDead` sets the hand or head to `ai[0] = -2`, refills `life` to `lifeMax`, sets `dontTakeDamage`, and spawns one True Eye (NPC 400) with `ai[3]` = core whoAmI (L84151-84167). Detect a destroyed part by `ai[0] == -2`, not by `life`. The core works the same way: at 0 HP it goes to `ai[0] = 2` with `life = lifeMax` (L84168-84175) and dies 600 ticks later (L37832-37837).

Sub-phase inside `parts_fight`: the number of parts with `ai[0] == -2` (0-3), which equals the number of True Eyes spawned so far (one per part death, L84160-84163).

Per part:
- Hand: alive (`ai[0]` 0-3) or destroyed (`ai[0] == -2`: hovers beside the core at (±350, -100), invulnerable, no attacks, L38032-38060).
- Head: alive (`ai[0]` 0-3), destroyed (`ai[0] == -2`: invulnerable but still attacks with the tongue), or `core_dying` (`ai[0] == -3`: harmless, L38543-38561).
- True Eye: one phase, from its part's death until the core dies. Read the presence of NPC 400.

Vulnerability: read `npc.dontTakeDamage` (hands: L37995, `frameCounter >= 21`; head: L38504, `localAI[3] >= 15`). The eye counters move 1 per tick toward a target (L38273-38289, L38804-38837), so open/closed lags the state change by up to about 15-21 ticks.

### Attacks

Schedules are fixed tables. `MoonLordAttacksArray[set, part, 0=attack id / 1=duration, slot]` (L1747-1863): `set` = core `ai[2]` = 0; `part` 0 left hand, 1 right hand, 2 head. `MoonLordAttacksArray2[0=attack id / 1=duration, slot]` (L1865-1904) for True Eyes. Every scheduled attack ends when `ai[1]` reaches the next slot start.

Core: no attacks of its own. Use the core states as `attack_state`: `spawn_intro` (-1), `shielded` (0), `exposed` (1), `catch_up_teleport` (-2), `dying` (2), `despawn` (3).

Hands: fixed 600-tick (10 s) cycle on `ai[1]`, both hands in sync (spawned on the same tick). The very first cycle starts at `ai[1] = 1`, so its first slot is 1 tick shorter.

| Slot | Left hand (`ai[2]=0`, table `[0,0]`, L1771-1780) | Right hand (`ai[2]=1`, table `[0,1]`, L1781-1790) |
|---|---|---|
| 0 | idle 50, `ai[1]` 0-49 | eye_spray 70, 0-69 |
| 1 | eye_spray 70, 50-119 | idle 50, 70-119 |
| 2 | spheres 330, 120-449 | bolts 90, 120-209 |
| 3 | idle 60, 450-509 | idle 60, 210-269 |
| 4 | bolts 90, 510-599 | spheres 330, 270-599 |

`t` = `ai[1]` - slot start (L38026).

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `idle` | hand `ai[0] == 0` | Hovers at core + (±350, -100) (L38061-38083). Eye closes; invulnerable once `frameCounter` reaches 21 (about 21 ticks). | 50 or 60 ticks (0.83 or 1 s) | Next slot | none |
| `eye_spray` | hand `ai[0] == 1` | Pupil circles; fires Phantasmal Eyes outward along the circle (L38084-38126). Eye open. | 70 ticks (1.17 s) | Next slot | Proj 452 (damage 30) every 4 ticks at `t` = 28, 32, ..., 52: 7 eyes (L38097-38114) |
| `spheres` | hand `ai[0] == 2` | `t` 0-29: moves to core + (±320, -110). 30-209: sweeps 400 px outward, dropping a sphere every 30 ticks. 210-291: slows. 292: throws all its spheres at the nearest player at 12 px/tick. 292-329: returns (L38127-38227). Eye open 0-29 and 210-281, half-closed 30-209, closes from 282. | 330 ticks (5.5 s) | Next slot | Proj 454 (damage 40) at `t` = 30, 60, 90, 120, 150, 180: 6 spheres (L38152-38160), launched at `t` = 292 (L38187-38206) |
| `bolts` | hand `ai[0] == 3` | Retargets at `t` = 0, aims with lead (player velocity x 20) (L38228-38252). Eye open. | 90 ticks (1.5 s) | Next slot | Proj 462 (damage 30) at `t` = 76 and 83; sound at `t` = 55. The shot coded at `t == 90` is unreachable (`t` max 89). |
| `destroyed` | hand `ai[0] == -2` | See Phases. Invulnerable. | Until the core dies | Core dies | none |

The `switch (num1332)` debug block (L38290-38490) never runs (`num1332` is always 0).

Head: fixed 1200-tick (20 s) cycle on `ai[1]`, table `[0,2]` (L1791-1800).

| Slot | State | `ai[1]` range | Length |
|---|---|---|---|
| 0 | bolts | 0-179 | 180 ticks (3 s) |
| 1 | idle | 180-209 | 30 ticks (0.5 s) |
| 2 | leech | 210-644 | 435 ticks (7.25 s) |
| 3 | bolts | 645-824 | 180 ticks (3 s) |
| 4 | deathray | 825-1199 | 375 ticks (6.25 s) |

`t` = `ai[1]` - slot start (L38537).

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `idle` | head `ai[0] == 0` | Eye tracks the player (L38625-38644). Eye shut (`localAI[3]` to 15), invulnerable. | 30 ticks (0.5 s) | Next slot | none |
| `deathray` | head `ai[0] == 1` | `t` 0-179: charges (dust from 60). 180: fires the Phantasmal Deathray aimed 60° to one side of the player, sweeping toward and past them at 2π/540 rad/tick (0.667°/tick). 180-359: beam active. 360-374: eye closes (L38645-38740). Vulnerable until about `t` 360. | 375 ticks (6.25 s); beam 180 ticks (3 s) | Next slot | Proj 455 (damage 75), `ai[0]` = ±2π/540, `ai[1]` = head whoAmI (L38687-38704) |
| `leech` | head `ai[0] == 2` | `t` 0: sends a tongue at every living player within 3000 px of the mouth (head + (0, 216)). At `t` 120, 180, 240: for each tongue whose player has buff 145, spawns a Leech Blob at the target (L38741-38778). Eye shut, invulnerable. | 435 ticks (7.25 s) | Next slot | Proj 456 at `t` = 0; NPC 401 at `t` = 120, 180, 240 |
| `bolts` | head `ai[0] == 3` | Retargets at `t` = 1, aims with lead (L38779-38803). Vulnerable. | 180 ticks (3 s) | Next slot | Proj 462 (damage 30) at `t` = 166 and 173; sound at `t` = 145. The shot at `t == 180` is unreachable. |
| `destroyed_tongue` | head `ai[0] == -2` | Runs a tongue cycle on `ai[2]` (0-554, period 555 ticks = 9.25 s): tongue at `ai[2] == 120`, leech blobs at `ai[2]` = 240, 300, 360 (L38562-38624). Its deathray is killed on entering -2 (P35968-35972). Invulnerable. | Until the core dies | Core dies | Proj 456, NPC 401 |
| `core_dying` | head `ai[0] == -3` | Harmless, tilts (L38543-38561) | 600 ticks (10 s), the core's death animation | Core dies | none |

Tongue (proj 456, aiStyle 85, P36391-36459): flies at up to 16 px/tick to its player. On contact (< 20 px) it applies MoonLeech (buff 145) for 840 ticks in Classic (P36429-36441). It retracts after 330 ticks of life or if the player dies (P36407-36416).

True Eyes: fixed 1395-tick (23.25 s) cycle on `ai[1]`, table `MoonLordAttacksArray2` (L1883-1902). Each eye starts at `ai[1] = 0` when it spawns, so eyes are out of phase with each other.

| Slot | State | `ai[1]` range | Length |
|---|---|---|---|
| 0 | hover | 0-89 | 90 ticks (1.5 s) |
| 1 | bolts | 90-179 | 90 ticks (1.5 s) |
| 2 | hover | 180-269 | 90 ticks (1.5 s) |
| 3 | sphere_dash | 270-404 | 135 ticks (2.25 s) |
| 4 | hover | 405-494 | 90 ticks (1.5 s) |
| 5 | spin_eyes | 495-694 | 200 ticks (3.33 s) |
| 6 | hover | 695-784 | 90 ticks (1.5 s) |
| 7 | deathray | 785-1159 | 375 ticks (6.25 s) |
| 8 | hover | 1160-1249 | 90 ticks (1.5 s) |
| 9 | sphere_dash | 1250-1394 | 135 ticks (2.25 s) |

`t` = `ai[1]` - slot start (L39050).

| attack_state | Read from | What it does | Length | Ends when | Fires |
|---|---|---|---|---|---|
| `hover` | eye `ai[0] == 0` | Flies toward a point 200 px above the player at up to 24 px/tick; pushes away from other eyes closer than 150 px (L39093-39136) | 90 ticks (1.5 s) | Next slot | none |
| `bolts` | eye `ai[0] == 1` | Retargets at `t` 0, slows to a stop, aims with lead (L39137-39174) | 90 ticks (1.5 s) | Next slot | Proj 462 (damage 35) at `t` = 76 and 83; sound at 55. The `t == 90` shot is unreachable. |
| `sphere_dash` | eye `ai[0] == 2` | `t` 0-14: stops. 15-74: builds a ring of 6 spheres, one every 10 ticks (`t` = 15, 25, ..., 65). 75: jumps up at 7 px/tick (spheres too). 75-104: aims (`ai[2]` = angle to player + π/2). 105-119: dashes at the player at 24 px/tick and launches the spheres at 12 px/tick (on `t` = 105). 120-134: slows (L39175-39305). | 135 ticks (2.25 s) | Next slot | 6x proj 454 (damage 40, `ai[0]` = 30, `ai[1]` = eye whoAmI) |
| `spin_eyes` | eye `ai[0] == 3` | `t` 0-14: slows. 15-44: wobble tell. 45-184: flies in a circle (speed 8 to 20 px/tick, random direction picked at `t` 45), firing a Phantasmal Eye every 10 ticks (`t` = 45, 55, ..., 175). 185-199: slows (L39306-39371). | 200 ticks (3.33 s) | Next slot | 14x proj 452 (damage 35) |
| `deathray` | eye `ai[0] == 4` | Same as the head: `t` 0-179 charges (stops moving); 180 fires a beam 60° off the player, sweeping 2π/540 rad/tick; 180-359 beam; 360-374 closes (L39372-39472). | 375 ticks (6.25 s); beam 180 ticks (3 s) | Next slot | Proj 455 (damage 50), `ai[1]` = eye whoAmI |

### Timer

- Core: `ai[1]` counts up in states -1, -2, 2, 3. Reset to 0 when entering -1, -2 or 3 and when -1 or -2 end (L37564, L37588, L37935). Not a timer in states 0 and 1 (always 0). State 2 is entered from `checkDead` without a reset, but `ai[1]` is already 0 in state 1.
- Hand: `t = ai[1] - slotStart(side, ai[1])`, recomputed as the game does (L38009-38026). `ai[1]` counts up and wraps 600 to 0. In -2, `ai[1]` is a 0-31 animation loop, not a timer.
- Head: `t = ai[1] - slotStart(ai[1])`, period 1200. In -2, use `ai[2]` (0-554) as the tongue-cycle timer. In -3 there is no timer (`ai[1]` is a 0-31 loop).
- True Eye: `t = ai[1] - slotStart(ai[1])`, period 1395. `ai[2]` is never a timer.
- Deathray projectile: `localAI[0]`, age 0-179.
- Slot starts: left hand [0, 50, 120, 450, 510], right hand [0, 70, 120, 210, 270], both period 600; head [0, 180, 210, 645, 825], period 1200; True Eye [0, 90, 180, 270, 405, 495, 695, 785, 1160, 1250], period 1395.
- The schedule is fixed, so ticks until next state = slot length - `t`, and the next attack comes from the table.

### Phantasmal Deathray

Proj 455. SetDefaults P5629-5639: width = height = 36, aiStyle 84, timeLeft 600, `tileCollide = false`. AI P35959-36239. Hit test P15123-15131.

| Field | Meaning | Lines |
|---|---|---|
| `ai[0]` | Rotation added per tick: ±2π/540 rad; the sign is the sweep direction | P36148-36154 |
| `ai[1]` | Owner whoAmI (head 396 or True Eye 400) | P35966-35982 |
| `localAI[0]` | Age in ticks; the beam dies at 180 (3 s) | P36106-36111 |
| `localAI[1]` | Beam length in px; `localAI[1] / 16` = tiles | P36187-36213, hit test P15126 |
| `velocity` | Unit direction of the beam, rotated each tick | P36148-36154 |
| `Center` | Beam start, snapped every tick to the owner's pupil: owner.Center + the point at angle owner `localAI[0]` on an ellipse with radii (27, 59) x owner `localAI[1]` for the head, (30, 30) x owner `localAI[1]` for an eye | P35973-35981 |

Length: `Collision.LaserScan` from `Center` along `velocity`, 3 samples at width `36 * scale`, max 2400 px (150 tiles), averaged (P36162-36194). Then smoothed each tick: `localAI[1] = Lerp(localAI[1], scan, 0.5)` (P36213). So it starts at 0, grows over the first few ticks, and lags wall changes. Head beam only: if the head has no line of sight to its target, length = `min(2400, distance(head, player) + 150)` with lerp 0.75 (P36196-36208), so it reaches the player through walls. A True Eye beam stops at tiles.

Thickness: `scale = min(maxScale, 10 * sin(localAI[0] * π / 180))`, maxScale 1.0 for the head and 0.4 for a True Eye (P36101-36116). It ramps up over the first ~6 ticks (head) or ~3 ticks (eye), holds, and ramps down over the last few ticks. Hit test: `Collision.CheckAABBvLineCollision(playerRect, Center, Center + velocity * localAI[1], 36f * scale, ...)` (P15123-15131). Width parameter = 36·scale px: 36 px (2.25 tiles) for the head, 14.4 px (0.9 tiles) for an eye at full scale.

Killed at age 180; at once if the owner head enters -2 (P35968-35972) or the owner is no longer an active 396/400 (P36005-36011); by the core at death-animation tick 60 (L37704) or despawn tick 40 (L37855).

### Open questions

- Not checked in-game: each bolt attack (hands, head, True Eyes) fires 2 bolts, not 3, because the shot at `t == duration` is unreachable by the slot lookup (L38009-38026, L38520-38537, L39033-39050).
- Head tongue after destruction: `ai[2]` is not reset on entering -2. It holds 0 if the deathray was never used, else the signed beam angle, about ±(6.3-12.6). So the first tongue comes about 107-133 ticks after destruction, not exactly 120; the 555-tick cycle is regular after that.
- Guess: the width `36*scale` passed to `Collision.CheckAABBvLineCollision` is the full beam width (half on each side). That function is not in the sources.
- Guess: the pre-spawn countdown takes 60 s (`MoonLordCountdown` max 3600, L435-437); the code that runs it is outside the two source files.
- Guess: `MoonLordLeechBlob` (NPC 401) heals the Moon Lord. Its AI was not read.
