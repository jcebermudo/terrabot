using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Graphics;
using Terraria;
using Terraria.GameContent;

namespace TerrabotStateTracker
{
	/// <summary>Draw-only. Delete this file (and the layer in StateDebugSystem) to remove the HUD; the snapshot reader doesn't depend on it.</summary>
	public static class StateDebugOverlay
	{
		const float Scale = 0.8f;
		const int Pad = 6;

		/// <summary>Click the header to collapse/expand. UI-only state, so the reader and system don't depend on it.</summary>
		public static bool Collapsed;

		public static void Draw(SpriteBatch sb, GameStateSnapshot s, Vector2 arenaCenter)
		{
			var lines = new List<(string text, Color color)>();
			Color head = Color.Gold, body = Color.White;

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
				lines.Add(($"hp {b.HpRatio:F2}   ai0 {b.Ai0:F2}   ai1 {b.Ai1:F2}   dir {b.Direction}", body));
			}
			else {
				lines.Add(("BOSS: None", head));
			}

			lines.Add(($"THREATS ({s.Threats.Count}/{GameStateSnapshot.MaxThreats})", head));
			foreach (ThreatState t in s.Threats)
				lines.Add(($"{(t.IsProjectile ? "proj" : "npc ")}  d {t.Dx:F2}, {t.Dy:F2}   v {t.Vx:F2}, {t.Vy:F2}", body));

			if (Collapsed)
				lines.Clear();
			lines.Insert(0, (Collapsed ? "[+] STATE DEBUG" : "[-] STATE DEBUG", Color.Cyan));

			var font = FontAssets.MouseText.Value;
			float lineH = font.LineSpacing * Scale;
			float width = 0f;
			foreach (var (text, _) in lines)
				width = System.Math.Max(width, font.MeasureString(text).X * Scale);

			// Below the vanilla hotbar; fixed width-per-line avoids box jitter from F2 text.
			var origin = new Vector2(10f, 80f);
			var box = new Rectangle((int)origin.X, (int)origin.Y, (int)width + Pad * 2, (int)(lineH * lines.Count) + Pad * 2);
			sb.Draw(TextureAssets.MagicPixel.Value, box, Color.Black * 0.6f);

			// Header acts as the collapse button; block item use while the mouse is over the panel.
			var header = new Rectangle(box.X, box.Y, box.Width, (int)lineH + Pad);
			Point mouse = Main.MouseScreen.ToPoint();
			if (box.Contains(mouse))
				Main.LocalPlayer.mouseInterface = true;
			if (header.Contains(mouse)) {
				sb.Draw(TextureAssets.MagicPixel.Value, header, Color.White * 0.15f);
				if (Main.mouseLeft && Main.mouseLeftRelease)
					Collapsed = !Collapsed;
			}

			var pos = origin + new Vector2(Pad);
			foreach (var (text, color) in lines) {
				sb.DrawString(font, text, pos, color, 0f, Vector2.Zero, Scale, SpriteEffects.None, 0f);
				pos.Y += lineH;
			}
		}
	}
}
