using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.GameInput;

namespace TerrabotStateTracker
{
	/// <summary>One line in a panel. A null OnClick makes it a plain text label.</summary>
	public record PanelRow(string Label, Color Fill, Action OnClick);

	/// <summary>
	/// A collapsible panel: a clickable title bar, then one row per entry.
	/// Rows are rebuilt every frame, so panels can show live state.
	/// </summary>
	public class Panel
	{
		public static readonly Color Idle = new(60, 70, 110);
		public static readonly Color Active = new(40, 150, 60);

		const float TextScale = 0.8f;
		const int Pad = 6;

		readonly string title;
		readonly Func<List<PanelRow>> buildRows;
		bool collapsed;

		public Panel(string title, Func<List<PanelRow>> buildRows)
		{
			this.title = title;
			this.buildRows = buildRows;
		}

		/// <summary>Draws the panel with its top-left corner at <c>origin</c> and returns the area it covers.</summary>
		public Rectangle Draw(SpriteBatch sb, Point origin)
		{
			DynamicSpriteFont font = FontAssets.MouseText.Value;
			Texture2D pixel = TextureAssets.MagicPixel.Value;
			float lineH = font.LineSpacing * TextScale;
			List<PanelRow> rows = buildRows();

			// Layout: a header row, then (when expanded) one row per entry, as wide as the longest label.
			float textWidth = font.MeasureString("[-] " + title).X;
			foreach (PanelRow r in rows)
				textWidth = Math.Max(textWidth, font.MeasureString(r.Label).X);
			int width = (int)(textWidth * TextScale) + Pad * 4;
			int rowH = (int)lineH + Pad;
			int height = (int)lineH + Pad * 2 + (collapsed ? 0 : rows.Count * rowH);
			var box = new Rectangle(origin.X, origin.Y, width, height);
			sb.Draw(pixel, box, Color.Black * 0.6f);

			Point mouse = UiMouse();
			bool clicked = Main.mouseLeft && Main.mouseLeftRelease;
			if (box.Contains(mouse))
				Main.LocalPlayer.mouseInterface = true; // keep panel clicks from firing the held item

			DrawHeader(sb, font, pixel, box, lineH, mouse, clicked);
			if (collapsed)
				return box;

			int y = box.Y + (int)lineH + Pad * 2;
			foreach (PanelRow row in rows) {
				var rect = new Rectangle(box.X + Pad, y, box.Width - Pad * 2, (int)lineH);
				DrawRow(sb, font, pixel, rect, row, mouse, clicked);
				y += rowH;
			}
			return box;
		}

		/// <summary>Title row. Clicking it collapses or expands the panel.</summary>
		void DrawHeader(SpriteBatch sb, DynamicSpriteFont font, Texture2D pixel, Rectangle box, float lineH, Point mouse, bool clicked)
		{
			var header = new Rectangle(box.X, box.Y, box.Width, (int)lineH + Pad * 2);
			if (header.Contains(mouse)) {
				sb.Draw(pixel, header, Color.White * 0.15f);
				if (clicked)
					collapsed = !collapsed;
			}

			string text = (collapsed ? "[+] " : "[-] ") + title;
			sb.DrawString(font, text, new Vector2(box.X + Pad, box.Y + Pad), Color.Cyan, 0f, Vector2.Zero, TextScale, SpriteEffects.None, 0f);
		}

		/// <summary>A button (filled, clickable) or a text label (no fill, no click).</summary>
		static void DrawRow(SpriteBatch sb, DynamicSpriteFont font, Texture2D pixel, Rectangle rect, PanelRow row, Point mouse, bool clicked)
		{
			bool isButton = row.OnClick != null;
			bool hover = isButton && rect.Contains(mouse);
			if (isButton)
				sb.Draw(pixel, rect, row.Fill * (hover ? 1f : 0.75f));

			Vector2 size = font.MeasureString(row.Label) * TextScale;
			Vector2 pos = isButton ? rect.Center.ToVector2() - size / 2f : new Vector2(rect.X, rect.Y);
			Color color = isButton ? Color.White : Color.Gray;
			sb.DrawString(font, row.Label, pos, color, 0f, Vector2.Zero, TextScale, SpriteEffects.None, 0f);

			if (hover && clicked)
				row.OnClick();
		}

		/// <summary>
		/// Mouse position in UI space. Uses the real mouse, not Main.mouseX/Y,
		/// because the aimbot overwrites those to aim.
		/// </summary>
		static Point UiMouse()
		{
			var realMouse = new Vector2(PlayerInput.MouseX, PlayerInput.MouseY);
			return Vector2.Transform(realMouse, Matrix.Invert(Main.UIScaleMatrix)).ToPoint();
		}
	}
}
