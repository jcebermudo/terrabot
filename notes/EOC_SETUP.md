# Eye of Cthulhu: training and recording setup

Setup for recording human demos against the Eye of Cthulhu. Everything is fixed so every fight happens under the same
conditions, which keeps the data consistent (see `DATA.md` for what gets recorded).

## 1. World and difficulty

| Setting | Value |
|---|---|
| Mode | Journey Mode, with the enemy difficulty slider left at Classic (see the Journey powers below) |
| Boss | Eye of Cthulhu (2,800 HP) |
| Biome | Surface Forest (avoids unwanted biome enemies) |
| World time | Frozen at midnight (12:00 AM) with the Journey time powers |
| Boss spawn offset | About 45 tiles (720 px) directly above `arenaCenter` |

### Journey powers

Open the power menu (the Journey button next to the inventory) and set these once per world. Journey settings are saved with
the world, but check them before every session.

| Power | Setting | Why |
|---|---|---|
| Time | Set to midnight (12:00 AM), then turn on **Freeze Time** | Stops the 4:30 AM sunrise from despawning the boss during long fights. No code needed |
| Spawn Rate | Lowest setting (0 if available) | Stops zombies and demon eyes from adding extra threats to the data |
| Difficulty (enemy strength) | **Classic** (default) | Boss HP and damage change with this slider. The 2,800 HP target only holds at Classic |
| Godmode | **Off** | Otherwise there are no deaths or damage signals in the data |
| Other powers | Leave at defaults (gravity, run speed, time speed, and so on) | Keeps physics the same across every episode |

If you ever need to lock the time from code instead, set it every tick:

```csharp
Main.dayTime = false;
Main.time = 16200.0;
```

## 2. Loadout (stats and gear)

Apply the **Eye of Cthulhu** set in the mod's Loadout panel before recording (click it twice). It wipes the inventory and
equipment, then gives exactly this, so every fight starts the same. Defined in `mod/TerrabotStateTracker/Loadouts.cs`.

| | Value |
|---|---|
| Max health | 100 HP (held there whatever Life Crystals the character has used) |
| Max mana | 1 (unused) |
| Weapon | Gold Bow (hotbar slot 1) |
| Ammo | Flaming Arrows, never used up while the set is active |
| Other items | 9,999 Suspicious Looking Eyes (hotbar slot 2), to summon the boss; 9,999 Healing Potions (first inventory slot, every loadout gets them) for Quick Heal |
| Accessories | Hermes Boots, Cloud in a Bottle, Shackle, Band of Regeneration |
| Armor | Gold Helmet, Gold Chainmail, Gold Greaves |
| Active buff potions | None. This keeps movement speed, defense and physics identical in every episode |

Demos recorded before this set (Minishark, Platinum Armor, wings, 300 HP) were made with different gear. Keep that in mind
when mixing old and new recordings.

**Dash:** vanilla pre-Hardmode has no dash accessory at Classic difficulty. The Shield of Cthulhu is Expert-only. Leave `dash = 0`
with the Journey difficulty slider at Classic. If you raise it to Expert, equip the Shield of Cthulhu.

## 4. Arena (matches `GameStateSnapshot.cs`)

One Terraria tile is 16 x 16 pixels.

| Setting | Value |
|---|---|
| Normalization | `arenaHalfWidth = 1600f` px (100 tiles), `arenaHalfHeight = 900f` px (56.25 tiles) |
| Interior size | 200 tiles wide x 112 tiles tall |
| Enclosure | Solid Wood or Stone blocks on all four sides (floor, ceiling, left wall, right wall), so the player stays inside -1.0 to 1.0 normalized coordinates |
| Platforms | 3 full-width rows of Wooden Platforms, 18 tiles apart vertically |
| Buffs | 2 to 3 Campfires and 2 to 3 Heart Lanterns, spaced evenly (permanent passive regen, no timers to expire) |
| Calibration | Stand in the exact center of the box and press **F9** (Set Arena Center) before recording or training. The Recenter item does the same |

## 5. Recording checklist (human demos)

- [ ] Check the Journey powers (frozen midnight, spawn rate, Classic difficulty, Godmode off) and the arena, then apply the **Eye of Cthulhu** loadout.
- [ ] Press **F9** at the exact center of the arena box.
- [ ] Press **P** (or click **Record** on the HUD) before summoning the Eye of Cthulhu.
- [ ] Record 15 to 30 fights (about 10 to 20 minutes total at 15 Hz, one step per 4 ticks).
- [ ] Include a mix of clean wins, fights where you take hits, and a few deaths, so the world model sees both damage rewards and danger states.
- [ ] Click **Extract** on the HUD to export the `.csv` files.

## Open points (not in the original plan)

- **Journey power names:** the power menu labels and the lowest spawn rate value are from memory. Check them in game.
- **Boss spawn:** the mod has no tool to summon the boss 45 tiles above the center yet.
