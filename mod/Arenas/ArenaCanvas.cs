using System;
using Terraria;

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

		/// <summary>Empties the rectangle: tiles, walls and liquid.</summary>
		public void Clear(int dx, int up, int w, int h) =>
			ForEach(dx, up, w, h, tile => {
				tile.ClearTile();
				tile.WallType = 0;
				tile.LiquidAmount = 0;
			});

		/// <summary>
		/// Places a multi-tile object (campfire, lantern...) using the same tile and style the item would.
		/// (dx, up) is the object's origin tile: bottom-middle for floor objects, top for hanging ones.
		/// </summary>
		public void PlaceItem(int itemId, int dx, int up)
		{
			var item = new Item();
			item.SetDefaults(itemId);
			WorldGen.PlaceObject(originX + dx, floorY - up, item.createTile, true, item.placeStyle);
		}

		/// <summary>Lets Terraria fix tile shapes and frames across everything drawn. Call once at the end.</summary>
		public void Finish()
		{
			if (minX <= maxX)
				WorldGen.RangeFrame(minX, minY, maxX, maxY);
		}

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
