// RawState.cs: the extra "full state" CSV columns, for the next model.
//
// DemoRecorder writes these at the end of every row, after the 59 model inputs and the tile grid.
// Unlike GameStateSnapshot, nothing here is scaled: positions are world pixels, HP is real HP,
// items and buffs are their game IDs. Python (clean.py) decides how to scale them later.
// Column list: notes/DATA.md, "Full state". Names and Append() must stay in the same order.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Extra CSV columns for the next model (see notes/DATA.md, "Full state"). Raw facts, not model inputs:
	/// world pixels, real HP, item and buff IDs. clean.py decides how to scale and encode them, so that can change
	/// without re-recording. Recorded only; the live model still uses GameStateSnapshot.ToFloatArray (59 numbers).
	/// </summary>
	public static class RawState
	{
		// ── 1. Column layout ────────────────────────────────────────────────

		public const int HotbarSlots = 10, BuffSlots = 22, BossSlots = 16, ThreatSlots = 16, ShotSlots = 16;

		/// <summary>Item kinds for the hotbar "kind" column.</summary>
		public const int Empty = 0, Melee = 1, Ranged = 2, Magic = 3, Summon = 4, HealPotion = 5, Other = 6;

		static readonly string[] PlayerCols = {
			"pl_x", "pl_y", "pl_vx", "pl_vy", "pl_hp", "pl_hp_max", "pl_defense", "pl_dir",
			"pl_wing_time", "pl_wing_max", "pl_extra_jump", "pl_run_max", "pl_dash_type", "pl_life_regen", "pl_potion_delay",
		};
		static readonly string[] ItemCols = { "id", "kind", "damage", "use_time", "shoot_speed", "knockback", "heal", "stack", "selected" };
		static readonly string[] BuffCols = { "id", "time" };
		static readonly string[] BossCols = { "id", "dx", "dy", "vx", "vy", "hp", "hp_max", "damage", "ai0", "ai1", "ai2", "ai3", "immune", "visible" };
		static readonly string[] ThreatCols = { "is_proj", "id", "dx", "dy", "vx", "vy", "damage" };
		/// <summary>Your own projectiles (arrows, bullets): without them the model can't see a hit on the boss coming.</summary>
		static readonly string[] ShotCols = { "id", "dx", "dy", "vx", "vy", "damage" };
		static readonly string[] Biomes = {
			"surface", "underground", "caverns", "underworld", "sky", "corrupt", "crimson", "jungle",
			"snow", "desert", "dungeon", "hallow", "beach", "graveyard",
		};

		// Must come after the arrays above: static fields are set up in the order they're written.
		public static readonly string[] Names = BuildNames();

		static string[] BuildNames()
		{
			var names = new List<string>(PlayerCols);
			for (int i = 0; i < HotbarSlots; i++) foreach (string c in ItemCols) names.Add($"hb{i}_{c}");
			for (int i = 0; i < BuffSlots; i++) foreach (string c in BuffCols) names.Add($"bf{i}_{c}");
			for (int i = 0; i < BossSlots; i++) foreach (string c in BossCols) names.Add($"bp{i}_{c}");
			for (int i = 0; i < ThreatSlots; i++) foreach (string c in ThreatCols) names.Add($"th{i}_{c}");
			for (int i = 0; i < ShotSlots; i++) foreach (string c in ShotCols) names.Add($"sh{i}_{c}");
			names.Add("ctx_boss_id");
			foreach (string b in Biomes) names.Add($"ctx_{b}");
			names.Add("ctx_loadout");
			names.Add("act_quick_heal");
			names.Add("act_slot");
			return names.ToArray();
		}

		// ── 2. Writing one row ──────────────────────────────────────────────

		/// <summary>Last real hotbar slot (0-9). selectedItem is 58 while an item is held on the mouse cursor.</summary>
		static int lastSlot;

		/// <summary>Appends one row of these columns (each preceded by a comma). Empty slots are all zeros.</summary>
		public static void Append(StringBuilder sb, Player p, int bossNpcIndex, bool quickHeal)
		{
			AppendPlayer(sb, p);
			AppendHotbar(sb, p);
			AppendBuffs(sb, p);
			AppendBossPartsAndThreats(sb, p);
			AppendShots(sb, p);
			AppendContext(sb, p, bossNpcIndex);

			// Extra actions
			Add(sb, quickHeal ? 1 : 0);
			Add(sb, lastSlot);
		}

		static void AppendPlayer(StringBuilder sb, Player p)
		{
			Add(sb, p.Center.X); Add(sb, p.Center.Y); Add(sb, p.velocity.X); Add(sb, p.velocity.Y);
			Add(sb, p.statLife); Add(sb, p.statLifeMax2); Add(sb, (int)p.statDefense); Add(sb, p.direction);
			Add(sb, p.wingTime); Add(sb, p.wingTimeMax); Add(sb, p.AnyExtraJumpUsable() ? 1 : 0);
			Add(sb, p.maxRunSpeed); Add(sb, p.dashType); Add(sb, p.lifeRegen); Add(sb, p.potionDelay);
		}

		static void AppendHotbar(StringBuilder sb, Player p)
		{
			if (p.selectedItem < HotbarSlots)
				lastSlot = p.selectedItem;
			for (int i = 0; i < HotbarSlots; i++) {
				Item it = p.inventory[i];
				if (it.IsAir) { Zeros(sb, ItemCols.Length); continue; }
				Add(sb, it.type); Add(sb, Kind(it)); Add(sb, it.damage > 0 ? p.GetWeaponDamage(it) : 0);
				Add(sb, it.useTime); Add(sb, it.shootSpeed); Add(sb, it.knockBack); Add(sb, it.healLife);
				Add(sb, it.stack); Add(sb, i == lastSlot ? 1 : 0);
			}
		}

		/// <summary>The first 22 active buffs, then zeros.</summary>
		static void AppendBuffs(StringBuilder sb, Player p)
		{
			int written = 0;
			for (int i = 0; i < p.buffType.Length && written < BuffSlots; i++) {
				if (p.buffType[i] <= 0 || p.buffTime[i] <= 0) continue;
				Add(sb, p.buffType[i]); Add(sb, p.buffTime[i]);
				written++;
			}
			Zeros(sb, (BuffSlots - written) * BuffCols.Length);
		}

		/// <summary>Boss parts, then threats, each nearest first.</summary>
		static void AppendBossPartsAndThreats(StringBuilder sb, Player p)
		{
			var parts = new List<(float distSq, NPC npc)>();
			var threats = new List<(float distSq, bool isProj, int id, Vector2 center, Vector2 velocity, int damage)>();
			for (int i = 0; i < Main.maxNPCs; i++) {
				NPC n = Main.npc[i];
				if (!n.active) continue;
				float distSq = Vector2.DistanceSquared(n.Center, p.Center);
				if (IsBossPart(n))
					parts.Add((distSq, n));
				else if (!n.friendly && n.damage > 0)
					threats.Add((distSq, false, n.type, n.Center, n.velocity, n.damage));
			}
			for (int i = 0; i < Main.maxProjectiles; i++) {
				Projectile pr = Main.projectile[i];
				if (pr.active && pr.hostile && pr.damage > 0)
					threats.Add((Vector2.DistanceSquared(pr.Center, p.Center), true, pr.type, pr.Center, pr.velocity, pr.damage));
			}
			parts.Sort((a, b) => a.distSq.CompareTo(b.distSq));
			threats.Sort((a, b) => a.distSq.CompareTo(b.distSq));

			for (int i = 0; i < BossSlots; i++) {
				if (i >= parts.Count) { Zeros(sb, BossCols.Length); continue; }
				NPC n = parts[i].npc;
				Add(sb, n.type); Add(sb, n.Center.X - p.Center.X); Add(sb, n.Center.Y - p.Center.Y);
				Add(sb, n.velocity.X); Add(sb, n.velocity.Y); Add(sb, n.life); Add(sb, n.lifeMax); Add(sb, n.damage);
				Add(sb, n.ai[0]); Add(sb, n.ai[1]); Add(sb, n.ai[2]); Add(sb, n.ai[3]);
				Add(sb, n.dontTakeDamage ? 1 : 0);
				Add(sb, Collision.CanHitLine(p.position, p.width, p.height, n.position, n.width, n.height) ? 1 : 0);
			}
			for (int i = 0; i < ThreatSlots; i++) {
				if (i >= threats.Count) { Zeros(sb, ThreatCols.Length); continue; }
				var t = threats[i];
				Add(sb, t.isProj ? 1 : 0); Add(sb, t.id); Add(sb, t.center.X - p.Center.X); Add(sb, t.center.Y - p.Center.Y);
				Add(sb, t.velocity.X); Add(sb, t.velocity.Y); Add(sb, t.damage);
			}
		}

		/// <summary>Your own damaging projectiles, nearest first.</summary>
		static void AppendShots(StringBuilder sb, Player p)
		{
			var shots = new List<(float distSq, Projectile pr)>();
			for (int i = 0; i < Main.maxProjectiles; i++) {
				Projectile pr = Main.projectile[i];
				if (pr.active && pr.friendly && pr.owner == p.whoAmI && pr.damage > 0)
					shots.Add((Vector2.DistanceSquared(pr.Center, p.Center), pr));
			}
			shots.Sort((a, b) => a.distSq.CompareTo(b.distSq));
			for (int i = 0; i < ShotSlots; i++) {
				if (i >= shots.Count) { Zeros(sb, ShotCols.Length); continue; }
				Projectile pr = shots[i].pr;
				Add(sb, pr.type); Add(sb, pr.Center.X - p.Center.X); Add(sb, pr.Center.Y - p.Center.Y);
				Add(sb, pr.velocity.X); Add(sb, pr.velocity.Y); Add(sb, pr.damage);
			}
		}

		/// <summary>Boss type, biome flags (same order as Biomes), loadout name.</summary>
		static void AppendContext(StringBuilder sb, Player p, int bossNpcIndex)
		{
			Add(sb, bossNpcIndex >= 0 ? Main.npc[bossNpcIndex].type : 0);
			foreach (bool inZone in new[] {
				p.ZoneOverworldHeight, p.ZoneDirtLayerHeight, p.ZoneRockLayerHeight, p.ZoneUnderworldHeight, p.ZoneSkyHeight,
				p.ZoneCorrupt, p.ZoneCrimson, p.ZoneJungle, p.ZoneSnow, p.ZoneDesert, p.ZoneDungeon, p.ZoneHallow,
				p.ZoneBeach, p.ZoneGraveyard })
				Add(sb, inZone ? 1 : 0);
			sb.Append(',').Append(Loadouts.Active?.Name ?? "none");
		}

		// ── 3. Classifying NPCs and items ───────────────────────────────────

		/// <summary>The boss itself, a segment sharing its health (worm bodies), or an NPC the game counts as a boss.
		/// Eater of Worlds segments are none of these (each has its own health; the game's list only has the head),
		/// so its body and tail are named here. Skeletron's hands are separate non-boss NPCs, so they land in threats.</summary>
		static bool IsBossPart(NPC n) =>
			n.boss
			|| NPCID.Sets.ShouldBeCountedAsBoss[n.type]
			|| n.type == NPCID.EaterofWorldsBody || n.type == NPCID.EaterofWorldsTail
			|| (n.realLife >= 0 && Main.npc[n.realLife].active && Main.npc[n.realLife].boss);

		static int Kind(Item it)
		{
			if (it.healLife > 0 && it.potion) return HealPotion;
			if (it.damage <= 0) return Other;
			if (it.DamageType.CountsAsClass(DamageClass.Melee)) return Melee;
			if (it.DamageType.CountsAsClass(DamageClass.Ranged)) return Ranged;
			if (it.DamageType.CountsAsClass(DamageClass.Magic)) return Magic;
			if (it.DamageType.CountsAsClass(DamageClass.Summon)) return Summon;
			return Other;
		}

		// ── 4. Number formatting ────────────────────────────────────────────

		static void Add(StringBuilder sb, int v) => sb.Append(',').Append(v);
		// Up to 3 decimals, always with a dot (InvariantCulture), whatever the PC's language.
		static void Add(StringBuilder sb, float v) => sb.Append(',').Append(v.ToString("0.###", CultureInfo.InvariantCulture));
		static void Zeros(StringBuilder sb, int count) { for (int i = 0; i < count; i++) sb.Append(",0"); }
	}
}
