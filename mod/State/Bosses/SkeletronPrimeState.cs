using Terraria;
using Terraria.ID;
using static TerrabotStateTracker.BossDecoder;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Skeletron Prime and its four arms. Rules: "Skeletron Prime" in notes/BOSS_AI.md. The head has no life-based
	/// phase, so the phase is the head's mode, and each arm reports it too. An arm keeps its head's index in ai[1].
	/// </summary>
	public static class SkeletronPrimeState
	{
		public static (string Phase, string Attack) Decode(NPC npc)
		{
			bool isHead = npc.type == NPCID.SkeletronPrime;
			NPC head = isHead ? npc : Active(npc.ai[1], NPCID.SkeletronPrime);
			int mode = head == null ? 0 : (int)head.ai[1]; // 0 hover, 1 spin, 2 day enrage, 3 despawn
			return (Phase(mode), isHead ? HeadAttack(mode) : ArmAttack(npc, headBusy: mode != 0));
		}

		static string Phase(int mode) => mode switch {
			2 => "day_enraged",
			3 => "despawning",
			_ => "normal",
		};

		static string HeadAttack(int mode) => mode switch {
			0 => "hover",
			1 => "spin",
			2 => "day_enrage",
			3 => "despawn",
			_ => Unknown,
		};

		/// <summary>While the head is not hovering, the arms drop their own cycle and chase or fire faster.</summary>
		static string ArmAttack(NPC arm, bool headBusy)
		{
			int state = (int)arm.ai[2];
			return arm.type switch {
				NPCID.PrimeSaw => Saw(state, headBusy),
				NPCID.PrimeVice => Vice(state, headBusy),
				NPCID.PrimeCannon => Cannon(state, headBusy),
				_ => Laser(state, headBusy),
			};
		}

		// In every arm, state 99 means "flying back to the head" and states 0 and 3 are the same hover.

		static string Saw(int state, bool headBusy) =>
			state is 0 or 3 && headBusy ? "saw_head_busy" : state switch {
				0 => "saw_hover",
				1 => "saw_rise",
				2 => "saw_dash",
				3 => "saw_hover2",
				4 => "saw_chase",
				99 => "saw_return",
				_ => Unknown,
			};

		static string Vice(int state, bool headBusy) =>
			state is 0 or 3 && headBusy ? "vice_head_busy" : state switch {
				0 => "vice_hover",
				1 => "vice_rise",
				2 => "vice_lunge_down",
				3 => "vice_hover2",
				4 => "vice_windup_side",
				5 => "vice_swipe",
				99 => "vice_return",
				_ => Unknown,
			};

		static string Cannon(int state, bool headBusy) =>
			state == 0 && headBusy ? "cannon_head_busy" : state switch {
				0 => "cannon_lob",
				1 => "cannon_aimed",
				_ => Unknown,
			};

		static string Laser(int state, bool headBusy) =>
			state == 0 && headBusy ? "laser_head_busy" : state switch {
				0 => "laser_snipe",
				1 => "laser_barrage",
				_ => Unknown,
			};
	}
}
