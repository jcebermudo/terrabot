using System;
using Terraria;
using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Draws into the world relative to a floor tile. Coordinates are tiles:
	/// <c>dx</c> is columns right of the origin, <c>up</c> is rows above the floor row
	/// (0 = the floor row itself, 1 = the first air row, -1 = just below the floor).
	/// A rectangle's (dx, up) is its bottom-left corner and it grows right and up.
	/// </summary>
	public class ArenaCanvas
	{
		readonly int originX, floorY;
		int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;

		public ArenaCanvas(int originX, int floorY)
		{
			this.originX = originX;
			this.floorY = floorY;
		}

		/// <summary>Places a solid tile type over the rectangle, replacing whatever was there.</summary>
		public void Fill(ushort tileType, int dx, int up, int w, int h) =>
			ForEach(dx, up, w, h, tile => tile.ResetToType(tileType));

		/// <summary>Empties the rectangle: tiles, walls, liquid, wires and actuators.</summary>
		public void Clear(int dx, int up, int w, int h) =>
			ForEach(dx, up, w, h, tile => tile.ClearEverything());

		/// <summary>Sets a background wall over the rectangle (0 removes walls).</summary>
		public void Wall(ushort wallType, int dx, int up, int w, int h) =>
			ForEach(dx, up, w, h, tile => tile.WallType = wallType);

		/// <summary>Fills the rectangle with liquid (a LiquidID value). It must sit on solid tiles to stay put.</summary>
		public void Liquid(int liquidId, int dx, int up, int w, int h) =>
			ForEach(dx, up, w, h, tile => {
				tile.ClearTile();
				tile.LiquidType = liquidId;
				tile.LiquidAmount = 255;
			});

		/// <summary>Places a torch on the air tile at (dx, up). It attaches to whatever is below or beside it.</summary>
		public void PlaceTorch(int dx, int up) =>
			WorldGen.PlaceTile(WorldX(dx), floorY - up, TileID.Torches, true, false, -1, 0);

		/// <summary>Torches along a row, one every <c>step</c> columns at columns where (dx - phase) is a multiple of step.</summary>
		public void TorchRow(int fromDx, int toDx, int up, int step, int phase = 0)
		{
			for (int dx = fromDx; dx <= toDx; dx++) {
				if (((dx - phase) % step + step) % step == 0)
					PlaceTorch(dx, up);
			}
		}

		/// <summary>Torches up a column, one every <c>step</c> rows at rows where (up - phase) is a multiple of step.</summary>
		public void TorchColumn(int dx, int fromUp, int toUp, int step, int phase = 0)
		{
			for (int up = fromUp; up <= toUp; up++) {
				if (((up - phase) % step + step) % step == 0)
					PlaceTorch(dx, up);
			}
		}

		/// <summary>
		/// Places a multi-tile object (campfire, lantern...) using the tile and style the item resolves to.
		/// (dx, up) is the object's origin tile: bottom-middle for floor objects, top for hanging ones.
		/// Returns whether the object is really there afterwards.
		/// </summary>
		public bool PlaceItem(int itemId, int dx, int up)
		{
			Item item = ContentSamples.ItemsByType[itemId];
			int x = WorldX(dx), y = floorY - up;
			WorldGen.PlaceObject(x, y, item.createTile, true, item.placeStyle);
			Tile tile = Main.tile[x, y];
			return tile.HasTile && tile.TileType == item.createTile;
		}

		/// <summary>Lets Terraria fix tile shapes and frames across everything drawn. Call once at the end.</summary>
		public void Finish()
		{
			if (minX <= maxX)
				WorldGen.RangeFrame(minX, minY, maxX, maxY);
		}

		int WorldX(int dx) => originX + dx;

		void ForEach(int dx, int up, int w, int h, Action<Tile> edit)
		{
			int left = originX + dx;
			int bottom = floorY - up;   // world y grows downward
			int top = bottom - (h - 1);

			for (int x = left; x < left + w; x++) {
				for (int y = top; y <= bottom; y++) {
					if (WorldGen.InWorld(x, y, 10))
						edit(Main.tile[x, y]);
				}
			}

			minX = Math.Min(minX, left);
			maxX = Math.Max(maxX, left + w - 1);
			minY = Math.Min(minY, top);
			maxY = Math.Max(maxY, bottom);
		}
	}
}
