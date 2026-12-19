using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;

namespace TerrabotStateTracker
{
	/// <summary>Where the player spawns in an arena, relative to the build origin (the floor row).</summary>
	public readonly record struct ArenaSpawn(int Dx, int Up);

	/// <summary>
	/// Builds the arenas from the world spec (World Specs.md) around the spot the player stands on.
	/// Each arena is a recipe in <c>Recipes/</c> that draws on an <see cref="ArenaCanvas"/>;
	/// this class picks the recipe, runs it and registers the result.
	/// </summary>
	public static class ArenaBuilder
	{
		static readonly Dictionary<string, Func<ArenaCanvas, ArenaSpawn>> Recipes = new(StringComparer.OrdinalIgnoreCase) {
			["Surface"] = SurfaceArena.Draw,
			["Corruption"] = CorruptionArena.Draw,
			["Underworld"] = UnderworldArena.Draw,
			["Jungle"] = JungleArena.Draw,
			["Temple"] = TempleArena.Draw,
		};

		public static IEnumerable<string> Ids => Recipes.Keys.OrderBy(k => k);

		public static bool Exists(string id) => Recipes.ContainsKey(id);

		/// <summary>The arena's proper name, whatever capitalization was typed.</summary>
		public static string Canonical(string id) => Recipes.Keys.First(k => k.Equals(id, StringComparison.OrdinalIgnoreCase));

		/// <summary>Builds the arena, saves it to the arena list, teleports the player to its spawn and sets it as the spawn point.</summary>
		public static void Build(Player player, string id)
		{
			// The tile under the player's feet is the origin: the floor row of the arena.
			int originX = (int)(player.Center.X / 16f);
			int floorY = (int)((player.position.Y + player.height) / 16f);

			var canvas = new ArenaCanvas(originX, floorY);
			ArenaSpawn spawn = Recipes[id](canvas);
			canvas.Finish();

			// Spawn at the arena's spawn point: save it, teleport there (which also sets the player's
			// respawn point), and make it the world spawn so new characters start there too.
			int spawnX = originX + spawn.Dx;
			int spawnY = floorY - spawn.Up;
			ArenaSystem.Add(Canonical(id), spawnX, spawnY);
			ArenaSystem.TeleportTo(player, ArenaSystem.Arenas.Last());
			Main.spawnTileX = spawnX;
			Main.spawnTileY = spawnY;
		}
	}
}
