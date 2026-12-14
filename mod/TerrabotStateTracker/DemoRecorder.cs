// DemoRecorder.cs: records play to a CSV file for training.
//
// Every tick, StateDebugSystem hands it the player and the latest GameStateSnapshot.
// Every 4 ticks it builds one CSV row in memory: what the game looked like, what buttons were
// pressed, and whether the fight just ended. ExtractToCsv() writes all rows to disk.
//
// There are three recorders: your demos (StateDebugSystem.Recorder), AI runs (AgentClient.Log)
// and take-overs (AgentClient.Takeover). They all write the same columns (see notes/DATA.md).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Records human demonstrations at 15 Hz (one row per 4 game ticks) into memory, then dumps them to CSV.
	/// No drawing and no keybinds here, so the same state/action layout can be reused by the TCP bridge.
	///
	/// Row: episode_id, step, 59 state floats, 6 action floats, boss_hp, player_hp, done, 256 tile kinds (16x16 grid, see
	/// GameStateSnapshot.CellKind), then the full raw state for the next model (RawState).
	/// done: 0 ongoing, 1 boss defeated, -1 player died or boss despawned. A done row is written the moment it
	/// is detected (so it can land off the 4-tick grid), then a new episode starts.
	/// </summary>
	public class DemoRecorder
	{
		// ── 1. Settings and state ───────────────────────────────────────────

		public const int SampleEveryTicks = 4;

		static readonly string[] ActionNames = { "move_x", "jump", "dash", "attack", "aim_dx", "aim_dy" };
		static readonly string[] OutcomeNames = { "boss_hp", "player_hp", "done" };

		readonly List<string> rows = new();
		readonly string filePrefix, label;

		public bool IsRecording { get; private set; }
		public int RowCount => rows.Count;

		int episodeId;
		int step;
		int ticksInWindow;

		// Inputs latched across the current 4-tick window, so brief taps aren't lost between samples.
		bool anyLeft, anyRight, anyJump, anyAttack, anyQuickHeal;
		float dash;
		int prevDashDelay;

		// Episode tracking: which boss we're fighting, and whether the player was dead last tick.
		bool hadBoss;
		int bossIndex = -1;
		int bossType;
		bool wasDead;
		// After an episode ends, ignore any boss still on screen (it may be despawning after the
		// player died) until the arena is clear and the player is alive again.
		bool waitForClear;

		/// <param name="filePrefix">CSV name prefix: demo_ for human demos, ai_ for AI runs.</param>
		public DemoRecorder(string filePrefix = "demo", string label = "Demo")
		{
			this.filePrefix = filePrefix;
			this.label = label;
		}

		// ── 2. Start and stop ───────────────────────────────────────────────

		public void Toggle()
		{
			if (IsRecording)
				Stop();
			else
				Start();
		}

		public void Start()
		{
			if (IsRecording)
				return;
			IsRecording = true;
			episodeId++;
			step = 0;
			ResetWindow();
			hadBoss = false;
			bossIndex = -1;
			waitForClear = false;
			wasDead = Main.LocalPlayer.dead;
			prevDashDelay = Main.LocalPlayer.dashDelay;
			Main.NewText($"{label} recording started (episode {episodeId}).", Color.LightGreen);
		}

		public void Stop()
		{
			if (!IsRecording)
				return;
			IsRecording = false;
			Main.NewText($"{label} recording stopped. {rows.Count} rows buffered.", Color.Orange);
		}

		// ── 3. Every tick ───────────────────────────────────────────────────

		/// <summary>Call once per game tick with the snapshot captured this tick.</summary>
		public void Tick(Player player, GameStateSnapshot snap)
		{
			if (!IsRecording)
				return;

			LatchInputs(player);
			int done = DetectEpisodeEnd(player, snap);
			TrackBoss(player, snap);

			// Don't record the time spent dead; the death itself was already written as done = -1.
			if (player.dead && done == 0) {
				ResetWindow();
				return;
			}

			ticksInWindow++;
			if (ticksInWindow < SampleEveryTicks && done == 0)
				return;

			rows.Add(BuildRow(player, snap, done));
			step++;
			ResetWindow();

			if (done != 0)
				StartNextEpisode();
		}

		void LatchInputs(Player player)
		{
			anyLeft |= player.controlLeft;
			anyRight |= player.controlRight;
			anyJump |= player.controlJump;
			anyAttack |= player.controlUseItem;
			anyQuickHeal |= player.controlQuickHeal;

			// A dash starts when dashDelay leaves 0 (-1 on its first frame, then a 20/30 tick cooldown).
			// dashTime is only the double-tap window, so it is not used.
			if (prevDashDelay == 0 && player.dashDelay != 0)
				dash = player.direction >= 0 ? 1f : -1f;
			prevDashDelay = player.dashDelay;
		}

		/// <summary>Returns the "done" value for this tick: 0 ongoing, 1 boss defeated, -1 died or boss despawned.</summary>
		int DetectEpisodeEnd(Player player, GameStateSnapshot snap)
		{
			int done = 0;
			if (player.dead && !wasDead) {
				done = -1;
			}
			else if (hadBoss && !snap.HasBoss) {
				// No boss NPC left at all (so a single dead segment of a multi-part boss doesn't count).
				// Win if the last tracked NPC is dead, otherwise it despawned.
				NPC last = Main.npc[bossIndex];
				done = last.type == bossType && last.life <= 0 ? 1 : -1;
			}
			wasDead = player.dead;
			return done;
		}

		void TrackBoss(Player player, GameStateSnapshot snap)
		{
			if (waitForClear && !snap.HasBoss && !player.dead)
				waitForClear = false;

			if (snap.HasBoss && !waitForClear) {
				hadBoss = true;
				bossIndex = snap.BossNpcIndex;
				bossType = Main.npc[bossIndex].type;
			}
		}

		void StartNextEpisode()
		{
			episodeId++;
			step = 0;
			hadBoss = false;
			bossIndex = -1;
			waitForClear = true;
		}

		void ResetWindow()
		{
			ticksInWindow = 0;
			anyLeft = anyRight = anyJump = anyAttack = anyQuickHeal = false;
			dash = 0f;
		}

		// ── 4. Building one CSV row ─────────────────────────────────────────

		/// <summary>The column names, in the same order BuildRow writes values.</summary>
		public static string Header()
		{
			var cols = new List<string> { "episode_id", "step" };
			cols.AddRange(GameStateSnapshot.FeatureNames);
			cols.AddRange(ActionNames);
			cols.AddRange(OutcomeNames);
			cols.AddRange(GameStateSnapshot.TileNames);
			cols.AddRange(RawState.Names);
			return string.Join(",", cols);
		}

		static readonly DemoRecorder liveRows = new("live", "Live");

		/// <summary>One row for the AI server, same columns as Header(). Inputs, episode and step are 0:
		/// the server only reads the state columns. Same code as the recordings, so live = training.</summary>
		public static string LiveRow(Player player, GameStateSnapshot snap) => liveRows.BuildRow(player, snap, 0);

		string BuildRow(Player player, GameStateSnapshot snap, int done)
		{
			float moveX = anyLeft == anyRight ? 0f : (anyLeft ? -1f : 1f);

			Vector2 aim = Main.MouseWorld - player.Center;
			if (aim.LengthSquared() > 0f)
				aim.Normalize();
			else
				aim = Vector2.Zero;

			int bossHp = snap.HasBoss ? Math.Max(0, Main.npc[snap.BossNpcIndex].life) : 0;

			var sb = new System.Text.StringBuilder(8192);
			sb.Append(episodeId).Append(',').Append(step);
			foreach (float v in snap.ToFloatArray())
				sb.Append(',').Append(Format(v));
			foreach (float v in new[] { moveX, anyJump ? 1f : 0f, dash, anyAttack ? 1f : 0f, aim.X, aim.Y })
				sb.Append(',').Append(Format(v));
			sb.Append(',').Append(bossHp).Append(',').Append(player.statLife).Append(',').Append(done);
			foreach (int t in snap.Tiles)
				sb.Append(',').Append(t);
			RawState.Append(sb, player, snap.HasBoss ? snap.BossNpcIndex : -1, anyQuickHeal);
			return sb.ToString();
		}

		/// <summary>4 decimals, always with a dot (InvariantCulture), whatever the PC's language.</summary>
		static string Format(float v) => v.ToString("F4", CultureInfo.InvariantCulture);

		// ── 5. Saving to disk ───────────────────────────────────────────────

		public void ExtractToCsv()
		{
			if (rows.Count == 0) {
				Main.NewText($"{label} recorder: nothing to extract (0 rows).", Color.Orange);
				return;
			}

			try {
				string dir = Path.Combine(Main.SavePath, "TerrariaAI_Demos");
				Directory.CreateDirectory(dir);
				string path = Path.Combine(dir, $"{filePrefix}_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
				File.WriteAllText(path, Header() + "\n" + string.Join("\n", rows) + "\n");

				int count = rows.Count;
				rows.Clear();
				Main.NewText($"Saved {count} rows to {path}", Color.LightGreen);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
				// Keep the buffer so nothing is lost; the user can retry.
				Main.NewText($"{label} export failed: {e.Message} (rows kept in memory)", Color.Red);
			}
		}
	}
}
