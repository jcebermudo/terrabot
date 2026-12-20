using Terraria;
using Terraria.ID;
using static TerrabotStateTracker.BossDecoder;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Eater of Worlds. Rules: "Eater of Worlds" in notes/BOSS_AI.md. It has no phases and no attacks in Classic.
	/// Only the head steers, so every segment reports its own head's movement.
	/// </summary>
	public static class EaterOfWorldsState
	{
		public static (string Phase, string Attack) Decode(NPC npc)
		{
			NPC head = HeadOf(npc);
			string attack = head == null ? Unknown
				: head.localAI[0] == 1f ? "burrow_chase" // in tiles, steering toward the player
				: "airborne";                            // out of the ground, falling in an arc
			return ("none", attack);
		}

		/// <summary>A body or tail follows the segment in front of it (ai[1]). Follow that chain up to a head.</summary>
		static NPC HeadOf(NPC segment)
		{
			NPC n = segment;
			for (int i = 0; n != null && i < Main.npc.Length; i++) {
				if (n.type == NPCID.EaterofWorldsHead)
					return n;
				n = Active(n.ai[1]);
			}
			return null;
		}
	}
}
