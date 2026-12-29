using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Graphics;
using Terraria.Graphics.Effects;
using Terraria.Graphics.Shaders;
using Terraria.ID;
using Terraria.IO;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Runs single-player boss fights without a window, from the shell. tModLoader's server mode loads the mod and the world
	/// without graphics or sound; where it would start listening for players, this takes over instead and never returns.
	/// Only when the environment variable TERRABOT_HEADLESS is 1 (headless/headless.py sets it and sends the jobs).
	/// </summary>
	public class Headless : ModSystem
	{
		public static readonly bool Active = Environment.GetEnvironmentVariable("TERRABOT_HEADLESS") == "1";

		/// <summary>The move being pressed, or -1 when the player or AI play decides.</summary>
		public static int Move { get; internal set; } = -1;
		/// <summary>True while the teacher plays ahead.</summary>
		public static bool Thinking { get; internal set; }
		/// <summary>Every player, NPC and shot draws from a seed of its own each tick, to compare two ways of playing on.</summary>
		internal static bool Repeatable;

		[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "_gameUpdateCount")]
		static extern ref uint GameUpdateCount(Main main);
		/// <summary>The game's own tick counter. It is read-only elsewhere.</summary>
		internal static uint TickCount { get => GameUpdateCount(null); set => GameUpdateCount(null) = value; }

		[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "noSpawnCycle")]
		internal static extern ref bool NoSpawnCycle(NPC npc);

		static Action<Stopwatch> updateWorld;
		static readonly Stopwatch unused = new();

		public override void Load()
		{
			if (Active || WindowCheck.Window) { // nothing is ever saved: not the player, not the world
				On_WorldGen.saveToonWhilePlaying += _ => { };
				On_WorldGen.SaveAndQuit += (_, _) => { };
				On_WorldFile.SaveWorld += _ => { };
			}
			if (!Active)
				return;
			On_Netplay.StartServer += _ => Run();
			On_Main.startDedInput += _ => { }; // the server's own reader would take the jobs
			// A play-ahead must not leave anything behind that Snapshot doesn't put back.
			On_Main.NewText_string_byte_byte_byte += (_, text, _, _, _) => { if (!Thinking) Console.WriteLine("game: " + text); };
			On_WorldGen.KillTile += (orig, i, j, fail, effectOnly, noItem) => { if (!Thinking) orig(i, j, fail, effectOnly, noItem); };
			On_Wiring.HitSwitch += (orig, i, j) => { // a pressure plate can set off a trap that kills, so it counts as losing all health
				if (Thinking) TeacherPlayer.Damage += Main.LocalPlayer.statLifeMax2;
				else orig(i, j);
			};
			Terraria.GameContent.On_DoorOpeningHelper.Update += (orig, self, player) => { if (!Thinking) orig(self, player); }; // doors open and close by themselves
			On_WorldGen.PlaceTile += (orig, i, j, type, mute, forced, plr, style) => !Thinking && orig(i, j, type, mute, forced, plr, style);
			On_WorldGen.TileFrame += (orig, i, j, resetFrame, noBreak) => { // with KillTile off, an object that should fall apart would call this forever
				if (!Thinking) orig(i, j, resetFrame, noBreak);
			};
			On_Item.NewItem_Inner += (orig, source, x, y, w, h, clone, type, stack, silent, prefix, noDelay, reverse) => // 400: "none was made"
				Thinking ? Main.maxItems : orig(source, x, y, w, h, clone, type, stack, silent, prefix, noDelay, reverse);
			On_Player.GrabItems += (orig, self, i) => { if (!Thinking) orig(self, i); };
			On_NPC.NPCLoot += (orig, self) => { if (!Thinking) orig(self); };
			On_Player.KillMe += (orig, self, source, damage, direction, pvp) => { if (!Thinking) orig(self, source, damage, direction, pvp); };
			// The average roll, so that luck doesn't decide between two plans.
			On_Main.DamageVar_float_int_float += (orig, damage, percent, luck) => Thinking && !Repeatable ? (int)Math.Round(damage) : orig(damage, percent, luck);
			Lighting.Mode = Terraria.Graphics.Light.LightMode.Color; // it's always dark, but gold critters look up the light to sparkle
			Shortcuts.Load();
		}

		static void Run()
		{
			Console.WriteLine("HEADLESS STARTED"); // headless.py waits for this: without the mod, the server would wait for players
			// headless.py ends the input when there are no more jobs. If it was killed, the input ends too, maybe during a fight.
			var jobs = new BlockingCollection<string>();
			string jobFile = Environment.GetEnvironmentVariable("TERRABOT_HEADLESS_JOB_FILE");
			if (string.IsNullOrEmpty(jobFile)) {
				new Thread(() => {
					while (Console.ReadLine() is { } job)
						jobs.Add(job);
					Environment.Exit(0);
				}) { IsBackground = true }.Start();
			}
			else {
				new Thread(() => {
					while (true) {
						if (File.Exists(jobFile)) {
							string job = File.ReadAllText(jobFile);
							File.Delete(jobFile);
							if (job == "QUIT") Environment.Exit(0);
							if (!string.IsNullOrWhiteSpace(job)) jobs.Add(job);
						}
						Thread.Sleep(10);
					}
				}) { IsBackground = true }.Start();
			}
			try {
				for (bool first = true; ; first = false) {
					string job = jobs.Take();
					if (!first)
						WorldGen.serverLoadWorldCallBack(); // the world as it is in the file, not as the last fight left it
					Start();
					HeadlessJobs.Run(job.Split('\t'));
					Console.WriteLine("HEADLESS DONE"); // headless.py answers with the next job
				}
			}
			catch (Exception e) {
				Console.WriteLine("HEADLESS FAILED: " + e);
				Environment.Exit(1);
			}
		}

		/// <summary>What the menus do before a single-player game starts.</summary>
		static void Start()
		{
			(Move, Repeatable, Teacher.LastPlan, AutoCombat.Target, AutoCombat.Enabled) = (0, false, null, null, false); // from the last fight
			ResetWorldDice();
			updateWorld = typeof(Main).GetMethod("DoUpdateInWorld", BindingFlags.NonPublic | BindingFlags.Instance)
				.CreateDelegate<Action<Stopwatch>>(Main.instance);
			Main.netMode = NetmodeID.SinglePlayer;
			Main.myPlayer = 0;
			Main.gameMenu = false;
			Main.hasFocus = true; // without it the game ignores the player's controls
			Main.ignoreErrors = false; // a broken update should stop the run, not be skipped
			Main.gfxQuality = 1f;
			(Main.screenWidth, Main.screenHeight) = (1920, 1080);
			Main.GameViewMatrix = new SpriteViewMatrix(null);
			Main.GameViewMatrix.SetViewportOverride(new Viewport(0, 0, Main.screenWidth, Main.screenHeight));
			Main.WaveQuality = 0;
			foreach (string effect in new[] { "Graveyard", "Sepia", "WaterDistortion", "HeatDistortion", "Sandstorm", "Blizzard" })
				Filters.Scene[effect] = new Filter(new ScreenShaderData("none")); // looked up by the player's zone checks, never drawn
			foreach (string sky in new[] { "Lantern", "Party", "Slime" })
				SkyManager.Instance[sky] = new NoSky(); // Lantern Night, a party and slime rain start by chance, and crash the game without one
			Player player = Main.player[0] = NewPlayer();
			player.Spawn(PlayerSpawnContext.SpawningIntoWorld);
			Camera(player);
		}

		/// <summary>A sky that only remembers whether it is on.</summary>
		class NoSky : CustomSky
		{
			bool on;
			public override void Activate(Vector2 position, params object[] args) => on = true;
			public override void Deactivate(params object[] args) => on = false;
			public override void Reset() => on = false;
			public override bool IsActive() => on;
			public override void Update(GameTime gameTime) { }
			public override void Draw(SpriteBatch spriteBatch, float minDepth, float maxDepth) { }
		}

		internal static void ResetWorldDice()
		{
			WorldGen._genRand = null; // the dice of plants and tiles: starts again from the world's seed
			// Left over from the last fight, these would roll the dice at other moments.
			NoSpawnCycle(null) = false;
			Main.checkForSpawns = 0;
			Star.starfallBoost = 1f; // how many falling stars; the game draws it again at every nightfall
		}

		internal static Player NewPlayer() => new() { name = "Teacher", whoAmI = 0, active = true,
			savedPerPlayerFieldsThatArentInThePlayerClass = new Player.SavedPlayerDataWithAnnoyingRules() };

		/// <summary>One whole game update, as in DoUpdate, without menus, input and drawing.</summary>
		public static void Tick()
		{
			SystemLoader.PreUpdateEntities();
			updateWorld(unused);
			FastForward.UpdateCamera();
			if (Main.GameUpdateCount % 5 == 0)
				Main.LocalPlayer.ForceUpdateBiomes(); // see FastForward.StandInForDraw
		}

		/// <summary>Aiming converts between world and screen positions, so the camera has to follow the player. The part of the game's
		/// own camera (<see cref="FastForward.UpdateCamera"/>) that matters while playing ahead. gfxOffY: walking up a step or slope.</summary>
		public static void Camera(Player player) =>
			Main.screenPosition = new Vector2(player.position.X + player.width * 0.5f - Main.screenWidth / 2,
				player.position.Y + player.height - 21 - Main.screenHeight / 2 + player.gfxOffY).Floor();
	}
}
