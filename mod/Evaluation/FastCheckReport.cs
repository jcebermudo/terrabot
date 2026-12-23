using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>The result of <see cref="FastCheck"/>, saved to evals/ as JSON and Markdown.</summary>
	public sealed class FastCheckReport
	{
		public sealed record Comparison(string Boss, int Seed, FastCheck.Mode Mode, int Ticks, string Outcome, string OtherOutcome,
			int? DifferentFromTick, string Difference, int? PlayerDifferentFromTick)
		{
			public bool Same => Difference == null;
		}

		readonly List<Comparison> all = new();
		readonly DateTime started = DateTime.UtcNow;
		readonly Dictionary<string, object> policy = AiPlay.PolicyInfo;

		public int Count => all.Count;
		public Comparison Last => all[^1];

		internal static string Name(FastCheck.Mode mode) => mode switch {
			FastCheck.Mode.Fast => "fast",
			FastCheck.Mode.FastAgain => "fast again",
			FastCheck.Mode.NoWaiting => "fast with a fault on purpose",
			FastCheck.Mode.Normal => "normal speed",
			_ => "normal speed again",
		};

		internal void Add(string boss, int seed, FastCheck.Mode mode, FightTrace first, FightTrace second)
		{
			var difference = FightTrace.FirstDifference(first, second);
			all.Add(new(boss, seed, mode, second.Ticks, second.Outcome, first.Outcome, difference?.Tick, difference?.What,
				FightTrace.PlayerDifference(first, second)));
		}

		/// <summary>One sentence. Passes only if every fight was compared and every comparison came out as it should.</summary>
		public string Verdict(string problem)
		{
			bool AllSame(FastCheck.Mode mode) => all.Where(c => c.Mode == mode).All(c => c.Same);
			if (!AllSame(FastCheck.Mode.FastAgain))
				return "NO RESULT: the same fight doesn't repeat exactly, even at the same speed.";
			if (!AllSame(FastCheck.Mode.Normal))
				return all.Any(c => c.Mode == FastCheck.Mode.NormalAgain && c.Same)
					? "FAILED: fast mode changed a fight that repeats exactly at normal speed."
					: "NO RESULT: a normal-speed fight differed from the fast one, and it wasn't shown to repeat at normal speed.";
			if (all.Any(c => c.Mode == FastCheck.Mode.NoWaiting && c.Same))
				return "NO RESULT: the check missed the fault made on purpose.";
			return problem != null ? "NOT COMPLETE: no problem found so far."
				: "PASSED: every fast fight was identical to the same fight at normal speed.";
		}

		/// <summary>Returns the Markdown file's path, or null if it couldn't be saved.</summary>
		public string Save(string problem)
		{
			try {
				string folder = Path.Combine(AiPlay.FindRepositoryRoot(), "evals");
				Directory.CreateDirectory(folder);
				string path = Path.Combine(folder, $"{started:yyyyMMdd'T'HHmmss'Z'}_fast-mode-check");
				File.WriteAllText(path + ".json", JsonSerializer.Serialize(new Dictionary<string, object>(policy) {
					["schema_version"] = "fast_check_v1",
					["started_utc"] = started.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
					["verdict"] = Verdict(problem),
					["incomplete_because"] = problem,
					["comparisons"] = all.Select(c => new {
						boss = c.Boss, seed = c.Seed, compared = c.Mode.ToString(), same = c.Same, ticks = c.Ticks, outcome = c.Outcome,
						other_outcome = c.OtherOutcome, different_from_tick = c.DifferentFromTick, difference = c.Difference,
						player_different_from_tick = c.PlayerDifferentFromTick,
					}),
				}, new JsonSerializerOptions { WriteIndented = true }));
				File.WriteAllText(path + ".md", Markdown(problem));
				return path + ".md";
			}
			catch (Exception error) {
				ModContent.GetInstance<TerrabotStateTracker>().Logger.Warn("Couldn't save the fast mode check", error);
				RecorderChat.Error($"Couldn't save the report: {error.Message}");
				return null;
			}
		}

		string Markdown(string problem)
		{
			var md = new StringBuilder("# Fast mode check\n\n").Append(Verdict(problem)).Append("\n\n");
			if (problem != null)
				md.Append($"Ended early: {problem}.\n\n");
			md.Append($"Model: `{policy["policy_checkpoint"]}` ({policy["policy_sha256"]}), Move Randomness {policy["policy_temperature"]:0.##}.\n\n");
			md.Append("Each fight is compared with the fast fight of the same seed (\"normal speed again\" with the first normal one). ");
			md.Append("The fault on purpose should differ. All others should be identical.\n\n");
			md.Append("| Boss | Seed | Fight | Result | Length | Compared | First difference |\n|---|---|---|---|---|---|---|\n");
			foreach (Comparison c in all)
				md.Append($"| {c.Boss} | {c.Seed} | {Name(c.Mode)} | {c.Outcome} | {c.Ticks} ticks | {(c.Same ? "identical" : "different")} | "
					+ (c.Same ? "" : $"tick {c.DifferentFromTick}: {c.Difference}. Player: {(c.PlayerDifferentFromTick is int tick ? $"from tick {tick}" : "same throughout")}") + " |\n");
			return md.ToString();
		}
	}
}
