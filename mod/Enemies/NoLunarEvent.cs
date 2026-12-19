using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Turns off the lunar event. In vanilla, killing the Lunatic Cultist calls WorldGen.TriggerLunarApocalypse, which
	/// spawns the four Celestial Pillars; killing all four starts a countdown that summons Moon Lord. Here that call
	/// does nothing, so beating the Cultist ends the fight and nothing follows. Moon Lord is still available from the panel.
	/// </summary>
	public class NoLunarEvent : ModSystem
	{
		public override void Load() => On_WorldGen.TriggerLunarApocalypse += _ => { };

		/// <summary>Ends an event that was already running when the world was loaded (e.g. a save made before this mod change).</summary>
		public override void PostUpdateWorld()
		{
			if (!NPC.LunarApocalypseIsUp)
				return;
			NPC.LunarApocalypseIsUp = false;
			NPC.TowerActiveSolar = NPC.TowerActiveVortex = NPC.TowerActiveNebula = NPC.TowerActiveStardust = false;
			foreach (NPC npc in Main.npc)
				if (npc.active && (npc.type == NPCID.LunarTowerSolar || npc.type == NPCID.LunarTowerVortex
					|| npc.type == NPCID.LunarTowerNebula || npc.type == NPCID.LunarTowerStardust))
					npc.active = false;
		}
	}
}
