using Terraria;
using Terraria.ID;
using static TerrabotStateTracker.BossDecoder;

namespace TerrabotStateTracker
{
	/// <summary>Skeletron and its hands. Rules: "Skeletron" in notes/BOSS_AI.md.</summary>
	public static class SkeletronState
	{
		public static (string Phase, string Attack) Decode(NPC npc)
		{
			bool isHead = npc.type == NPCID.SkeletronHead;
			NPC head = isHead ? npc : Active(npc.ai[1], NPCID.SkeletronHead); // a hand keeps its head's index in ai[1]
			// No life-based phase in Classic. The only change is the daytime enrage, which never ends.
			string phase = head != null && (int)head.ai[1] == 2 ? "enraged" : "normal";
			return (phase, isHead ? HeadAttack(npc) : HandAttack(npc));
		}

		static string HeadAttack(NPC head) => (int)head.ai[1] switch {
			0 => "hover",
			1 => "spin",
			2 => "enraged",
			3 => "despawn",
			_ => Unknown,
		};

		/// <summary>The two idle states are named by the attack that follows them.</summary>
		static string HandAttack(NPC hand) => (int)hand.ai[2] switch {
			0 => "idle_before_slam",
			1 => "slam_windup",
			2 => "slam",
			3 => "idle_before_swipe",
			4 => "swipe_windup",
			5 => "swipe",
			_ => Unknown, // 10 and up: the head is gone and the hand is dying
		};
	}
}
