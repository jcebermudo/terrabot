using Terraria;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Stops Corruption, Crimson and Hallow from spreading, so an arena stays the same from one recorded fight to the next.
	/// The game turns WorldGen.AllowedToSpreadInfections back on at the start of every world update, so PreUpdateWorld is
	/// too early to turn it off. Wiring.UpdateMech is the first call after that reset and runs before any tile spreads.
	/// Tiles that are already corrupted stay corrupted.
	/// </summary>
	public class NoBiomeSpread : ModSystem
	{
		public override void Load() => On_Wiring.UpdateMech += orig =>
		{
			WorldGen.AllowedToSpreadInfections = false;
			orig();
		};
	}
}
