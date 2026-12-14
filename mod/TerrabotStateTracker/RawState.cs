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
		public const int HotbarSlots = 10, BuffSlots = 22, BossSlots = 16, ThreatSlots = 16;

		static readonly string[] PlayerCols = {
			"pl_x", "pl_y", "pl_vx", "pl_vy", "pl_hp", "pl_hp_max", "pl_defense", "pl_dir",
			"pl_wing_time", "pl_wing_max", "pl_extra_jump", "pl_run_max", "pl_dash_type", "pl_life_regen", "pl_potion_delay",
		};
		static readonly string[] ItemCols = { "id", "kind", "damage", "use_time", "shoot_speed", "knockback", "heal", "stack", "selected" };
		static readonly string[] BuffCols = { "id", "time" };
		static readonly string[] BossCols = { "id", "dx", "dy", "vx", "vy", "hp", "hp_max", "damage", "ai0", "ai1", "ai2", "ai3", "immune", "visible" };
		static readonly string[] ThreatCols = { "is_proj", "id", "dx", "dy", "vx", "vy", "damage" };
		static readonly string[] Biomes = {
			"surface", "underground", "caverns", "underworld", "sky", "corrupt", "crimson", "jungle",
			"snow", "desert", "dungeon", "hallow", "beach", "graveyard",
		};

		/// <summary>Item kinds for the hotbar "kind" column.</summary>
		public const int Empty = 0, Melee = 1, Ranged = 2, Magic = 3, Summon = 4, HealPotion = 5, Other = 6;

		public static readonly string[] Names = BuildNames();

		/// <summary>Last real hotbar slot (0-9). selectedItem is 58 while an item is held on the mouse cursor.</summary>
		static int lastSlot;

		static string[] BuildNames()
		{
			var n = new List<string>(PlayerCols);
			for (int i = 0; i < HotbarSlots; i++) foreach (string c in ItemCols) n.Add($"hb{i}_{c}");
			for (int i = 0; i < BuffSlots; i++) foreach (string c in BuffCols) n.Add($"bf{i}_{c}");
			for (int i = 0; i < BossSlots; i++) foreach (string c in BossCols) n.Add($"bp{i}_{c}");
			for (int i = 0; i < ThreatSlots; i++) foreach (string c in ThreatCols) n.Add($"th{i}_{c}");
			n.Add("ctx_boss_id");
			foreach (string b in Biomes) n.Add($"ctx_{b}");
			n.Add("ctx_loadout");
			n.Add("act_quick_heal");
			n.Add("act_slot");
			return n.ToArray();
		}

		/// <summary>Appends one row of these columns (each preceded by a comma). Empty slots are all zeros.</summary>
		public static void Append(StringBuilder sb, Player p, int bossNpcIndex, bool quickHeal)
		{
			// --- Player: world pixels, real values ---
			Add(sb, p.Center.X); Add(sb, p.Center.Y); Add(sb, p.velocity.X); Add(sb, p.velocity.Y);
			Add(sb, p.statLife); Add(sb, p.statLifeMax2); Add(sb, (int)p.statDefense); Add(sb, p.direction);
			Add(sb, p.wingTime); Add(sb, p.wingTimeMax); Add(sb, p.AnyExtraJumpUsable() ? 1 : 0);
			Add(sb, p.maxRunSpeed); Add(sb, p.dashType); Add(sb, p.lifeRegen); Add(sb, p.potionDelay);

			// --- Hotbar ---
			if (p.selectedItem < HotbarSlots)
				lastSlot = p.selectedItem;
			for (int i = 0; i < HotbarSlots; i++) {
				Item it = p.inventory[i];
				if (it.IsAir) { Zeros(sb, ItemCols.Length); continue; }
				Add(sb, it.type); Add(sb, Kind(it)); Add(sb, it.damage > 0 ? p.GetWeaponDamage(it) : 0);
				Add(sb, it.useTime); Add(sb, it.shootSpeed); Add(sb, it.knockBack); Add(sb, it.healLife);
				Add(sb, it.stack); Add(sb, i == lastSlot ? 1 : 0);
			}

			// --- Buffs: the first 22 active ---
			int buffs = 0;
			for (int i = 0; i < p.buffType.Length && buffs < BuffSlots; i++) {
				if (p.buffType[i] <= 0 || p.buffTime[i] <= 0) continue;
				Add(sb, p.buffType[i]); Add(sb, p.buffTime[i]);
				buffs++;
			}
			Zeros(sb, (BuffSlots - buffs) * BuffCols.Length);

			// --- Boss parts and threats, nearest first ---
			var parts = new List<(float d, NPC n)>();
			var threats = new List<(float d, bool proj, int id, Vector2 c, Vector2 v, int dmg)>();
			for (int i = 0; i < Main.maxNPCs; i++) {
				NPC n = Main.npc[i];
				if (!n.active) continue;
				float d = Vector2.DistanceSquared(n.Center, p.Center);
				if (IsBossPart(n))
					parts.Add((d, n));
				else if (!n.friendly && n.damage > 0)
					threats.Add((d, false, n.type, n.Center, n.velocity, n.damage));
			}
			for (int i = 0; i < Main.maxProjectiles; i++) {
				Projectile pr = Main.projectile[i];
				if (pr.active && pr.hostile && pr.damage > 0)
					threats.Add((Vector2.DistanceSquared(pr.Center, p.Center), true, pr.type, pr.Center, pr.velocity, pr.damage));
			}
			parts.Sort((a, b) => a.d.CompareTo(b.d));
			threats.Sort((a, b) => a.d.CompareTo(b.d));

			for (int i = 0; i < BossSlots; i++) {
				if (i >= parts.Count) { Zeros(sb, BossCols.Length); continue; }
				NPC n = parts[i].n;
				Add(sb, n.type); Add(sb, n.Center.X - p.Center.X); Add(sb, n.Center.Y - p.Center.Y);
				Add(sb, n.velocity.X); Add(sb, n.velocity.Y); Add(sb, n.life); Add(sb, n.lifeMax); Add(sb, n.damage);
				Add(sb, n.ai[0]); Add(sb, n.ai[1]); Add(sb, n.ai[2]); Add(sb, n.ai[3]);
				Add(sb, n.dontTakeDamage ? 1 : 0);
				Add(sb, Collision.CanHitLine(p.position, p.width, p.height, n.position, n.width, n.height) ? 1 : 0);
			}
			for (int i = 0; i < ThreatSlots; i++) {
				if (i >= threats.Count) { Zeros(sb, ThreatCols.Length); continue; }
				var t = threats[i];
				Add(sb, t.proj ? 1 : 0); Add(sb, t.id); Add(sb, t.c.X - p.Center.X); Add(sb, t.c.Y - p.Center.Y);
				Add(sb, t.v.X); Add(sb, t.v.Y); Add(sb, t.dmg);
			}

			// --- Context ---
			Add(sb, bossNpcIndex >= 0 ? Main.npc[bossNpcIndex].type : 0);
			foreach (bool z in new[] {
				p.ZoneOverworldHeight, p.ZoneDirtLayerHeight, p.ZoneRockLayerHeight, p.ZoneUnderworldHeight, p.ZoneSkyHeight,
				p.ZoneCorrupt, p.ZoneCrimson, p.ZoneJungle, p.ZoneSnow, p.ZoneDesert, p.ZoneDungeon, p.ZoneHallow,
				p.ZoneBeach, p.ZoneGraveyard })
				Add(sb, z ? 1 : 0);
			sb.Append(',').Append(Loadouts.Active?.Name ?? "none");

			// --- Extra actions ---
			Add(sb, quickHeal ? 1 : 0);
			Add(sb, lastSlot);
		}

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

		static void Add(StringBuilder sb, int v) => sb.Append(',').Append(v);
		static void Add(StringBuilder sb, float v) => sb.Append(',').Append(v.ToString("0.###", CultureInfo.InvariantCulture));
		static void Zeros(StringBuilder sb, int count) { for (int i = 0; i < count; i++) sb.Append(",0"); }
	}
}
