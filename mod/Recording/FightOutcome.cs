using Terraria;

namespace TerrabotStateTracker
{
	/// <summary>How a recorded fight ends. The table is "End" in notes/COMBAT_CONTROLLER.md.</summary>
	public static class FightOutcome
	{
		public const string Victory = "victory";
		public const string PlayerDeath = "player_death";
		public const string BossDespawn = "boss_despawn";
		public const string Stopped = "stopped"; // recording switched off, world left, or the boss never appeared

		internal const int BossWaitTicks = 600; // give up if the boss hasn't appeared after 10 seconds
		const int KillWindowTicks = 2; // parts can vanish a tick or two after the kill (the Golem's head)

		/// <summary>True if the fight ended on its own (terminated). False if it was cut off (truncated).</summary>
		public static bool IsTerminal(string outcome) => outcome is Victory or PlayerDeath;

		/// <summary>The outcome if the fight ended on this tick, else null. Checked at the end of every update.</summary>
		public static string Check(Episode fight, Player player) => Check(fight.BossSeen, fight.StartTick, fight.Boss, player);

		/// <summary>The same rules for a fight that isn't recorded (<see cref="Evaluation"/>).</summary>
		public static string Check(bool bossSeen, uint startTick, string boss, Player player)
		{
			if (!bossSeen)
				return Main.GameUpdateCount - startTick > BossWaitTicks ? Stopped : null;

			bool bossAlive = BossKills.AnyAlive(boss);
			long sinceKill = Main.GameUpdateCount - BossKills.LastKillTick;
			bool justKilled = sinceKill >= 0 && sinceKill <= KillWindowTicks; // negative: a kill in a world loaded earlier, as the counter restarts
			if (!bossAlive && justKilled)
				return Victory; // also when the player died on the same tick: player_died in the summary says so
			if (player.dead)
				return PlayerDeath;
			if (!bossAlive)
				return BossDespawn;
			return null;
		}
	}
}
