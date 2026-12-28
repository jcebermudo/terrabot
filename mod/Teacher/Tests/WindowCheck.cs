using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.IO;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Is a fight without a window the same as in the normal game? "headless.py window" plays one fight per boss twice:
	///   1. Without a window, as for a dataset: the teacher plays. Its moves and every tick of the fight go to a file.
	///   2. In a normal game with its window, started by itself: the same moves, without the teacher. Every tick must be the same.
	/// At the end the window plays one fight with a wrong move in it. That must be noticed, or the check says nothing.
	///
	/// Both sides run the code below, draw from the same seeds (<see cref="RepeatableFight.SeedRandom"/>) and start at the same time of
	/// day. The town's NPCs are taken out, because they wander around before the fight and take the first places in the list of NPCs.
	/// Only when headless.py starts the game. In a game that a person starts, nothing here ever runs.
	/// </summary>
	public class WindowCheck : ModSystem
	{
		/// <summary>The folder with the fights that a game with a window has to play again, or null.</summary>
		static readonly string folder = Environment.GetEnvironmentVariable("TERRABOT_WINDOW");
		static readonly bool normalSpeed = Environment.GetEnvironmentVariable("TERRABOT_NORMAL_SPEED") == "1";
		internal static bool Window => !string.IsNullOrEmpty(folder);

		internal static bool Running { get; private set; }
		/// <summary>From the reset until the fight is over.</summary>
		internal static bool Fighting { get; private set; }
		internal static bool FastNow => Window && Running && !normalSpeed;

		const int LongestFight = 6 * 60 * 60;
		static BossLoadouts.Preset preset;
		static string path;
		static int seed, wrongMove; // the decision to play wrong on purpose, or -1
		static uint start;
		static Random dice;
		static List<byte> moves;
		static FightTrace trace, saved; // saved: the fight without a window, null while it is being played
		static Queue<string> left;
		static bool failed;

		static void Say(string text) => Console.WriteLine("T " + text);

		/// <summary>The job "window BOSS SEED FILE" of <see cref="HeadlessJobs"/>.</summary>
		internal static void Record(BossLoadouts.Preset boss, int number, string file)
		{
			(preset, seed, path, saved, wrongMove, dice, moves) = (boss, number, file, null, -1, new Random(number), new());
			Running = AutoCombat.Enabled = true;
			while (Running) {
				RepeatableFight.BeforeUpdate();
				Headless.Tick();
			}
		}

		/// <summary>The same world, time, weather and player for every fight. The world comes from its file again, because plants grow
		/// all the time, and cutting one rolls the dice and may let a critter out.</summary>
		static void StartOver()
		{
			WorldGen.serverLoadWorldCallBack();
			Headless.ResetWorldDice();
			foreach (NPC npc in Main.npc) npc.active &= !npc.townNPC;
			(Main.dayTime, Main.time, Main.raining, Main.windSpeedCurrent, Main.windSpeedTarget) = (true, 27000, false, 0, 0);
			(Main.rainTime, Main.maxRaining, Main.cloudAlpha) = (0, 0, 0);
			RepeatableFight.SaveStart(Headless.NewPlayer()); // after the world, because loading it clears this
			RepeatableFight.ResetFight(preset, seed);
		}

		public override void PreUpdateEntities()
		{
			if (Window && !Running && !Main.gameMenu && left == null) {
				left = new(Directory.GetFiles(folder, "*.fight").Order());
				Running = AutoCombat.Enabled = true;
				Next();
			}
			if (!Running)
				return;
			if (!Fighting) {
				if (Main.GameUpdateCount % RepeatableFight.AlignTicks != 0 || Main.LocalPlayer.dead)
					return;
				StartOver();
				(Fighting, trace, start, Headless.Move) = (true, null, Main.GameUpdateCount, 0); // the count starts again with the world
			}
			RepeatableFight.RestoreWeather();
			RepeatableFight.SeedRandom(6);
			if (Main.GameUpdateCount - start == RepeatableFight.SettleTicks) {
				trace = new FightTrace();
				BossLoadouts.Apply(preset);
			}
			if (trace != null && trace.Ticks % MoveActions.DecisionTicks == 0)
				Headless.Move = NextMove(trace.Ticks / MoveActions.DecisionTicks);
		}

		static int NextMove(int decision)
		{
			if (saved == null) {
				const int gradeEvery = 4; // as in the fights for a dataset
				moves.Add((byte)(decision % gradeEvery == 0 ? Teacher.Choose(Teacher.Costs(dice.Next(), gradeEvery), Headless.Move) : Teacher.Planned(decision % gradeEvery)));
			}
			int move = moves[Math.Min(decision, moves.Count - 1)];
			return decision == wrongMove ? (move + 1) % 9 : move;
		}

		public override void PostUpdateEverything()
		{
			if (!Fighting || trace == null)
				return;
			trace.Add(Main.LocalPlayer);
			if (Window && trace.Ticks % 3600 == 0)
				Say($"{preset.Name}: {trace.Ticks} ticks played"); // headless.py closes a window that says nothing for 3 minutes
			trace.Outcome = FightOutcome.Check(BossSeen(), start + RepeatableFight.SettleTicks, Recorder.BossId(preset), Main.LocalPlayer);
			if (trace.Outcome == null && trace.Ticks >= LongestFight)
				trace.Outcome = Evaluation.Timeout;
			if (trace.Outcome == null)
				return;
			Fighting = bossSeen = false;
			BossLoop.ClearFight();
			if (saved == null)
				Save();
			else
				Compare();
		}

		static bool bossSeen;
		static bool BossSeen() => bossSeen |= BossKills.AnyAlive(Recorder.BossId(preset));

		static void Save()
		{
			if (trace.Outcome is FightOutcome.Stopped or FightOutcome.BossDespawn) // two empty arenas are always the same
				throw new Exception($"{preset.Name} didn't come or didn't stay, so there is no fight to compare");
			using (var file = new BinaryWriter(File.Create(path))) {
				file.Write(Recorder.BossId(preset));
				file.Write(seed);
				file.Write(moves.Count);
				file.Write(moves.ToArray());
				trace.Write(file);
			}
			Say($"{preset.Name}: played without a window, {trace.Outcome} after {trace.Ticks} ticks");
			Running = false;
		}

		static void Compare()
		{
			var difference = FightTrace.FirstDifference(saved, trace);
			bool good = (difference == null) == (wrongMove < 0);
			failed |= !good;
			Say($"{preset.Name}{(wrongMove < 0 ? "" : ", with a wrong move on purpose")}: "
				+ (difference is { } d ? $"different from tick {d.Tick} of {saved.Ticks}: {d.What}" : $"all {trace.Ticks} ticks are the same, {trace.Outcome}")
				+ (good ? "" : "  <- WRONG"));
			Next();
		}

		static void Next()
		{
			if (left.Count > 0)
				(path, wrongMove) = (left.Dequeue(), -1);
			else if (wrongMove < 0 && path != null)
				wrongMove = moves.Count / 2;
			else {
				Console.WriteLine(path == null ? "HEADLESS FAILED: no fights to play" : failed ? "HEADLESS FAILED: a fight isn't the same with a window" : "HEADLESS DONE");
				(Running, left) = (false, new()); // headless.py closes the window now
				return;
			}
			using var file = new BinaryReader(File.OpenRead(path));
			string boss = file.ReadString();
			preset = BossLoadouts.Presets.First(p => Recorder.BossId(p) == boss);
			seed = file.ReadInt32();
			moves = new(file.ReadBytes(file.ReadInt32()));
			saved = FightTrace.Read(file);
		}

		// The game with a window: past the menus into the world, with a new player that is never saved.
		public override void Load()
		{
			if (!Window)
				return;
			var active = typeof(Game).GetField("<IsActive>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance);
			int menuTicks = 0;
			On_Main.DoUpdate += (On_Main.orig_DoUpdate orig, Main self, ref GameTime time) => {
				active?.SetValue(self, true); // the game pauses while another window is in front
				if (Main.gameMenu && ready && ++menuTicks == 60)
					EnterWorld();
				orig(self, ref time);
			};
			// The one place where only a window rolls the fight's dice: explosions around the Moon Lord after it is beaten. The game
			// leaves them out on a server, so for that moment this is one.
			On_NPC.VanillaAI += (orig, self) => {
				Main.dedServ = Fighting && self.type == NPCID.MoonLordCore;
				orig(self);
				Main.dedServ = false;
			};
		}

		static bool ready;
		public override void PostSetupContent() => ready = true;

		static void EnterWorld()
		{
			var file = new PlayerFileData(Main.GetPlayerPathFromName("Teacher", false), false) {
				Metadata = FileMetadata.FromCurrentSettings(FileType.Player), Player = Headless.NewPlayer() };
			file.SetAsActive();
			Main.ActiveWorldFileData = WorldFile.GetAllMetadata(Directory.GetFiles(Main.WorldPath, "*.wld")[0], false);
			Main.menuMode = 10;
			WorldGen.playWorld();
		}
	}
}
