// StateDebugOverlay.cs: the on-screen debug HUD.
//
// StateDebugSystem calls three draw methods each frame:
//   Draw          - the main panel: snapshot values plus Record / Extract / AI Play / Take Over buttons
//   DrawLoadouts  - one button per loadout (Loadouts.cs), next to the main panel
//   DrawTileGrid  - the 16x16 tile grid the recorder saves, below the main panel
// Only drawing and clicks live here. Delete this file (and the layer in StateDebugSystem)
// to remove the HUD; the reader and recorders don't depend on it.

using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.GameInput;

namespace TerrabotStateTracker
{
	/// <summary>Draw + clicks only. Delete this file (and the layer in StateDebugSystem) to remove the HUD; the reader and recorder don't depend on it.</summary>
	public static class StateDebugOverlay
	{
		// ── 1. Layout settings and colors ───────────────────────────────────

		const float Scale = 0.8f;
		const int Pad = 6;
		const int ButtonPadX = 12;
		const int ButtonGap = 8;
		const int Cell = 6; // tile grid square size, in pixels

		static readonly Color ButtonIdle = new(60, 70, 110);

		/// <summary>Colors for tile codes 1-6 (index 0 unused). Air is not drawn.</summary>
		static readonly Color[] TileColors = {
			Color.Transparent,
			new Color(139, 90, 43),   // 1 safe solid: brown
			Color.Transparent,        // 2 air
			new Color(210, 180, 140), // 3 platform: tan
			new Color(60, 120, 255),  // 4 water: blue
			Color.Red,                // 5 dangerous block
			Color.Orange,             // 6 lava
		};

		/// <summary>Click the header to collapse/expand. UI-only state.</summary>
		public static bool Collapsed;

		// ── 2. Main panel ───────────────────────────────────────────────────

		/// <summary>Draws the debug panel and returns its box.</summary>
		public static Rectangle Draw(SpriteBatch sb, GameStateSnapshot s, Vector2 arenaCenter, DemoRecorder rec)
		{
			var font = FontAssets.MouseText.Value;
			Texture2D pixel = TextureAssets.MagicPixel.Value;

			var lines = BuildPanelLines(s, arenaCenter, rec, out int buttonRow);

			// Fixed button widths (sized for the longer label) so they don't jump around when toggled.
			int recW = ButtonWidth(font, rec.IsRecording ? "Stop" : "Record");
			int extW = ButtonWidth(font, "Extract");
			int aiW = ButtonWidth(font, "Stop AI");
			int tkW = ButtonWidth(font, "Stop Take Over");

			float lineH = font.LineSpacing * Scale;
			float width = 0f;
			foreach (var (text, _) in lines)
				width = System.Math.Max(width, font.MeasureString(text).X * Scale);
			if (!Collapsed)
				width = System.Math.Max(width, recW + ButtonGap + extW + ButtonGap + aiW + ButtonGap + tkW);

			var origin = new Vector2(10f, 80f);
			var box = new Rectangle((int)origin.X, (int)origin.Y, (int)width + Pad * 2, (int)(lineH * lines.Count) + Pad * 2);
			sb.Draw(pixel, box, Color.Black * 0.6f);

			Point mouse = PanelMouse(box, out bool clicked);

			// Header = collapse button.
			var header = new Rectangle(box.X, box.Y, box.Width, (int)lineH + Pad);
			if (header.Contains(mouse)) {
				sb.Draw(pixel, header, Color.White * 0.15f);
				if (clicked)
					Collapsed = !Collapsed;
			}

			var pos = origin + new Vector2(Pad);
			for (int i = 0; i < lines.Count; i++) {
				sb.DrawString(font, lines[i].text, pos, lines[i].color, 0f, Vector2.Zero, Scale, SpriteEffects.None, 0f);
				pos.Y += lineH;
			}

			if (buttonRow >= 0) {
				int y = (int)(origin.Y + Pad + lineH * buttonRow);
				int h = (int)lineH;
				var recRect = new Rectangle((int)origin.X + Pad, y, recW, h);
				var extRect = new Rectangle(recRect.Right + ButtonGap, y, extW, h);
				var aiRect = new Rectangle(extRect.Right + ButtonGap, y, aiW, h);
				var tkRect = new Rectangle(aiRect.Right + ButtonGap, y, tkW, h);
				DrawPanelButtons(sb, font, rec, recRect, extRect, aiRect, tkRect, mouse, clicked);
			}
			return box;
		}

		/// <summary>The panel's text lines. buttonRow is the blank line kept for the buttons, or -1 when collapsed.</summary>
		static List<(string text, Color color)> BuildPanelLines(GameStateSnapshot s, Vector2 arenaCenter, DemoRecorder rec, out int buttonRow)
		{
			Color head = Color.Gold, body = Color.White;
			var lines = new List<(string text, Color color)>();
			string recTag = rec.IsRecording ? $"  REC {rec.RowCount}" : "";
			lines.Add(((Collapsed ? "[+] STATE DEBUG" : "[-] STATE DEBUG") + recTag, rec.IsRecording ? Color.Red : Color.Cyan));

			buttonRow = -1;
			if (Collapsed)
				return lines;

			string ai = AgentClient.Enabled ? "   AI: ON" : AgentClient.Takeover.IsRecording ? $"   TAKE-OVER: {AgentClient.Takeover.RowCount}" : "";
			lines.Add((rec.IsRecording ? $"STATUS: REC   Rows: {rec.RowCount}{ai}" : $"STATUS: IDLE   Rows: {rec.RowCount}{ai}", rec.IsRecording ? Color.Red : AgentClient.Enabled ? Color.LimeGreen : Color.Gray));
			buttonRow = lines.Count;
			lines.Add((" ", body));

			PlayerState p = s.Player;
			lines.Add(("PLAYER", head));
			lines.Add(($"pos  {p.PosX:F2}, {p.PosY:F2}   vel  {p.VelX:F2}, {p.VelY:F2}", body));
			lines.Add(($"hp {p.HpRatio:F2}   wings {p.WingRatio:F2}   dash {p.DashDelay:F2}", body));
			lines.Add(($"grounded {p.Grounded}   immune {p.Immune}   weaponReady {p.WeaponReady}", body));
			lines.Add(($"arena center {arenaCenter.X / 16f:F0}, {arenaCenter.Y / 16f:F0} (tiles)", Color.Gray));

			if (s.HasBoss) {
				BossState b = s.Boss;
				lines.Add(($"BOSS: {b.Name}", head));
				lines.Add(($"rel  {b.Dx:F2}, {b.Dy:F2}   vel  {b.Vx:F2}, {b.Vy:F2}", body));
				lines.Add(($"hp {b.HpRatio:F2}   ai0 {b.Ai0:F2}   ai1 {b.Ai1:F2} (raw)   dir {b.Direction}   visible {b.Visible}", body));
			}
			else {
				lines.Add(("BOSS: None", head));
			}

			lines.Add(($"THREATS ({s.Threats.Count}/{GameStateSnapshot.MaxThreats})", head));
			foreach (ThreatState t in s.Threats)
				lines.Add(($"{(t.IsProjectile ? "proj" : "npc ")}  d {t.Dx:F2}, {t.Dy:F2}   v {t.Vx:F2}, {t.Vy:F2}", body));
			return lines;
		}

		static void DrawPanelButtons(SpriteBatch sb, DynamicSpriteFont font, DemoRecorder rec,
			Rectangle recRect, Rectangle extRect, Rectangle aiRect, Rectangle tkRect, Point mouse, bool clicked)
		{
			Color recFill = rec.IsRecording ? new Color(190, 40, 40) : ButtonIdle;
			if (DrawButton(sb, font, recRect, rec.IsRecording ? "Stop" : "Record", recFill, mouse) && clicked)
				rec.Toggle();
			if (DrawButton(sb, font, extRect, "Extract", ButtonIdle, mouse) && clicked)
				rec.ExtractToCsv();
			Color aiFill = AgentClient.Enabled ? new Color(40, 150, 60) : ButtonIdle;
			if (DrawButton(sb, font, aiRect, AgentClient.Enabled ? "Stop AI" : "AI Play", aiFill, mouse) && clicked)
				AgentClient.Toggle();
			Color tkFill = AgentClient.Takeover.IsRecording ? new Color(200, 120, 30) : ButtonIdle;
			if (DrawButton(sb, font, tkRect, AgentClient.Takeover.IsRecording ? "Stop Take Over" : "Take Over", tkFill, mouse) && clicked)
				AgentClient.ToggleTakeover();
		}

		// ── 3. Loadout panel ────────────────────────────────────────────────

		/// <summary>Loadout waiting for its second click, or -1. Expires after 5 s, so a click made long ago
		/// (then the HUD hidden, or the world left) can't turn a later single click into a wipe.</summary>
		static int armed = -1;
		static uint armedAt;
		const uint ArmTicks = 300;

		/// <summary>Loadout panel: one button per set. Takes two clicks, because it wipes the inventory.</summary>
		public static void DrawLoadouts(SpriteBatch sb, Vector2 origin, DemoRecorder rec)
		{
			if (armed >= 0 && Main.GameUpdateCount - armedAt > ArmTicks)
				armed = -1;
			// Swapping gear and healing mid-recording would put an impossible jump into the data.
			bool busy = rec.IsRecording || AgentClient.Enabled || AgentClient.Takeover.IsRecording || AgentClient.Log.IsRecording;
			if (busy)
				armed = -1;
			var font = FontAssets.MouseText.Value;
			float lineH = font.LineSpacing * Scale;
			string title = "LOADOUT: " + (Loadouts.Active?.Name ?? "none") + (busy ? "  (stop recording / AI to change)" : "");
			const string confirm = "Click again: wipes inventory";

			float width = font.MeasureString(title).X * Scale;
			foreach (Loadout l in Loadouts.All)
				width = System.Math.Max(width, font.MeasureString(l.Name).X * Scale + ButtonPadX * 2);
			if (armed >= 0)
				width = System.Math.Max(width, font.MeasureString(confirm).X * Scale + ButtonPadX * 2);

			int rows = 1 + Loadouts.All.Length;
			var box = new Rectangle((int)origin.X, (int)origin.Y, (int)width + Pad * 2, (int)(lineH * rows + ButtonGap * (rows - 1)) + Pad * 2);
			sb.Draw(TextureAssets.MagicPixel.Value, box, Color.Black * 0.6f);
			Point mouse = PanelMouse(box, out bool clicked);

			var pos = origin + new Vector2(Pad);
			sb.DrawString(font, title, pos, Color.Cyan, 0f, Vector2.Zero, Scale, SpriteEffects.None, 0f);
			bool hitAny = false;
			for (int i = 0; i < Loadouts.All.Length; i++) {
				pos.Y += lineH + ButtonGap;
				var r = new Rectangle((int)pos.X, (int)pos.Y, (int)width, (int)lineH);
				Color fill = busy ? new Color(50, 50, 50) : armed == i ? new Color(190, 40, 40) : ButtonIdle;
				if (DrawButton(sb, font, r, armed == i ? confirm : Loadouts.All[i].Name, fill, mouse) && clicked && !busy) {
					hitAny = true;
					if (armed == i) {
						Loadouts.Apply(Main.LocalPlayer, Loadouts.All[i]);
						armed = -1;
					}
					else {
						armed = i;
						armedAt = Main.GameUpdateCount;
					}
				}
			}
			if (clicked && !hitAny)
				armed = -1; // clicking anywhere else cancels
		}

		// ── 4. Tile grid ────────────────────────────────────────────────────

		/// <summary>The 16x16 tile grid the recorder saves, as colored squares. The player's cell is outlined.</summary>
		public static void DrawTileGrid(SpriteBatch sb, GameStateSnapshot s, Vector2 origin)
		{
			Texture2D pixel = TextureAssets.MagicPixel.Value;
			int n = GameStateSnapshot.TileGrid;
			var box = new Rectangle((int)origin.X, (int)origin.Y, n * Cell + Pad * 2, n * Cell + Pad * 2);
			sb.Draw(pixel, box, Color.Black * 0.6f);
			for (int r = 0; r < n; r++)
				for (int c = 0; c < n; c++) {
					int code = s.Tiles[r * n + c];
					if (code > 0 && code < TileColors.Length)
						sb.Draw(pixel, new Rectangle(box.X + Pad + c * Cell, box.Y + Pad + r * Cell, Cell - 1, Cell - 1), TileColors[code]);
				}
			// Player's cell: row 8, col 8.
			var p = new Rectangle(box.X + Pad + n / 2 * Cell - 1, box.Y + Pad + n / 2 * Cell - 1, Cell + 1, Cell + 1);
			foreach (Rectangle edge in new[] {
				new Rectangle(p.X, p.Y, p.Width, 1), new Rectangle(p.X, p.Bottom - 1, p.Width, 1),
				new Rectangle(p.X, p.Y, 1, p.Height), new Rectangle(p.Right - 1, p.Y, 1, p.Height) })
				sb.Draw(pixel, edge, Color.Lime);
		}

		// ── 5. Shared helpers: mouse and buttons ────────────────────────────

		/// <summary>Mouse position in UI space, and whether the left button was just clicked.</summary>
		static Point PanelMouse(Rectangle box, out bool clicked)
		{
			// This layer is drawn with UI scaling, so bring the mouse into the same space.
			// Use the real mouse: while the AI plays it moves Main.mouseX/Y to aim.
			var realMouse = new Vector2(PlayerInput.MouseX, PlayerInput.MouseY);
			Point mouse = Vector2.Transform(realMouse, Matrix.Invert(Main.UIScaleMatrix)).ToPoint();
			clicked = Main.mouseLeft && Main.mouseLeftRelease;

			// Keep clicks on the panel from swinging/firing the held item.
			// Not while the AI plays: mouseInterface makes Terraria block item use until attack is released,
			// and the AI holds attack, so it would never fire again.
			if (box.Contains(mouse) && !AgentClient.Enabled)
				Main.LocalPlayer.mouseInterface = true;
			return mouse;
		}

		static int ButtonWidth(DynamicSpriteFont font, string label) => (int)(font.MeasureString(label).X * Scale) + ButtonPadX * 2;

		/// <summary>Draws a button and returns true if the mouse is over it.</summary>
		static bool DrawButton(SpriteBatch sb, DynamicSpriteFont font, Rectangle r, string label, Color fill, Point mouse)
		{
			bool hover = r.Contains(mouse);
			sb.Draw(TextureAssets.MagicPixel.Value, r, fill * (hover ? 1f : 0.75f));
			Vector2 size = font.MeasureString(label) * Scale;
			Vector2 textPos = r.Center.ToVector2() - size / 2f;
			sb.DrawString(font, label, textPos, Color.White, 0f, Vector2.Zero, Scale, SpriteEffects.None, 0f);
			return hover;
		}
	}
}
