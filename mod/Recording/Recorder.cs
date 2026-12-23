using System;
using System.Collections.Generic;
using Terraria;
using Terraria.ModLoader;
using static TerrabotStateTracker.MoveActions;
using static TerrabotStateTracker.RecorderChat;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Records boss fights for imitation learning: one file per fight, with an (s_t, a_t) step every 3 ticks.
	/// Rules: "Recording rules" in notes/DATA_PIPELINE.md and "Episodes" in notes/COMBAT_CONTROLLER.md.
	///
	/// This class runs the flow: the panel toggle, starting a fight, the per-tick work and ending it. The pieces live
	/// in their own files: <see cref="StartChecks"/>, <see cref="Episode"/>, <see cref="FightOutcome"/>,
	/// <see cref="Observation"/> and <see cref="EpisodeFile"/>.
	///
	/// Timing, from the game's update order: each update runs the player hooks, then raises the tick counter, then
	/// updates the NPCs and runs PostUpdateEverything. So s_t, captured in PostUpdateEverything at counter N, is the
	/// end of an update, and the next SetControls, where <see cref="ActionTracker"/> picks a_t, also sees N.
	/// </summary>
	public class Recorder : ModSystem
	{
		/// <summary>The panel toggle. When on, boss buttons check the arena and record the fight.</summary>
		public static bool Enabled { get; private set; }

		public static bool Recording => episode != null;

		static Episode episode;

		/// <summary>"The Twins" becomes "the-twins", as in EncounterTracker.BossIds and the recording folders.</summary>
		internal static string BossId(BossLoadouts.Preset preset) => preset.Name.ToLowerInvariant().Replace(' ', '-');

		// ---- Panel and config -------------------------------------------------------------------------------------

		public static void Toggle()
		{
			if (Evaluation.InControl) { // its fights must not end up in the training data
				Warn("Recording can't be switched on during an evaluation.");
				return;
			}
			Enabled = !Enabled;
			if (Enabled)
				Ok("Recording during fights: ON");
			else
				Warn("Recording during fights: OFF");
			if (!Enabled && Recording)
				End(FightOutcome.Stopped);
		}

		public static void OpenFolder()
		{
			string folder = RecorderConfig.Instance.Folder;
			if (EpisodeFile.CheckWritable(folder) is string error)
				Error($"Can't open the recording path: {error}");
			else
				Utils.OpenFolder(folder);
		}

		/// <summary>
		/// Called when the path is saved in Mod Configuration. Recording stays on either way: a fight in progress keeps
		/// writing to its own folder, and every new fight checks the path again before it starts.
		/// </summary>
		public static void OnPathChanged(string folder)
		{
			if (EpisodeFile.CheckWritable(folder) is string error)
				Error($"Can't write to recording path: {error}. New recordings will be refused until it's fixed.");
			else
				Ok($"Recording path set: {folder}");
		}

		// ---- Start ------------------------------------------------------------------------------------------------

		/// <summary>
		/// Called by the boss button before it moves the player, gives the loadout and spawns the boss. Returns false, after saying why
		/// in chat, when the fight must not start.
		/// </summary>
		internal static bool TryStart(BossLoadouts.Preset preset)
		{
			List<string> problems = StartChecks.Problems(preset, out ArenaRecord arena);
			if (problems.Count > 0) {
				problems.ForEach(Error);
				return false;
			}

			try {
				episode = new Episode(BossId(preset), arena);
			}
			catch (Exception e) {
				Error($"Couldn't start the recording: {e.Message}");
				return false;
			}
			Ok($"Recording started: {episode.Id}");
			return true;
		}

		// ---- Every tick -------------------------------------------------------------------------------------------

		/// <summary>End of each update: end the fight if it's over, otherwise capture s_t on decision ticks.</summary>
		public override void PostUpdateEverything()
		{
			if (episode == null)
				return;
			Player player = Main.LocalPlayer;
			try {
				episode.TrackWeapon(player);
				episode.BossSeen |= BossKills.AnyAlive(episode.Boss);

				if (FightOutcome.Check(episode, player) is string outcome)
					End(outcome);
				else if (episode.BossSeen && Main.GameUpdateCount % DecisionTicks == 0)
					episode.Capture(player);
			}
			catch (Exception e) {
				Fail(e);
			}
		}

		/// <summary>
		/// Called by <see cref="ActionTracker"/> when it picks a_t, to write the step (s_t, a_t). Source is "human" for
		/// the player's keys and "agent" for AI play. agentAction: on a takeover step, the policy's move (-1: none).
		/// </summary>
		public static void OnDecision(int action, string source, long fromTick = -1, int agentAction = -1)
		{
			try {
				episode?.AddStep(action, source, fromTick, agentAction);
			}
			catch (Exception e) {
				Fail(e);
			}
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
					Warn("Recording ended before any steps were written. Nothing was saved.");
					return;
				}
				string label = outcome == FightOutcome.Victory && died ? "victory, you also died" : outcome;
				string text = $"Recording saved ({label}, {Clock(ending.DurationSec)}, {ending.Steps:N0} steps): {saved}";
				if (FightOutcome.IsTerminal(outcome))
					Ok(text);
				else
					Warn(text);
			}
			catch (Exception e) {
				ending.Abandon();
				Error($"Recording stopped: couldn't write the file ({e.Message}). The .partial file was kept.");
			}
		}

		/// <summary>An error while reading the state or writing the file. The full error goes to client.log.</summary>
		static void Fail(Exception e)
		{
			episode?.Abandon();
			episode = null;
			ModContent.GetInstance<TerrabotStateTracker>().Logger.Error("Recording stopped", e);
			Error($"Recording stopped by an error ({e.Message}). The .partial file was kept, and client.log has the details.");
		}

		public override void OnWorldUnload()
		{
			if (Recording)
				End(FightOutcome.Stopped);
		}

		public override void Unload()
		{
			episode?.Abandon();
			episode = null;
			Enabled = false;
		}

		static string Clock(float seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";
	}
}
