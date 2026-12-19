# World and arena specs

This file describes the benchmark world the project generates, and the five boss arenas inside it. Every number below comes from the generated world and its `world_verify.json` (seed `terrabot_v1_seed001`, 115 checks passed, both after generation and after a reload).

To regenerate it:

```sh
python3 scripts/generate_benchmark_world.py --seed terrabot_v1_seed001 --difficulty 0 --world-name terrabot_v1_seed001_classic --out-dir worlds/classic
```

## Reading coordinates

- `x` grows to the right. `y` grows downward, so a bigger y is deeper.
- The world is 4200 tiles wide (x 0 to 4199) and 1200 tiles tall (y 0 to 1199).
- A floor row is the row of solid tiles you stand on. The player's feet are in the row above it.
- A spawn tile is the bottom-left tile of the player's 2 by 3 hitbox. The floor is the row just below it (spawn y + 1).
- A platform "height" is how many rows it sits above the floor row. A platform at height 6 on floor row 206 is at y = 200.

## The world

| Setting | Value |
|---|---|
| Size | Small, 4200 by 1200 tiles |
| Seed | `terrabot_v1_seed001` |
| Difficulty | Classic (game mode 0). Journey is available with `--difficulty 3` |
| Evil biome | Corruption, forced by the mod. The world has 58,278 corrupt tiles and no Crimson |
| World spawn | Arena A's spawn, x 2100, floor row 206 |
| Surface line | y 337 (`worldSurface`). Everything above it counts as surface |
| Rock layer | y 469 (`rockLayer`). The Cavern layer starts here |
| Underworld | y 1000 and below (`maxTilesY - 200`) |

The mod builds the arenas after every normal world generation step, so nothing in the normal terrain can overwrite them. Each arena is also kept at least 100 tiles from the left and right world edges.

### Where the arenas sit

```
x:     0        900              2100            3300         4199
       |         |                |               |             |
y 206  |         |            [ A Surface ]        |             |    surface
y 337  |---------|----------------|---------------|-------------|    worldSurface
y 469  |---------|----------------|---------------|-------------|    rockLayer
y 659  |    [ B Corruption ]  [ D Jungle ]    [ E Temple ]       |    Cavern layer
y 1000 |---------|----------------|---------------|-------------|    Underworld starts
y 1090 |         |                |   [ C Underworld runway ]   |    x 2400 to 3899
```

The three cavern arenas are at least 1,200 tiles apart, so the biome scan box around the player (170 by 125 tiles) never reaches a neighboring arena. Arena C is in the right half of the world on purpose: when the player is on the right half, the Wall of Flesh spawns on the right and moves left.

## Summary

| | A Surface | B Corruption | C Underworld | D Jungle | E Temple |
|---|---|---|---|---|---|
| Target boss | Eye of Cthulhu, Skeletron, The Destroyer, The Twins, Skeletron Prime, Lunatic Cultist, Moon Lord | Eater of Worlds | Wall of Flesh | Plantera | Golem |
| Layer | Surface | Cavern | Underworld | Cavern | Cavern |
| Interior | 400 by 100 | 140 by 50 | 1,500 by 40 | 120 by 100 | 60 by 40 |
| Interior x | 1900 to 2299 | 830 to 969 | 2400 to 3899 | 2040 to 2159 | 3270 to 3329 |
| Interior y | 106 to 205 | 609 to 658 | 1050 to 1089 | 559 to 658 | 619 to 658 |
| Floor row | 206 | 659 | 1090 (the bridge) | 659 | 659 |
| Spawn tile | (2100, 205) | (900, 658) | (3869, 1089) | (2100, 628) | (3280, 658) |
| Platforms | 4 | 4 | 0 | 3 | 2 |
| Campfires | 3 | 1 | 0 | 1 | 1 |
| Heart lanterns | 3 | 1 | 0 | 1 | 1 |
| Boss movement | any | any | left | any | any |

Interior bounds are the empty air inside each arena, both ends included.

## Arena A: Surface

General purpose arena for the seven bosses that fight in the open.

- **Core:** 400 wide and 100 tall, open on the sides and above.
- **Flanks:** the ground is flattened and cleared for 175 more tiles on each side (750 wide in total, x 1725 to 2474). Fast bosses such as Moon Lord and the Twins can leave the core without hitting uneven terrain.
- **Floor:** flat stone, 8 tiles deep. If the original terrain dipped below it, the gap is filled with stone down to solid ground.
- **Platforms** (wood, centered on x 2100):

| Height | y | Width | x range |
|---|---|---|---|
| 6 | 200 | 380 | 1910 to 2289 |
| 12 | 194 | 360 | 1920 to 2279 |
| 24 | 182 | 340 | 1930 to 2269 |
| 42 | 164 | 320 | 1940 to 2259 |

- **Campfires:** three, on the top platform, at x 1970, 2100 and 2230 (y 163).
- **Heart lanterns:** three, hanging under the top platform at the same x values (y 165).
- To decide: the original spec turned the heart lanterns off for Eye of Cthulhu. The world has them, and they raise `net_regen_rate` in that fight.
- **Torches:** every 20 tiles along the floor and each platform.
- **Spawn:** the center, on the floor.

The surface height changes with the seed (the floor is row 206 for this seed, 226 for `terrabot_v1_seed002`). The arena is built on whatever the surface is at the center of the world.

## Arena B: Corruption

For Eater of Worlds. A closed room deep in the Cavern layer.

- **Interior:** 140 wide and 50 tall.
- **Shell:** 20 tiles of Ebonstone on every side, with a 4 tile gray brick border around the outside. Gray brick cannot be corrupted, so Corruption cannot spread out of the pocket after Hardmode starts.
- **Overall footprint:** x 806 to 993, y 585 to 682.
- **Platforms** (wood, 120 wide, x 840 to 959, so 10 tile drop shafts remain on both sides):

| Height | y |
|---|---|
| 6 | 653 |
| 12 | 647 |
| 18 | 641 |
| 24 | 635 |

- **Campfire:** x 900, y 634, on the top platform.
- **Heart lantern:** x 900, y 636, hanging under the top platform.
- **Torches:** every 20 tiles on the platforms, and every 15 tiles up both side walls.
- **No sunflowers anywhere nearby.** Sunflowers lower the Corruption score.
- **Biome count:** Corruption tiles within the biome scan box are at least 5,218 at all five sample points (the center and the four inner corners, inset by 5). The game needs 300.
- **Spawn:** the center, on the floor.

## Arena C: Underworld runway

For the Wall of Flesh. A long straight bridge to run along.

- **Bridge:** 1,500 tiles of ash, one tile thick, no gaps and no raised parts. It runs from x 2400 to 3899 at y 1090.
- **Overhead:** 40 rows of clear air above the bridge (y 1050 to 1089), plus 30 more tiles of clear air past each end. This also removes any ruined houses and furniture.
- **Underneath:** 4 rows of air (y 1091 to 1094), then a lava pool 14 rows deep (y 1095 to 1108), then an ash floor at y 1109. Ash caps at both ends keep the lava in.
- **Overall footprint:** x 2369 to 3930, y 1050 to 1109.
- **Torches:** every 25 tiles along the bridge (60 in total). There are no campfires or heart lanterns.
- **Spawn:** x 3869, standing on the bridge, 30 tiles from the right (starting) end. The wall moves left, toward x 2400.

## Arena D: Jungle

For Plantera. A closed room inside a jungle shell.

- **Interior:** 120 wide and 100 tall.
- **Shell:** 20 tiles of mud, with a 4 tile gray brick border.
- **Overall footprint:** x 2016 to 2183, y 535 to 682.
- **Jungle coat:** plain mud does not count as jungle, so the whole inner surface (floor, ceiling and both walls) is covered in jungle grass. In addition, three strips of jungle grass are buried inside the mud on every side, at depths 6, 12 and 18 tiles from the inner surface. Players cannot reach them. They keep the jungle tile count high everywhere in the room.
- **Platforms** (wood, 100 wide, x 2050 to 2149, so 10 tile drop shafts remain on both sides):

| Height | y |
|---|---|
| 30 | 629 |
| 55 | 604 |
| 80 | 579 |

The 30 tiles under the lowest platform are an open pit.

- **Campfire:** x 2100, y 603, on the middle platform.
- **Heart lantern:** x 2100, y 605, hanging under the middle platform.
- **Torches:** every 20 tiles on the platforms and up both side walls.
- **Biome count:** jungle tiles within the scan box are at least 748 at all five sample points. The game needs 140.
- **Spawn:** the center of the lowest platform (y 628).

## Arena E: Temple

For Golem. A small Lihzahrd room.

- **Interior:** 60 wide and 40 tall.
- **Shell:** 15 tiles of Lihzahrd brick on every side.
- **Overall footprint:** x 3255 to 3344, y 604 to 673.
- **Background:** every interior tile has the natural (unsafe) Lihzahrd wall, which is the type the real temple uses.
- **Altar:** the Lihzahrd altar at the center of the floor, x 3300, y 658.
- **Platforms** (wood, 48 wide, x 3276 to 3323, so 6 tile drop shafts remain on both sides):

| Height | y |
|---|---|
| 14 | 645 |
| 26 | 633 |

- **Campfire:** x 3300, y 644, on the lower platform, above the altar.
- **Heart lantern:** x 3300, y 646, hanging under the lower platform.
- **Torches:** every 15 tiles on the platforms and along the background wall.
- **Biome count:** Lihzahrd bricks within the scan box number 3,900 at every sample point. The game needs 140.
- **Spawn:** x 3280, 10 tiles from the left inner wall, on the floor.

## What was checked

The audit in `world_verify.json` runs 115 checks. It passes on the fresh world and again on the world loaded back from disk. In short, for every arena it checks:

- The spawn hitbox is empty, with solid ground or a platform under the feet.
- The interior has no solid blocks and no liquid, apart from the platforms.
- There are no wires, actuators, traps, sunflowers, slopes or half blocks in anything the build wrote.
- Each platform has the exact height and width and does not extend a tile further.
- Every campfire, heart lantern and the altar is at its listed coordinates.
- Each arena is at least 100 tiles from the world edges, in the right layer, and clear of the others.

Arena specific checks cover the flat floor and flanks (A), the Corruption count and no sunflowers (B), the bridge, overhead air, lava and right half position (C), the jungle count (D), and the walls, altar and Lihzahrd count (E).

Heart lanterns hung directly under a platform on the first try, so the fallback (swapping one platform tile for a wood block) never ran.

## Files

- `worlds/classic/` holds the generated world and results. It is git-ignored, so run the script to recreate it.
- `arenas_manifest.json` in that folder lists the coordinates above in a form other tools can read. Its `arena_id` is the letter A to E.
- `artifacts/arena_*.txt` are text maps of each arena.
- On the panel, the generated arenas appear as Surface, Corruption, Underworld, Jungle and Temple.
- The code is in `mod/Benchmark/`. The full build rules are in `BenchmarkArenas.cs`.
