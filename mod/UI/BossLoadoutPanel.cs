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
	/// <summary>A separate draggable panel for equipping and spawning boss encounters.</summary>
	public class BossLoadoutPanel : ModSystem
	{
		const float TextScale = 0.8f;
		const int Pad = 6;
		const int DragThreshold = 4;
		static Point origin = new(330, 80);
		static bool collapsed;
		static bool dragging, dragMoved;
		static Point dragGrabOffset, dragStart;
		static readonly Color ButtonColor = new(80, 55, 115);

		record Row(string Label, Action OnClick);

		public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
		{
			int index = layers.FindIndex(layer => layer.Name == "Vanilla: Mouse Text");
			if (index < 0)
				return;

			layers.Insert(index, new LegacyGameInterfaceLayer("TerrabotStateTracker: Boss Loadouts", () => {
				if (!Main.gameMenu)
					Draw(Main.spriteBatch);
				return true;
			}, InterfaceScaleType.UI));
		}

		static void Draw(SpriteBatch sb)
		{
			DynamicSpriteFont font = FontAssets.MouseText.Value;
			Texture2D pixel = TextureAssets.MagicPixel.Value;
			float lineH = font.LineSpacing * TextScale;
			int rowH = (int)lineH + Pad;
			var rows = new List<Row>();
			foreach (BossLoadouts.Preset preset in BossLoadouts.Presets)
				rows.Add(new Row($"Equip + spawn: {preset.Name} ({preset.MaxHealth} HP)", () => BossLoadouts.Apply(preset)));

			float textWidth = font.MeasureString("TERRABOT BOSSES").X;
			foreach (Row row in rows)
				textWidth = Math.Max(textWidth, font.MeasureString(row.Label).X);
			int width = (int)(textWidth * TextScale) + Pad * 4;
			int headerH = (int)lineH + Pad * 2;
			int height = headerH + (collapsed ? 0 : rows.Count * rowH);
			Point mouse = UiMouse();
			UpdateDrag(mouse, width, headerH);

			var box = new Rectangle(origin.X, origin.Y, width, height);
			sb.Draw(pixel, box, Color.Black * 0.65f);
			bool clicked = Main.mouseLeft && Main.mouseLeftRelease && !dragging;
			if (dragging || box.Contains(mouse))
				Main.LocalPlayer.mouseInterface = true;

			var header = new Rectangle(box.X, box.Y, box.Width, headerH);
			if (dragging || header.Contains(mouse))
				sb.Draw(pixel, header, Color.White * (dragging ? 0.25f : 0.15f));
			string title = collapsed ? "[+] TERRABOT BOSSES" : "[-] TERRABOT BOSSES";
			sb.DrawString(font, title, new Vector2(box.X + Pad, box.Y + Pad), Color.Cyan,
				0f, Vector2.Zero, TextScale, SpriteEffects.None, 0f);

			if (collapsed)
				return;

			int y = box.Y + headerH;
			foreach (Row row in rows) {
				var rect = new Rectangle(box.X + Pad, y, box.Width - Pad * 2, (int)lineH);
				bool hover = rect.Contains(mouse);
				sb.Draw(pixel, rect, ButtonColor * (hover ? 1f : 0.75f));
				Vector2 size = font.MeasureString(row.Label) * TextScale;
				sb.DrawString(font, row.Label, rect.Center.ToVector2() - size / 2f, Color.White,
					0f, Vector2.Zero, TextScale, SpriteEffects.None, 0f);
				if (hover && clicked)
					row.OnClick();
				y += rowH;
			}
		}

		static void UpdateDrag(Point mouse, int width, int headerH)
		{
			var header = new Rectangle(origin.X, origin.Y, width, headerH);
			bool pressed = Main.mouseLeft && Main.mouseLeftRelease;
			if (!dragging && pressed && header.Contains(mouse)) {
				dragging = true;
				dragMoved = false;
				dragStart = mouse;
				dragGrabOffset = new Point(mouse.X - origin.X, mouse.Y - origin.Y);
			}
			if (!dragging)
				return;

			if (!Main.mouseLeft) {
				dragging = false;
				if (!dragMoved)
					collapsed = !collapsed;
				return;
			}

			if (Math.Abs(mouse.X - dragStart.X) > DragThreshold || Math.Abs(mouse.Y - dragStart.Y) > DragThreshold)
				dragMoved = true;
			if (!dragMoved)
				return;

			int screenW = (int)(Main.screenWidth / Main.UIScale), screenH = (int)(Main.screenHeight / Main.UIScale);
			origin = new Point(
				Math.Clamp(mouse.X - dragGrabOffset.X, 0, Math.Max(0, screenW - width)),
				Math.Clamp(mouse.Y - dragGrabOffset.Y, 0, Math.Max(0, screenH - headerH)));
		}

		static Point UiMouse()
		{
			var realMouse = new Vector2(PlayerInput.MouseX, PlayerInput.MouseY);
			return Vector2.Transform(realMouse, Matrix.Invert(Main.UIScaleMatrix)).ToPoint();
		}
	}
}
