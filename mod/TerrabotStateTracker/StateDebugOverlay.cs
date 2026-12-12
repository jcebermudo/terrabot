using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Graphics;
using Terraria;
using Terraria.GameContent;

namespace TerrabotStateTracker
{
	/// <summary>Draw + clicks only. Delete this file (and the layer in StateDebugSystem) to remove the HUD; the reader and recorder don't depend on it.</summary>
	public static class StateDebugOverlay
	{
		const float Scale = 0.8f;
		const int Pad = 6;
		const int ButtonPadX = 12;
		const int ButtonGap = 8;

		/// <summary>Click the header to collapse/expand. UI-only state.</summary>
		public static bool Collapsed;

		public static void Draw(SpriteBatch sb, GameStateSnapshot s, Vector2 arenaCenter, DemoRecorder rec)
		{
			var font = FontAssets.MouseText.Value;
			Texture2D pixel = TextureAssets.MagicPixel.Value;
			Color head = Color.Gold, body = Color.White;

			var lines = new List<(string text, Color color)>();
			string recTag = rec.IsRecording ? $"  REC {rec.RowCount}" : "";
			lines.Add(((Collapsed ? "[+] STATE DEBUG" : "[-] STATE DEBUG") + recTag, rec.IsRecording ? Color.Red : Color.Cyan));

			int buttonRow = -1;
			if (!Collapsed) {
				lines.Add((rec.IsRecording ? $"STATUS: REC   Rows: {rec.RowCount}" : $"STATUS: IDLE   Rows: {rec.RowCount}", rec.IsRecording ? Color.Red : Color.Gray));
				buttonRow = lines.Count;
				lines.Add((" ", body)); // reserved row for the buttons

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
					lines.Add(($"hp {b.HpRatio:F2}   ai0 {b.Ai0:F2}   ai1 {b.Ai1:F2} (raw)   dir {b.Direction}", body));
				}
				else {
					lines.Add(("BOSS: None", head));
				}

				lines.Add(($"THREATS ({s.Threats.Count}/{GameStateSnapshot.MaxThreats})", head));
				foreach (ThreatState t in s.Threats)
					lines.Add(($"{(t.IsProjectile ? "proj" : "npc ")}  d {t.Dx:F2}, {t.Dy:F2}   v {t.Vx:F2}, {t.Vy:F2}", body));
			}

			string recLabel = rec.IsRecording ? "Stop" : "Record";
			const string extractLabel = "Extract";
			int recW = (int)(font.MeasureString(recLabel).X * Scale) + ButtonPadX * 2;
			int extW = (int)(font.MeasureString(extractLabel).X * Scale) + ButtonPadX * 2;

			float lineH = font.LineSpacing * Scale;
			float width = 0f;
			foreach (var (text, _) in lines)
				width = System.Math.Max(width, font.MeasureString(text).X * Scale);
			if (!Collapsed)
				width = System.Math.Max(width, recW + ButtonGap + extW);

			var origin = new Vector2(10f, 80f);
			var box = new Rectangle((int)origin.X, (int)origin.Y, (int)width + Pad * 2, (int)(lineH * lines.Count) + Pad * 2);
			sb.Draw(pixel, box, Color.Black * 0.6f);

			// This layer is drawn with UI scaling, so bring the mouse into the same space.
			Point mouse = Vector2.Transform(Main.MouseScreen, Matrix.Invert(Main.UIScaleMatrix)).ToPoint();
			bool clicked = Main.mouseLeft && Main.mouseLeftRelease;

			// Keep clicks on the panel from swinging/firing the held item.
			if (box.Contains(mouse))
				Main.LocalPlayer.mouseInterface = true;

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

				Color recFill = rec.IsRecording ? new Color(190, 40, 40) : new Color(60, 70, 110);
				if (DrawButton(sb, font, recRect, recLabel, recFill, mouse) && clicked)
					rec.Toggle();
				if (DrawButton(sb, font, extRect, extractLabel, new Color(60, 70, 110), mouse) && clicked)
					rec.ExtractToCsv();
			}
		}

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
