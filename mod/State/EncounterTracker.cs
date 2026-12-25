using System;
using System.Collections.Generic;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Follows the current boss fight every tick, so the encounter features are right even when nothing is being
	/// captured: which benchmark boss is alive, when the fight started, and how much of the fight's health is left.
	/// </summary>
	public class EncounterTracker : ModSystem
	{
		/// <summary>The 11 benchmark bosses in one-hot order (same IDs as the recording folders), then "none".</summary>
		public static readonly string[] BossIds = {
			"eye-of-cthulhu", "eater-of-worlds", "skeletron", "wall-of-flesh", "the-destroyer", "the-twins",
			"skeletron-prime", "plantera", "golem", "lunatic-cultist", "moon-lord", "none",
		};

		static readonly Dictionary<int, string> BossByNpc = new() {
			[NPCID.EyeofCthulhu] = "eye-of-cthulhu",
			[NPCID.EaterofWorldsHead] = "eater-of-worlds",
			[NPCID.EaterofWorldsBody] = "eater-of-worlds",
			[NPCID.EaterofWorldsTail] = "eater-of-worlds",
			[NPCID.SkeletronHead] = "skeletron",
			[NPCID.WallofFlesh] = "wall-of-flesh",
			[NPCID.TheDestroyer] = "the-destroyer",
			[NPCID.Retinazer] = "the-twins",
			[NPCID.Spazmatism] = "the-twins",
			[NPCID.SkeletronPrime] = "skeletron-prime",
			[NPCID.Plantera] = "plantera",
			[NPCID.Golem] = "golem",
			[NPCID.GolemHead] = "golem",
			[NPCID.CultistBoss] = "lunatic-cultist",
			[NPCID.MoonLordCore] = "moon-lord",
			[NPCID.MoonLordHead] = "moon-lord",
			[NPCID.MoonLordHand] = "moon-lord",
		};

		public static string Boss { get; private set; } = "none";
		public static uint StartTick { get; private set; }
		public static float HpFraction { get; private set; }

		// The largest total max HP seen this fight. Dividing by it keeps the fraction falling when a part dies
		// (one of the Twins, a Moon Lord eye) instead of jumping back up because that part left the sum.
		static int peakMaxHp;

		static readonly HashSet<int> counted = new();

		public override void PostUpdateNPCs()
		{
			string boss = CurrentBoss();

			if (boss != Boss) {
				Boss = boss;
				StartTick = Main.GameUpdateCount;
				peakMaxHp = 0;
				HpFraction = 0f;
			}
			if (boss == "none")
				return;

			// Sum each health pool once: parts that share HP (worm segments, Wall of Flesh eyes) point at one owner
			// through realLife. Only this fight's pools count, so another boss that is alive does not change it.
			counted.Clear();
			int life = 0, lifeMax = 0;
			foreach (NPC npc in Main.npc) {
				if (!npc.active || (!TargetPicker.IsBossPart(npc) && !BossByNpc.ContainsKey(npc.type)))
					continue;
				NPC owner = npc.realLife >= 0 ? Main.npc[npc.realLife] : npc;
				if (!BossByNpc.TryGetValue(owner.type, out string ownerBoss) || ownerBoss != boss || !counted.Add(owner.whoAmI))
					continue;
				life += MoonLordState.IsDestroyed(owner) ? 0 : Math.Max(0, owner.life); // the game refills destroyed Moon Lord parts
				lifeMax += owner.lifeMax;
			}
			peakMaxHp = Math.Max(peakMaxHp, lifeMax);
			HpFraction = peakMaxHp > 0 ? (float)life / peakMaxHp : 0f;
		}

		/// <summary>Stays on the current boss while any of its NPCs is alive. Otherwise takes the first one found.</summary>
		static string CurrentBoss()
		{
			string first = "none";
			foreach (NPC npc in Main.npc) {
				if (!npc.active || !BossByNpc.TryGetValue(npc.type, out string id))
					continue;
				if (id == Boss)
					return id;
				if (first == "none")
					first = id;
			}
			return first;
		}

		public override void ClearWorld()
		{
			Boss = "none";
			peakMaxHp = 0;
			HpFraction = 0f;
		}
	}
}
