using Terraria;
using Terraria.ID;
using static TerrabotStateTracker.BossDecoder;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Plantera and its hooks and tentacles. Rules: "Plantera" in notes/BOSS_AI.md. It keeps no state in ai[] and has
	/// no discrete attacks, so the attack follows the phase. The hooks and tentacles have no attacks of their own and
	/// report Plantera's phase.
	/// </summary>
	public static class PlanteraState
	{
		public static (string Phase, string Attack) Decode(NPC npc)
		{
			// The parent is not in any slot. Plantera stores its own index in NPC.plantBoss.
			NPC plantera = npc.type == NPCID.Plantera ? npc : Active(NPC.plantBoss, NPCID.Plantera);
			if (plantera == null)
				return (Unknown, "none");

			bool secondPhase = plantera.life <= plantera.lifeMax / 2; // it never goes back
			string phase = secondPhase ? "phase_2" : "phase_1";
			// The one-tick "tentacle_spawn" step is over before this runs, so it is not decoded.
			string attack = npc.type != NPCID.Plantera ? "none" : secondPhase ? "spore_release" : "seed_volley";
			return (phase, attack);
		}
	}
}
