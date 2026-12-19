using System.Linq;
using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>Pieces shared by several arena recipes.</summary>
	static class ArenaParts
	{
		/// <summary>An array of <c>count</c> copies of <c>value</c>, for platform layers that share one width.</summary>
		public static int[] Same(int value, int count) => Enumerable.Repeat(value, count).ToArray();

		/// <summary>
		/// A hollow room: a solid shell of <c>shellTile</c> with the inside carved out.
		/// <c>width</c> and <c>height</c> are the inside; the shell wraps floor, ceiling and both side walls.
		/// </summary>
		public static void Room(ArenaCanvas c, ushort shellTile, int width, int height, int shell)
		{
			int half = width / 2;
			c.Fill(shellTile, -half - shell, -(shell - 1), width + shell * 2, height + shell * 2);
			c.Clear(-half, 1, width, height);
		}

		/// <summary>Wood platform layers centered on the origin, with torches on top of each one.</summary>
		public static void PlatformsWithTorches(ArenaCanvas c, int[] heights, int[] widths, int torchStep, int torchPhase)
		{
			for (int i = 0; i < heights.Length; i++) {
				int left = -widths[i] / 2;
				c.Fill(TileID.Platforms, left, heights[i], widths[i], 1);
				c.TorchRow(left, left + widths[i] - 1, heights[i] + 1, torchStep, torchPhase);
			}
		}

		/// <summary>Torches up the inside of both side walls of a room of the given half-width.</summary>
		public static void WallTorches(ArenaCanvas c, int half, int fromUp, int toUp, int step, int phase)
		{
			c.TorchColumn(-half, fromUp, toUp, step, phase);
			c.TorchColumn(half - 1, fromUp, toUp, step, phase);
		}

		/// <summary>A campfire on top of the platform and a heart lantern hanging under it, at each x.</summary>
		public static void PlaceHealing(ArenaCanvas c, int platformUp, int[] xs)
		{
			foreach (int x in xs) {
				c.PlaceItem(ItemID.Campfire, x, platformUp + 1);
				c.PlaceItem(ItemID.HeartLantern, x, platformUp - 1);
			}
		}
	}
}
