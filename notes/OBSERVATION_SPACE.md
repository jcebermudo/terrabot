# Observation space (v1.0)

Continuous inputs are converted to common units (tiles, tiles/tick, seconds or HP fractions) and normalized before they reach the model. Raw values (`player.buffType[]`, `npc.ai[]`, `knockback`, absolute world coordinates) are still saved in the offline logs for debugging and later feature experiments.

The observation has three parts: fixed features `[F]`, a variable set of entities, and a terrain grid `[6, 33, 33]`.

## A. Fixed features `[F]`

These go straight into the Actor and Critic MLPs, next to the nested DeepSets and CNN embeddings.

### 1. Player physics and movement

| Feature | Meaning | Encoding and tModLoader source |
| --- | --- | --- |
| `vel_x`, `vel_y` | Current horizontal and vertical speed. | Normalized floats in tiles/tick, from `player.velocity` (`+X` right, `+Y` down). |
| `frac_tile_x`, `frac_tile_y` | Exact position inside the center block of the 33 × 33 grid, so small pixel shifts don't look identical. | Floats in `[0, 1)`: `player.Center` modulo 16 pixels. |
| `hitbox_width`, `hitbox_height` | Size of the player's collision box, so the agent knows which gaps it fits through. | Normalized floats in tiles, from `player.width` and `player.height` (a standard player is about 20 × 42 pixels, roughly 1.25 × 2.6 tiles). |
| `is_grounded` | Whether the feet rest on a solid floor or platform (normal jump and flight recharge are available). | Binary. Use a custom foot-collision check below the hitbox. Don't rely on `velocity.Y == 0` alone. |
| `is_on_platform` | Whether the player stands on a one-way wooden platform, so `Drop` actually falls through. | Binary. Foot-collision check against platform tiles under the player. |
| `is_jump_ascending` | Whether the player is still rising from the base jump (holding Jump extends it without spending a double jump or flight). | Binary: `player.jump > 0`. |
| `prev_jump_held` | Whether Jump was held on the previous tick. Needed so double-jump timing is Markovian (see `ACTION_SPACE.md`). | Binary: `!player.releaseJump`. |
| `extra_jumps_available` | Number of mid-air double jumps charged and ready (Cloud in a Bottle, Bundle of Balloons). | Normalized count, from `AnyExtraJumpUsable()` and the extra-jump states. |
| `has_aerial_flight` | Whether any flight gear is equipped (wings, or rocket, Spectre or Terraspark boots). | Binary: `(player.wingTimeMax + player.rocketTimeMax) > 0`. |
| `flight_time_fraction` | Flight fuel left (`1.0` is full, `0.0` is empty until landing). | Float in `[0, 1]`: `(wingTime + rocketTime) / max(1, wingTimeMax + rocketTimeMax)`. |
| `max_flight_time` | Fuel capacity of the loadout. Separates short Pre-Hardmode boot hops from long Hardmode wing flights. | Normalized seconds: `wingTimeMax + rocketTimeMax`. |
| `max_move_speed` | Top running speed right now. Includes Hermes and Terraspark Boots, Swiftness, Well Fed and Slow. | Normalized tiles/tick: `max(maxRunSpeed, accRunSpeed) * moveSpeed`. |
| `move_acceleration` | How fast the player can accelerate, brake or reverse. | Normalized float: `player.runAcceleration`, with slowdown and air-control scaling. |
| `jump_capability` | How high the base jump reaches with current accessories and buffs (Shiny Red Balloon, Frog Leg). | Normalized float: effective jump speed and height from `Player.jumpSpeed` and `jumpHeight`, plus boosts. |
| `gravity_modifier` | How hard gravity pulls (changes in Space or with Featherfall Potion). | Normalized float: `player.gravity` relative to standard surface gravity. |

### 2. Survivability, buffs and debuffs

Stat-changing buffs and debuffs (Ironskin, Swiftness, Wrath, Lifeforce, Broken Armor, Potion Sickness) are already reflected in the stats below. Raw `BuffID`s are not fed to the model, which avoids 350+ extra inputs.

| Feature | Meaning | Encoding and tModLoader source |
| --- | --- | --- |
| `hp_fraction` | Current health as a share of max HP (`1.0` is full, `0.2` is near death). | Float in `[0, 1]`: `statLife / statLifeMax2`. |
| `max_hp` | Size of the health pool, so the agent can judge what a hit costs across progression (200 HP versus 500 HP). | Normalized float: `statLifeMax2` (includes Lifeforce). |
| `defense` | Flat damage reduction from armor, accessories and buffs (Ironskin, Bast, Broken Armor, Ichor). | Normalized float: `statDefense`. |
| `damage_reduction` | Percentage damage reduction, separate from flat defense (Endurance Potion, Worm Scarf). | Float in `[0, 1]`: `player.endurance`. |
| `has_knockback_immunity` | Whether a hit will push the player back (Cobalt, Obsidian and Ankh Shield stop it). | Binary: `player.noKnockback`. |
| `immunity_time_remaining` | Remaining post-hit invulnerability (iframes). | Normalized seconds: `max(player.immuneTime, player.hurtCooldowns[])`. |
| `healing_cooldown` | Time until the auto-healer may drink another potion (Potion Sickness). | Normalized seconds: `player.potionDelay`. |
| `potion_healing_amount` | HP restored by the configured healing potion. | Normalized HP. Fixed per loadout (for example 50, 100, 150 or 200). |
| `net_regen_rate` | Net passive HP gain or loss per second (Campfire, Heart Lantern, Regeneration, Honey, and active damage over time). | Signed normalized HP/s, from `player.lifeRegen` (positive heals, negative drains). |
| `dot_dps` | Damage per second from active burns and poisons (On Fire!, Poisoned, Cursed Inferno). | Normalized HP/s: summed negative regen from active damage-over-time debuffs. |
| `dot_time_remaining` | Time until the longest damage-over-time debuff ends. | Normalized seconds: the maximum remaining duration among those debuffs. |
| `is_immobilized` | Whether Frozen, Webbed or Stoned is locking movement. | Binary: `player.frozen \|\| player.webbed \|\| player.stoned`. |
| `is_pulled` | Whether the Wall of Flesh's The Tongue is dragging the player. | Binary: `player.tongued`. |
| `controls_reversed` | Whether the Confused debuff is flipping Left and Right. | Binary: `player.confused`. |
| `lava_immunity_time` | Seconds of lava immunity left (Obsidian Skin, Lava Charm), which says whether touching lava is temporarily safe. | Normalized seconds: `player.lavaImmune`, or the remaining `lavaTime` or Obsidian Skin buff time. |

### 3. Combat context

These tell the movement policy where to position itself so the hardcoded aiming and weapon can keep landing hits. `knockback` is left out of the model input because bosses are knockback-immune, but it stays in the raw logs.

| Feature | Meaning | Encoding and tModLoader source |
| --- | --- | --- |
| `attack_damage` | Effective damage per hit of the equipped weapon, including Wrath, Rage, Archery and armor bonuses. | Normalized float: `player.GetWeaponDamage(heldItem)`. |
| `projectile_speed` | Speed of the player's bullets, arrows and other projectiles. Tells the agent how close it must stay for shots to land. | Normalized tiles/tick: `heldItem.shootSpeed` with ammo and buff velocity multipliers. |
| `effective_weapon_range` | Practical distance from which the weapon can hit. | Normalized tiles, derived per weapon class and loadout. |
| `attack_cooldown` | Time until the next shot or swing. | Normalized seconds: `player.itemTime` or `itemAnimation`. |
| `ready_to_attack` | Whether the weapon can fire on this tick. | Binary: `player.itemTime == 0`. |
| `selected_target_rel_x`, `selected_target_rel_y` | Where the combat controller's chosen target is, relative to the player. | Normalized tiles. Computed before the observation is finalized. `0` when there is no valid target. |
| `has_valid_target` | Whether the controller has a valid enemy or boss part locked on. | Binary: output of the deterministic target selector. |
| `line_of_sight_to_target` | Whether the path to the target is clear, so shots don't hit walls or bridges. | Binary: `Collision.CanHitLine()`, adjusted for weapons that pierce walls. |

### 4. Boss and encounter context

| Feature | Meaning | Encoding and tModLoader source |
| --- | --- | --- |
| `boss_encounter_type` | Which of the 11 benchmark bosses is being fought, or none. | One-hot over 12 classes (11 bosses plus `none`). Active encounter ID. |
| `time_since_fight_started` | Seconds since the boss spawned. | Normalized seconds: fight ticks / 60. |
| `encounter_hp_fraction` | Overall remaining health of the whole fight, without double-counting shared worm or multi-part HP. | Float in `[0, 1]`. Encounter-specific aggregator that uses `npc.realLife` where HP is shared. |
| `has_encounter_hp` | Whether `encounter_hp_fraction` is valid. | Binary: `1` during an active boss fight, `0` otherwise. |

### 5. Environment context

These features exist in any standard Terraria world, so they do not depend on the arena.

| Feature | Meaning | Encoding and tModLoader source |
| --- | --- | --- |
| `active_biome_flags` | Biomes the game thinks the player is in. Lets the agent avoid leaving Corruption or Jungle, which could trigger enrages or despawns. | Multi-hot, from the non-exclusive `player.Zone*` flags (Surface, Corrupt, Jungle, LihzhardTemple, Underworld and so on). |
| `world_depth_layer` | Vertical band of the world: Space, Surface, Underground, Cavern or Underworld. | One-hot over 5 classes, from `ZoneSkyHeight`, `ZoneOverworldHeight`, `ZoneDirtLayerHeight`, `ZoneRockLayerHeight` and `ZoneUnderworldHeight`. |
| `is_daytime` | Day or night. Night bosses despawn at dawn. | Binary: `Main.dayTime`. |
| `time_to_day_night_transition` | Time left until sunrise or sunset. Works as a deadline warning for night fights. | Normalized seconds: ticks until `Main.dayTime` flips. |

## B. Variable entities (ragged set)

Each active boss, boss part, hostile minion, hostile projectile or special hazard is one entity. Order does not matter. This set is the input to the nested DeepSets encoder. Each entity is sent as `(feature_id, value)` tokens, and only for the features that apply to it. A projectile has no `hp_fraction` token, and only beam entities have `beam_length` and `beam_thickness` tokens.

| Tier | Feature | Meaning | Encoding and tModLoader source |
| --- | --- | --- | --- |
| V1 core | `rel_x`, `rel_y` | Position relative to the player (`+X` right, `+Y` down). | Normalized tiles: `(entity.Center - player.Center) / 16f`. |
| | `vel_x`, `vel_y` | Direction and speed. Key for predicting collisions. | Normalized tiles/tick: `entity.velocity / 16f`. |
| | `hp_fraction` | Health left on this enemy or boss part. Not applicable to projectiles. | Float in `[0, 1]` (with a mask, or omitted): `npc.life / npc.lifeMax`, resolved through `npc.realLife` when HP is shared. |
| | `hitbox_width`, `hitbox_height` | Size of the damaging collision box. | Normalized tiles, from the actual `entity.Hitbox`. |
| | `damage` | Contact or projectile damage. Lets the agent put lethal attacks ahead of minor ones. | Normalized float: effective contact or projectile damage. |
| | `entity_category` | Role: main boss, boss part, hostile minion, projectile or special hazard. | One-hot over 5 classes, derived from entity type and flags. |
| | `entity_subtype` | Exact identity (Eye of Cthulhu, Servant, Eater of Worlds Head or Body). | Embedding or one-hot. `npc.type` and `projectile.type` are namespaced separately (`npc:` and `proj:`), with an `UNKNOWN` fallback. |
| | `is_hostile` | Whether the entity can hurt the player right now. | Binary: NPC hostility checks, or `projectile.hostile`. |
| | `is_damageable` | Whether the player's attacks can hurt it now (for example `0` during an invulnerable phase). | Binary: `npc.CanBeChasedBy()` for NPCs, `0` for projectiles. |
| | `is_selected_target` | Marks the entity the combat controller is aiming at. | Binary: `1` for the selected target, `0` for the rest. |
| | `rotation_sin`, `rotation_cos` | Which way the entity faces. Sine and cosine make the angle wrap smoothly at 0° and 360°. | Two floats in `[-1, 1]`: `sin(entity.rotation)`, `cos(entity.rotation)`. |
| V1 boss telegraph (Eye of Cthulhu first, expand per boss) | `individual_phase` | Major phase of this boss (for example Eye of Cthulhu phase 1 versus enraged phase 2). | Categorical or one-hot. Decoded per boss from verified `npc.ai[]` slots. Raw `ai[0..3]` is always logged. |
| | `attack_state` | Which attack the boss is doing or winding up (hovering versus charging). | Categorical or one-hot. Decoded per boss, so the agent can anticipate a dash before contact. |
| | `attack_state_timer` | Progress inside the current attack. Shows when a windup is about to become a dash. | Normalized seconds. Decoded per boss from verified `npc.ai[]` timer slots. |
| Extended (multi-boss) | `remaining_lifetime` | Time before a temporary projectile disappears. | Normalized seconds: `projectile.timeLeft / 60f`. Not applicable to NPCs. |
| | `collision_shape` | Whether the threat hits as a rectangle, an extended beam or laser, or a custom shape. | Categorical or one-hot. `rectangle` by default in V1, `beam` for the Moon Lord deathray and similar. |
| | `beam_length`, `beam_thickness` | Size of sweeping beams whose danger zone a simple box can't describe. | Normalized tiles. Extracted only for beam projectiles and hazards. |

## C. Spatial terrain `[6, 33, 33]`

The input to the terrain CNN. It is a window of 33 × 33 tiles centered on the player: 16 tiles left and right, 16 up and down, plus the center tile.

On disk it is stored as integer IDs. Before the CNN it is one-hot encoded into 6 binary channels. When two properties overlap on one tile (a platform under lava, for example), the highest danger priority wins.

| Priority | Stored ID | Tile class | Meaning | Examples |
| --- | --- | --- | --- | --- |
| 1 (highest) | 6 | Damaging liquid | Burns on contact unless lava immunity is active. | Lava |
| 2 | 5 | Damaging solid | Blocks movement and hurts on touch. | Hellstone, Meteorite, Temple and Dungeon Spikes |
| 3 | 1 | Safe solid | Ground, walls and ceilings that block movement and are safe to stand on. | Dirt, Stone, Ebonstone, Mud, Lihzahrd Brick |
| 4 | 3 | One-way platform | A thin ledge the player can jump up through, stand on, or drop through with `Drop`. | Wood platforms |
| 5 | 4 | Non-damaging liquid | Slows movement and allows swimming, but does no damage. | Water, Honey, Shimmer |
| 6 (lowest) | 2 | Empty or non-collidable | Open air, or background and decorative objects the player passes through. | Air, background walls, torches, campfires, Heart Lanterns, Lihzahrd Altar |

Channel order follows stored ID (channel = ID minus 1), not priority. Priority only decides which class a tile gets.
