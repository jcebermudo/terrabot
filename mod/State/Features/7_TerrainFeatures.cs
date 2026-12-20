using Terraria;
using Terraria.ID;
using static TerrabotStateTracker.Units;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Terrain. Spec: "Spatial terrain" in notes/OBSERVATION_SPACE.md.
	/// The 33 x 33 tiles centered on the player's tile, one class ID per tile, row by row from the top-left.
	/// </summary>
	public static class TerrainFeatures
	{
		public const int Size = 33;
		const int Half = Size / 2; // 16 tiles each way from the center tile

		// Class IDs as written to the logs.
		public const byte SafeSolid = 1, Empty = 2, Platform = 3, Liquid = 4, DamagingSolid = 5, Lava = 6;

		public static byte[] Read(Player p)
		{
			var grid = new byte[Size * Size];
			int cx = (int)(p.Center.X / TileSize), cy = (int)(p.Center.Y / TileSize);
			for (int dy = -Half; dy <= Half; dy++)
				for (int dx = -Half; dx <= Half; dx++)
					grid[(dy + Half) * Size + dx + Half] = Classify(cx + dx, cy + dy);
			return grid;
		}

		/// <summary>One tile's class. Checks run in the spec's priority order and the first match wins.</summary>
		static byte Classify(int x, int y)
		{
			if (!WorldGen.InWorld(x, y))
				return SafeSolid;                                      // past the world edge: treated as a wall
			Tile tile = Main.tile[x, y];
			bool liquid = tile.LiquidAmount >= 128;                    // at least half full
			bool block = tile.HasTile && !tile.IsActuated;             // actuated blocks don't collide

			if (liquid && tile.LiquidType == LiquidID.Lava)             return Lava;          // priority 1
			if (block && Main.tileSolid[tile.TileType] && !Main.tileSolidTop[tile.TileType]
				&& Damages(tile.TileType))                              return DamagingSolid; // priority 2
			if (block && Main.tileSolid[tile.TileType]
				&& !Main.tileSolidTop[tile.TileType])                   return SafeSolid;     // priority 3
			if (block && Main.tileSolidTop[tile.TileType])              return Platform;      // priority 4
			if (liquid)                                                 return Liquid;        // priority 5: water, honey, shimmer
			return Empty;                                                                     // priority 6
		}

		static bool Damages(ushort type) =>
			TileID.Sets.TouchDamageHot[type] || TileID.Sets.TouchDamageImmediate[type] > 0 || TileID.Sets.TouchDamageBleeding[type];
	}
}
