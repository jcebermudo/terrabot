using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.Utilities;

namespace TerrabotStateTracker
{
	/// <summary>
	/// The panel's "Check fast mode" button: plays the same fights at normal and at fast speed, and compares every tick.
	///
	/// Fights normally differ because the game and the policy draw random numbers. Here both draw from a seed, and every
	/// fight starts from the same player state, so the same seed should give the same fight. For each boss and seed:
	///   1. Fast, twice. They must match, or a fight can't be repeated and the check says nothing.
	///   2. Fast without waiting for the policy's replies. It must NOT match: this shows the check notices a real fault.
	///   3. Normal speed. It must match the fast fight.
	///   4. Only if 3 fails: normal speed again, to tell a fast mode fault from a fight that doesn't repeat at normal speed.
	///
	/// Held equal at both speeds, so not tested: graphics quality (kept at 1), and when the surroundings are scanned for
	/// biomes and campfires (every tick here; every 5th drawn frame in normal play, starting at any tick).
	/// Wind and rain stay as they were at the start. Falling stars are off: their dice come after dust and plant growth all over the world, which never repeat.
	/// </summary>
	public class FastCheck : ModSystem
	{
		static readonly string[] BossNames = { "Eye of Cthulhu", "Eater of Worlds" };
		const int Seeds = 3;
		/// <summary>Fights start on a multiple of this, so "every Nth tick" rules line up between fights.</summary>
		internal const int AlignTicks = 360;
		/// <summary>From the reset to the boss, for the camera to come to rest at the arena.</summary>
		internal const int SettleTicks = 180;
		const int StartupLimitTicks = 60 * 60;
		const int TimeLimitTicks = 6 * 60 * 60;
		const int ReplyLimitMs = 5000;

		public enum Mode { Fast, FastAgain, NoWaiting, Normal, NormalAgain }

		public static bool Running { get; private set; }
		/// <summary>Everything except the normal-speed fights runs fast, the waits between fights too.</summary>
		public static bool FastNow => Running && ready && !(inFight && mode is Mode.Normal or Mode.NormalAgain);

		static bool ready;   // the model has loaded
		static bool inFight; // from the reset until the fight is over
		static bool Seeded => Running && inFight || WindowCheck.Fighting;
		static bool aiWasOn;
		static bool bossSeen;
		static uint startupTick, resetTick, fightTick;
		static uint scannedTick;
		static int bossIndex, seed;
		static Mode mode;
		static BossLoadouts.Preset preset;
		static FightTrace trace;
		static readonly Dictionary<Mode, FightTrace> traces = new(); // this boss and seed
		static FastCheckReport report;
		static List<(FieldInfo Field, object Value)> playerStart;
		static Action restoreTime, restoreWeather;
		static readonly UnifiedRandom visuals = new();
		static float starfallBoost;

		public static string Label => Running ? "Stop the check" : "Check fast mode (about 20 min)";
		public static string Progress => !ready ? "Loading the model..."
			: $"{BossNames[bossIndex]} {seed}/{Seeds}: {FastCheckReport.Name(mode)}";

		/// <summary>
		/// How many random numbers dust, gore and the numbers shown for a hit draw depends on what is on screen and how much of it
		/// there already is (without a window there are no such numbers), so in a check they get their own generator. Otherwise they would change the dice of the boss that made them.
		/// </summary>
		public override void Load()
		{
			On_Dust.NewDust += (orig, position, width, height, type, speedX, speedY, alpha, color, scale) =>
				WithVisualRandom(() => orig(position, width, height, type, speedX, speedY, alpha, color, scale));
			On_Gore.NewGore_IEntitySource_Vector2_Vector2_int_float += (orig, source, position, velocity, type, scale) =>
				WithVisualRandom(() => orig(source, position, velocity, type, scale));
			On_CombatText.NewText_Rectangle_Color_string_bool_bool += (orig, location, color, text, dramatic, dot) => // the numbers when something is hit
				WithVisualRandom(() => orig(location, color, text, dramatic, dot));
		}

		static int WithVisualRandom(Func<int> make)
		{
			if (!Seeded)
				return make();
			UnifiedRandom fight = Main.rand;
			Main.rand = visuals;
			int made = make();
			Main.rand = fight;
			return made;
		}

		public static void Toggle()
		{
			if (Running)
				Finish("stopped from the panel");
			else
				Start();
		}

		static BossLoadouts.Preset PresetOf(string name) => BossLoadouts.Presets.First(p => p.Name == name);

		static void Start()
		{
			foreach (string name in BossNames)
				if (Evaluation.Problem(PresetOf(name)) is string problem) {
					RecorderChat.Error($"Check not started: {problem}");
					return;
				}
			if (Main.FrameSkipMode == Terraria.Enums.FrameSkipMode.On) { // a lagging normal fight would then skip drawing, as fast mode does
				RecorderChat.Error("Check not started: set Frame Skip to Subtle or Off in the video settings first.");
				return;
			}
			if (BossLoop.Enabled)
				BossLoop.Toggle();
			aiWasOn = AiPlay.Enabled;
			if (AiPlay.Enabled)
				AiPlay.Toggle();
			AiPlay.Toggle(); // restarted, so it plays the model the panel shows
			if (!AiPlay.Enabled)
				return;

			ready = inFight = false;
			bossIndex = 0;
			seed = 1;
			mode = Mode.Fast;
			traces.Clear();
			playerStart = null;
			report = new FastCheckReport();
			startupTick = Main.GameUpdateCount;
			starfallBoost = Star.starfallBoost;
			Running = true;
		}

		public override void PreUpdateEntities()
		{
			if (!Running)
				return;
			if (!AiPlay.Enabled || BossLoop.Enabled) {
				Finish(AiPlay.Enabled ? "Loop was turned on" : "AI play was turned off");
				return;
			}
			if (!ready) {
				if (Main.GameUpdateCount - startupTick > StartupLimitTicks)
					Finish($"the AI didn't start ({AiPlay.Status})");
				ready = AiPlay.Playing;
				return;
			}
			if (inFight)
				restoreWeather(); // after the game's own weather step, whose timers carry over from fight to fight
			SeedRandom(6);
			if (!inFight) {
				if (!Main.LocalPlayer.dead && Main.GameUpdateCount % AlignTicks == 0)
					Reset();
			}
			else if (Main.GameUpdateCount - resetTick == SettleTicks) {
				fightTick = Main.GameUpdateCount;
				bossSeen = false;
				trace = new FightTrace();
				if (!BossLoadouts.Apply(preset))
					Finish("the fight couldn't start");
			}
		}

		static void Reset()
		{
			ResetFight(PresetOf(BossNames[bossIndex]), seed);
			if (!AiPlay.Reseed(seed, ReplyLimitMs)) {
				Finish($"the AI stopped answering ({AiPlay.Status})");
				return;
			}
			trace = null;
			inFight = true;
			SeedRandom(0);
		}

		internal static void RestoreWeather() => restoreWeather();

		/// <summary>Puts everything a fight depends on back to the same start.</summary>
		internal static void ResetFight(BossLoadouts.Preset boss, int number)
		{
			Player player = Main.LocalPlayer;
			(preset, seed, resetTick) = (boss, number, Main.GameUpdateCount);
			BossLoop.ClearFight();
			foreach (Item item in Main.item) // a heart left by the last fight would heal in this one
				item.active = false;

			if (playerStart == null)
				SaveStart(player);
			foreach (var (field, value) in playerStart)
				field.SetValue(player, value is Array array ? array.Clone() : value);
			restoreTime();
			restoreWeather();
			foreach (NPC npc in Main.npc) // critters come and go, which would shift the slot the boss gets
				if (npc.CountsAsACritter)
					npc.active = false;
			ArenaSystem.GoToArenaOf(preset.Name, player, toSpawn: true);
			player.ForceUpdateBiomes(); // the last scan was where the last fight ended, maybe near other campfires
			BossLoop.ResetPlayer(player);
			ModContent.GetInstance<EncounterTracker>().ClearWorld();
			ModContent.GetInstance<BossStateTracker>().ClearWorld();
			BossLoadouts.GiveLoadout(player, preset); // now, so the ticks before the boss are the same in every fight too
		}

		/// <summary>
		/// Copies every plain value on the player (numbers, flags, vectors, and arrays of them): velocity, regeneration
		/// counters, cooldowns, jump state and so on. Items and other objects are left alone; Apply replaces the loadout.
		/// </summary>
		internal static void SaveStart(Player player)
		{
			playerStart = new();
			for (Type type = typeof(Player); type != typeof(object); type = type.BaseType)
				foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)) {
					Type value = field.FieldType.IsArray ? field.FieldType.GetElementType() : field.FieldType;
					if (field.IsInitOnly || !IsPlainValue(value))
						continue;
					object now = field.GetValue(player);
					playerStart.Add((field, now is Array array ? array.Clone() : now));
				}

			var (time, day, wind, windTarget) = (Main.time, Main.dayTime, Main.windSpeedCurrent, Main.windSpeedTarget);
			var (raining, rainTime, maxRaining, clouds) = (Main.raining, Main.rainTime, Main.maxRaining, Main.cloudAlpha);
			restoreTime = () => (Main.time, Main.dayTime) = (time, day);
			restoreWeather = () => {
				(Main.windSpeedCurrent, Main.windSpeedTarget) = (wind, windTarget);
				(Main.raining, Main.rainTime, Main.maxRaining, Main.cloudAlpha) = (raining, rainTime, maxRaining, clouds);
			};
		}

		static bool IsPlainValue(Type type) => type.IsValueType && !type.IsPointer && !type.IsByRefLike
			&& !(bool)typeof(RuntimeHelpers).GetMethod(nameof(RuntimeHelpers.IsReferenceOrContainsReferences))
				.MakeGenericMethod(type).Invoke(null, null);

		/// <summary>Called by FastForward before every update, at both speeds.</summary>
		internal static void BeforeUpdate()
		{
			if (!Seeded)
				return;
			Main.gfxQuality = 1f;
			Star.starfallBoost = 0f;
			if (scannedTick != Main.GameUpdateCount) { // at normal speed most calls only wait for the next tick
				scannedTick = Main.GameUpdateCount;
				Main.LocalPlayer.ForceUpdateBiomes();
			}
			SeedRandom(0);
		}

		/// <summary>
		/// A fresh random stream for this tick and this player, NPC or projectile. Drawing and visual effects use the same
		/// generator, and fast mode draws less, so one stream for the whole fight would drift apart for no real reason.
		/// </summary>
		internal static void SeedRandom(int who)
		{
			if (!Seeded && !Headless.Repeatable)
				return;
			uint h = unchecked((uint)seed * 73856093u ^ (Main.GameUpdateCount - resetTick) * 19349663u ^ (uint)who * 83492791u);
			h = unchecked((h ^ h >> 16) * 0x85ebca6bu);
			h = unchecked((h ^ h >> 13) * 0xc2b2ae35u);
			Main.rand = new UnifiedRandom((int)((h ^ h >> 16) & 0x7fffffff));
		}

		// The parts of an update that aren't one player, NPC or projectile. Dust in between draws a varying amount.
		public override void PreUpdateNPCs() => SeedRandom(2);
		public override void PreUpdateItems() => SeedRandom(3);
		public override void PreUpdateTime() => SeedRandom(4);
		public override void PreUpdateWorld() => SeedRandom(5);

		/// <summary>The policy's part of <see cref="Evaluation.AwaitMove"/>. Skipped on purpose in the fight with a fault.</summary>
		internal static void AwaitMove()
		{
			if (ready && inFight && mode != Mode.NoWaiting && !AiPlay.WaitForReply(ReplyLimitMs))
				Finish($"the AI stopped answering ({AiPlay.Status})");
		}

		public override void PostUpdateEverything()
		{
			if (!Running || trace == null)
				return;
			Player player = Main.LocalPlayer;
			trace.Add(player);
			string boss = Recorder.BossId(preset);
			bossSeen |= BossKills.AnyAlive(boss);
			string outcome = FightOutcome.Check(bossSeen, fightTick, boss, player);
			if (outcome == null && trace.Ticks >= TimeLimitTicks)
				outcome = Evaluation.Timeout;
			if (outcome == null)
				return;
			if (outcome == FightOutcome.Stopped) { // identical traces of an empty arena would count as a pass
				Finish("the boss didn't appear");
				return;
			}

			trace.Outcome = outcome;
			traces[mode] = trace;
			trace = null;
			inFight = false;
			BossLoop.ClearFight();
			Next();
		}

		/// <summary>Compares the fight that just ended and picks the next one.</summary>
		static void Next()
		{
			string boss = BossNames[bossIndex];
			void Compare(Mode a, Mode b) => report.Add(boss, seed, b, traces[a], traces[b]);
			switch (mode) {
				case Mode.Fast:
					mode = Mode.FastAgain;
					return;
				case Mode.FastAgain:
					Compare(Mode.Fast, Mode.FastAgain);
					if (!report.Last.Same) {
						Finish("the same fight didn't play out the same twice in fast mode");
						return;
					}
					mode = Mode.NoWaiting;
					return;
				case Mode.NoWaiting:
					Compare(Mode.Fast, Mode.NoWaiting);
					mode = Mode.Normal;
					return;
				case Mode.Normal:
					Compare(Mode.Fast, Mode.Normal);
					if (!report.Last.Same) {
						mode = Mode.NormalAgain;
						return;
					}
					break;
				case Mode.NormalAgain:
					Compare(Mode.Normal, Mode.NormalAgain);
					break;
			}

			traces.Clear();
			mode = Mode.Fast;
			report.Save("still running");
			if (++seed <= Seeds)
				return;
			seed = 1;
			if (++bossIndex < BossNames.Length)
				return;
			bossIndex = 0;
			Finish(null);
		}

		static void Finish(string problem)
		{
			bool midFight = inFight;
			Running = ready = inFight = false;
			trace = null;
			traces.Clear();
			playerStart = null;
			restoreTime = restoreWeather = null;
			Main.rand = new UnifiedRandom();
			Star.starfallBoost = starfallBoost;
			if (midFight)
				BossLoop.ClearFight();
			if (AiPlay.Enabled && !aiWasOn)
				AiPlay.Toggle();

			if (problem != null)
				RecorderChat.Warn($"Check ended early: {problem}.");
			if (report.Count > 0 && report.Save(problem) is string path)
				RecorderChat.Ok($"{report.Verdict(problem)} Saved to {path}");
		}

		public override void OnWorldUnload()
		{
			if (Running)
				Finish("the world was closed");
		}
	}

	/// <summary>Seeds each player, NPC and projectile update (<see cref="FastCheck.SeedRandom"/>). Does nothing outside a check.</summary>
	public class FastCheckPlayer : ModPlayer
	{
		public override void PreUpdate() => FastCheck.SeedRandom(1);
	}

	public class FastCheckNpc : GlobalNPC
	{
		public override bool PreAI(NPC npc)
		{
			FastCheck.SeedRandom(1000 + npc.whoAmI);
			return true;
		}
	}

	public class FastCheckProjectile : GlobalProjectile
	{
		public override bool PreAI(Projectile projectile)
		{
			FastCheck.SeedRandom(10_000 + projectile.whoAmI * 100 + projectile.numUpdates + 1); // some move several times a tick
			return true;
		}
	}
}
