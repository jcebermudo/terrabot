using Terraria;
using Terraria.ID;
using static TerrabotStateTracker.BossDecoder;

namespace TerrabotStateTracker
{
	/// <summary>
	/// The Destroyer. Rules: "The Destroyer" in notes/BOSS_AI.md. It has no phases. No ai[] slot holds an attack, so the
	/// attack is the head's movement mode. Body and tail keep their head's index in ai[3].
	/// </summary>
	public static class DestroyerState
	{
		public static (string Phase, string Attack) Decode(NPC npc)
		{
			NPC head = npc.type == NPCID.TheDestroyer ? npc : Active(npc.ai[3], NPCID.TheDestroyer);
			string attack = head == null ? Unknown
				: head.localAI[0] == 1f ? "destroyer_chase" // in tiles, steering toward the player
				: "destroyer_fall";                         // out of tiles, falling in an arc
			return ("none", attack);
		}
	}
}
