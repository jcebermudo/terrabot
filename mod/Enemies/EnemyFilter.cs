using System.Collections.Generic;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Optional "no enemies" switch. While <see cref="EnemiesOn"/> is false, hostile NPCs cannot spawn and existing
	/// ones are removed, except during a boss fight: while any boss is alive nothing is removed, so the boss, all
	/// its parts and its minions stay. Town NPCs and critters are never touched.
	///
	/// Separately, and whatever the switch says: while a boss is alive, town NPC shots are removed
	/// (<see cref="TownNpcShots"/>), so the boss and its minions only take damage from the player.
	/// </summary>
	public class EnemyFilter : GlobalNPC
	{
		/// <summary>Flipped by the panel's Enemies button. Off by default (no enemies). Singleplayer only: it is not synced to a server.</summary>
		public static bool EnemiesOn = false;

		static int checkedTick = -1;
		static bool bossAlive;

		/// <summary>True while any boss (or boss part) is alive. Looked up once per tick, not once per NPC.</summary>
		internal static bool BossAlive()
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
			!EnemiesOn && !npc.townNPC && !npc.friendly && npc.catchItem == 0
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
			if (!EnemiesOn)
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

	/// <summary>
	/// The Guide's arrows and other town NPC shots would damage the boss and kill its minions, which changes the
	/// fight's length and the HP the recording sees. While a boss is alive they are removed in their first update,
	/// before they can hit anything. The game sets npcProj just after creating the shot, so a spawn hook would miss it.
	/// ponytail: covers shooting and magic town NPCs only; melee swingers (none in the benchmark world) hit directly.
	/// </summary>
	public class TownNpcShots : GlobalProjectile
	{
		public override bool PreAI(Projectile projectile)
		{
			if (!projectile.npcProj || !EnemyFilter.BossAlive())
				return true;
			projectile.active = false;
			return false;
		}
	}
}
