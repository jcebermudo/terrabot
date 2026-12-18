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
	/// <summary>Collapsible panel (top-left) with one button that toggles the aimbot.</summary>
	public class AimbotPanel : ModSystem
	{
		const float TextScale = 0.8f;
		const int Pad = 6;
		static readonly Point Origin = new(10, 80);

		static bool collapsed;

		public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
		{
			int index = layers.FindIndex(l => l.Name == "Vanilla: Mouse Text");
			if (index < 0)
				return;

			layers.Insert(index, new LegacyGameInterfaceLayer("TerrabotStateTracker: Aimbot Panel", () => {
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

			// Layout: a header row, plus a button row when expanded.
			int width = (int)(font.MeasureString("Aimbot: OFF").X * TextScale) + Pad * 4;
			int height = (int)lineH + Pad * 2 + (collapsed ? 0 : (int)lineH + Pad);
			var box = new Rectangle(Origin.X, Origin.Y, width, height);
			sb.Draw(pixel, box, Color.Black * 0.6f);

			Point mouse = UiMouse();
			bool clicked = Main.mouseLeft && Main.mouseLeftRelease;
			if (box.Contains(mouse))
				Main.LocalPlayer.mouseInterface = true; // keep panel clicks from firing the held item

			DrawHeader(sb, font, pixel, box, lineH, mouse, clicked);
			if (!collapsed)
				DrawToggleButton(sb, font, pixel, box, lineH, mouse, clicked);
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

			string title = collapsed ? "[+] AIMBOT" : "[-] AIMBOT";
			sb.DrawString(font, title, new Vector2(box.X + Pad, box.Y + Pad), Color.Cyan, 0f, Vector2.Zero, TextScale, SpriteEffects.None, 0f);
		}

		/// <summary>Green when on, blue when off. Clicking flips <see cref="Aimbot.Enabled"/>.</summary>
		static void DrawToggleButton(SpriteBatch sb, DynamicSpriteFont font, Texture2D pixel, Rectangle box, float lineH, Point mouse, bool clicked)
		{
			var button = new Rectangle(box.X + Pad, box.Y + Pad * 2 + (int)lineH, box.Width - Pad * 2, (int)lineH);
			bool hover = button.Contains(mouse);

			Color fill = Aimbot.Enabled ? new Color(40, 150, 60) : new Color(60, 70, 110);
			sb.Draw(pixel, button, fill * (hover ? 1f : 0.75f));

			string label = Aimbot.Enabled ? "Aimbot: ON" : "Aimbot: OFF";
			Vector2 size = font.MeasureString(label) * TextScale;
			sb.DrawString(font, label, button.Center.ToVector2() - size / 2f, Color.White, 0f, Vector2.Zero, TextScale, SpriteEffects.None, 0f);

			if (hover && clicked)
				Aimbot.Enabled = !Aimbot.Enabled;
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
