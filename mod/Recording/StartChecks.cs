using System.Collections.Generic;
using System.Linq;

namespace TerrabotStateTracker
{
	/// <summary>Everything that must be true before a fight can be recorded, checked in this order.</summary>
	internal static class StartChecks
	{
		/// <summary>
		/// Chat lines saying why the fight can't be recorded, or an empty list if it can. On success, arena is the
		/// boss's benchmark arena. The boss button takes the player there after these checks pass.
		/// </summary>
		public static List<string> Problems(BossLoadouts.Preset preset, out ArenaRecord arena)
		{
			arena = null;
			if (Recorder.Recording)
				return One("Already recording a fight. Switch recording off to stop it first.");
			if (!BossKills.IsKnown(Recorder.BossId(preset)))
				return One($"No recording rules for {preset.Name}, not recording.");
			if (EpisodeFile.CheckWritable(RecorderConfig.Instance.Folder) is string error)
				return One($"Can't write to recording path: {error}. Not recording.");

			arena = ArenaSystem.ArenaOf(preset.Name);
			if (arena == null)
				return One($"This world has no benchmark arena for {preset.Name}, not recording.");

			List<string> failed = FailedArenaChecks(arena);
			if (failed.Count > 0)
				return failed.Select(f => "  " + f).Prepend($"Arena {arena.Id} failed its check, not recording:").ToList();
			return new List<string>();
		}

		/// <summary>The arena audit's failed checks (BenchmarkVerifier.RunArena).</summary>
		internal static List<string> FailedArenaChecks(ArenaRecord arena)
		{
			var audit = new BenchmarkVerifier(BenchmarkWorld.Arenas);
			audit.RunArena(arena);
			return audit.Checks.Where(c => !c.Passed)
				.Select(c => string.IsNullOrEmpty(c.Detail) ? c.Name : $"{c.Name} ({c.Detail})")
				.ToList();
		}

		static List<string> One(string line) => new() { line };
	}
}
