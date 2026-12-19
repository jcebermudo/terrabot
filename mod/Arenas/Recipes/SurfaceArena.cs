using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Arena A, general-purpose surface: 400-wide open arena with a flat stone floor, nothing overhead
	/// or at the sides, and four wood platform layers. The floor and clear air extend 175 tiles past each
	/// side of the 400 so the Moon Lord and the Twins have room.
	/// Extras: 3 campfires on top of the highest platform, 3 heart lanterns under it, torches along floor and platforms.
	/// </summary>
	static class SurfaceArena
	{
		const int ArenaWidth = 400, Margin = 175, AirHeight = 100, FloorDepth = 8;
		const int FlatWidth = ArenaWidth + Margin * 2;

		public static ArenaSpawn Draw(ArenaCanvas c)
		{
			int flatLeft = -FlatWidth / 2;

			// Flatten: empty everything above the floor, then lay a solid floor.
			c.Clear(flatLeft, 1, FlatWidth, AirHeight);
			c.Fill(TileID.Stone, flatLeft, -(FloorDepth - 1), FlatWidth, FloorDepth);

			int[] heights = { 6, 12, 24, 42 };
			int[] widths = { 380, 360, 340, 320 };
			ArenaParts.PlatformsWithTorches(c, heights, widths, torchStep: 20, torchPhase: 5);
			c.TorchRow(-ArenaWidth / 2, ArenaWidth / 2, 1, 20, 5); // floor

			ArenaParts.PlaceHealing(c, heights[^1], new[] { -130, 0, 130 });

			return new ArenaSpawn(0, 0); // center, ground level
		}
	}
}
