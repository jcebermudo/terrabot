using Terraria;
using static TerrabotStateTracker.BossDecoder;

namespace TerrabotStateTracker
{
	/// <summary>Eye of Cthulhu. Rules: "Eye of Cthulhu" in notes/BOSS_AI.md.</summary>
	public static class EyeOfCthulhuState
	{
		public static (string Phase, string Attack) Decode(NPC npc)
		{
			int phase = (int)npc.ai[0]; // 0 first form, 1 and 2 transform spin, 3 second form
			int sub = (int)npc.ai[1];   // first and second form only: 0 hover, 1 dash windup, 2 dash. 3 to 5 are Expert-only.

			string name = phase switch {
				0 => "phase_1",
				1 or 2 => "transform",
				3 => "phase_2",
				_ => Unknown,
			};
			// It flies away in daytime or when the target is dead, and its ai[] freezes.
			string attack = Flees(npc) ? "flee" : (phase, sub) switch {
				(0, 0) => "p1_hover",
				(0, 1) => "p1_dash_windup",
				(0, 2) => "p1_dash",
				(1, _) => "transform_spin_up",
				(2, _) => "transform_spin_down",
				(3, 0) => "p2_hover",
				(3, 1) => "p2_dash_windup",
				(3, 2) => "p2_dash",
				_ => Unknown,
			};
			return (name, attack);
		}
	}
}
