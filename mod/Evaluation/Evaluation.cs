using System;
using System.Diagnostics;
using Terraria;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// The panel's Evaluate button: the AI fights one boss <see cref="Fights"/> times in a row, then the results are saved
	/// as JSON (<see cref="EvalReport"/>). Turn it on, then press a boss button.
	///
	/// The fights run through <see cref="BossLoop"/>, so each starts exactly like a fight started by hand. Nothing is
	/// recorded: it refuses to start while recording is on, and recording can't be turned on until it ends.
	/// The player's keys are ignored, so the result is the AI's alone.
	/// </summary>
	public class Evaluation : ModSystem
	{
		/// <summary>How many fights: the running evaluation's number, else the one in Mod Configuration. A change there counts from the next one.</summary>
		public static int Fights => Running ? report.Planned : AiPlayConfig.Instance.EvaluationFights;
		/// <summary>6 minutes of game time. The longest human Eater of Worlds fight took 3:53.</summary>
		const int TimeLimitTicks = 6 * 60 * 60;
		const int StartupLimitTicks = 60 * 60; // for Python to load the model
		const int ReplyLimitMs = 5000;
		public const string Timeout = "timeout";

		/// <summary>The button is on and waiting for a boss button.</summary>
		public static bool Armed { get; private set; }
		/// <summary>From the boss button until the report is saved.</summary>
		public static bool Running => preset != null;
		/// <summary>From the start of a fight to its end; false in the pause between two.</summary>
		internal static bool Fighting => fight != null;
		/// <summary>Finished fights of this evaluation, or of the last one.</summary>
		internal static int Fought => report?.Results.Count ?? 0;
		/// <summary>The Fast button. Can be switched during an evaluation, but then the report can't be called fast or normal.</summary>
		public static bool Fast { get; private set; } = true;
		/// <summary>True while the game should run as fast as it can.</summary>
		public static bool FastNow => Fast && fighting || WindowCheck.FastNow;
		/// <summary>An evaluation or the window check is running: no keys, no recording, and the panel is mostly locked.</summary>
		public static bool InControl => Running || WindowCheck.Running;

		static BossLoadouts.Preset preset;
		static ArenaRecord arena;
		static EvalReport report;
		static bool aiWasOn;
		static bool fighting; // the AI has loaded and the first fight has started
		static uint startupTick;

		// The current fight.
		static EvalReport.Fight fight; // null in the pause between fights
		static uint fightStart;
		static bool bossSeen;

		static readonly Stopwatch sinceLastTick = new();

		public static string Label => Running ? "Stop evaluation" : Armed ? "Evaluate: pick a boss" : $"Evaluate ({Fights} fights)";

		/// <summary>One line for the panel.</summary>
		public static string Progress => !fighting ? "Loading the model..."
			: $"Fight {Math.Min(report.Results.Count + 1, Fights)}/{Fights}, {report.Wins} won, {report.Speed:0.0}x speed";

		public static void Toggle()
		{
			if (Running)
				Finish("stopped from the panel");
			else
				Armed = !Armed;
		}

		public static void ToggleFast()
		{
			Fast = !Fast;
			if (Running)
				report.SpeedChanged = true;
		}

		/// <summary>Every boss button on the panel comes through here.</summary>
		internal static void BossClicked(BossLoadouts.Preset clicked)
		{
			if (Armed)
				Start(clicked);
			else
				BossLoadouts.Apply(clicked);
		}

		/// <summary>A panel button that would change the fights: during an evaluation it only says so.</summary>
		internal static Action Locked(Action onClick) => () => {
			if (InControl)
				RecorderChat.Warn("An evaluation is running. Stop it first.");
			else
				onClick();
		};

		static void Start(BossLoadouts.Preset chosen)
		{
			Armed = false;
			string problem = Problem(chosen);
			if (problem != null) {
				RecorderChat.Error("Evaluation not started: " + problem);
				return;
			}
			// Restarted even if it was on, so it plays the model the panel shows.
			aiWasOn = AiPlay.Enabled;
			if (AiPlay.Enabled)
				AiPlay.Toggle();
			AiPlay.Toggle();
			if (!AiPlay.Enabled) // it said why in chat
				return;

			arena = ArenaSystem.ArenaOf(chosen.Name);
			report = new EvalReport(Recorder.BossId(chosen), arena.Id, Fast, Fights);
			preset = chosen;
			fighting = false;
			fight = null;
			startupTick = Main.GameUpdateCount;
		}

		/// <summary>Why the evaluation can't start, or null. The arena gets the same audit as before a recording.</summary>
		internal static string Problem(BossLoadouts.Preset chosen)
		{
			if (Main.netMode != NetmodeID.SinglePlayer)
				return "it only works in single-player.";
			if (Recorder.Enabled || Recorder.Recording)
				return "turn Record during fight off first.";
			if (!BossKills.IsKnown(Recorder.BossId(chosen)))
				return $"no rules for how a {chosen.Name} fight ends.";
			ArenaRecord record = ArenaSystem.ArenaOf(chosen.Name);
			if (record == null)
				return $"this world has no benchmark arena for {chosen.Name}.";
			var failed = StartChecks.FailedArenaChecks(record);
			return failed.Count > 0 ? $"arena {record.Id} failed its check: {string.Join("; ", failed)}" : null;
		}

		/// <summary>Starts the first fight once the model answers, at the same point in the update as a boss button.</summary>
		public override void PreUpdateEntities()
		{
			if (!Running || fighting)
				return;
			if (!AiPlay.Enabled || Main.GameUpdateCount - startupTick > StartupLimitTicks) {
				Finish($"the AI didn't start ({AiPlay.Status})");
				return;
			}
			// A dead player would lose the fight on its first tick.
			if (Main.LocalPlayer.dead || !AiPlay.Playing || Main.GameUpdateCount % MoveActions.DecisionTicks != 0)
				return;
			// Wait for a move that answers this very tick, so the first fight starts with the AI keeping up.
			if (!AiPlay.WaitForReply(ReplyLimitMs)) {
				Finish($"the AI stopped answering ({AiPlay.Status})");
				return;
			}
			if (AiPlay.Current.FromTick != Main.GameUpdateCount)
				return; // that was the reply to an older observation; the next one is sent in time
			fighting = true;
			sinceLastTick.Restart();
			if (!BossLoop.Enabled)
				BossLoop.Toggle();
			if (!BossLoadouts.Apply(preset))
				Finish("the fight couldn't start");
		}

		/// <summary>Called by BossLoop when any fight starts.</summary>
		internal static void FightStarted()
		{
			if (!fighting)
				return;
			fight = new EvalReport.Fight();
			fightStart = Main.GameUpdateCount;
			bossSeen = false;
		}

		public override void PostUpdateEverything()
		{
			if (!fighting)
				return;
			// A long gap is a pause (the window lost focus), not a slow tick.
			report.AddTick(Math.Min(sinceLastTick.Elapsed.TotalSeconds, 0.25));
			sinceLastTick.Restart();

			if (fight != null)
				WatchFight(Main.LocalPlayer);
			if (!fighting)
				return; // that was the last one
			if (!AiPlay.Enabled)
				Finish("AI play was turned off");
			else if (!BossLoop.Enabled)
				Finish("the boss loop stopped");
		}

		static void WatchFight(Player player)
		{
			fight.Ticks = (int)(Main.GameUpdateCount - fightStart);
			fight.LowestHp = Math.Min(fight.LowestHp, Math.Max(0, player.statLife) / (float)player.statLifeMax2);
			var tile = player.Center.ToTileCoordinates();
			if (tile.X < arena.MinX || tile.X > arena.MaxX || tile.Y < arena.MinY || tile.Y > arena.MaxY)
				fight.OutsideTicks++;
			if (BossKills.AnyAlive(report.Boss)) {
				bossSeen = true;
				fight.BossHpLeft = EncounterTracker.HpFraction; // kept from the last tick it was alive, in case it flies away
			}

			string outcome = FightOutcome.Check(bossSeen, fightStart, report.Boss, player); // the recorder's own rules
			bool timedOut = outcome == null && fight.Ticks >= TimeLimitTicks;
			if (outcome == null && !timedOut)
				return;

			fight.Outcome = timedOut ? Timeout : outcome;
			if (outcome == FightOutcome.Victory)
				fight.BossHpLeft = 0f;
			EvalReport.Fight ended = fight;
			fight = null;
			if (outcome == FightOutcome.Stopped)
				return; // the boss never appeared: not a fight. The loop stops too, which ends the evaluation.
			report.Results.Add(ended);
			if (timedOut)
				BossLoop.ClearFight(); // the loop sees the boss gone and starts the next fight
			if (report.Results.Count >= report.Planned)
				Finish(null);
			else
				report.Save("still running"); // so a crash doesn't lose the fights so far
		}

		/// <summary>Called from ActionTracker before it locks in the policy's move: the game stands still until the reply
		/// to this tick's observation is in. So the AI is never late, at any speed.</summary>
		internal static void AwaitMove()
		{
			if (!fighting)
				return;
			if (!AiPlay.WaitForReply(ReplyLimitMs)) {
				Finish($"the AI stopped answering ({AiPlay.Status})");
				return;
			}
			if (fight == null)
				return; // the pause between fights: the reply to the tick the player died on can still be on its way
			report.Decisions++;
			if (AiPlay.Current.FromTick != Main.GameUpdateCount)
				report.LateMoves++;
		}

		internal static void PlayerHit(int damage)
		{
			if (fight == null)
				return;
			fight.Hits++;
			fight.DamageTaken += damage;
		}

		/// <summary>Saves the report and puts everything back. problem is null when all fights were fought.</summary>
		static void Finish(string problem)
		{
			EvalReport finished = report;
			bool midFight = fight != null;
			bool started = fighting;
			preset = null;
			fighting = false;
			fight = null;
			if (started) {
				if (midFight)
					BossLoop.ClearFight();
				if (BossLoop.Enabled)
					BossLoop.Toggle();
			}
			if (AiPlay.Enabled && !aiWasOn)
				AiPlay.Toggle();

			if (problem != null)
				RecorderChat.Warn($"Evaluation ended early: {problem}.");
			if (finished.Results.Count == 0)
				return;
			string path = finished.Save(problem);
			if (path != null)
				RecorderChat.Ok($"Evaluation: {finished.Wins} of {finished.Results.Count} won. Saved to {path}");
		}

		/// <summary>On exit to the menu. ClearWorld would be too late: it runs when the next world loads.</summary>
		public override void OnWorldUnload()
		{
			Armed = false;
			if (Running)
				Finish("the world was closed");
		}
	}

	public class EvaluationPlayer : ModPlayer
	{
		public override void OnHurt(Player.HurtInfo info)
		{
			if (Player.whoAmI == Main.myPlayer)
				Evaluation.PlayerHit(info.Damage);
		}

		/// <summary>
		/// Drops the human's key presses before the game acts on them. SetControls is too late: by then the game has
		/// already handled quick heal, mount, buff potions and armor loadouts (F1 to F3). Two stay: the left mouse button,
		/// for the panel (auto-combat decides about attacking), and the inventory key, which also opens the menu.
		/// </summary>
		public override void PreUpdate()
		{
			if (!Evaluation.InControl || Player.whoAmI != Main.myPlayer)
				return;
			TriggersSet keys = PlayerInput.Triggers.Current;
			bool mouse = keys.MouseLeft, inventory = keys.Inventory;
			keys.Reset();
			keys.MouseLeft = mouse;
			keys.Inventory = inventory;
		}

		/// <summary>Keeps the loadout's weapon in hand. The scroll wheel could otherwise pick the backup Zenith.</summary>
		public override bool PreItemCheck()
		{
			if (Evaluation.InControl && Player.whoAmI == Main.myPlayer)
				Player.selectedItem = 0;
			RepeatableFight.SeedRandom(7); // the shot itself
			return true;
		}
	}
}
