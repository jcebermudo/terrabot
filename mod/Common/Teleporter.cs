using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>Moves the player so they stand on a given floor tile.</summary>
	public static class Teleporter
	{
		/// <summary>(tileX, floorY) is the tile the player ends up standing on, like an arena's spawn.</summary>
		public static void To(Player player, int tileX, int floorY)
		{
			var position = new Vector2(tileX * 16f + 8f - player.width / 2f, floorY * 16f - player.height);
			player.Teleport(position, TeleportationStyleID.DebugTeleport);
			player.velocity = Vector2.Zero;
		}
	}
}
