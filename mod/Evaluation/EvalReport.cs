using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Terraria;
using Terraria.ModLoader;
using static TerrabotStateTracker.Units;

namespace TerrabotStateTracker
{
	/// <summary>The results of one evaluation, saved to evals/ in the repo as .json. Times are game time.</summary>
	public sealed class EvalReport
	{
		public sealed class Fight
		{
			public string Outcome;
			public int Ticks, Hits, DamageTaken, OutsideTicks;
			public float LowestHp = 1f, BossHpLeft;
		}

		public readonly string Boss;
		/// <summary>How many fights this evaluation should have.</summary>
		public readonly int Planned;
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

		public EvalReport(string boss, string arena, bool fast, int planned)
		{
			Boss = boss;
			Planned = planned;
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

		/// <summary>Writes the file, replacing the one from earlier in this evaluation. Returns its path, or null
		/// (after saying why in chat) if it can't be written. problem: why it isn't complete, or null.</summary>
		public string Save(string problem)
		{
			try {
				string folder = Path.Combine(AiPlay.FindRepositoryRoot(), "evals");
				Directory.CreateDirectory(folder);
				string path = Path.Combine(folder, name + ".json");
				File.WriteAllText(path, JsonSerializer.Serialize(Json(problem), new JsonSerializerOptions { WriteIndented = true }));
				return path;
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

		// ---- The file -----------------------------------------------------------------------------------------------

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
			json["fights_planned"] = Planned;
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
	}
}
