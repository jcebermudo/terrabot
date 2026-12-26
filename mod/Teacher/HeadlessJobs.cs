using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Microsoft.Xna.Framework;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ID;
using Terraria.Utilities;

namespace TerrabotStateTracker
{
	/// <summary>
	/// What a run without a window can do (generator/headless.py starts them):
	///   fight BOSS SEED               the teacher plays a fight
	///   mistakes BOSS SEED            the same with mistakes on purpose: can the teacher get out of trouble, as it tells students to?
	///   make BOSS SEED FOLDER [PT]    a fight for a dataset, with the teacher's grades: the teacher plays, or the student in PT
	///   replay BOSS SEED FILE         plays a fight from a dataset again without the teacher, and compares every saved number
	///   window BOSS SEED FILE         the teacher plays a fight that a game with a window then plays again (WindowCheck)
	///   evaluate BOSS PT              the panel's Evaluate button with the student in PT, and its report
	///   same, exact, leaks BOSS [N]   checks that playing ahead is right
	///   grading BOSS                  checks the points of the penalties
	/// </summary>
	static class HeadlessJobs
	{
		static Player player => Main.LocalPlayer;
		static bool BossAlive => Main.npc.Any(n => n.active && TargetPicker.IsBossPart(n));
		static int BossHealth => Main.npc.Where(n => n.active && TargetPicker.IsBossPart(n)).Sum(n => n.life);
		static readonly Random pick = new(1);

		static void Say(string text) => Console.WriteLine("T " + text);

		public static void Run(string[] job)
		{
			int number = job.Length > 2 && int.TryParse(job[2], out int n) ? n : 1;
			Main.rand = job[0] == "evaluate" ? new() : new(number); // the same run every time, but no two evaluations are the same
			for (int i = 0; i < 60; i++) Headless.Tick(); // the player lands
			var preset = BossLoadouts.Presets.FirstOrDefault(p => Recorder.BossId(p) == job[1])
				?? throw new Exception($"no loadout for {job[1]}, only for {string.Join(", ", BossLoadouts.Presets.Select(Recorder.BossId))}");
			AutoCombat.Enabled = true;
			if (job[0] is "fight" or "mistakes" or "make") {
				Fight(preset, number, job.ElementAtOrDefault(3), job.ElementAtOrDefault(4), job[0] == "mistakes");
				return;
			}
			if (job[0] == "replay") {
				Replay(preset, number, job[3]);
				return;
			}
			if (job[0] == "window") {
				WindowCheck.Record(preset, number, job[3]);
				return;
			}
			if (job[0] == "evaluate") {
				Evaluate(preset, job[2]);
				return;
			}
			BossLoadouts.Apply(preset);
			for (int i = 0; i < 180; i++) Headless.Tick();
			switch (job[0]) {
				case "same": Same(number); break;
				case "exact": Exact(number); break;
				case "leaks": Leaks(); break;
				case "grading": Grading(); break;
				default: throw new Exception($"no job called {job[0]}");
			}
		}

		/// <summary>The panel's Evaluate button, as fast as the game can run. Its report goes to evals/.</summary>
		static void Evaluate(BossLoadouts.Preset preset, string model)
		{
			Headless.Move = -1; // the model decides
			AiPlayConfig.Instance.CheckpointPath = model;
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
		const int GradeEvery = 4, LongestFight = 7200;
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
					step = Episode.Step(Main.GameUpdateCount, observation, move, "teacher");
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
		static uint StartFight(BossLoadouts.Preset preset, Random dice)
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
		static string Play(int move, uint start, string boss, ref int hits, ref int damage)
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

		/// <summary>Plays a saved fight again with the same moves and dice, but without the teacher or a student. Every saved number
		/// must be what the game has at that moment, or the teacher's thinking has changed the fight or what is saved of it.</summary>
		static void Replay(BossLoadouts.Preset preset, int seed, string path)
		{
			using var file = new StreamReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
			uint start = StartFight(preset, new Random(seed));
			int moments = 0, hits = 0, damage = 0;
			string outcome = null, name = Path.GetFileName(path);
			while (file.ReadLine() is { } line) {
				JsonElement saved = JsonDocument.Parse(line).RootElement;
				if (saved.TryGetProperty("observation", out JsonElement observation)) {
					string now = JsonSerializer.Serialize(Observation.Read(player), EpisodeFile.Json);
					if (now != observation.GetRawText())
						throw new Exception($"{name}, moment {moments}: {Difference("", observation, JsonDocument.Parse(now).RootElement)}");
					moments++;
					foreach (JsonElement move in saved.GetProperty("moves").EnumerateArray())
						outcome = Play(move.GetInt32(), start, Recorder.BossId(preset), ref hits, ref damage);
				}
				else if (saved.TryGetProperty("outcome", out JsonElement end) && (end.GetString() != (outcome ?? "timeout") || saved.GetProperty("hits").GetInt32() != hits))
					throw new Exception($"{name} ended with {end.GetString()} and {saved.GetProperty("hits")} hits, but now with {outcome ?? "timeout"} and {hits}");
			}
			Say($"replay: {name}, all {moments} moments are the same, {outcome ?? "timeout"}");
		}

		/// <summary>The first value that isn't the same.</summary>
		static string Difference(string path, JsonElement saved, JsonElement now)
		{
			if (saved.ValueKind == JsonValueKind.Object && now.ValueKind == JsonValueKind.Object)
				return saved.EnumerateObject().Zip(now.EnumerateObject()).Where(p => p.First.Value.GetRawText() != p.Second.Value.GetRawText())
					.Select(p => Difference($"{path}.{p.First.Name}", p.First.Value, p.Second.Value)).FirstOrDefault() ?? path;
			if (saved.ValueKind == JsonValueKind.Array && now.ValueKind == JsonValueKind.Array && saved.GetArrayLength() == now.GetArrayLength())
				return Enumerable.Range(0, saved.GetArrayLength()).Where(i => saved[i].GetRawText() != now[i].GetRawText())
					.Select(i => Difference($"{path}[{i}]", saved[i], now[i])).FirstOrDefault() ?? path;
			return $"{path[1..]} is saved as {saved.GetRawText()}, but in the game it is {now.GetRawText()}";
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

		/// <summary>Plays the same 2 seconds with <see cref="Teacher.Step"/> and with the whole game, all through a fight. The
		/// player starts each time with full health and the boss with a little less, so that all its phases come by.</summary>
		static void Same(int count)
		{
			int same = 0, done = 0;
			var start = new Snapshot();
			Headless.Repeatable = true;
			// What a play-ahead leaves out, on purpose, must not make the rest differ: falling stars, the town's NPCs, and the dice
			// of the work it skips.
			foreach (NPC npc in Main.npc) npc.active &= !npc.townNPC;
			SkippedWorkRollsItsOwnDice();
			int deaths = player.numberOfDeathsPVE;
			for (; done < count && BossAlive; done++) {
				player.statLife = player.statLifeMax2;
				foreach (NPC npc in Main.npc)
					if (npc.active && !npc.friendly && !npc.dontTakeDamage)
						npc.life = Math.Min(npc.life, Math.Max(1, npc.lifeMax * (count - done) / count));
				int[] moves = Enumerable.Range(0, 12).Select(_ => pick.Next(9)).ToArray();
				FightTrace a = new(), b = new();
				start.Save();
				Headless.Thinking = true; // with the shortcuts
				for (int t = 0; t < 120; t++) { Teacher.Step(moves[t / 10]); a.Add(player); }
				Headless.Thinking = false;
				start.Restore();
				for (int t = 0; t < 120; t++) { Star.starfallBoost = 0; Headless.Move = moves[t / 10]; Headless.Tick(); b.Add(player); }
				if (player.numberOfDeathsPVE > deaths)
					break; // playing ahead goes on past a death, on purpose
				if (FightTrace.FirstDifference(a, b) is { } difference)
					Say($"  window {done}: tick {difference.Tick}, {difference.What}");
				else same++;
			}
			Say($"same: {same} of {done}, hp {player.statLife}, boss {BossHealth}");
			if (done < count / 3) throw new Exception("the fight was over too soon to say much");
			if (done - same > done / 10) throw new Exception("playing ahead isn't like the game");
		}

		static void SkippedWorkRollsItsOwnDice()
		{
			var dice = new Stack<UnifiedRandom>();
			foreach (var (type, names) in new[] {
				(typeof(WorldGen), new[] { "KillTile", "TileFrame", "PlaceTile" }), (typeof(Item), new[] { "NewItem_Inner" }), (typeof(NPC), new[] { "NPCLoot" }),
				(typeof(Projectile), new[] { "UpdateEnchantmentVisuals" }),
				(typeof(Player), new[] { "GrabItems", "PlayerFrame", "UpdateDyes", "UpdateVisibleAccessories", "UpdateSocialShadow", "UpdatePet",
					"UpdatePetLight", "UpdateBiomes", "UpdateLuck", "PurgeDD2EnergyCrystals" }) })
				foreach (MethodInfo method in type.GetMethods((BindingFlags)60).Where(m => names.Contains(m.Name) && m.DeclaringType == type))
					hooks.Add(new ILHook(method, il => {
						var code = new ILCursor(il);
						code.EmitDelegate(() => { dice.Push(Main.rand); if (Headless.Repeatable) Main.rand = new UnifiedRandom(1); });
						while (code.TryGotoNext(MoveType.AfterLabel, i => i.MatchRet())) {
							code.EmitDelegate(() => { Main.rand = dice.Pop(); });
							code.Index++;
						}
					}));
		}
		static readonly List<ILHook> hooks = new(); // a hook that nothing holds is removed

		/// <summary>Shared beginnings and early stops must give the grades of playing every plan to its end.</summary>
		static void Exact(int count)
		{
			int wrong = 0, done = 0;
			double fast = 0, slow = 0;
			for (; done < count && !player.dead && BossAlive; done++) {
				byte[] before = Teacher.LastPlan;
				int seed = pick.Next();
				var clock = Stopwatch.StartNew();
				float[] costs = Teacher.Costs(seed);
				fast += clock.Elapsed.TotalMilliseconds;
				clock.Restart();
				float[] all = Teacher.CostsTheLongWay(seed, before);
				slow += clock.Elapsed.TotalMilliseconds;
				float limit = all.Min() + Teacher.Cutoff;
				if (Enumerable.Range(0, 9).Any(m => Math.Abs(costs[m] - Math.Min(all[m], limit)) > 1e-3)) {
					wrong++;
					Say($"  {done}: {string.Join(" ", costs.Select(c => c.ToString("0.000")))} | {string.Join(" ", all.Select(c => c.ToString("0.000")))}");
				}
				Headless.Move = pick.Next(3) == 0 ? pick.Next(9) : Teacher.Choose(costs, Headless.Move); // some bad moves, for harder moments
				for (int t = 0; t < 30; t++) Headless.Tick();
			}
			Say($"exact: {wrong} of {done} wrong, {Teacher.PlanCount} plans, {fast / done:0} ms per decision against {slow / done:0} the long way");
			if (done < count / 3) throw new Exception("the fight was over too soon to say much");
			if (wrong > 0) throw new Exception("the fast grades are wrong");
			if (Teacher.PlanCount != 200) throw new Exception("the README says 200 plans");
		}

		/// <summary>The points must be as in generator/README.md, "How a move is graded": for distance, when the boss can't be shot,
		/// for falls, and for burning.</summary>
		static void Grading()
		{
			NPC boss = Main.npc.First(n => n.active && TargetPicker.IsBossPart(n));
			foreach (NPC npc in Main.npc) npc.active = npc == boss;
			foreach (Projectile shot in Main.projectile) shot.active = false;
			boss.active = false;
			player.AddBuff(BuffID.CursedInferno, 120);
			(int full, float lost) = (player.statLife, 0);
			Headless.Thinking = true;
			for (int t = 0; t < 120; t++) {
				TeacherPlayer.Damage = 0;
				Teacher.Step(0);
				lost += Teacher.HealthLost(player);
			}
			Headless.Thinking = false;
			if (lost < 20 || Math.Abs(full - player.statLife - lost) > 1.1f) throw new Exception($"burning took {full - player.statLife} health and counts as {lost:0.0}");
			boss.active = true;
			player.immuneTime = 0;
			boss.damage = 1; // the Moon Lord's body does none
			void Check(string what, float tiles, float left, float points)
			{
				boss.position = new Vector2(left, player.Center.Y - boss.height / 2f);
				float got = Teacher.PositionPenalty(player);
				if (Math.Abs(got - points) > 0.03f) throw new Exception($"{what} {tiles} tiles costs {got:0.00}, not {points}");
			}
			foreach (var (gap, points) in new[] { (10f, 0f), (7.5f, 0.6f), (5f, 2.5f), (2.5f, 5.6f), (0f, 10f) })
				Check("a gap of", gap, player.position.X + player.width + gap * 16, points);
			foreach (var (sideways, points) in new[] { (30f, 0f), (37.5f, 0.6f), (45f, 2.5f), (52.5f, 5.6f), (60f, 10f), (75f, 22.5f) })
				Check("being away", sideways, player.Center.X + sideways * 16 - boss.width / 2f, points);
			void Shot(string what, float right, float up, bool can)
			{
				boss.Center = player.Center + new Vector2(right, -up) * 16;
				if (Teacher.CanShoot(player) != can) throw new Exception($"a boss {what} counts as {(can ? "impossible" : "possible")} to shoot");
			}
			(int x, int y) = ((int)player.Center.X / 16, (int)player.Center.Y / 16);
			for (int i = 0; i < 40 * 30; i++) // a wall right next to the player also blocks the line of sight, as beside Golem's start
				Main.tile[x - 5 + i % 40, y - 20 + i / 40].ClearTile();
			Shot("in the open", 20, 5, true);
			Shot("beside the screen", 65, 5, false);
			Shot("above the screen", 20, 40, false);
			for (int i = -20; i < 10; i++) {
				Tile wall = Main.tile[x + 10, y + i];
				(wall.HasTile, wall.TileType) = (true, TileID.Stone);
			}
			Shot("behind a wall", 20, 5, false);
			(player.velocity.Y, player.fallStart, player.noFallDmg) = (1, (int)(player.position.Y / 16) - 40 - player.extraFall, false);
			foreach (var (wings, health) in new[] { ((Item)null, 150 - player.statDefense / 2), (new Item(), 0) }) {
				player.equippedWings = wings;
				if (Teacher.UnfinishedFall(player) != health) throw new Exception($"a fall of 40 tiles costs {Teacher.UnfinishedFall(player)} health, not {health}");
			}
			Say("grading: the points are those in the README");
		}

		static void Leaks()
		{
			var start = new Snapshot();
			void Ahead(int move)
			{
				Headless.Thinking = true;
				start.Save();
				for (int t = 0; t < 120; t++) Teacher.Step(move);
				start.Restore();
				Headless.Thinking = false;
			}
			Ahead(4);
			Ahead(4);
			// Fallen stars: one to pick up, one about to land. They come at night, and a play-ahead must not keep them.
			Item.NewItem(player.GetSource_FromThis(), player.Hitbox, ItemID.FallenStar, noGrabDelay: true);
			Projectile.NewProjectile(player.GetSource_FromThis(), player.Center - new Vector2(160, 160), new Vector2(0, 10), ProjectileID.FallingStar, 1000, 10, player.whoAmI);
			var before = LeakCheck.Fingerprint();
			Ahead(5);
			var leaks = LeakCheck.Differences(before, LeakCheck.Fingerprint()).ToList();
			Say($"leaks: {leaks.Count} of {before.Count}");
			foreach (string leak in leaks) Say("  " + leak);
		}
	}
}
