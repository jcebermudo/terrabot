using System;
using System.Diagnostics;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Runs the game faster than 60 ticks per second during an evaluation, and never at any other time.
	///
	/// One update always moves the game by one tick, so running many updates per drawn frame changes how long a fight
	/// takes in real time, not what happens in it. The exceptions are a few things the game only refreshes when it
	/// draws. <see cref="StandInForDraw"/> refreshes those between undrawn updates, as often as at normal speed.
	/// The policy's replies are the other real-time part: <see cref="Evaluation.AwaitMove"/> waits for each one.
	/// </summary>
	public class FastForward : ModSystem
	{
		/// <summary>Draw once per this much real time. Longer is faster, but a quick click on the panel could be missed.</summary>
		const int FrameMs = 50;
		const double TickSeconds = 1.0 / 60;
		/// <summary>The lighting engine rescans the surroundings every 5th drawn frame (LegacyLighting.RenderPhases + 1).</summary>
		const int ScanEveryTicks = 5;

		internal static Action UpdateCamera { get; private set; }
		static int ticksSinceScan;

		public override void Load()
		{
			UpdateCamera = typeof(Main).GetMethod("DoDraw_UpdateCameraPosition", BindingFlags.NonPublic | BindingFlags.Static)
				.CreateDelegate<Action>();
			On_Main.DoUpdate += Update;
		}

		static void Update(On_Main.orig_DoUpdate orig, Main self, ref GameTime gameTime)
		{
			if (!Evaluation.FastNow) {
				RepeatableFight.BeforeUpdate();
				orig(self, ref gameTime);
				return;
			}
			var clock = Stopwatch.StartNew();
			while (true) {
				// The game's 60 ticks per second limit is a wait until this holds one tick's worth of time.
				Main.UpdateTimeAccumulator = TickSeconds;
				// The game lowers this when few frames are drawn, and it also sets how fast liquids flow. 1 is its value at 60 fps.
				Main.gfxQuality = 1f;

				RepeatableFight.BeforeUpdate();
				uint before = Main.GameUpdateCount;
				orig(self, ref gameTime);

				bool paused = Main.GameUpdateCount == before; // the window lost focus, or a menu is open
				bool clicked = Main.mouseLeft && Main.mouseLeftRelease; // true for one tick only, and the panel sees it when drawing
				if (paused || clicked || !Evaluation.FastNow || clock.ElapsedMilliseconds >= FrameMs) {
					// With Frame Skip on, the engine would now call this again for every 1/60 s it took, before drawing.
					// The game sets this back on its next update.
					if (!paused)
						self.IsFixedTimeStep = false;
					return; // the game draws next
				}
				StandInForDraw();
			}
		}

		/// <summary>What drawing would have refreshed that the fight depends on.</summary>
		static void StandInForDraw()
		{
			UpdateCamera(); // aiming converts between world and screen positions
			if (++ticksSinceScan >= ScanEveryTicks) {
				ticksSinceScan = 0;
				Main.LocalPlayer.ForceUpdateBiomes(); // biomes, and the campfires and heart lanterns that heal
			}
		}

		public override void Unload() => UpdateCamera = null;
	}
}
