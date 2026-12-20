using Terraria;
using Terraria.ID;
using static TerrabotStateTracker.BossDecoder;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Golem: the body, two fists, the attached head and the free head. Rules: "Golem" in notes/BOSS_AI.md.
	/// The phase is whether the attached head is alive. The parent is not in any slot, so every part reads the
	/// phase from the world.
	/// </summary>
	public static class GolemState
	{
		public static (string Phase, string Attack) Decode(NPC npc)
		{
			string phase = NPC.AnyNPCs(NPCID.GolemHead) ? "phase_1_head_attached" : "phase_2_head_free";
			string attack = npc.type switch {
				NPCID.Golem => Body(npc),
				NPCID.GolemFistLeft or NPCID.GolemFistRight => Fist(npc),
				NPCID.GolemHead => npc.ai[0] == 0f ? "head_fireball" : "head_fireball_laser", // ai[0] 1 = own life under half
				_ => "free_head_fireball_laser", // fireballs and eye beams run at the same time
			};
			return (phase, attack);
		}

		/// <summary>ai[0] is 1 in the air. On the ground ai[1] charges up, or counts -20 to -1 while it crouches.</summary>
		static string Body(NPC golem) =>
			golem.ai[0] == 1f ? "jump"
			: golem.ai[1] < 0f ? "jump_windup"
			: "idle_charge";

		static string Fist(NPC fist) => (int)fist.ai[0] switch {
			0 => "fist_return_ready",
			1 => "fist_windup",
			2 => "fist_punch",
			_ => Unknown,
		};
	}
}
