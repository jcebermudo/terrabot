using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Arena E, jungle temple: 60x40 Lihzahrd brick room with Lihzahrd background walls and an altar at the
	/// center of the floor. Two platforms (width 48). Campfire and heart lantern at the center of the lower
	/// platform. Torches on platforms and the background wall. Spawn 10 tiles from the left wall.
	/// </summary>
	static class TempleArena
	{
		const int Width = 60, Height = 40, Shell = 4;

		public static ArenaSpawn Draw(ArenaCanvas c)
		{
			int half = Width / 2;

			ArenaParts.Room(c, TileID.LihzahrdBrick, Width, Height, Shell);
			c.Wall(WallID.LihzahrdBrickUnsafe, -half, 1, Width, Height);

			c.PlaceItem(ItemID.LihzahrdAltar, 0, 1);

			int[] heights = { 14, 26 };
			ArenaParts.PlatformsWithTorches(c, heights, ArenaParts.Same(48, heights.Length), torchStep: 15, torchPhase: 7);
			c.TorchRow(-half, half - 1, 20, 15, 7); // on the background wall between the platforms

			ArenaParts.PlaceHealing(c, heights[0], new[] { 0 });
			return new ArenaSpawn(-half + 10, 0);
		}
	}
}
