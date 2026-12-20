using System.Collections.Generic;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Optional "no enemies" switch. While <see cref="Disabled"/> is true, hostile NPCs cannot spawn and existing
	/// ones are removed, except during a boss fight: while any boss is alive nothing is removed, so the boss, all
	/// its parts and its minions stay. Town NPCs and critters are never touched.
	///
	/// Separately, and whatever the switch says: while a boss is alive, town NPC shots hit nothing, so the boss
	/// and its minions only take damage from the player.
	/// </summary>
	public class EnemyFilter : GlobalNPC
	{
		/// <summary>Flipped by the panel button. On by default (no enemies). Singleplayer only: it is not synced to a server.</summary>
		public static bool Disabled = true;

		static int checkedTick = -1;
		static bool bossAlive;

		/// <summary>True while any boss (or boss part) is alive. Looked up once per tick, not once per NPC.</summary>
		static bool BossAlive()
		{
			if ((int)Main.GameUpdateCount == checkedTick)
				return bossAlive;
			checkedTick = (int)Main.GameUpdateCount;
			bossAlive = false;
			foreach (NPC n in Main.npc) {
				if (n.active && (n.boss || NPCID.Sets.ShouldBeCountedAsBoss[n.type] || TargetPicker.IsBossPart(n))) {
					bossAlive = true;
					break;
				}
			}
			return bossAlive;
		}

		static bool ShouldRemove(NPC npc) =>
			Disabled && !npc.townNPC && !npc.friendly && npc.catchItem == 0
			&& npc.type != NPCID.TargetDummy && !IsCultistDragonPart(npc) && !BossAlive();

		/// <summary>Keep every segment's AI running so the Phantasm Dragon chain stays linked and moves together.</summary>
		static bool IsCultistDragonPart(NPC npc) =>
			npc.type == NPCID.CultistDragonHead
			|| npc.type == NPCID.CultistDragonBody1
			|| npc.type == NPCID.CultistDragonBody2
			|| npc.type == NPCID.CultistDragonBody3
			|| npc.type == NPCID.CultistDragonBody4
			|| npc.type == NPCID.CultistDragonTail;

		/// <summary>No natural spawns while disabled.</summary>
		public override void EditSpawnPool(IDictionary<int, float> pool, NPCSpawnInfo spawnInfo)
		{
			if (Disabled)
				pool.Clear();
		}

		/// <summary>
		/// The Guide's arrows and other town NPC shots (npcProj) would damage the boss and kill its minions, which
		/// changes the fight's length and the HP the recording sees. ponytail: covers shooting and magic town NPCs
		/// only; melee swingers (none in the benchmark world) hit through a different path.
		/// </summary>
		public override bool? CanBeHitByProjectile(NPC npc, Projectile projectile) =>
			projectile.npcProj && BossAlive() ? false : null;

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
