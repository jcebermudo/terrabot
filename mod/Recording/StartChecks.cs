using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrabotStateTracker
{
	/// <summary>Everything that must be true before a fight can be recorded, checked in this order.</summary>
	internal static class StartChecks
	{
		/// <summary>
		/// Chat lines saying why the fight can't be recorded, or an empty list if it can. On success, arena is the
		/// benchmark arena the player stands in.
		/// </summary>
		public static List<string> Problems(BossLoadouts.Preset preset, Player player, out ArenaRecord arena)
		{
			arena = null;
			if (Recorder.Recording)
				return One("Already recording a fight. Switch recording off to stop it first.");
			if (!BossKills.IsKnown(Recorder.BossId(preset)))
				return One($"No recording rules for {preset.Name}, not recording.");
			if (EpisodeFile.CheckWritable(RecorderConfig.Instance.Folder) is string error)
				return One($"Can't write to recording path: {error}. Not recording.");

			arena = ArenaAt(player);
			if (arena == null)
				return One("Not in a saved arena, not recording. Teleport to an arena first.");

			List<string> failed = FailedArenaChecks(arena, preset.Name);
			if (failed.Count > 0)
				return failed.Select(f => "  " + f).Prepend($"Arena {arena.Id} failed its check, not recording:").ToList();
			return new List<string>();
		}

		/// <summary>The benchmark arena whose footprint contains the player, or null.</summary>
		static ArenaRecord ArenaAt(Player player)
		{
			Point tile = player.Center.ToTileCoordinates();
			return BenchmarkWorld.Arenas.FirstOrDefault(r => r.Footprint.Contains(tile));
		}

		/// <summary>The arena audit's failed checks (BenchmarkVerifier.RunArena), plus one if the boss isn't fought here.</summary>
		static List<string> FailedArenaChecks(ArenaRecord arena, string bossName)
		{
			var audit = new BenchmarkVerifier(BenchmarkWorld.Arenas);
			audit.RunArena(arena);
			List<string> failed = audit.Checks.Where(c => !c.Passed)
				.Select(c => string.IsNullOrEmpty(c.Detail) ? c.Name : $"{c.Name} ({c.Detail})")
				.ToList();
			if (!arena.Bosses.Contains(bossName))
				failed.Add($"{bossName} is not fought here. This arena is for: {string.Join(", ", arena.Bosses)}");
			return failed;
		}

		static List<string> One(string line) => new() { line };
	}
}
