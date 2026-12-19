using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.GameInput;
using Terraria.ID;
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
		const int IconSize = 26;
		static Point origin = new(330, 80);
		static bool collapsed;
		static bool dragging, dragMoved;
		static Point dragGrabOffset, dragStart;
		static readonly Color ButtonColor = new(80, 55, 115);

		record Row(string Label, int IconNpc, Action OnClick);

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
			int buttonH = Math.Max((int)lineH, IconSize);
			int rowH = buttonH + Pad;
			var rows = new List<Row>();
			foreach (BossLoadouts.Preset preset in BossLoadouts.Presets)
				rows.Add(new Row(preset.Name, preset.IconNpc, () => BossLoadouts.Apply(preset)));

			float titleWidth = font.MeasureString("[-] TERRABOT BOSSES").X * TextScale;
			float labelWidth = 0;
			foreach (Row row in rows)
				labelWidth = Math.Max(labelWidth, font.MeasureString(row.Label).X * TextScale);
			int width = (int)Math.Max(titleWidth, IconSize + Pad + labelWidth) + Pad * 4;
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
				var rect = new Rectangle(box.X + Pad, y, box.Width - Pad * 2, buttonH);
				bool hover = rect.Contains(mouse);
				sb.Draw(pixel, rect, ButtonColor * (hover ? 1f : 0.75f));
				DrawIcon(sb, row.IconNpc, new Rectangle(rect.X + Pad, rect.Y, IconSize, buttonH));
				Vector2 size = font.MeasureString(row.Label) * TextScale;
				sb.DrawString(font, row.Label, new Vector2(rect.X + Pad * 2 + IconSize, rect.Center.Y - size.Y / 2f), Color.White,
					0f, Vector2.Zero, TextScale, SpriteEffects.None, 0f);
				if (hover && clicked)
					row.OnClick();
				y += rowH;
			}
		}

		/// <summary>Draws the boss's map icon, shrunk to fit <paramref name="area"/> and centered in it. Skips bosses without one.</summary>
		static void DrawIcon(SpriteBatch sb, int npcType, Rectangle area)
		{
			int index = ContentSamples.NpcsByNetId[npcType].GetBossHeadTextureIndex();
			if (index < 0 || index >= TextureAssets.NpcHeadBoss.Length)
				return;
			Texture2D icon = TextureAssets.NpcHeadBoss[index].Value;
			float scale = Math.Min(1f, Math.Min((float)area.Width / icon.Width, (float)area.Height / icon.Height));
			Vector2 size = new Vector2(icon.Width, icon.Height) * scale;
			sb.Draw(icon, area.Center.ToVector2() - size / 2f, null, Color.White, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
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
