using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using static TerrabotStateTracker.Units;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Records boss fights for imitation learning: one file per fight, an (s_t, a_t) step every 3 ticks.
	/// Format and rules: "Recording rules" and "Raw format" in notes/DATA_PIPELINE.md.
	///
	/// Timing, from the game's update order: the player hooks run first, then the tick counter goes up, then the
	/// NPCs and PostUpdateEverything. So the state captured in PostUpdateEverything at counter N is the end of the
	/// previous update, and the next SetControls, where <see cref="ActionTracker"/> picks the action, also sees N.
	/// </summary>
	public class Recorder : ModSystem
	{
		const int DecisionTicks = 3;     // 20 steps per second
		const int BossWaitTicks = 600;   // give up if the boss hasn't appeared after 10 seconds
		const int KillWindowTicks = 2;   // parts can vanish a tick or two after the kill (the Golem's head)
		const int FlushEverySteps = 100; // about 5 seconds

		static readonly Color Ok = Color.LightGreen;
		static readonly Color Warn = Color.Orange;
		static readonly Color Error = new(255, 90, 90);

		/// <summary>The panel toggle. When on, boss buttons check the arena and record the fight.</summary>
		public static bool Enabled { get; private set; }

		public static bool Recording => episode != null;

		static Episode episode;

		// ---- Panel and config -------------------------------------------------------------------------------------

		public static void Toggle()
		{
			Enabled = !Enabled;
			Say(Enabled ? "Recording during fights: ON" : "Recording during fights: OFF", Enabled ? Ok : Warn);
			if (!Enabled && Recording)
				End("stopped");
		}

		public static void OpenFolder()
		{
			string folder = RecorderConfig.Instance.Folder;
			if (EpisodeFile.CheckWritable(folder) is string error)
				Say($"Can't open the recording path: {error}", Error);
			else
				Utils.OpenFolder(folder);
		}

		public static void OnPathChanged(string folder)
		{
			// Recording stays on: a fight in progress keeps writing to its own folder, and TryStart checks the path
			// again before every new fight.
			if (EpisodeFile.CheckWritable(folder) is string error)
				Say($"Can't write to recording path: {error}. New recordings will be refused until it's fixed.", Error);
			else
				Say($"Recording path set: {folder}", Ok);
		}

		// ---- Start ------------------------------------------------------------------------------------------------

		/// <summary>
		/// Called by the boss button before it gives the loadout and spawns the boss. Returns false, after saying why
		/// in chat, when the fight must not start.
		/// </summary>
		internal static bool TryStart(BossLoadouts.Preset preset, Player player)
		{
			if (Recording) {
				Say("Already recording a fight. Switch recording off to stop it first.", Error);
				return false;
			}
			string boss = preset.Name.ToLowerInvariant().Replace(' ', '-'); // "The Twins" -> "the-twins", as in EncounterTracker.BossIds
			if (!BossKills.IsKnown(boss)) {
				Say($"No recording rules for {preset.Name}, not recording.", Error);
				return false;
			}
			if (EpisodeFile.CheckWritable(RecorderConfig.Instance.Folder) is string error) {
				Enabled = false;
				Say($"Can't write to recording path: {error}. Recording is off.", Error);
				return false;
			}

			ArenaRecord arena = ArenaAt(player);
			if (arena == null) {
				Say("Not in a saved arena, not recording. Teleport to an arena first.", Error);
				return false;
			}
			List<string> failures = AuditArena(arena, preset.Name);
			if (failures.Count > 0) {
				Say($"Arena {arena.Id} failed its check, not recording:", Error);
				foreach (string failure in failures)
					Say("  " + failure, Error);
				return false;
			}

			try {
				episode = new Episode(boss, arena);
			}
			catch (Exception e) {
				Say($"Couldn't start the recording: {e.Message}", Error);
				return false;
			}
			Say($"Recording started: {episode.Id}", Ok);
			return true;
		}

		/// <summary>The benchmark arena the player is standing in, or null.</summary>
		static ArenaRecord ArenaAt(Player player)
		{
			Point tile = player.Center.ToTileCoordinates();
			return BenchmarkWorld.Arenas.FirstOrDefault(r => r.Footprint.Contains(tile));
		}

		/// <summary>The arena's failed checks, one line each, plus a line if this boss isn't fought in this arena.</summary>
		static List<string> AuditArena(ArenaRecord arena, string bossName)
		{
			var audit = new BenchmarkVerifier(BenchmarkWorld.Arenas);
			audit.RunArena(arena);
			List<string> failures = audit.Checks.Where(c => !c.Passed)
				.Select(c => string.IsNullOrEmpty(c.Detail) ? c.Name : $"{c.Name} ({c.Detail})").ToList();
			if (!arena.Bosses.Contains(bossName))
				failures.Add($"{bossName} is not fought here. This arena is for: {string.Join(", ", arena.Bosses)}");
			return failures;
		}

		// ---- Every tick -------------------------------------------------------------------------------------------

		/// <summary>End of the update: check whether the fight ended, otherwise capture s_t on decision ticks.</summary>
		public override void PostUpdateEverything()
		{
			if (episode == null)
				return;
			Player player = Main.LocalPlayer;
			try {
				episode.TrackWeapon(player);
				if (Outcome(player) is string outcome)
					End(outcome);
				else if (episode.BossSeen && Main.GameUpdateCount % DecisionTicks == 0)
					episode.Capture(player);
			}
			catch (Exception e) {
				Fail(e);
			}
		}

		/// <summary>Called by <see cref="ActionTracker"/> when it picks a_t: writes the step (s_t, a_t).</summary>
		public static void OnDecision(int action)
		{
			try {
				episode?.Decide(action);
			}
			catch (Exception e) {
				Fail(e);
			}
		}

		/// <summary>The outcome if the fight ended on this tick, else null. Outcomes: notes/COMBAT_CONTROLLER.md, "End".</summary>
		static string Outcome(Player player)
		{
			bool alive = BossKills.AnyAlive(episode.Boss);
			if (!episode.BossSeen) {
				if (alive)
					episode.BossSeen = true;
				else if (Main.GameUpdateCount - episode.StartTick > BossWaitTicks)
					return "stopped";
				return null;
			}
			bool justKilled = Main.GameUpdateCount - BossKills.LastKillTick <= KillWindowTicks;
			if (!alive && justKilled)
				return "victory"; // also when the player died on the same tick (player_died says so)
			if (player.dead)
				return "player_death";
			if (!alive)
				return "boss_despawn";
			return null;
		}

		// ---- End --------------------------------------------------------------------------------------------------

		static void End(string outcome)
		{
			Episode ending = episode;
			episode = null;
			bool died = Main.LocalPlayer.dead;
			try {
				string saved = ending.Finish(outcome, died);
				if (saved == null) {
					Say("Recording ended before any steps were written. Nothing was saved.", Warn);
					return;
				}
				string label = outcome == "victory" && died ? "victory, you also died" : outcome;
				bool clean = outcome is "victory" or "player_death";
				Say($"Recording saved ({label}, {Clock(ending.DurationSec)}, {ending.Steps:N0} steps): {saved}", clean ? Ok : Warn);
			}
			catch (Exception e) {
				ending.Abandon();
				Say($"Recording stopped: couldn't write the file ({e.Message}). The .partial file was kept.", Error);
			}
		}

		/// <summary>An error while reading the state or writing the file. The full error goes to client.log.</summary>
		static void Fail(Exception e)
		{
			episode?.Abandon();
			episode = null;
			ModContent.GetInstance<TerrabotStateTracker>().Logger.Error("Recording stopped", e);
			Say($"Recording stopped by an error ({e.Message}). The .partial file was kept, and client.log has the details.", Error);
		}

		public override void OnWorldUnload()
		{
			if (Recording)
				End("stopped");
		}

		public override void Unload()
		{
			episode?.Abandon();
			episode = null;
			Enabled = false;
		}

		static void Say(string text, Color color) => Main.NewText(text, color);

		static string Clock(float seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";

		// ---- One fight --------------------------------------------------------------------------------------------

		/// <summary>The state of the fight being recorded, and the lines written for it.</summary>
		sealed class Episode
		{
			public readonly string Id;
			public readonly string Boss;
			public readonly uint StartTick = Main.GameUpdateCount;
			public bool BossSeen;
			public int Steps;
			public float DurationSec => (Main.GameUpdateCount - StartTick) / Tps;

			readonly EpisodeFile file;
			readonly HashSet<string> weapons = new();
			int timingErrors;
			long lastStepTick = -1;

			Dictionary<string, object> observation; // s_t, waiting for a_t
			uint observationTick;

			// The newest step is held back one decision, so the last one can still be marked terminated or truncated.
			Dictionary<string, object> heldStep;

			public Episode(string boss, ArenaRecord arena)
			{
				RecorderConfig config = RecorderConfig.Instance;
				Boss = boss;
				// Random.Shared, not Main.rand, so naming the file doesn't change the fight's random numbers.
				Id = $"{boss}_{config.SafePlayerId}_{DateTime.UtcNow:yyyyMMdd'T'HHmmss'Z'}_{Random.Shared.Next(0x10000):x4}";
				file = new EpisodeFile(config.Folder, boss, Id);
				file.WriteLine(Meta(config, arena));
				file.Flush();
			}

			/// <summary>Line 1. Fields: notes/DATA_PIPELINE.md, "Line 1: episode_meta".</summary>
			Dictionary<string, object> Meta(RecorderConfig config, ArenaRecord arena) => new() {
				["record_type"] = "episode_meta",
				["schema_version"] = "v1.0",
				["episode_id"] = Id,
				["boss"] = Boss,
				["player_id"] = config.SafePlayerId,
				["mod_version"] = ModContent.GetInstance<TerrabotStateTracker>().Version.ToString(),
				["world_id"] = Main.ActiveWorldFileData.UniqueId.ToString(),
				["world_seed"] = Main.ActiveWorldFileData.SeedText,
				["screen_width"] = Main.screenWidth,
				["screen_height"] = Main.screenHeight,
				["zoom"] = Main.GameZoomTarget,
				["difficulty"] = Main.GameMode switch {
					GameModeID.Normal => "classic",
					GameModeID.Expert => "expert",
					GameModeID.Master => "master",
					GameModeID.Creative => "journey",
					_ => "unknown",
				},
				["arena_id"] = arena.Id,
				["auto_combat"] = AutoCombat.Enabled,
				["decision_cadence_ticks"] = DecisionTicks,
				["loadout_id"] = Boss, // one loadout per boss in BossLoadouts
			};

			/// <summary>Remembers each damaging item used, so a fight won with the backup Zenith can be filtered out.</summary>
			public void TrackWeapon(Player player)
			{
				if (player.itemAnimation > 0 && player.HeldItem.damage > 0)
					weapons.Add(player.HeldItem.Name);
			}

			public void Capture(Player player)
			{
				observation = Observation.Read(player);
				observationTick = Main.GameUpdateCount;
			}

			/// <summary>Pairs the captured s_t with a_t. Only if s_t was captured for this exact tick.</summary>
			public void Decide(int action)
			{
				if (observation == null || observationTick != Main.GameUpdateCount)
					return;

				// Steps must be exactly 3 ticks apart. Say so once, and count every slip for the summary.
				if (lastStepTick >= 0 && observationTick - lastStepTick != DecisionTicks) {
					timingErrors++;
					if (timingErrors == 1)
						Say($"Recording: step timing slipped at tick {observationTick} (gap of {observationTick - lastStepTick})", Warn);
				}

				WriteHeld();
				heldStep = new() {
					["record_type"] = "step",
					["tick"] = observationTick,
					["observation"] = observation,
					["action_executed"] = action,
					["action_source"] = "human",
					["terminated"] = false,
					["truncated"] = false,
				};
				lastStepTick = observationTick;
				observation = null;
				Steps++;
				if (Steps % FlushEverySteps == 0)
					file.Flush();
			}

			void WriteHeld()
			{
				if (heldStep != null)
					file.WriteLine(heldStep);
				heldStep = null;
			}

			/// <summary>
			/// Marks the last step, writes episode_summary and renames the file. Returns the saved file's name, or null
			/// (and deletes the file) if no step was written.
			/// </summary>
			public string Finish(string outcome, bool playerDied)
			{
				bool terminated = outcome is "victory" or "player_death";
				if (heldStep != null) {
					heldStep["terminated"] = terminated;
					heldStep["truncated"] = !terminated;
					WriteHeld();
				}
				if (Steps == 0) {
					file.Delete();
					return null;
				}
				file.WriteLine(new Dictionary<string, object> {
					["record_type"] = "episode_summary",
					["outcome"] = outcome,
					["total_steps"] = Steps,
					["duration_sec"] = DurationSec,
					["player_died"] = playerDied,
					["weapons_used"] = weapons.ToArray(),
					["timing_errors"] = timingErrors,
				});
				file.Finish();
				return file.RelativeName;
			}

			/// <summary>Closes the file without finishing it. The .partial file stays.</summary>
			public void Abandon() => file.Dispose();
		}
	}
}
