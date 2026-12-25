using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using static TerrabotStateTracker.MoveActions;
using static TerrabotStateTracker.Units;

namespace TerrabotStateTracker
{
	/// <summary>
	/// One fight being recorded: its file and the steps written so far. <see cref="Recorder"/> decides when it starts
	/// and ends. The line formats are in "Raw format" in notes/DATA_PIPELINE.md.
	/// </summary>
	public sealed class Episode
	{
		const int FlushEverySteps = 100; // about 5 seconds, so a crash loses little

		public string Id { get; }
		public string Boss { get; }
		public uint StartTick { get; } = Main.GameUpdateCount;
		public bool BossSeen { get; set; }
		public int Steps { get; private set; }
		public float DurationSec => (Main.GameUpdateCount - StartTick) / Tps;

		readonly EpisodeFile file;
		readonly HashSet<string> weapons = new();
		int timingErrors;
		long lastStepTick = -1;

		// s_t, captured at the end of an update and waiting for a_t at the start of the next one.
		Dictionary<string, object> observation;
		uint observationTick;

		// The newest step is written one decision late, so the last one can still be marked terminated or truncated.
		Dictionary<string, object> heldStep;

		/// <summary>Opens the file and writes episode_meta. Throws if the file can't be created.</summary>
		public Episode(string boss, ArenaRecord arena)
		{
			RecorderConfig config = RecorderConfig.Instance;
			Boss = boss;
			Id = NewId(boss, config.SafePlayerId);
			file = new EpisodeFile(config.Folder, boss, Id);
			file.WriteLine(Meta(Id, boss, arena));
			file.Flush();
		}

		// ---- During the fight -------------------------------------------------------------------------------------

		/// <summary>
		/// Remembers each damaging item used, so a fight won with the backup Zenith can be filtered out. Saved by
		/// internal name ("Zenith", "GoldBow"), which unlike the display name is the same in every game language.
		/// </summary>
		public void TrackWeapon(Player player)
		{
			if (player.itemAnimation > 0 && player.HeldItem.damage > 0)
				weapons.Add(ItemID.Search.GetName(player.HeldItem.type));
		}

		/// <summary>Saves s_t. It is written once its action arrives in <see cref="AddStep"/>.</summary>
		public void Capture(Player player)
		{
			observation = Observation.Read(player);
			observationTick = Main.GameUpdateCount;
		}

		/// <summary>Pairs the waiting s_t with a_t into one step. Skipped unless s_t was captured for this exact tick.</summary>
		public void AddStep(int action, string source, long fromTick = -1, int agentAction = -1)
		{
			if (observation == null || observationTick != Main.GameUpdateCount)
				return;

			CheckSpacing(observationTick);
			WriteHeldStep();
			heldStep = Step(observationTick, observation, action, source);
			if (source == "agent")
				heldStep["action_from_tick"] = fromTick; // the observation the policy answered; -1: idle fallback
			if (agentAction >= 0)
				heldStep["agent_action"] = agentAction; // takeover: the move the policy wanted instead
			lastStepTick = observationTick;
			observation = null;

			Steps++;
			if (Steps % FlushEverySteps == 0)
				file.Flush();
		}

		/// <summary>Steps must be exactly 3 ticks apart. Says so once in chat, and counts every slip for the summary.</summary>
		void CheckSpacing(uint tick)
		{
			if (lastStepTick < 0 || tick - lastStepTick == DecisionTicks)
				return;
			timingErrors++;
			if (timingErrors == 1)
				RecorderChat.Warn($"Recording: step timing slipped at tick {tick} (gap of {tick - lastStepTick})");
		}

		void WriteHeldStep()
		{
			if (heldStep != null)
				file.WriteLine(heldStep);
			heldStep = null;
		}

		// ---- End --------------------------------------------------------------------------------------------------

		/// <summary>
		/// Marks the last step, writes episode_summary and gives the file its final name. Returns that name, or null
		/// (after deleting the file) if no step was written.
		/// </summary>
		public string Finish(string outcome, bool playerDied)
		{
			if (heldStep != null) {
				bool terminated = FightOutcome.IsTerminal(outcome);
				heldStep["terminated"] = terminated;
				heldStep["truncated"] = !terminated;
				WriteHeldStep();
			}
			if (Steps == 0) {
				file.Delete();
				return null;
			}
			file.WriteLine(Summary(outcome, playerDied));
			file.Finish();
			return file.RelativeName;
		}

		/// <summary>Closes the file without finishing it, after an error. The .partial file stays.</summary>
		public void Abandon() => file.Dispose();

		// ---- The lines --------------------------------------------------------------------------------------------

		/// <summary>boss_player_UTC time_4 hex digits. Random.Shared, not Main.rand, so naming the file doesn't change the fight.</summary>
		static string NewId(string boss, string playerId) =>
			$"{boss}_{playerId}_{DateTime.UtcNow:yyyyMMdd'T'HHmmss'Z'}_{Random.Shared.Next(0x10000):x4}";

		internal static Dictionary<string, object> Meta(string id, string boss, ArenaRecord arena)
		{
			var meta = new Dictionary<string, object> {
				["record_type"] = "episode_meta",
				["schema_version"] = "v1.0",
				["episode_id"] = id,
				["boss"] = boss,
				["player_id"] = RecorderConfig.Instance.SafePlayerId,
				["mod_version"] = ModContent.GetInstance<TerrabotStateTracker>().Version.ToString(),
				["world_id"] = Main.ActiveWorldFileData.UniqueId.ToString(),
				["world_seed"] = Main.ActiveWorldFileData.SeedText,
				["screen_width"] = Main.screenWidth,
				["screen_height"] = Main.screenHeight,
				["zoom"] = Main.GameZoomTarget,
				["difficulty"] = Difficulty(),
				["arena_id"] = arena.Id,
				["auto_combat"] = AutoCombat.Enabled,
				["decision_cadence_ticks"] = DecisionTicks,
				["loadout_id"] = boss, // one loadout per boss in BossLoadouts
				["ai_play"] = AiPlay.Enabled,
			};
			if (AiPlay.Enabled) // which model was playing, so each takeover correction can be traced to it
				foreach (var (key, value) in AiPlay.PolicyInfo)
					meta[key] = value;
			return meta;
		}

		internal static Dictionary<string, object> Step(uint tick, Dictionary<string, object> observation, int action, string source) => new() {
			["record_type"] = "step",
			["tick"] = tick,
			["observation"] = observation,
			["action_executed"] = action,
			["action_source"] = source,
			["auto_combat"] = AutoCombat.Enabled, // per step: auto-combat can be switched mid-fight
			["terminated"] = false, // the last step gets its real flags in Finish
			["truncated"] = false,
		};

		Dictionary<string, object> Summary(string outcome, bool playerDied) => new() {
			["record_type"] = "episode_summary",
			["outcome"] = outcome,
			["total_steps"] = Steps,
			["duration_sec"] = DurationSec,
			["player_died"] = playerDied,
			["weapons_used"] = weapons.ToArray(),
			["timing_errors"] = timingErrors,
		};

		static string Difficulty() => Main.GameMode switch {
			GameModeID.Normal => "classic",
			GameModeID.Expert => "expert",
			GameModeID.Master => "master",
			GameModeID.Creative => "journey",
			_ => "unknown",
		};
	}
}
