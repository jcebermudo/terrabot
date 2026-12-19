using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Builds the arenas from the world spec (World Specs.md) around the spot the player stands on.
	/// Each recipe draws on an <see cref="ArenaCanvas"/> and returns the spawn offset from the origin.
	/// Dimensions in the spec are the inside of the room; shells are built around them.
	/// </summary>
	public static class ArenaBuilder
	{
		/// <summary>Where the player spawns, relative to the build origin (floor row).</summary>
		record Spawn(int Dx, int Up);

		/// <summary>Optional switches typed after the arena id.</summary>
		public record Options(bool Mirror, bool NoLanterns);

		static readonly Dictionary<string, Func<ArenaCanvas, Options, Spawn>> Recipes = new(StringComparer.OrdinalIgnoreCase) {
			["A"] = BuildA,
			["B"] = BuildB,
			["C"] = BuildC,
			["D"] = BuildD,
			["E"] = BuildE,
		};

		public static IEnumerable<string> Ids => Recipes.Keys.OrderBy(k => k);

		public static bool Exists(string id) => Recipes.ContainsKey(id);

		/// <summary>Builds the arena, saves it to the arena list, teleports the player to its spawn and sets it as the spawn point.</summary>
		public static void Build(Player player, string id, Options options)
		{
			int originX = (int)(player.Center.X / 16f);
			int floorY = (int)((player.position.Y + player.height) / 16f);

			var canvas = new ArenaCanvas(originX, floorY, options.Mirror);
			Spawn spawn = Recipes[id](canvas, options);
			canvas.Finish();

			// Spawn at the arena's spawn point: save it, teleport there (which also sets the player's
			// respawn point), and make it the world spawn so new characters start there too.
			int spawnX = originX + (options.Mirror ? -spawn.Dx : spawn.Dx);
			int spawnY = floorY - spawn.Up;
			ArenaSystem.Add(id.ToUpperInvariant(), spawnX, spawnY);
			ArenaSystem.TeleportTo(player, ArenaSystem.Arenas.Last());
			Main.spawnTileX = spawnX;
			Main.spawnTileY = spawnY;
		}

		// ---- A: general-purpose surface ----------------------------------------------------

		/// <summary>
		/// 400-wide open arena: flat stone floor, nothing overhead or at the sides, four wood platform
		/// layers. The floor and clear air extend 175 tiles past each side of the 400 so the Moon Lord
		/// and the Twins have room. Extras: 3 campfires on top of the highest platform, 3 heart lanterns
		/// under it (skipped with "nolanterns", for the Eye of Cthulhu), torches along floor and platforms.
		/// </summary>
		static Spawn BuildA(ArenaCanvas c, Options o)
		{
			const int arenaWidth = 400, margin = 175, airHeight = 100, floorDepth = 8;
			const int flatWidth = arenaWidth + margin * 2;
			int flatLeft = -flatWidth / 2;

			// Flatten: empty everything above the floor, then lay a solid floor.
			c.Clear(flatLeft, 1, flatWidth, airHeight);
			c.Fill(TileID.Stone, flatLeft, -(floorDepth - 1), flatWidth, floorDepth);

			int[] heights = { 6, 12, 24, 42 };
			int[] widths = { 380, 360, 340, 320 };
			PlatformsWithTorches(c, heights, widths, torchStep: 20, torchPhase: 5);
			c.TorchRow(-arenaWidth / 2, arenaWidth / 2, 1, 20, 5); // floor

			int top = heights[^1];
			PlaceHealing(c, top, new[] { -130, 0, 130 }, o);

			return new Spawn(0, 0); // center, ground level
		}

		// ---- B: underground corruption -----------------------------------------------------

		/// <summary>
		/// 140x50 room inside a thick ebonstone shell. Four platforms (width 120). Campfire and heart
		/// lantern at the center of the top platform; torches on platforms and both side walls.
		/// </summary>
		static Spawn BuildB(ArenaCanvas c, Options o)
		{
			const int width = 140, height = 50, shell = 8;
			int half = width / 2;

			// Solid shell first, then hollow out the room.
			c.Fill(TileID.Ebonstone, -half - shell, -(shell - 1), width + shell * 2, height + shell * 2);
			c.Clear(-half, 1, width, height);

			int[] heights = { 6, 12, 18, 24 };
			PlatformsWithTorches(c, heights, Same(120, heights.Length), torchStep: 20, torchPhase: 10);
			WallTorches(c, half, 1, height, step: 15, phase: 8);

			PlaceHealing(c, heights[^1], new[] { 0 }, o);
			return new Spawn(0, 0);
		}

		// ---- C: underworld runway ----------------------------------------------------------

		/// <summary>
		/// 1,500-tile ash bridge running right from the build spot (add "mirror" to run left), with
		/// 40 tiles of cleared air above (this also removes ruined houses) and lava in a basin below.
		/// Torches every 25 tiles. No campfires or lanterns.
		/// </summary>
		static Spawn BuildC(ArenaCanvas c, Options o)
		{
			const int length = 1500, clearance = 40, lavaDepth = 11;

			c.Clear(0, 1, length, clearance);
			c.Clear(0, -(lavaDepth + 1), length, lavaDepth + 2);              // rows for basin, lava and bridge
			c.Fill(TileID.Ash, 0, -(lavaDepth + 1), length, 1);                // basin floor
			c.Fill(TileID.Ash, -1, -(lavaDepth + 1), 1, lavaDepth + 2);        // end caps hold the lava in
			c.Fill(TileID.Ash, length, -(lavaDepth + 1), 1, lavaDepth + 2);
			c.Liquid(LiquidID.Lava, 0, -lavaDepth, length, lavaDepth);
			c.Fill(TileID.Ash, 0, 0, length, 1);                               // the bridge

			c.TorchRow(0, length - 1, 1, 25, 12);

			return new Spawn(30, 0); // 30 tiles from the starting end, running away from the boss
		}

		// ---- D: underground jungle ---------------------------------------------------------

		/// <summary>
		/// 120x100 room, mud shell coated in jungle grass (plain mud doesn't count for the biome).
		/// Three platforms (width 100) with a 30-tile pit below the lowest. Campfire and heart lantern
		/// at the center of the middle platform. Spawn on the lowest platform.
		/// </summary>
		static Spawn BuildD(ArenaCanvas c, Options o)
		{
			const int width = 120, height = 100, shell = 8;
			int half = width / 2;

			c.Fill(TileID.Mud, -half - shell, -(shell - 1), width + shell * 2, height + shell * 2);
			c.Clear(-half, 1, width, height);

			// Jungle grass coat on every surface facing the room.
			c.Fill(TileID.JungleGrass, -half - 1, 0, width + 2, 1);            // floor
			c.Fill(TileID.JungleGrass, -half - 1, height + 1, width + 2, 1);   // ceiling
			c.Fill(TileID.JungleGrass, -half - 1, 1, 1, height);               // left wall
			c.Fill(TileID.JungleGrass, half, 1, 1, height);                    // right wall

			int[] heights = { 30, 55, 80 };
			PlatformsWithTorches(c, heights, Same(100, heights.Length), torchStep: 20, torchPhase: 10);
			WallTorches(c, half, 1, height, step: 20, phase: 10);

			PlaceHealing(c, heights[1], new[] { 0 }, o);
			return new Spawn(0, heights[0]); // center of the lowest platform
		}

		// ---- E: jungle temple --------------------------------------------------------------

		/// <summary>
		/// 60x40 Lihzahrd brick room with Lihzahrd background walls and an altar at the center of the floor.
		/// Two platforms (width 48). Campfire and heart lantern at the center of the lower platform.
		/// Torches on platforms and the background wall. Spawn 10 tiles from the left wall.
		/// </summary>
		static Spawn BuildE(ArenaCanvas c, Options o)
		{
			const int width = 60, height = 40, shell = 4;
			int half = width / 2;

			c.Fill(TileID.LihzahrdBrick, -half - shell, -(shell - 1), width + shell * 2, height + shell * 2);
			c.Clear(-half, 1, width, height);
			c.Wall(WallID.LihzahrdBrickUnsafe, -half, 1, width, height);

			c.PlaceItem(ItemID.LihzahrdAltar, 0, 1);

			int[] heights = { 14, 26 };
			PlatformsWithTorches(c, heights, Same(48, heights.Length), torchStep: 15, torchPhase: 7);
			c.TorchRow(-half, half - 1, 20, 15, 7); // on the background wall between the platforms

			PlaceHealing(c, heights[0], new[] { 0 }, o);
			return new Spawn(-half + 10, 0);
		}

		// ---- Shared pieces -----------------------------------------------------------------

		static int[] Same(int value, int count) => Enumerable.Repeat(value, count).ToArray();

		/// <summary>Wood platform layers centered on the origin, with torches on top of each one.</summary>
		static void PlatformsWithTorches(ArenaCanvas c, int[] heights, int[] widths, int torchStep, int torchPhase)
		{
			for (int i = 0; i < heights.Length; i++) {
				int left = -widths[i] / 2;
				c.Fill(TileID.Platforms, left, heights[i], widths[i], 1);
				c.TorchRow(left, left + widths[i] - 1, heights[i] + 1, torchStep, torchPhase);
			}
		}

		/// <summary>Torches up the inside of both side walls of a room of the given half-width.</summary>
		static void WallTorches(ArenaCanvas c, int half, int fromUp, int toUp, int step, int phase)
		{
			c.TorchColumn(-half, fromUp, toUp, step, phase);
			c.TorchColumn(half - 1, fromUp, toUp, step, phase);
		}

		/// <summary>A campfire on top of the platform and a heart lantern hanging under it, at each x.</summary>
		static void PlaceHealing(ArenaCanvas c, int platformUp, int[] xs, Options o)
		{
			foreach (int x in xs) {
				c.PlaceItem(ItemID.Campfire, x, platformUp + 1);
				if (!o.NoLanterns)
					c.PlaceItem(ItemID.HeartLantern, x, platformUp - 1);
			}
		}
	}
}
