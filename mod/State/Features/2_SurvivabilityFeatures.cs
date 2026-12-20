using System;
using System.Linq;
using Terraria;
using Terraria.ID;
using static TerrabotStateTracker.Units;

namespace TerrabotStateTracker
{
	/// <summary>Survivability, buffs and debuffs. Spec: "Survivability, buffs and debuffs" in notes/OBSERVATION_SPACE.md.</summary>
	public static class SurvivabilityFeatures
	{
		public static Fields Read(Player p) => new() {
			{ "hp_fraction",             (float)p.statLife / Math.Max(1, p.statLifeMax2) }, // 0 to 1
			{ "max_hp",                  p.statLifeMax2 },                                  // HP, includes Lifeforce
			{ "defense",                 (int)p.statDefense },                              // flat defense
			{ "damage_reduction",        p.endurance },                                     // 0 to 1
			{ "has_knockback_immunity",  p.noKnockback },
			{ "immunity_time_remaining", ImmunityTicks(p) / Tps },                          // seconds of hit immunity left
			{ "healing_cooldown",        p.potionDelay / Tps },                             // seconds of Potion Sickness left
			{ "potion_healing_amount",   p.QuickHeal_GetItemToUse()?.healLife ?? 0 },       // HP healed by the potion quick-heal would drink
			{ "net_regen_rate",          p.lifeRegen / 2f },                                // HP/s; lifeRegen is in half HP per second
			{ "dot_dps",                 DamageOverTimePenalty(p) / 2f },                   // HP/s lost to debuffs, see DamageOverTime
			{ "dot_time_remaining",      DamageOverTimeTicks(p) / Tps },                    // seconds until the longest one ends
			{ "is_immobilized",          p.frozen || p.webbed || p.stoned },
			{ "is_pulled",               p.tongued },                                       // caught by the Wall of Flesh's tongue
			{ "controls_reversed",       p.confused },
			{ "lava_immunity_time",      LavaImmunitySeconds(p) },                          // seconds, see LavaImmunitySeconds
		};

		/// <summary>
		/// Damage-over-time debuffs: name, the player flag the game sets, the buff ID, and how much it lowers
		/// lifeRegen (from Player.UpdateLifeRegen). HP/s lost = penalty / 2.
		/// </summary>
		static readonly (string Name, Func<Player, bool> Active, int Buff, int Penalty)[] DamageOverTime = {
			("Poisoned",       p => p.poisoned,     BuffID.Poisoned,      4),
			("Venom",          p => p.venom,        BuffID.Venom,         30),
			("On Fire!",       p => p.onFire,       BuffID.OnFire,        8),
			("Hellfire",       p => p.onFire3,      BuffID.OnFire3,       8),
			("Frostburn",      p => p.onFrostBurn,  BuffID.Frostburn,     16),
			("Frostbite",      p => p.onFrostBurn2, BuffID.Frostburn2,    16),
			("Cursed Inferno", p => p.onFire2,      BuffID.CursedInferno, 24),
			("Burning",        p => p.burned,       BuffID.Burning,       60),
			("Suffocation",    p => p.suffocating,  BuffID.Suffocation,   40),
			("Electrified",    p => p.electrified,  BuffID.Electrified,   8),  // 40 while moving left or right, see DamageOverTimePenalty
		};

		// ---- Helpers ----------------------------------------------------------------------------------------------

		/// <summary>Hit immunity left: the longer of the general timer and the per-source cooldowns.</summary>
		static int ImmunityTicks(Player p) => Math.Max(p.immune ? p.immuneTime : 0, p.hurtCooldowns.Max());

		static int DamageOverTimePenalty(Player p)
		{
			int penalty = 0;
			foreach (var dot in DamageOverTime)
				if (dot.Active(p))
					penalty += dot.Penalty;
			if (p.electrified && (p.controlLeft || p.controlRight))
				penalty += 32;
			if (p.tongued && Main.expertMode)
				penalty += 100; // the tongue also drains 50 HP/s in Expert mode
			return penalty;
		}

		static int DamageOverTimeTicks(Player p)
		{
			int longest = 0;
			foreach (var dot in DamageOverTime)
				if (dot.Active(p))
					longest = Math.Max(longest, BuffTicks(p, dot.Buff));
			return longest;
		}

		/// <summary>Obsidian Skin's time left if active. 999 if gear gives unlimited immunity. Otherwise the Lava Charm's time left.</summary>
		static float LavaImmunitySeconds(Player p)
		{
			int obsidianSkin = BuffTicks(p, BuffID.ObsidianSkin);
			if (obsidianSkin > 0)
				return obsidianSkin / Tps;
			return p.lavaImmune ? 999f : p.lavaTime / Tps;
		}

		static int BuffTicks(Player p, int buff)
		{
			int i = p.FindBuffIndex(buff);
			return i >= 0 ? p.buffTime[i] : 0;
		}
	}
}
