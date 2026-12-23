using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Terraria;
using Terraria.ModLoader;
using static TerrabotStateTracker.Units;

namespace TerrabotStateTracker
{
	/// <summary>The results of one evaluation, saved to evals/ in the repo as .json (all of it) and .md (to read).
	/// Times are game time. compare_evals.py in model/ compares two of these.</summary>
	public sealed class EvalReport
	{
		public sealed class Fight
		{
			public string Outcome;
			public int Ticks, Hits, DamageTaken, OutsideTicks;
			public float LowestHp = 1f, BossHpLeft;
		}

		public readonly string Boss;
		public readonly List<Fight> Results = new();
		public int Decisions, LateMoves;
		public bool SpeedChanged;

		readonly string arena, name;
		readonly bool fast;
		readonly DateTime started = DateTime.UtcNow;
		readonly string worldId = Main.ActiveWorldFileData.UniqueId.ToString();
		readonly Dictionary<string, object> policy = AiPlay.PolicyInfo;
		long ticks;
		double realSeconds;

		public int Wins => Count(FightOutcome.Victory);
		/// <summary>Game time over real time, since the first fight started.</summary>
		public double Speed => realSeconds > 0 ? ticks / Tps / realSeconds : 1;

		public EvalReport(string boss, string arena, bool fast)
		{
			Boss = boss;
			this.arena = arena;
			this.fast = fast;
			name = $"{started:yyyyMMdd'T'HHmmss'Z'}_{boss}_{Path.GetFileNameWithoutExtension(Model)}_{(fast ? "fast" : "normal")}";
		}

		string Model => (string)policy["policy_checkpoint"];
		string SpeedMode => SpeedChanged ? "mixed" : fast ? "fast" : "normal";
		int Count(string outcome) => Results.Count(f => f.Outcome == outcome);

		public void AddTick(double seconds)
		{
			ticks++;
			realSeconds += seconds;
		}

		/// <summary>Writes both files, replacing the ones from earlier in this evaluation. Returns the .md's path, or null
		/// (after saying why in chat) if they can't be written. problem: why it isn't complete, or null.</summary>
		public string Save(string problem)
		{
			try {
				string folder = Path.Combine(AiPlay.FindRepositoryRoot(), "evals");
				Directory.CreateDirectory(folder);
				string path = Path.Combine(folder, name);
				File.WriteAllText(path + ".json", JsonSerializer.Serialize(Json(problem), new JsonSerializerOptions { WriteIndented = true }));
				File.WriteAllText(path + ".md", Markdown(problem));
				return path + ".md";
			}
			catch (Exception e) {
				RecorderChat.Error($"Couldn't save the evaluation: {e.Message}");
				return null;
			}
		}

		// ---- Numbers ------------------------------------------------------------------------------------------------

		double Minutes => Math.Max(Results.Sum(f => f.Ticks) / Tps / 60, 1e-9);
		double HitsPerMinute => Results.Sum(f => f.Hits) / Minutes;
		double DamagePerMinute => Results.Sum(f => f.DamageTaken) / Minutes;
		double AverageSeconds => Results.Average(f => f.Ticks) / Tps;
		double OutsideShare => Results.Sum(f => f.OutsideTicks) / Math.Max(1.0, Results.Sum(f => f.Ticks));
		double? BossHpLeftWhenNotWon => Results.Where(f => f.Outcome != FightOutcome.Victory).Select(f => (double?)f.BossHpLeft).Average();

		/// <summary>The 95% range the true win rate is likely in (Wilson score interval). Wide with few fights.</summary>
		(double Low, double High) WinRange()
		{
			const double z = 1.96;
			double n = Results.Count, p = Wins / n, scale = 1 + z * z / n;
			double middle = (p + z * z / (2 * n)) / scale;
			double half = z * Math.Sqrt(p * (1 - p) / n + z * z / (4 * n * n)) / scale;
			return (Math.Max(0, middle - half), Math.Min(1, middle + half));
		}

		// ---- The files ----------------------------------------------------------------------------------------------

		Dictionary<string, object> Json(string problem)
		{
			var (low, high) = WinRange();
			var json = new Dictionary<string, object> {
				["schema_version"] = "eval_v1",
				["started_utc"] = started.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
				["boss"] = Boss,
				["arena_id"] = arena,
			};
			foreach (var (key, value) in policy) // file name, SHA-256 prefix and Move Randomness
				json[key] = value;
			json["mod_version"] = ModContent.GetInstance<TerrabotStateTracker>().Version.ToString();
			json["world_id"] = worldId;
			json["enemies_on"] = EnemyFilter.EnemiesOn;
			json["speed_mode"] = SpeedMode;
			json["speed"] = Math.Round(Speed, 2);
			json["decisions"] = Decisions;
			json["late_moves"] = LateMoves; // moves that answered an older observation; should be 0
			json["fights_planned"] = Evaluation.Fights;
			json["incomplete_because"] = problem;
			json["summary"] = new Dictionary<string, object> {
				["fights"] = Results.Count,
				["wins"] = Wins,
				["deaths"] = Count(FightOutcome.PlayerDeath),
				["timeouts"] = Count(Evaluation.Timeout),
				["boss_despawns"] = Count(FightOutcome.BossDespawn),
				["win_rate"] = Math.Round((double)Wins / Results.Count, 3),
				["win_rate_95_low"] = Math.Round(low, 3),
				["win_rate_95_high"] = Math.Round(high, 3),
				["hits_per_minute"] = Math.Round(HitsPerMinute, 2),
				["damage_per_minute"] = Math.Round(DamagePerMinute, 1),
				["average_duration_sec"] = Math.Round(AverageSeconds, 1),
				["outside_arena_share"] = Math.Round(OutsideShare, 3),
				["boss_hp_left_when_not_won"] = BossHpLeftWhenNotWon is double left ? Math.Round(left, 3) : null,
			};
			json["fights"] = Results.Select((f, i) => new Dictionary<string, object> {
				["fight"] = i + 1,
				["outcome"] = f.Outcome,
				["duration_sec"] = Math.Round(f.Ticks / Tps, 2),
				["hits"] = f.Hits,
				["damage_taken"] = f.DamageTaken,
				["lowest_hp_fraction"] = Math.Round(f.LowestHp, 3),
				["boss_hp_left"] = Math.Round(f.BossHpLeft, 3),
				["outside_arena_sec"] = Math.Round(f.OutsideTicks / Tps, 2),
			}).ToList();
			return json;
		}

		string Markdown(string problem)
		{
			var (low, high) = WinRange();
			var md = new StringBuilder();
			md.AppendLine($"# {Boss}: {Wins} of {Results.Count} won").AppendLine();
			if (problem != null)
				md.AppendLine($"Not complete ({Results.Count} of {Evaluation.Fights} fights): {problem}.").AppendLine();
			if (LateMoves > 0)
				md.AppendLine($"Warning: {LateMoves} of {Decisions} moves answered an older observation. The AI may look worse than it is.").AppendLine();
			md.AppendLine("| | |").AppendLine("|---|---|");
			void Row(string label, string value) => md.AppendLine($"| {label} | {value} |");
			Row("Model", $"`{Model}` ({policy["policy_sha256"]})");
			Row("Move Randomness", $"{policy["policy_temperature"]:0.##}");
			Row("Started (UTC)", $"{started:yyyy-MM-dd HH:mm}");
			Row("Speed", $"{Speed:0.0}x ({SpeedMode})");
			Row("Win rate", $"{(double)Wins / Results.Count:P0} (likely between {low:P0} and {high:P0})");
			Row("Deaths, timeouts, boss left", $"{Count(FightOutcome.PlayerDeath)}, {Count(Evaluation.Timeout)}, {Count(FightOutcome.BossDespawn)}");
			Row("Hits per minute", $"{HitsPerMinute:0.0}");
			Row("Damage per minute", $"{DamagePerMinute:0}");
			Row("Average fight", $"{AverageSeconds:0} s");
			Row("Time outside the arena", $"{OutsideShare:P0}");
			if (BossHpLeftWhenNotWon is double left)
				Row("Boss health left when not won", $"{left:P0}");
			md.AppendLine().AppendLine("Times are game time.").AppendLine();
			md.AppendLine("| Fight | Result | Length | Hits | Damage | Lowest health | Boss health left | Outside arena |");
			md.AppendLine("|---|---|---|---|---|---|---|---|");
			for (int i = 0; i < Results.Count; i++) {
				Fight f = Results[i];
				md.AppendLine($"| {i + 1} | {f.Outcome} | {f.Ticks / Tps:0} s | {f.Hits} | {f.DamageTaken} | {f.LowestHp:P0} | {f.BossHpLeft:P0} | {f.OutsideTicks / Tps:0} s |");
			}
			return md.ToString();
		}
	}
}
