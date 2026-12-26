using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Which NPCs must die for each boss fight to count as won, and when one of them was last killed. Kept apart from
	/// <see cref="EncounterTracker"/>, which also counts parts that don't need to die (the Golem's head).
	/// </summary>
	public class BossKills : GlobalNPC
	{
		static readonly Dictionary<string, int[]> MustDie = new() {
			["eye-of-cthulhu"]  = new int[] { NPCID.EyeofCthulhu },
			["eater-of-worlds"] = new int[] { NPCID.EaterofWorldsHead, NPCID.EaterofWorldsBody, NPCID.EaterofWorldsTail }, // every segment
			["skeletron"]       = new int[] { NPCID.SkeletronHead },
			["wall-of-flesh"]   = new int[] { NPCID.WallofFlesh },
			["the-destroyer"]   = new int[] { NPCID.TheDestroyer }, // the segments share its life and die with it
			["the-twins"]       = new int[] { NPCID.Retinazer, NPCID.Spazmatism },
			["skeletron-prime"] = new int[] { NPCID.SkeletronPrime },
			["plantera"]        = new int[] { NPCID.Plantera },
			["golem"]           = new int[] { NPCID.Golem },
			["lunatic-cultist"] = new int[] { NPCID.CultistBoss },
			["moon-lord"]       = new int[] { NPCID.MoonLordCore },
		};

		/// <summary>The game tick when an NPC from any boss's list was last killed (not despawned).</summary>
		public static long LastKillTick { get; internal set; } = Never;
		internal const long Never = -1000;

		public static bool IsKnown(string boss) => MustDie.ContainsKey(boss);

		/// <summary>Whether any NPC that must die for this boss is still active.</summary>
		public static bool AnyAlive(string boss) =>
			Main.npc.Any(npc => npc.active && MustDie[boss].Contains(npc.type));

		/// <summary>Runs only for real kills. An NPC that despawns (flies away at dawn) never gets here.</summary>
		public override void OnKill(NPC npc)
		{
			if (MustDie.Values.Any(types => types.Contains(npc.type)))
				LastKillTick = Main.GameUpdateCount;
		}
	}
}
