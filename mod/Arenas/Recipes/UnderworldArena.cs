using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Arena C, underworld runway: a 1,500-tile ash bridge running right from the build spot, with
	/// 40 tiles of cleared air above (this also removes ruined houses) and lava in a basin below.
	/// Torches every 25 tiles. No campfires or lanterns.
	/// </summary>
	static class UnderworldArena
	{
		const int Length = 1500, Clearance = 40, LavaDepth = 11;

		public static ArenaSpawn Draw(ArenaCanvas c)
		{
			int basinFloor = -(LavaDepth + 1);
			int basinHeight = LavaDepth + 2; // basin floor, the lava and the bridge row

			c.Clear(0, 1, Length, Clearance);
			c.Clear(0, basinFloor, Length, basinHeight);
			c.Fill(TileID.Ash, 0, basinFloor, Length, 1);          // basin floor
			c.Fill(TileID.Ash, -1, basinFloor, 1, basinHeight);    // end caps hold the lava in
			c.Fill(TileID.Ash, Length, basinFloor, 1, basinHeight);
			c.Liquid(LiquidID.Lava, 0, -LavaDepth, Length, LavaDepth);
			c.Fill(TileID.Ash, 0, 0, Length, 1);                   // the bridge

			c.TorchRow(0, Length - 1, 1, 25, 12);

			return new ArenaSpawn(30, 0); // 30 tiles from the starting end, running away from the boss
		}
	}
}
