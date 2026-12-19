using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Arena D, underground jungle: 120x100 room, mud shell coated in jungle grass (plain mud doesn't count
	/// for the biome). Three platforms (width 100) with a 30-tile pit below the lowest.
	/// Campfire and heart lantern at the center of the middle platform. Spawn on the lowest platform.
	/// </summary>
	static class JungleArena
	{
		const int Width = 120, Height = 100, Shell = 8;

		public static ArenaSpawn Draw(ArenaCanvas c)
		{
			int half = Width / 2;

			ArenaParts.Room(c, TileID.Mud, Width, Height, Shell);

			// Jungle grass coat on every surface facing the room.
			c.Fill(TileID.JungleGrass, -half - 1, 0, Width + 2, 1);            // floor
			c.Fill(TileID.JungleGrass, -half - 1, Height + 1, Width + 2, 1);   // ceiling
			c.Fill(TileID.JungleGrass, -half - 1, 1, 1, Height);               // left wall
			c.Fill(TileID.JungleGrass, half, 1, 1, Height);                    // right wall

			int[] heights = { 30, 55, 80 };
			ArenaParts.PlatformsWithTorches(c, heights, ArenaParts.Same(100, heights.Length), torchStep: 20, torchPhase: 10);
			ArenaParts.WallTorches(c, half, 1, Height, step: 20, phase: 10);

			ArenaParts.PlaceHealing(c, heights[1], new[] { 0 });
			return new ArenaSpawn(0, heights[0]); // center of the lowest platform
		}
	}
}
