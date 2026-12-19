using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Builds the arenas from the world spec around the spot the player stands on.
	/// Each recipe draws on an <see cref="ArenaCanvas"/> and returns the spawn offset from the origin.
	/// </summary>
	public static class ArenaBuilder
	{
		/// <summary>Where the player spawns, relative to the build origin (floor row).</summary>
		record Spawn(int Dx, int Up);

		static readonly Dictionary<string, Func<ArenaCanvas, Spawn>> Recipes = new(StringComparer.OrdinalIgnoreCase) {
			["A"] = BuildA,
		};

		public static IEnumerable<string> Ids => Recipes.Keys.OrderBy(k => k);

		public static bool Exists(string id) => Recipes.ContainsKey(id);

		/// <summary>Builds the arena, saves it to the arena list and teleports the player to its spawn.</summary>
		public static void Build(Player player, string id)
		{
			int originX = (int)(player.Center.X / 16f);
			int floorY = (int)((player.position.Y + player.height) / 16f);

			var canvas = new ArenaCanvas(originX, floorY);
			Spawn spawn = Recipes[id](canvas);
			canvas.Finish();

			// Spawn at the arena's center: save it, teleport there (which also sets the player's
			// respawn point), and make it the world spawn so new characters start there too.
			int spawnX = originX + spawn.Dx, spawnY = floorY - spawn.Up;
			ArenaSystem.Add(id.ToUpperInvariant(), spawnX, spawnY);
			ArenaSystem.TeleportTo(player, ArenaSystem.Arenas.Last());
			Main.spawnTileX = spawnX;
			Main.spawnTileY = spawnY;
		}

		// ---- A: general-purpose surface ----------------------------------------------------

		/// <summary>
		/// 400-wide open arena: flat stone floor, nothing overhead or at the sides, four wood platform
		/// layers, structure only (no campfire or lantern). The floor and clear air extend 175 tiles past each side
		/// of the 400 so the Moon Lord and the Twins have room.
		/// </summary>
		static Spawn BuildA(ArenaCanvas c)
		{
			const int arenaWidth = 400, margin = 175, airHeight = 100, floorDepth = 8;
			const int flatWidth = arenaWidth + margin * 2;
			int flatLeft = -flatWidth / 2;

			// 1. Flatten: empty everything above the floor, then lay a solid floor.
			c.Clear(flatLeft, 1, flatWidth, airHeight);
			c.Fill(TileID.Stone, flatLeft, -(floorDepth - 1), flatWidth, floorDepth);

			// 2. Wood platform layers, centered. Heights are rows above the floor.
			int[] heights = { 6, 12, 24, 42 };
			int[] widths = { 380, 360, 340, 320 };
			for (int i = 0; i < heights.Length; i++)
				c.Fill(TileID.Platforms, -widths[i] / 2, heights[i], widths[i], 1);

			return new Spawn(0, 0); // center, ground level
		}
	}
}
