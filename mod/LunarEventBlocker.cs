using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>Stops the Cultist's death from starting the Lunar Apocalypse.</summary>
	public class LunarEventBlocker : GlobalNPC
	{
		static ulong cultistDeathTick = ulong.MaxValue;

		public override void Load()
		{
			On_WorldGen.TriggerLunarApocalypse += BlockCultistTriggeredApocalypse;
		}

		public override void Unload()
		{
			On_WorldGen.TriggerLunarApocalypse -= BlockCultistTriggeredApocalypse;
			cultistDeathTick = ulong.MaxValue;
		}

		public override bool PreKill(NPC npc)
		{
			if (npc.type == NPCID.CultistBoss && Main.netMode != NetmodeID.MultiplayerClient)
				cultistDeathTick = Main.GameUpdateCount;

			return true;
		}

		static void BlockCultistTriggeredApocalypse(On_WorldGen.orig_TriggerLunarApocalypse orig)
		{
			if (cultistDeathTick == Main.GameUpdateCount) {
				cultistDeathTick = ulong.MaxValue;
				return;
			}

			orig();
		}
	}
}
