// StateDebugSystem.cs: the hub that runs everything once per tick.
//
// tModLoader calls this ModSystem automatically. Each tick it:
//   1. reads the keybinds (F8 HUD, F9 arena center, P record, O AI),
//   2. takes a fresh GameStateSnapshot,
//   3. feeds it to the three recorders (demo, AI run, take-over).
// It also adds the HUD (StateDebugOverlay) to the game's UI layers,
// and cleans up when you leave the world or the mod unloads.

using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.ModLoader;
using Terraria.UI;

namespace TerrabotStateTracker
{
	public class StateDebugSystem : ModSystem
	{
		// ── 1. Keybinds and state ───────────────────────────────────────────

		public static ModKeybind ToggleHudKeybind { get; private set; }
		public static ModKeybind SetArenaCenterKeybind { get; private set; }
		public static ModKeybind ToggleRecordKeybind { get; private set; }
		public static ModKeybind ToggleAgentKeybind { get; private set; }

		/// <summary>Records your demos (the Record button / P key).</summary>
		public DemoRecorder Recorder { get; } = new DemoRecorder();

		/// <summary>Latest snapshot. AgentClient reads it to feed the AI.</summary>
		public static GameStateSnapshot Snapshot { get; private set; } = new GameStateSnapshot();

		public static float ArenaHalfWidth = 1600f;
		public static float ArenaHalfHeight = 900f;

		bool showHud = true;
		Vector2? arenaCenter; // null until set; defaults to the player's spawn position

		// ── 2. Loading, unloading, entering and leaving a world ─────────────

		public override void Load()
		{
			if (Main.dedServ)
				return;
			ToggleHudKeybind = KeybindLoader.RegisterKeybind(Mod, "Toggle Debug HUD", Keys.F8);
			SetArenaCenterKeybind = KeybindLoader.RegisterKeybind(Mod, "Set Arena Center", Keys.F9);
			ToggleRecordKeybind = KeybindLoader.RegisterKeybind(Mod, "Toggle Demo Recording", Keys.P);
			ToggleAgentKeybind = KeybindLoader.RegisterKeybind(Mod, "Toggle AI Agent", Keys.O);
		}

		public override void Unload()
		{
			ToggleHudKeybind = null;
			SetArenaCenterKeybind = null;
			ToggleRecordKeybind = null;
			ToggleAgentKeybind = null;
			AgentClient.Disconnect();
			Snapshot = new GameStateSnapshot();
		}

		public override void OnWorldLoad() => arenaCenter = null;

		public override void OnWorldUnload()
		{
			Recorder.Stop();
			Loadouts.Active = null;
			AgentClient.Disconnect();
			AgentClient.StopTakeover();
		}

		// ── 3. Every tick ───────────────────────────────────────────────────

		public override void PostUpdateEverything()
		{
			if (Main.dedServ || Main.gameMenu)
				return;

			Player player = Main.LocalPlayer;
			arenaCenter ??= player.Center;

			if (ToggleHudKeybind.JustPressed)
				showHud = !showHud;

			if (SetArenaCenterKeybind.JustPressed)
				SetArenaCenter(player.Center);

			Snapshot = GameStateSnapshot.Capture(player, arenaCenter.Value, ArenaHalfWidth, ArenaHalfHeight);

			if (ToggleRecordKeybind.JustPressed)
				Recorder.Toggle();
			Recorder.Tick(player, Snapshot);
			AgentClient.Log.Tick(player, Snapshot);
			AgentClient.Takeover.Tick(player, Snapshot);

			if (ToggleAgentKeybind.JustPressed)
				AgentClient.Toggle();
		}

		/// <summary>Used by the F9 keybind and the Recenter item.</summary>
		public void SetArenaCenter(Vector2 center)
		{
			arenaCenter = center;
			Main.NewText($"Arena center set ({center.X / 16f:F0}, {center.Y / 16f:F0} tiles)", Color.LightGreen);
		}

		// ── 4. Adding the HUD to the screen ─────────────────────────────────

		public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
		{
			// Draw just under the mouse tooltip, so the HUD never covers it.
			int index = layers.FindIndex(l => l.Name == "Vanilla: Mouse Text");
			if (index < 0)
				return;

			layers.Insert(index, new LegacyGameInterfaceLayer("TerrabotStateTracker: Debug HUD", () => {
				if (showHud && !Main.gameMenu && arenaCenter.HasValue) {
					Rectangle box = StateDebugOverlay.Draw(Main.spriteBatch, Snapshot, arenaCenter.Value, Recorder);
					StateDebugOverlay.DrawLoadouts(Main.spriteBatch, new Vector2(box.Right + 10, box.Y), Recorder);
					StateDebugOverlay.DrawTileGrid(Main.spriteBatch, Snapshot, new Vector2(box.X, box.Bottom + 10));
				}
				return true;
			}, InterfaceScaleType.UI));
		}
	}
}
