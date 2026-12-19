using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.GameInput;
using Terraria.ModLoader;
using Terraria.UI;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Collapsible panel (top-left): an auto-combat toggle, then one teleport button per saved arena.
	/// Rows are rebuilt every frame, so new arenas show up immediately.
	/// </summary>
	public class ControlPanel : ModSystem
	{
		const float TextScale = 0.8f;
		const int Pad = 6;
		static readonly Point Origin = new(10, 80);
		static readonly Color Idle = new(60, 70, 110);
		static readonly Color Active = new(40, 150, 60);

		static bool collapsed;

		/// <summary>One line in the panel. A null OnClick makes it a plain text label.</summary>
		record Row(string Label, Color Fill, Action OnClick);

		public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
		{
			int index = layers.FindIndex(l => l.Name == "Vanilla: Mouse Text");
			if (index < 0)
				return;

			layers.Insert(index, new LegacyGameInterfaceLayer("TerrabotStateTracker: Control Panel", () => {
				if (!Main.gameMenu)
					Draw(Main.spriteBatch);
				return true;
			}, InterfaceScaleType.UI));
		}

		// ---- Content ------------------------------------------------------------------------

		static List<Row> BuildRows()
		{
			var rows = new List<Row> {
				new(AutoCombat.Enabled ? "Auto-combat: ON" : "Auto-combat: OFF", AutoCombat.Enabled ? Active : Idle,
					() => AutoCombat.Enabled = !AutoCombat.Enabled),
				// Shows what auto-combat is looking at, so a missing attack can be told apart from a missing target.
				AutoCombat.Enabled
					? new("Target: " + AutoCombat.Status, Color.Transparent, null)
					: null,
				new(EnemyFilter.Disabled ? "Enemies: OFF" : "Enemies: ON", EnemyFilter.Disabled ? Active : Idle,
					() => EnemyFilter.Disabled = !EnemyFilter.Disabled),
			};

			rows.RemoveAll(r => r == null);
			if (ArenaSystem.Arenas.Count > 0) {
				rows.Add(new("Teleport to arena", Color.Transparent, null));
				foreach (Arena arena in ArenaSystem.Arenas.ToArray()) {
					Arena a = arena;
					rows.Add(new(a.Name, Idle, () => ArenaSystem.TeleportTo(Main.LocalPlayer, a)));
				}
			}
			return rows;
		}

		// ---- Drawing ------------------------------------------------------------------------

		static void Draw(SpriteBatch sb)
		{
			DynamicSpriteFont font = FontAssets.MouseText.Value;
			Texture2D pixel = TextureAssets.MagicPixel.Value;
			float lineH = font.LineSpacing * TextScale;
			List<Row> rows = BuildRows();

			// Layout: a header row, then (when expanded) one row per entry, as wide as the longest label.
			float textWidth = font.MeasureString("Auto-combat: OFF").X;
			foreach (Row r in rows)
				textWidth = Math.Max(textWidth, font.MeasureString(r.Label).X);
			int width = (int)(textWidth * TextScale) + Pad * 4;
			int rowH = (int)lineH + Pad;
			int height = (int)lineH + Pad * 2 + (collapsed ? 0 : rows.Count * rowH);
			var box = new Rectangle(Origin.X, Origin.Y, width, height);
			sb.Draw(pixel, box, Color.Black * 0.6f);

			Point mouse = UiMouse();
			bool clicked = Main.mouseLeft && Main.mouseLeftRelease;
			if (box.Contains(mouse))
				Main.LocalPlayer.mouseInterface = true; // keep panel clicks from firing the held item

			DrawHeader(sb, font, pixel, box, lineH, mouse, clicked);
			if (collapsed)
				return;

			int y = box.Y + (int)lineH + Pad * 2;
			foreach (Row row in rows) {
				var rect = new Rectangle(box.X + Pad, y, box.Width - Pad * 2, (int)lineH);
				DrawRow(sb, font, pixel, rect, row, mouse, clicked);
				y += rowH;
			}
		}

		/// <summary>Title row. Clicking it collapses or expands the panel.</summary>
		static void DrawHeader(SpriteBatch sb, DynamicSpriteFont font, Texture2D pixel, Rectangle box, float lineH, Point mouse, bool clicked)
		{
			var header = new Rectangle(box.X, box.Y, box.Width, (int)lineH + Pad * 2);
			if (header.Contains(mouse)) {
				sb.Draw(pixel, header, Color.White * 0.15f);
				if (clicked)
					collapsed = !collapsed;
			}

			string title = collapsed ? "[+] TERRABOT" : "[-] TERRABOT";
			sb.DrawString(font, title, new Vector2(box.X + Pad, box.Y + Pad), Color.Cyan, 0f, Vector2.Zero, TextScale, SpriteEffects.None, 0f);
		}

		/// <summary>A button (filled, clickable) or a text label (no fill, no click).</summary>
		static void DrawRow(SpriteBatch sb, DynamicSpriteFont font, Texture2D pixel, Rectangle rect, Row row, Point mouse, bool clicked)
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
		/// because auto-combat overwrites those to aim.
		/// </summary>
		static Point UiMouse()
		{
			var realMouse = new Vector2(PlayerInput.MouseX, PlayerInput.MouseY);
			return Vector2.Transform(realMouse, Matrix.Invert(Main.UIScaleMatrix)).ToPoint();
		}
	}
}
