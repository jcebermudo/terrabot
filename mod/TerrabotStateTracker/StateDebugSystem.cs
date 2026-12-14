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
		public static ModKeybind ToggleHudKeybind { get; private set; }
		public static ModKeybind SetArenaCenterKeybind { get; private set; }
		public static ModKeybind ToggleRecordKeybind { get; private set; }
		public static ModKeybind ToggleAgentKeybind { get; private set; }

		public DemoRecorder Recorder { get; } = new DemoRecorder();

		/// <summary>Latest snapshot; the future AI bridge can read this directly.</summary>
		public static GameStateSnapshot Snapshot { get; private set; } = new GameStateSnapshot();

		public static float ArenaHalfWidth = 1600f;
		public static float ArenaHalfHeight = 900f;

		bool showHud = true;
		Vector2? arenaCenter; // null until set; defaults to the player's spawn position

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

		public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
		{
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
