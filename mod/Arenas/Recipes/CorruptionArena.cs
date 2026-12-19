using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Arena B, underground corruption: 140x50 room inside a thick ebonstone shell, four platforms (width 120).
	/// Campfire and heart lantern at the center of the top platform; torches on platforms and both side walls.
	/// </summary>
	static class CorruptionArena
	{
		const int Width = 140, Height = 50, Shell = 8;

		public static ArenaSpawn Draw(ArenaCanvas c)
		{
			ArenaParts.Room(c, TileID.Ebonstone, Width, Height, Shell);

			int[] heights = { 6, 12, 18, 24 };
			ArenaParts.PlatformsWithTorches(c, heights, ArenaParts.Same(120, heights.Length), torchStep: 20, torchPhase: 10);
			ArenaParts.WallTorches(c, Width / 2, 1, Height, step: 15, phase: 8);

			ArenaParts.PlaceHealing(c, heights[^1], new[] { 0 });
			return new ArenaSpawn(0, 0);
		}
	}
}
