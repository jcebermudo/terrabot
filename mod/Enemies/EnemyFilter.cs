using System.Collections.Generic;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Optional "no enemies" switch. While <see cref="Disabled"/> is true, hostile NPCs that are not part of a boss
	/// cannot spawn and any that exist are removed. Bosses, their body parts, town NPCs and critters are left alone.
	/// Boss minions (e.g. Servants of Cthulhu) count as non-boss and are removed too.
	/// </summary>
	public class EnemyFilter : GlobalNPC
	{
		/// <summary>Flipped by the panel button. Off by default. Singleplayer only: it is not synced to a server.</summary>
		public static bool Disabled;

		static bool ShouldRemove(NPC npc) =>
			Disabled && !npc.townNPC && !npc.friendly && npc.catchItem == 0
			&& npc.type != NPCID.TargetDummy && !AimTargeting.BelongsToBoss(npc);

		/// <summary>No natural spawns while disabled.</summary>
		public override void EditSpawnPool(IDictionary<int, float> pool, NPCSpawnInfo spawnInfo)
		{
			if (Disabled)
				pool.Clear();
		}

		/// <summary>Removes anything that got through (invasions, statues, spawns from other mods, enemies already alive).</summary>
		public override bool PreAI(NPC npc)
		{
			if (!ShouldRemove(npc))
				return true;
			npc.active = false;
			npc.netUpdate = true;
			return false;
		}
	}
}
