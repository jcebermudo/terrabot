using Terraria;
using Terraria.ID;
using static TerrabotStateTracker.BossDecoder;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Lunatic Cultist and its clones. Rules: "Lunatic Cultist" in notes/BOSS_AI.md. A clone copies its parent's
	/// ai[0] and ai[1] every tick and keeps the parent's index in ai[3], so it reports what the real cultist does.
	/// </summary>
	public static class LunaticCultistState
	{
		public static (string Phase, string Attack) Decode(NPC npc)
		{
			NPC cultist = npc.type == NPCID.CultistBoss ? npc : Active(npc.ai[3], NPCID.CultistBoss);
			if (cultist == null)
				return (Unknown, Unknown);

			int state = (int)cultist.ai[0];
			// The intro and the ritual (5, or 6 after a clone is hit) override the life-based phase.
			string phase = state == -1 ? "spawn_intro"
				: state is 5 or 6 ? "ritual"
				: cultist.life <= cultist.lifeMax / 2 ? "phase_2" // longer spell sequence with Ancient Light
				: "phase_1";
			string attack = state switch {
				-1 => "spawn_intro",
				0 => "idle",
				1 => "teleport_move",
				2 => "ice_mist",
				3 => "fireballs",
				4 => "lightning_orb",
				5 => "ritual",
				6 => "ritual_failed_pause",
				7 => "ancient_light",
				8 => "ancient_doom", // Expert only
				_ => Unknown,
			};
			return (phase, attack);
		}
	}
}
