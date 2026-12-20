# Observation space

The observation has three parts: fixed features `[F]`, a variable set of entities, and a terrain grid `[6, 33, 33]`.

## Names, order and units

These tables are the master feature list. The names are the exact keys in the raw logs, the `.npz` caches and live inference. Row order is column order in the fixed vector `[F]` and the entity vector `[D]`. A one-hot feature takes one column per class, in the order listed.

The mod logs raw game units (tiles, tiles/tick, seconds, HP) and never normalizes. Python normalizes, with the same code in the preprocessor and in live inference.

Normalization rule:

- Binary features, fractions in `[0, 1]`, sin and cos values and one-hots are used as they are.
- Every other number is divided by a fixed scale for that feature, then clipped to `[-5, 5]`.
- The scales are in `features.json`, versioned with `schema_version`. Set each one from the first recorded fights (about the 99th percentile of the absolute value, rounded), then freeze it, so new fights don't change the inputs of old caches or trained models.

Raw values that are not model inputs (`player.buffType[]`, `npc.ai[]`, `knockback`, absolute world coordinates, entity IDs and names) are still logged for debugging and later feature experiments.

Player stats are read after the player's update for the tick (`ModPlayer.PostUpdate`). By then the game has applied every buff, accessory and surface effect to them, so no formula below applies those effects a second time.

## A. Fixed features `[F]`

These go straight into the Actor and Critic MLPs, next to the nested DeepSets and CNN embeddings.

### 1. Player physics and movement

| Feature | Meaning | Raw unit and tModLoader source |
| --- | --- | --- |
| `vel_x`, `vel_y` | Current horizontal and vertical speed. | Tiles/tick, from `player.velocity / 16` (`+X` right, `+Y` down). |
| `frac_tile_x`, `frac_tile_y` | Exact position inside the center tile of the 33 × 33 grid, so small pixel shifts don't look identical. | In `[0, 1)`: (`player.Center` modulo 16 pixels) / 16. The center tile is `floor(player.Center / 16)`. |
| `hitbox_width`, `hitbox_height` | Size of the player's collision box. | Tiles, from `player.width` and `player.height` (a standard player is 20 × 42 pixels, 1.25 × 2.625 tiles). |
| `is_grounded` | Whether the feet rest on a solid floor or platform (normal jump and flight recharge are available). | Binary: not rising (`velocity.Y >= 0`) and a solid tile or platform in the tile row under the feet, with 2 pixels of slack. Don't rely on `velocity.Y == 0` alone, which is also true at the top of a jump. |
| `is_on_platform` | Whether the player stands on a one-way platform, so `Drop` falls through. | Binary: grounded, and every tile under the feet is a platform (`Main.tileSolidTop`). If any of them is solid, `Drop` doesn't fall through. |
| `jump_time_remaining` | Ticks of base-jump rise left. Holding Jump keeps rising until it reaches 0, without spending a double jump or flight. | Seconds: `player.jump / 60`. `0` when not rising. |
| `prev_jump_held` | Whether Jump was held on the previous tick. Needed so double-jump timing is Markovian (see `ACTION_SPACE.md`). | Binary: `!player.releaseJump`. |
| `extra_jumps_available` | Number of mid-air double jumps ready (Cloud in a Bottle, Bundle of Balloons). | Count of entries in `player.ExtraJumps` whose `Available` is true. |
| `has_aerial_flight` | Whether any flight gear is equipped (wings, or rocket, Spectre or Terraspark boots). | Binary: `(player.wingTimeMax + player.rocketTimeMax) > 0`. |
| `flight_time_fraction` | Flight fuel left (`1.0` is full, `0.0` is empty until landing). | In `[0, 1]`: `(wingTime + rocketTime) / max(1, wingTimeMax + rocketTimeMax)`. |
| `max_flight_time` | Fuel capacity of the loadout. Separates short boot hops from long wing flights. | Seconds: `(wingTimeMax + rocketTimeMax) / 60`. |
| `max_move_speed` | Top running speed right now. Includes Hermes and Terraspark Boots, Swiftness, Well Fed and Slow. | Tiles/tick: `max(maxRunSpeed, accRunSpeed) / 16`. `maxRunSpeed` already includes `moveSpeed` (Swiftness, Well Fed, Slow). `accRunSpeed` is the boots' top speed, which `moveSpeed` doesn't change. |
| `move_acceleration` | How fast the player can accelerate, brake or reverse. | Tiles/tick²: `player.runAcceleration / 16`. It already includes `moveSpeed`, ice and sand, sticky surfaces and wing air control. |
| `jump_capability` | How high the base jump reaches with current accessories and buffs (Shiny Red Balloon, Frog Leg). | Tiles the base jump rises while Jump is held: `Player.jumpSpeed * Player.jumpHeight / 16`. `jumpSpeed` already includes boosts (Frog Leg, Empress Brooch). Shiny Red Balloon raises both. |
| `gravity_modifier` | How hard gravity pulls (changes in Space or with Featherfall Potion). | `player.gravity / Player.defaultGravity` (0.4). |

### 2. Survivability, buffs and debuffs

Stat-changing buffs and debuffs (Ironskin, Swiftness, Wrath, Lifeforce, Broken Armor, Potion Sickness) already show up in the stats below, so raw `BuffID`s (350+ of them) are not model inputs.

| Feature | Meaning | Raw unit and tModLoader source |
| --- | --- | --- |
| `hp_fraction` | Current health as a share of max HP (`1.0` is full, `0.2` is near death). | In `[0, 1]`: `statLife / statLifeMax2`. |
| `max_hp` | Size of the health pool (for example 200 HP versus 500 HP). | HP: `statLifeMax2` (includes Lifeforce). |
| `defense` | Flat damage reduction from armor, accessories and buffs (Ironskin, Bast, Broken Armor, Ichor). | `statDefense`. |
| `damage_reduction` | Percentage damage reduction, separate from flat defense (Endurance Potion, Worm Scarf). | In `[0, 1]`: `player.endurance`. |
| `has_knockback_immunity` | Whether a hit will push the player back (Cobalt, Obsidian and Ankh Shield stop it). | Binary: `player.noKnockback`. |
| `immunity_time_remaining` | Remaining post-hit invulnerability (iframes). | Seconds: `max(player.immuneTime while immune, player.hurtCooldowns[]) / 60`. |
| `healing_cooldown` | Time until the auto-healer may drink another potion (Potion Sickness). | Seconds: `player.potionDelay / 60`. |
| `potion_healing_amount` | HP restored by the loadout's healing potion. | HP: `healLife` of the potion quick-heal would drink (`player.QuickHeal_GetItemToUse()`), which is the loadout's potion. |
| `net_regen_rate` | Net passive HP gain or loss per second (Campfire, Heart Lantern, Regeneration, Honey, and active damage over time). | HP/s: `player.lifeRegen / 2` (positive heals, negative drains). `lifeRegen` counts half HP per second. |
| `dot_dps` | Damage per second from active burns and poisons (On Fire!, Poisoned, Cursed Inferno). | HP/s: half the sum of each active debuff's `lifeRegen` penalty, from `Player.UpdateLifeRegen`: Poisoned 4, Venom 30, On Fire! 8, Hellfire 8, Frostburn 16, Frostbite 16, Cursed Inferno 24, Burning 60, Suffocation 40, Electrified 8 (40 while moving left or right), and The Tongue 100 in Expert mode. |
| `dot_time_remaining` | Time until the longest damage-over-time debuff ends. | Seconds: the longest remaining buff time among those debuffs. |
| `is_immobilized` | Whether Frozen, Webbed or Stoned is locking movement. | Binary: `player.frozen \|\| player.webbed \|\| player.stoned`. |
| `is_pulled` | Whether the Wall of Flesh's The Tongue is dragging the player. | Binary: `player.tongued`. |
| `controls_reversed` | Whether the Confused debuff is flipping Left and Right. | Binary: `player.confused`. |
| `lava_immunity_time` | Seconds of lava immunity left (Obsidian Skin, Lava Charm), which says whether touching lava is temporarily safe. | Seconds: Obsidian Skin's remaining buff time. `999` when gear makes the player immune with no time limit. Otherwise the Lava Charm's remaining `lavaTime / 60`. |

### 3. Combat context

These tell the movement policy where to stand so the combat controller (see `COMBAT_CONTROLLER.md`) can keep landing hits. `knockback` is not a model input because bosses are knockback-immune, but it is logged with this group: weapon plus ammo knockback, from `Player.PickAmmo`.

| Feature | Meaning | Raw unit and tModLoader source |
| --- | --- | --- |
| `attack_damage` | Damage per hit of the held weapon, including Wrath, Rage, Archery and armor bonuses. | `player.GetWeaponDamage(heldItem)`. |
| `projectile_speed` | Speed of the player's bullets, arrows and other projectiles. | Tiles/tick: the shot speed from `Player.PickAmmo` (weapon speed plus ammo speed, Archery, Magic Quiver), times `1 + extraUpdates` of the projectile fired, / 16. `0` when the weapon fires nothing. |
| `effective_weapon_range` | Distance from which the weapon reliably hits. | Tiles. A fixed number set per loadout. |
| `attack_cooldown` | Time until the next shot or swing. | Seconds: `max(player.itemTime, player.itemAnimation) / 60`. |
| `ready_to_attack` | Whether the weapon can fire on this tick. | Binary: `player.itemTime == 0`. |
| `selected_target_rel_x`, `selected_target_rel_y` | Where the controller's chosen target is, relative to the player. | Tiles. `0` when there is no target. |
| `has_valid_target` | Whether the controller has a target. | Binary: output of the target picker. |
| `line_of_sight_to_target` | Whether the path to the target is clear, so shots don't hit walls or bridges. | Binary: `Collision.CanHitLine()` from the player to the target. Always `1` with a target when the weapon's projectile ignores tiles (`tileCollide` false, as with Zenith). Channeled guns such as Vortex Beater still need a clear line, since only their held projectile ignores tiles. |

### 4. Boss and encounter context

| Feature | Meaning | Raw unit and tModLoader source |
| --- | --- | --- |
| `boss_encounter_type` | Which of the 11 benchmark bosses is being fought, or none. | One-hot over 12 classes: the 11 bosses, then `none`. |
| `time_since_fight_started` | Seconds since the boss spawned. | Seconds: ticks since a benchmark boss NPC became active, / 60. |
| `encounter_hp_fraction` | Remaining health of the whole fight, without double-counting shared worm or multi-part HP. | In `[0, 1]`: current HP summed over the boss's parts, counting each shared pool once through `npc.realLife`, divided by the largest total max HP seen this fight, so it keeps falling when a part dies. Optional parts with their own HP (Skeletron's hands, Golem's fists) count too. |
| `has_encounter_hp` | Whether `encounter_hp_fraction` is valid. | Binary: `1` during a boss fight, `0` otherwise. |

### 5. Environment context

These exist in any standard Terraria world, so they don't depend on the arena.

| Feature | Meaning | Raw unit and tModLoader source |
| --- | --- | --- |
| `active_biome_flags` | Biomes the game thinks the player is in. Leaving Corruption or Jungle can enrage or despawn a boss. | Multi-hot over the `player.Zone*` flags, in this order: `ZoneCorrupt`, `ZoneJungle`, `ZoneLihzhardTemple`, `ZoneUnderworldHeight`, `ZoneOverworldHeight`. |
| `world_depth_layer` | Vertical band of the world. | One-hot over 5 classes: Space (`ZoneSkyHeight`), Surface (`ZoneOverworldHeight`), Underground (`ZoneDirtLayerHeight`), Cavern (`ZoneRockLayerHeight`), Underworld (`ZoneUnderworldHeight`). |
| `is_daytime` | Day or night. Night bosses despawn at dawn. | Binary: `Main.dayTime`. |
| `time_to_day_night_transition` | Time left until sunrise or sunset, a deadline for night fights. | Seconds: ticks until `Main.dayTime` flips, / 60. |

## B. Variable entities

Each active boss, boss part, hostile minion, hostile projectile or special hazard is one entity. Order does not matter. This set is the input to the nested DeepSets encoder (see `MODEL.md`).

Each entity becomes one token per feature that applies to it (the "Applies to" column). A feature that doesn't apply is left out, never sent as `0`.

There are two token types:

- **Number tokens** carry one value, such as `rel_x` or `hp_fraction`.
- **Category tokens** carry a class index, such as `entity_subtype`. The model looks it up in a learned table for that feature instead of reading it as a number (type 4 and type 5 are not "close").

| Applies to | Feature | Type | Meaning | Raw unit and tModLoader source |
| --- | --- | --- | --- | --- |
| All entities | `rel_x`, `rel_y` | Number | Position relative to the player (`+X` right, `+Y` down). | Tiles: `(entity.Center - player.Center) / 16`. |
| | `vel_x`, `vel_y` | Number | Direction and speed. Needed to predict collisions. | Tiles/tick: `entity.velocity / 16`. |
| | `hitbox_width`, `hitbox_height` | Number | Size of the damaging collision box. | Tiles, from `entity.Hitbox`. |
| | `damage` | Number | Contact or projectile damage. | `npc.damage` or `projectile.damage`. |
| | `rotation_sin`, `rotation_cos` | Number | Which way the entity faces. Sine and cosine wrap smoothly at 0° and 360°. | Python derives both from the logged `rotation` (radians). |
| | `is_hostile` | Number | Whether the entity can hurt the player right now. | Binary: `npc.damage > 0`, or `projectile.hostile`. |
| | `is_selected_target` | Number | Whether the combat controller is aiming at this entity. | Binary. |
| | `entity_category` | Category | Role: boss, boss part, hostile minion, projectile or hazard. | 5 classes: `boss` (`npc.boss` or `NPCID.Sets.ShouldBeCountedAsBoss`), `boss_part` (any other part of a boss), `minion` (any other hostile NPC with contact damage), `projectile` (`projectile.hostile`), `hazard` (beam projectiles). |
| | `entity_subtype` | Category | Exact identity (Eye of Cthulhu, Servant of Cthulhu, Eater of Worlds Head or Body). | Index into the versioned vocabulary `entity_subtypes.json`, which maps keys like `npc:4` and `proj:83` to indices. Unknown keys map to `UNKNOWN`. |
| NPCs (bosses, parts, minions) | `hp_fraction` | Number | Health left on this enemy or boss part. | In `[0, 1]`: `npc.life / npc.lifeMax`, resolved through `npc.realLife` when HP is shared. |
| | `is_damageable` | Number | Whether the player's attacks can hurt it now (for example `0` during an invulnerable phase). | Binary: `npc.CanBeChasedBy()`. |
| Bosses and boss parts | `individual_phase` | Category | Major phase of this boss (for example Eye of Cthulhu phase 1 versus enraged phase 2). | Decoded per boss from `npc.ai[]` and `localAI[]` (rules in `BOSS_AI.md`, code in `mod/State/Bosses`). A part reports its boss's phase. Raw `ai[0..3]` is always logged. |
| | `attack_state` | Category | Which attack the boss is doing or winding up (hovering versus charging). | Decoded per boss from the same rules, so the agent can see a dash coming. `unknown` for values the rules don't cover. |
| | `attack_state_timer` | Number | Progress inside the current attack. Shows when a windup is about to become a dash. | Seconds since `attack_state` last changed, counted by the mod every tick. No `ai[]` timer slot is used because many attacks end on a position check and one slot can mean different things in different states. |
| Projectiles | `remaining_lifetime` | Number | Time before the projectile disappears on its own. | Seconds: `projectile.timeLeft / 60`. |
| Hazards and beams | `collision_shape` | Category | Whether the threat hits as a rectangle, a beam or laser, or a custom shape. | `rectangle` by default, `beam` for the Moon Lord deathray and similar. |
| | `beam_length`, `beam_thickness` | Number | Size of sweeping beams whose danger zone a box can't describe. | Tiles. Beams only. Length is `projectile.localAI[1] / 16` for the Moon Lord deathray (not yet verified in-game). Thickness is `projectile.width * scale / 16`. |

## C. Spatial terrain `[6, 33, 33]`

The input to the terrain CNN: a window of 33 × 33 tiles centered on the player's center tile, reaching 16 tiles in each direction.

The logs store one class ID per tile. Before the CNN it is one-hot encoded into 6 channels (channel = ID minus 1). When a tile fits two classes (a platform under lava, for example), the higher priority wins.

| Priority | Stored ID | Tile class | Rule | Examples |
| --- | --- | --- | --- | --- |
| 1 (highest) | 6 | Damaging liquid | Lava in the tile. | Lava |
| 2 | 5 | Damaging solid | A solid tile in `TileID.Sets.TouchDamageHot`, `TouchDamageImmediate` or `TouchDamageBleeding`. | Hellstone, Meteorite, spikes |
| 3 | 1 | Safe solid | Any other tile with `Main.tileSolid` that is not actuated. Slopes and half blocks count as solid. Closed doors are solid. | Dirt, Stone, Ebonstone, Mud, Lihzahrd Brick |
| 4 | 3 | One-way platform | A tile with `Main.tileSolidTop`. | Wood platforms |
| 5 | 4 | Non-damaging liquid | Water, honey or shimmer in the tile. | Water, Honey, Shimmer |
| 6 (lowest) | 2 | Empty | Everything else, including actuated blocks, open doors, background walls and furniture the player walks through. | Air, torches, campfires, Heart Lanterns, Lihzahrd Altar |

A tile counts as liquid when its liquid amount is at least half full (128 of 255).

To decide: the window reaches only 16 tiles up and down. In Arena D the platforms are 25 tiles apart, and in Arena A the platforms at heights 24 and 42 are out of view from the floor. Options are a larger window, a second coarse downsampled view, or fixed features such as the distance to the nearest platform above and below.
