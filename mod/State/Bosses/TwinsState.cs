using Terraria;
using Terraria.ID;
using static TerrabotStateTracker.BossDecoder;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Retinazer and Spazmatism. Rules: "The Twins" in notes/BOSS_AI.md. Each twin has its own phase, which it
	/// enters below 40% of its own life, and they use the same slot layout.
	/// </summary>
	public static class TwinsState
	{
		public static (string Phase, string Attack) Decode(NPC npc)
		{
			int phase = (int)npc.ai[0]; // 0 first phase, 1 and 2 transform spin, 3 second phase
			int sub = (int)npc.ai[1];   // first and second phase: 0 hover and shoot, 1 dash windup, 2 dash
			return (Phase(phase), Attack(npc, phase, sub));
		}

		static string Phase(int phase) => phase switch {
			0 => "phase_1",
			1 or 2 => "transform",
			3 => "phase_2",
			_ => Unknown,
		};

		static string Attack(NPC npc, int phase, int sub)
		{
			// Like the Eye, a twin flies away in daytime or when its target is dead, and its ai[] freezes.
			if (Flees(npc))
				return "flee";
			return phase switch {
				1 => "transform_spin_up",
				2 => "transform_spin_down",
				_ => npc.type == NPCID.Retinazer ? Retinazer(phase, sub) : Spazmatism(phase, sub),
			};
		}

		static string Retinazer(int phase, int sub) => (phase, sub) switch {
			(0, 0) => "ret_hover_laser",
			(0, 1) => "ret_dash_windup",
			(0, 2) => "ret_dash",
			(3, 0) => "ret_hover_deathlaser",
			(3, _) => "ret_side_rapidfire", // no second-phase dash: any other sub-state is the side rapid fire
			_ => Unknown,
		};

		static string Spazmatism(int phase, int sub) => (phase, sub) switch {
			(0, 0) => "spaz_hover_fireball",
			(3, 0) => "spaz_flamethrower",
			(0 or 3, 1) => "spaz_dash_windup",
			(0 or 3, 2) => "spaz_dash",
			_ => Unknown,
		};
	}
}
