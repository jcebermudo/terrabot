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
	/// <summary>A saved arena: a name and the tile you stand on when you spawn there.</summary>
	public class Arena
	{
		public string Name;
		public int X; // tile column
		public int Y; // tile row you stand on (the floor), y grows downward like the game
	}

	/// <summary>Holds the arena list for the current world and saves it with the world file.</summary>
	public class ArenaSystem : ModSystem
	{
		public static readonly List<Arena> Arenas = new();

		// ---- List management ----------------------------------------------------------------

		/// <summary>Saves the spot under the player's feet as an arena. Re-using a name replaces it.</summary>
		public static void Save(Player player, string name) =>
			Add(name, (int)(player.Center.X / 16f), (int)((player.position.Y + player.height) / 16f));

		/// <summary>Adds an arena at a tile position. Re-using a name replaces it.</summary>
		public static void Add(string name, int x, int y)
		{
			Remove(name);
			Arenas.Add(new Arena { Name = name, X = x, Y = y });
		}

		public static bool Remove(string name) =>
			Arenas.RemoveAll(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) > 0;

		// ---- Teleport -----------------------------------------------------------------------

		/// <summary>Moves the player to the arena's spawn point and makes it their respawn point too.</summary>
		public static void TeleportTo(Player player, Arena arena)
		{
			var position = new Vector2(arena.X * 16f + 8f - player.width / 2f, arena.Y * 16f - player.height);
			player.Teleport(position, TeleportationStyleID.DebugTeleport);
			player.velocity = Vector2.Zero;
			player.ChangeSpawn(arena.X, arena.Y);
			Main.NewText($"Teleported to arena {arena.Name}", Color.LightGreen);
		}

		// ---- Per-world save data ------------------------------------------------------------

		/// <summary>Called when a world loads or unloads, so one world's arenas never leak into another.</summary>
		public override void ClearWorld() => Arenas.Clear();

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
