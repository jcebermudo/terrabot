using Terraria;
using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Turns a boss's raw ai[] numbers into names: individual_phase and attack_state in notes/OBSERVATION_SPACE.md.
	/// The game gives these numbers no labels and every boss uses them differently, so each boss has its own file in
	/// this folder. The rules in each file come from notes/BOSS_AI.md, Classic mode only. attack_state_timer is
	/// counted by <see cref="BossStateTracker"/>.
	/// </summary>
	public static class BossDecoder
	{
		/// <summary>Name for a value the notes don't cover (Expert-only states, for example).</summary>
		public const string Unknown = "unknown";

		/// <summary>Phase and attack for a boss or one of its parts, or null for any other NPC.</summary>
		public static (string Phase, string Attack)? Decode(NPC npc) => npc.type switch {
			NPCID.EyeofCthulhu
				=> EyeOfCthulhuState.Decode(npc),
			NPCID.EaterofWorldsHead or NPCID.EaterofWorldsBody or NPCID.EaterofWorldsTail
				=> EaterOfWorldsState.Decode(npc),
			NPCID.SkeletronHead or NPCID.SkeletronHand
				=> SkeletronState.Decode(npc),
			NPCID.WallofFlesh or NPCID.WallofFleshEye or NPCID.TheHungry
				=> WallOfFleshState.Decode(npc),
			NPCID.TheDestroyer or NPCID.TheDestroyerBody or NPCID.TheDestroyerTail
				=> DestroyerState.Decode(npc),
			NPCID.Retinazer or NPCID.Spazmatism
				=> TwinsState.Decode(npc),
			NPCID.SkeletronPrime or NPCID.PrimeCannon or NPCID.PrimeSaw or NPCID.PrimeVice or NPCID.PrimeLaser
				=> SkeletronPrimeState.Decode(npc),
			NPCID.Plantera or NPCID.PlanterasHook or NPCID.PlanterasTentacle
				=> PlanteraState.Decode(npc),
			NPCID.Golem or NPCID.GolemHead or NPCID.GolemFistLeft or NPCID.GolemFistRight or NPCID.GolemHeadFree
				=> GolemState.Decode(npc),
			NPCID.CultistBoss or NPCID.CultistBossClone
				=> LunaticCultistState.Decode(npc),
			NPCID.MoonLordCore or NPCID.MoonLordHand or NPCID.MoonLordHead or NPCID.MoonLordFreeEye
				=> MoonLordState.Decode(npc),
			_ => null,
		};

		// ---- Helpers used by the boss files -----------------------------------------------------------------------

		/// <summary>The NPC at this index, if it is active. Parts keep their parent's index in an ai[] slot.</summary>
		public static NPC Active(float index)
		{
			int i = (int)index;
			return i >= 0 && i < Main.npc.Length && Main.npc[i].active ? Main.npc[i] : null;
		}

		/// <summary>Like <see cref="Active(float)"/>, but only if it is this type.</summary>
		public static NPC Active(float index, int type)
		{
			NPC npc = Active(index);
			return npc != null && npc.type == type ? npc : null;
		}

		/// <summary>The Eye and the Twins fly away in daytime (never in remix worlds) or when their target is dead.</summary>
		public static bool Flees(NPC npc) =>
			Main.IsItDay() || (npc.target >= 0 && npc.target < Main.player.Length && Main.player[npc.target].dead);
	}
}
