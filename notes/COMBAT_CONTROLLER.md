# Combat controller, loadouts and episodes

The combat controller is the hardcoded part of Terrabot: it picks a target, aims, fires and heals. The learned policy only moves.

Demos record the controller's behavior along with the human's movement, so freeze the controller before recording. Any rule change bumps `mod_version` in `episode_meta`, and fights from different versions are never mixed in one training run.

## What the mod does today

From `mod/AutoCombat/`:

1. **Look, every 3rd tick (20 Hz).** `TargetPicker.Pick` chooses the nearest threat.
   - A threat is a boss or boss part (including Eater of Worlds segments and parts linked through `npc.realLife`), or a hostile NPC with `npc.CanBeChasedBy()` and `npc.damage > 0`.
   - The threat must be inside a fixed view box and in line of sight (`Collision.CanHitLine`). The box is centered on the player and is the area a 1920 × 1080 screen shows at zoom 1 (120 × 67.5 tiles), so window size and zoom don't change what the controller targets.
   - Moon Lord parts use their own order: the forehead eye if open, else the core if vulnerable, else a hand eye.
2. **Lock, every tick.** Puts the cursor on the target (the game resets the cursor every tick). Arrow weapons aim higher to offset arrow drop.
3. **Decide, every tick.** Presses Use only when there is a target and the held item is a weapon. Auto-reuse and channeled weapons hold the button. Other weapons press every other tick, because the game only starts a use on a fresh press.

## What is still to build

- **Lead.** The mod aims at the target's center. It should aim where the target will be: find the time $t$ when a projectile fired now at `projectile_speed` meets the target (assuming constant target velocity), and aim at `target.Center + target.velocity * t`. Melee and weapons without projectiles skip this.
- **Observation hooks.** Write the target picked on each decision tick into `selected_target_rel_x/y`, `has_valid_target`, `line_of_sight_to_target` and each entity's `is_selected_target`.

## Loadouts

Each boss has one fixed loadout, identified by `loadout_id` in `episode_meta`. A loadout lists:

- armor and accessories
- weapon and ammo
- healing potion type
- max health

Every loadout follows the limits in `ACTION_SPACE.md`.

To decide: the Eye of Cthulhu loadout (`pre_eoc_v1`) and its heal threshold.

## Episodes

### Start: the boss button

Recording starts from a panel button, one per boss. Clicking "Eye of Cthulhu":

1. Runs the arena audit from `mod/Benchmark/` on the boss's arena (empty interior, exact platforms, campfires and lanterns in place). If it fails, the button refuses to record and shows what's wrong, for example "platform at height 12 is missing 3 tiles". The arena is the one built for the boss (each arena lists its bosses). So every recording was made in an arena that passed, and no field records it.
2. Opens a new recording in `data/recordings/eye-of-cthulhu/` and writes `episode_meta` (file naming and saving are in `DATA_PIPELINE.md`).
3. Clears the arena: removes leftover enemies, projectiles and dropped items. Built, except for dropped items (`BossLoop.ClearFight`).
4. Resets the player: full HP, all buffs and debuffs removed, no Potion Sickness. Built (`BossLoop.ResetPlayer`, and the loadout for HP).
5. Gives the loadout.
6. Sets the world flags to fixed values for this boss: Hardmode on or off, and which bosses count as defeated. One person's world state can't change another person's fights. Not built yet.
7. Sets the time. For Eye of Cthulhu that is the start of night.
8. Spawns the boss.
9. Starts writing `step` lines.

World saving stays off while recording (see `DATA_PIPELINE.md`, section 7). Not built yet, so don't save the world after recording the Wall of Flesh: killing it turns the world to Hardmode.

The player starts at the arena's spawn tile (see `WORLD.md`). The boss button takes the player there, unless they are already inside the boss's arena. The boss loop goes back there after every fight.

### End

The episode ends at the first of these, and the outcome goes in `episode_summary`. The mod checks at the end of every update. `victory` means every NPC that must die for the fight (for example both Twins, or every Eater of Worlds segment) is gone and one of them was killed in the last 2 ticks, which covers parts that vanish a tick after the kill. If the player dies on the same tick, it is still a `victory`, with `player_died: true`. A fight that ends before any step was written is not saved.

| Outcome | When | `terminated` | `truncated` |
| --- | --- | --- | --- |
| `victory` | The boss dies | true | false |
| `player_death` | The player dies | true | false |
| `boss_despawn` | The boss leaves (for example at dawn) | false | true |
| `timeout` | The time limit runs out (no time limit yet) | false | true |
| `stopped` | Recording is switched off, the player leaves the world, or the boss never appears within 10 seconds | false | true |

A file with no `episode_summary` (the game crashed) counts as `truncated` at its last step.

To decide: the time limit per boss.
