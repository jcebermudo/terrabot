using System;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrabotStateTracker
{
	/// <summary>Searches the world for a spot to stand in a given biome, and teleports the player there.</summary>
	public static class BiomeFinder
	{
		/// <summary>Scan every 4th column. Biomes are far wider than that, and it keeps the scan fast.</summary>
		const int ColumnStep = 4;

		/// <summary>Teleports to the nearest matching spot, or tells the player none exists in this world.</summary>
		public static void TeleportTo(Player player, Biome biome)
		{
			if (!TryFind(player, biome, out int x, out int floorY)) {
				Main.NewText($"Couldn't find {biome.Name} in this world.", Color.Yellow);
				return;
			}

			Teleporter.To(player, x, floorY);
			Main.NewText($"Teleported to {biome.Name}", Color.LightGreen);
		}

		/// <summary>Finds the standable spot of this biome that is closest to the player.</summary>
		static bool TryFind(Player player, Biome biome, out int foundX, out int foundY)
		{
			int playerX = (int)(player.Center.X / 16f);
			int playerY = (int)(player.Center.Y / 16f);
			GetRows(biome.Layer, out int firstRow, out int lastRow);

			long bestDistance = long.MaxValue;
			foundX = foundY = 0;

			for (int x = 10; x < Main.maxTilesX - 10; x += ColumnStep) {
				for (int y = firstRow; y < lastRow; y++) {
					if (!CanStand(x, y) || !IsFloorOf(biome, Main.tile[x, y].TileType))
						continue;

					long dx = x - playerX, dy = y - playerY;
					long distance = dx * dx + dy * dy;
					if (distance < bestDistance) {
						bestDistance = distance;
						foundX = x;
						foundY = y;
					}
				}
			}
			return bestDistance != long.MaxValue;
		}

		/// <summary>The rows (tile y) to search for a layer.</summary>
		static void GetRows(WorldLayer layer, out int firstRow, out int lastRow)
		{
			switch (layer) {
				case WorldLayer.Surface:
					firstRow = 10;
					lastRow = (int)Main.worldSurface;
					break;
				case WorldLayer.Underworld:
					firstRow = Main.UnderworldLayer;
					lastRow = Main.maxTilesY - 10;
					break;
				default:
					firstRow = 10;
					lastRow = Main.maxTilesY - 10;
					break;
			}
		}

		static bool IsFloorOf(Biome biome, int tileType) =>
			biome.Floors.Length == 0 || Array.IndexOf(biome.Floors, tileType) >= 0;

		/// <summary>
		/// True when (x, y) is a solid floor tile with room for the player above it:
		/// two columns wide, three tiles tall, no solid tiles and no liquid.
		/// </summary>
		static bool CanStand(int x, int y)
		{
			if (!IsSolidFloor(x, y) || !IsSolidFloor(x + 1, y))
				return false;

			for (int above = 1; above <= 3; above++) {
				if (!IsFree(x, y - above) || !IsFree(x + 1, y - above))
					return false;
			}
			return true;
		}

		static bool IsSolidFloor(int x, int y)
		{
			Tile tile = Main.tile[x, y];
			return tile.HasTile && Main.tileSolid[tile.TileType] && !Main.tileSolidTop[tile.TileType];
		}

		static bool IsFree(int x, int y)
		{
			Tile tile = Main.tile[x, y];
			return !(tile.HasTile && Main.tileSolid[tile.TileType]) && tile.LiquidAmount == 0;
		}
	}
}
