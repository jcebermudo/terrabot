using Terraria;
using static TerrabotStateTracker.Units;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Boss and encounter context. Spec: "Boss and encounter context" in notes/OBSERVATION_SPACE.md.
	/// The values come from <see cref="EncounterTracker"/>, which follows the fight every tick.
	/// </summary>
	public static class EncounterFeatures
	{
		public static Fields Read() => new() {
			{ "boss_encounter_type",      EncounterTracker.Boss },           // one of EncounterTracker.BossIds
			{ "time_since_fight_started", InFight ? FightTicks / Tps : 0f }, // seconds
			{ "encounter_hp_fraction",    EncounterTracker.HpFraction },     // 0 to 1, see EncounterTracker
			{ "has_encounter_hp",         InFight },
		};

		static bool InFight => EncounterTracker.Boss != "none";

		static uint FightTicks => Main.GameUpdateCount - EncounterTracker.StartTick;
	}
}
