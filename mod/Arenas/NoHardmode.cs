using Terraria;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Killing the Wall of Flesh doesn't change the world: no Hardmode, and no box of bricks where it died, which would make
	/// its arena fail the check before the next fight. A world that is already in Hardmode stays in it.
	/// </summary>
	public class NoHardmode : ModSystem
	{
		public override void Load()
		{
			On_WorldGen.StartHardmode += _ => { };
			On_NPC.CreateBrickBoxForWallOfFlesh += (_, _) => { };
		}
	}
}
