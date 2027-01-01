using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>
	/// What a run without a window can do (headless/headless.py starts them). The tests are in Tests/:
	///   fight BOSS SEED               the teacher plays a fight
	///   mistakes BOSS SEED            the same with mistakes on purpose: can the teacher get out of trouble, as it tells students to?
	///   make BOSS SEED FOLDER [PT]    a fight for a dataset, with the teacher's grades: the teacher plays, or the student in PT
	///   replay BOSS SEED FILE         plays a fight from a dataset again without the teacher, and compares every saved number (ReplayCheck)
	///   window BOSS SEED FILE         the teacher plays a fight that a game with a window then plays again (WindowCheck)
	///   evaluate BOSS PT FIGHTS       the panel's Evaluate button with the model in PT, and its report
	///   rl BOSS SEED PORT           a fight for Phase 2, where rl/helpers/env.py picks the moves (mod/RL/RlFight.cs)
	///   same, exact, leaks BOSS [N]   checks that playing ahead is right (TeacherChecks)
	///   grading BOSS                  checks the points of the penalties (TeacherChecks)
	/// </summary>
	static class HeadlessJobs
	{
		internal static Player player => Main.LocalPlayer;
		internal static bool BossAlive => Main.npc.Any(n => n.active && TargetPicker.IsBossPart(n));
		internal static int BossHealth => Main.npc.Where(n => n.active && TargetPicker.IsBossPart(n)).Sum(n => n.life);

		internal static void Say(string text) => Console.WriteLine("T " + text);

		public static void Run(string[] job)
		{
			int number = job.Length > 2 && int.TryParse(job[2], out int n) ? n : 1;
			Main.rand = job[0] == "evaluate" ? new() : new(number); // the same run every time, but no two evaluations are the same
			for (int i = 0; i < 60; i++) Headless.Tick(); // the player lands
			var preset = BossLoadouts.Presets.FirstOrDefault(p => Recorder.BossId(p) == job[1])
				?? throw new Exception($"no loadout for {job[1]}, only for {string.Join(", ", BossLoadouts.Presets.Select(Recorder.BossId))}");
			CheckArena(preset);
			AutoCombat.Enabled = true;
			if (job[0] is "fight" or "mistakes" or "make") {
				Fight(preset, number, job.ElementAtOrDefault(3), job.ElementAtOrDefault(4), job[0] == "mistakes");
				return;
			}
			if (job[0] == "rl") {
				RlFight.Run(preset, number, int.Parse(job[3]));
				return;
			}
			if (job[0] == "replay") {
				ReplayCheck.Replay(preset, number, job[3]);
				return;
			}
			if (job[0] == "window") {
				WindowCheck.Record(preset, number, job[3]);
				return;
			}
			if (job[0] == "evaluate") {
				Evaluate(preset, job[2], int.Parse(job[3]));
				return;
			}
			BossLoadouts.Apply(preset);
			for (int i = 0; i < 180; i++) Headless.Tick();
			switch (job[0]) {
				case "same": TeacherChecks.Same(number, job[1]); break;
				case "exact": TeacherChecks.Exact(number); break;
				case "leaks": TeacherChecks.Leaks(); break;
				case "grading": TeacherChecks.Grading(); break;
				default: throw new Exception($"no job called {job[0]}");
			}
		}

		/// <summary>The panel's Evaluate button, as fast as the game can run. Its report goes to evals/.</summary>
		static void Evaluate(BossLoadouts.Preset preset, string model, int fights)
		{
			Headless.Move = -1; // the model decides
			AiPlayConfig.Instance.CheckpointPath = model;
			AiPlayConfig.Instance.EvaluationFights = fights;
			Evaluation.Toggle();
			Evaluation.BossClicked(preset);
			if (!Evaluation.Running) throw new Exception("the evaluation didn't start"); // the chat says why
			for (int i = 0; i < MoveActions.DecisionTicks; i++) Headless.Tick(); // sends the first observation, which starts the model
			AiPlay.WaitForReply(60_000); // the evaluation's own limit is in ticks, and they pass too fast here
			while (Evaluation.Running) {
				bool started = Evaluation.Fighting;
				Headless.Tick();
				if (!started && Evaluation.Fighting) {
					CheckStart(preset);
					Say($"{preset.Name}: {Evaluation.Progress}");
				}
			}
			if (Evaluation.Fought < Evaluation.Fights) throw new Exception($"only {Evaluation.Fought} of {Evaluation.Fights} fights were fought");
		}

		/// <summary>The boss's arena must be as it was built, or the fights would teach something wrong. The same checks as before a recording.</summary>
		static void CheckArena(BossLoadouts.Preset preset)
		{
			ArenaRecord arena = ArenaSystem.ArenaOf(preset.Name) ?? throw new Exception($"the world has no arena for {preset.Name}");
			var failed = StartChecks.FailedArenaChecks(arena);
			if (failed.Count > 0) throw new Exception($"arena {arena.Id} isn't as it was built: {string.Join("; ", failed)}");
		}

		/// <summary>A fight must start at the arena's spawn point, with the boss's loadout.</summary>
		static void CheckStart(BossLoadouts.Preset preset)
		{
			Point spawn = ArenaSystem.ArenaOf(preset.Name).Spawn;
			float away = Vector2.Distance(player.Bottom, new Vector2(spawn.X * 16 + 8, (spawn.Y + 1) * 16)) / 16;
			if (away > 1) throw new Exception($"the fight started {away:0.0} tiles from the arena's spawn point"); // it has moved for one tick
			int[] gear = [preset.Head, preset.Body, preset.Legs, .. preset.Accessories], bag = [preset.Weapon, ItemID.Zenith, preset.Ammo, preset.Healing];
			if (!gear.SequenceEqual(player.armor.Take(gear.Length).Select(i => i.type)) || !bag.SequenceEqual(player.inventory.Take(bag.Length).Select(i => i.type))
				|| player.selectedItem != 0 || player.statLifeMax2 != preset.MaxHealth)
				throw new Exception("the fight started without the boss's loadout");
		}

		// Neighbouring moments are nearly the same, so only every 4th decision is graded and saved. In between, the teacher
		// follows its plan: 4 times less work, and it isn't hit more.
		internal const int GradeEvery = 4, LongestFight = 7200;
		const double Temperature = 0.25;
		// A mistake on purpose: about once per second, a random move for a quarter second.
		const int SlipDecisions = 5;
		const double SlipChance = 0.05;

		static double[] Odds(float[] costs)
		{
			double[] odds = costs.Select(cost => Math.Exp((costs.Min() - cost) / Temperature)).ToArray();
			return odds.Select(o => Math.Round(o / odds.Sum(), 4)).ToArray();
		}

		/// <summary>One fight, played by the teacher or by a student. With a folder, it is saved in the recorder's format plus
		/// "move_odds", the teacher's grades of all 9 moves as odds, and "moves", every move until the next saved moment.</summary>
		static void Fight(BossLoadouts.Preset preset, int seed, string folder, string student, bool mistakes)
		{
			string boss = Recorder.BossId(preset), id = $"{boss}_{(student == null ? "teacher" : "student")}_{seed:0000}";
			var dice = new Random(seed);
			if (student != null)
				StartStudent(student, seed);
			uint start = StartFight(preset, dice);
			var file = folder == null ? null : new EpisodeFile(folder, boss, id);
			if (file != null) {
				var meta = Episode.Meta(id, boss, ArenaSystem.ArenaOf(preset.Name));
				(meta["simulated"], meta["decision_cadence_ticks"]) = (true, MoveActions.DecisionTicks * GradeEvery);
				meta["grading"] = Teacher.Grading;
				file.WriteLine(meta);
			}

			long before = Teacher.Ticks;
			int hits = 0, damage = 0, decisions = 0, moments = 0, slip = 0, slipped = 0;
			string outcome = null;
			Dictionary<string, object> step = null; // written one late, so the last one can be marked as the end
			List<int> moves = null;
			var clock = Stopwatch.StartNew();
			while (outcome == null && decisions < LongestFight) {
				bool graded = decisions % GradeEvery == 0;
				var observation = graded && file != null ? Observation.Read(player) : null; // before anything else changes the player
				float[] costs = graded ? Teacher.Costs(dice.Next(), GradeEvery) : null;
				int move = graded ? Teacher.Choose(costs, Headless.Move) : Teacher.Planned(decisions % GradeEvery);
				if (student != null) {
					if (!AiPlay.WaitForReply(5000)) throw new Exception("the student stopped answering: " + AiPlay.Status);
					move = AiPlay.CurrentAction;
				}
				else if (mistakes) {
					if (slip == 0 && dice.NextDouble() < SlipChance)
						(slip, slipped) = (SlipDecisions, dice.Next(9));
					if (slip > 0)
						(slip, move) = (slip - 1, slipped);
				}
				if (observation != null) {
					if (step != null) file.WriteLine(step);
					step = Episode.Step(Main.GameUpdateCount, observation, move, student == null ? "teacher" : "student");
					step["move_odds"] = Odds(costs);
					step["moves"] = moves = new();
					moments++;
				}
				moves?.Add(move);
				outcome = Play(move, start, boss, ref hits, ref damage);
				if (++decisions % 200 == 0)
					Say($"  {decisions}: {clock.Elapsed.TotalMilliseconds / decisions:0} ms per decision, hp {player.statLife}, boss {BossHealth}, {hits} hits, x {player.position.X / 16:0}");
			}
			outcome ??= "timeout";
			double minutes = decisions / 1200.0;
			if (file != null) {
				step[FightOutcome.IsTerminal(outcome) ? "terminated" : "truncated"] = true;
				file.WriteLine(step);
				file.WriteLine(new Dictionary<string, object> { ["record_type"] = "episode_summary", ["outcome"] = outcome, ["total_steps"] = moments,
					["duration_sec"] = decisions / 20.0, ["player_died"] = player.dead, ["hits"] = hits });
				file.Finish();
			}
			Say($"{id}: {outcome} after {minutes * 60:0} s, {hits} hits ({hits / minutes:0.00} per minute), damage {damage}, hp {player.statLife}, boss {BossHealth}, "
				+ $"{clock.Elapsed.TotalMilliseconds / decisions:0} ms per decision, {(double)(Teacher.Ticks - before) / decisions:0} ticks ahead");
		}

		/// <summary>Brings the boss, and returns the tick.</summary>
		internal static uint StartFight(BossLoadouts.Preset preset, Random dice)
		{
			// Any time of day, as in the recordings. A boss that needs the night sets it in BossLoadouts.Apply.
			double hour = dice.NextDouble() * (Main.dayLength + Main.nightLength);
			(Main.dayTime, Main.time) = hour < Main.dayLength ? (true, hour) : (false, hour - Main.dayLength);
			// The boss's timers must not start at the same tick in every fight, or the saved moments always catch them at the same points.
			for (int wait = dice.Next(MoveActions.DecisionTicks); wait > 0; wait--) Headless.Tick();
			BossLoadouts.Apply(preset);
			uint start = Main.GameUpdateCount;
			for (int wait = dice.Next(GradeEvery); wait >= 0; wait--)
				do Headless.Tick(); while (Main.GameUpdateCount % MoveActions.DecisionTicks != 0);
			return start;
		}

		/// <summary>Presses the move for one decision. Returns how the fight ended, or null.</summary>
		internal static string Play(int move, uint start, string boss, ref int hits, ref int damage)
		{
			Headless.Move = move;
			string outcome = null;
			for (int t = 0; t < MoveActions.DecisionTicks && outcome == null; t++) {
				TeacherPlayer.Damage = 0;
				Headless.Tick();
				if (TeacherPlayer.Damage > 0) { hits++; damage += TeacherPlayer.Damage; }
				outcome = FightOutcome.Check(true, start, boss, player);
			}
			return outcome;
		}

		static void StartStudent(string checkpoint, int seed)
		{
			if (!AiPlay.Enabled) { // it stays on for this game's next fights
				AiPlayConfig.Instance.CheckpointPath = checkpoint;
				AiPlay.Toggle();
			}
			AiPlay.Send(player); // the first observation, which starts the model
			if (!AiPlay.Reseed(seed, 60_000)) throw new Exception("the student didn't start: " + AiPlay.Status);
		}
	}
}
