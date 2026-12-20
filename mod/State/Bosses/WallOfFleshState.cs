using System;
using Terraria;
using Terraria.ID;
using static TerrabotStateTracker.BossDecoder;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Wall of Flesh: the mouth, the two eyes and The Hungry. Rules: "Wall of Flesh" in notes/BOSS_AI.md.
	/// It has no phase variable. Everything changes with the mouth's life, so the phase is the life band.
	/// </summary>
	public static class WallOfFleshState
	{
		public static (string Phase, string Attack) Decode(NPC npc)
		{
			string attack = npc.type switch {
				NPCID.WallofFlesh => Mouth(npc),
				NPCID.WallofFleshEye => Eye(npc),
				_ => Hungry(npc),
			};
			return (LifeBand(), attack);
		}

		/// <summary>
		/// The mouth's life, in bands at the thresholds shared by the mouth's speed and the eyes' fire rate.
		/// The notes' 30% and 20% leech thresholds are left out.
		/// </summary>
		static string LifeBand()
		{
			NPC mouth = Active(Main.wofNPCIndex, NPCID.WallofFlesh);
			if (mouth == null)
				return Unknown;
			float life = (float)Math.Max(0, mouth.life) / Math.Max(1, mouth.lifeMax);
			return life >= 0.75f ? "life_above_75"
				: life >= 0.50f ? "life_75_50"
				: life >= 0.25f ? "life_50_25"
				: life >= 0.10f ? "life_25_10"
				: "life_below_10";
		}

		/// <summary>ai[2] is 0 while the leech timer runs and counts up the steps of a burst.</summary>
		static string Mouth(NPC mouth) => mouth.ai[2] == 0f ? "leech_cooldown" : "leech_burst";

		/// <summary>localAI[2] is 0 while the laser charges and counts up the shots of a burst.</summary>
		static string Eye(NPC eye) => eye.localAI[2] == 0f ? "laser_charge" : "laser_burst";

		/// <summary>A stun after a hit (ai[1] counts down from 10) wins over the reach cycle (ai[2] counts 0 to 200).</summary>
		static string Hungry(NPC hungry) =>
			hungry.ai[1] > 0f ? "hungry_stunned"
			: hungry.ai[2] > 100f ? "hungry_long_reach"
			: "hungry_short_reach";
	}
}
