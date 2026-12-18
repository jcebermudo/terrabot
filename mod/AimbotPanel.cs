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
	/// <summary>Collapsible panel with one button that toggles the aimbot.</summary>
	public class AimbotPanel : ModSystem
	{
		const float Scale = 0.8f;
		const int Pad = 6;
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
			var font = FontAssets.MouseText.Value;
			Texture2D pixel = TextureAssets.MagicPixel.Value;
			float lineH = font.LineSpacing * Scale;

			string title = collapsed ? "[+] AIMBOT" : "[-] AIMBOT";
			string label = Aimbot.Enabled ? "Aimbot: ON" : "Aimbot: OFF";
			int width = (int)(font.MeasureString("Aimbot: OFF").X * Scale) + Pad * 4;
			int height = (int)lineH + Pad * 2 + (collapsed ? 0 : (int)lineH + Pad);
			var box = new Rectangle(10, 80, width, height);
			sb.Draw(pixel, box, Color.Black * 0.6f);

			// Draw layer uses UI scaling; use the real mouse because the aimbot moves Main.mouseX/Y.
			var realMouse = new Vector2(PlayerInput.MouseX, PlayerInput.MouseY);
			Point mouse = Vector2.Transform(realMouse, Matrix.Invert(Main.UIScaleMatrix)).ToPoint();
			bool clicked = Main.mouseLeft && Main.mouseLeftRelease;
			if (box.Contains(mouse))
				Main.LocalPlayer.mouseInterface = true; // keep panel clicks from firing the held item

			var header = new Rectangle(box.X, box.Y, box.Width, (int)lineH + Pad * 2);
			if (header.Contains(mouse)) {
				sb.Draw(pixel, header, Color.White * 0.15f);
				if (clicked)
					collapsed = !collapsed;
			}
			sb.DrawString(font, title, new Vector2(box.X + Pad, box.Y + Pad), Color.Cyan, 0f, Vector2.Zero, Scale, SpriteEffects.None, 0f);

			if (collapsed)
				return;

			var button = new Rectangle(box.X + Pad, box.Y + Pad * 2 + (int)lineH, box.Width - Pad * 2, (int)lineH);
			bool hover = button.Contains(mouse);
			Color fill = Aimbot.Enabled ? new Color(40, 150, 60) : new Color(60, 70, 110);
			sb.Draw(pixel, button, fill * (hover ? 1f : 0.75f));
			Vector2 size = font.MeasureString(label) * Scale;
			sb.DrawString(font, label, button.Center.ToVector2() - size / 2f, Color.White, 0f, Vector2.Zero, Scale, SpriteEffects.None, 0f);
			if (hover && clicked)
				Aimbot.Enabled = !Aimbot.Enabled;
		}
	}
}
