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
		public const int SampleEveryTicks = 4;

		static readonly string[] ActionNames = { "move_x", "jump", "dash", "attack", "aim_dx", "aim_dy" };
		static readonly string[] OutcomeNames = { "boss_hp", "player_hp", "done" };

		readonly List<string> rows = new();
		readonly string filePrefix, label;

		/// <param name="filePrefix">CSV name prefix: demo_ for human demos, ai_ for AI runs.</param>
		public DemoRecorder(string filePrefix = "demo", string label = "Demo")
		{
			this.filePrefix = filePrefix;
			this.label = label;
		}

		public bool IsRecording { get; private set; }
		public int RowCount => rows.Count;

		int episodeId;
		int step;
		int ticksInWindow;

		// Inputs latched across the current 4-tick window.
		bool anyLeft, anyRight, anyJump, anyAttack, anyQuickHeal;
		float dash;

		int prevDashDelay;
		bool hadBoss;
		int bossIndex = -1;
		int bossType;
		bool wasDead;
		// After an episode ends, ignore any boss still on screen (it may be despawning after the
		// player died) until the arena is clear and the player is alive again.
		bool waitForClear;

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

		/// <summary>Call once per game tick with the snapshot captured this tick.</summary>
		public void Tick(Player player, GameStateSnapshot snap)
		{
			if (!IsRecording)
				return;

			// Latch inputs every tick so brief taps inside the window are kept.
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

			if (waitForClear && !snap.HasBoss && !player.dead)
				waitForClear = false;

			if (snap.HasBoss && !waitForClear) {
				hadBoss = true;
				bossIndex = snap.BossNpcIndex;
				bossType = Main.npc[bossIndex].type;
			}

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

			if (done != 0) {
				episodeId++;
				step = 0;
				hadBoss = false;
				bossIndex = -1;
				waitForClear = true;
			}
		}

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
				sb.Append(',').Append(F(v));
			foreach (float v in new[] { moveX, anyJump ? 1f : 0f, dash, anyAttack ? 1f : 0f, aim.X, aim.Y })
				sb.Append(',').Append(F(v));
			sb.Append(',').Append(bossHp).Append(',').Append(player.statLife).Append(',').Append(done);
			foreach (int t in snap.Tiles)
				sb.Append(',').Append(t);
			RawState.Append(sb, player, snap.HasBoss ? snap.BossNpcIndex : -1, anyQuickHeal);
			return sb.ToString();
		}

		static string F(float v) => v.ToString("F4", CultureInfo.InvariantCulture);

		void ResetWindow()
		{
			ticksInWindow = 0;
			anyLeft = anyRight = anyJump = anyAttack = anyQuickHeal = false;
			dash = 0f;
		}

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
