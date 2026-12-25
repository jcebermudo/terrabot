using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace TerrabotStateTracker
{
	/// <summary>Holds the arena list for the current world and saves it with the world file.</summary>
	public class ArenaSystem : ModSystem
	{
		public static readonly List<Arena> Arenas = new();

		static Arena last;

		/// <summary>The arena last teleported to or fought in, or the closest one if there was no teleport since the world loaded. Null
		/// if the world has no arenas.</summary>
		public static Arena LastArena(Player player) =>
			last ?? Arenas.MinBy(a => Vector2.DistanceSquared(player.Center, new Vector2(a.X, a.Y) * 16f));

		// ---- List management ----------------------------------------------------------------

		/// <summary>Saves the spot under the player's feet as an arena. Re-using a name replaces it.</summary>
		public static void Save(Player player, string name) =>
			Add(name, (int)(player.Center.X / 16f), (int)((player.position.Y + player.height) / 16f));

		/// <summary>Adds an arena at a tile position. Re-using a name replaces it.</summary>
		public static void Add(string name, int x, int y)
		{
			bool wasLast = IsNamed(last, name);
			Remove(name);
			var arena = new Arena { Name = name, X = x, Y = y };
			Arenas.Add(arena);
			if (wasLast)
				last = arena;
		}

		public static bool Remove(string name)
		{
			if (IsNamed(last, name))
				last = null;
			return Arenas.RemoveAll(a => IsNamed(a, name)) > 0;
		}

		static bool IsNamed(Arena arena, string name) => arena != null && arena.Name.Equals(name, StringComparison.OrdinalIgnoreCase);

		// ---- Teleport -----------------------------------------------------------------------

		/// <summary>Moves the player to the arena's spawn point and makes it their respawn point too.</summary>
		public static void TeleportTo(Player player, Arena arena)
		{
			var position = new Vector2(arena.X * 16f + 8f - player.width / 2f, arena.Y * 16f - player.height);
			player.Teleport(position, TeleportationStyleID.DebugTeleport);
			player.velocity = Vector2.Zero;
			player.ChangeSpawn(arena.X, arena.Y);
			last = arena;
			Main.NewText($"Teleported to arena {arena.Name}", Color.LightGreen);
		}

		/// <summary>The benchmark arena this boss is fought in, or null in a world without the benchmark arenas.</summary>
		internal static ArenaRecord ArenaOf(string bossName) => BenchmarkWorld.Arenas.Find(r => r.Bosses.Contains(bossName));

		/// <summary>
		/// Puts the player in the benchmark arena this boss is fought in, and makes it the arena they respawn in. A player
		/// already inside it stays where they are, unless toSpawn is on. In a world without the benchmark arenas, the player stays put and
		/// comes back to that spot after the fight.
		/// </summary>
		public static void GoToArenaOf(string bossName, Player player, bool toSpawn)
		{
			ArenaRecord record = ArenaOf(bossName);
			if (record == null) {
				last = new Arena { Name = "(start of the fight)", X = (int)(player.Center.X / 16f), Y = (int)((player.position.Y + player.height) / 16f) };
				return;
			}
			var arena = new Arena { Name = record.Label, X = record.Spawn.X, Y = record.Spawn.Y + 1 }; // Y is the floor under the feet
			Point tile = player.Center.ToTileCoordinates();
			bool inside = tile.X >= record.MinX && tile.X <= record.MaxX && tile.Y >= record.MinY && tile.Y <= record.MaxY;
			if (inside && !toSpawn)
				last = arena;
			else
				TeleportTo(player, arena);
		}

		// ---- Per-world save data ------------------------------------------------------------

		/// <summary>Called when a world loads or unloads, so one world's arenas never leak into another.</summary>
		public override void ClearWorld()
		{
			Arenas.Clear();
			last = null;
		}

		public override void SaveWorldData(TagCompound tag) =>
			tag["arenas"] = Arenas.Select(a => new TagCompound {
				["name"] = a.Name,
				["x"] = a.X,
				["y"] = a.Y,
			}).ToList();

		public override void LoadWorldData(TagCompound tag)
		{
			foreach (TagCompound t in tag.GetList<TagCompound>("arenas"))
				Arenas.Add(new Arena { Name = t.GetString("name"), X = t.GetInt("x"), Y = t.GetInt("y") });
		}
	}
}
