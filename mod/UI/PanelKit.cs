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
	/// <summary>Drawing helpers shared by the mod's panels: rounded fills, boss and item icons, the real mouse, and the UI layer.</summary>
	public class PanelKit : ModSystem
	{
		public const int Pad = 6;
		public const float CornerRatio = 0.35f; // button corner radius as a share of the button's height
		public const int Stroke = 2;            // button outline width, in pixels
		static readonly Dictionary<(int radius, int stroke), Texture2D> roundedCache = new();

		public static DynamicSpriteFont Font => FontAssets.MouseText.Value;

		/// <summary>Adds a UI layer that calls <paramref name="draw"/> while in a world, under the mouse text.</summary>
		public static void AddLayer(List<GameInterfaceLayer> layers, string name, Action<SpriteBatch> draw)
		{
			int index = layers.FindIndex(l => l.Name == "Vanilla: Mouse Text");
			if (index < 0)
				return;
			layers.Insert(index, new LegacyGameInterfaceLayer("TerrabotStateTracker: " + name, () => {
				if (!Main.gameMenu)
					draw(Main.spriteBatch);
				return true;
			}, InterfaceScaleType.UI));
		}

		public static int ButtonRadius(int height) => (int)(height * CornerRatio);

		/// <summary>
		/// Fills <paramref name="rect"/> with rounded corners, or with <paramref name="stroke"/> &gt; 0 draws only an outline
		/// that wide. Uses a small rounded square stretched like a 9-slice, so the corners keep their shape at any size.
		/// </summary>
		public static void Fill(SpriteBatch sb, Rectangle rect, Color color, int radius, int stroke = 0)
		{
			radius = Math.Max(0, Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2));
			stroke = Math.Min(stroke, radius);
			if (!roundedCache.TryGetValue((radius, stroke), out Texture2D tex))
				roundedCache[(radius, stroke)] = tex = MakeRounded(radius, stroke);
			Utils.DrawSplicedPanel(sb, tex, rect.X, rect.Y, rect.Width, rect.Height, radius, radius, radius, radius, color);
		}

		/// <summary>
		/// A white (2r+1)-pixel square with corners rounded to radius r and soft (antialiased) edges.
		/// With a stroke, only a ring that wide along the edge is drawn.
		/// </summary>
		static Texture2D MakeRounded(int r, int stroke)
		{
			int n = 2 * r + 1;
			var data = new Color[n * n];
			for (int y = 0; y < n; y++)
				for (int x = 0; x < n; x++) {
					// Signed distance from the pixel center to the shape's edge: negative inside, positive outside.
					float qx = r - Math.Min(x + 0.5f, n - x - 0.5f);
					float qy = r - Math.Min(y + 0.5f, n - y - 0.5f);
					float outside = MathF.Sqrt(MathF.Pow(Math.Max(qx, 0f), 2) + MathF.Pow(Math.Max(qy, 0f), 2));
					float dist = outside + Math.Min(Math.Max(qx, qy), 0f) - r;
					// Each edge fades over one pixel. A ring is the full shape minus the same shape shrunk by the stroke.
					float alpha = Math.Clamp(0.5f - dist, 0f, 1f);
					if (stroke > 0)
						alpha -= Math.Clamp(0.5f - (dist + stroke), 0f, 1f);
					data[y * n + x] = Color.White * alpha; // premultiplied, as the game's sprite batch expects
				}
			var tex = new Texture2D(Main.graphics.GraphicsDevice, n, n);
			tex.SetData(data);
			return tex;
		}

		public override void Unload()
		{
			foreach (Texture2D tex in roundedCache.Values)
				Main.QueueMainThreadAction(tex.Dispose);
			roundedCache.Clear();
		}

		/// <summary>Draws the boss's map icon, shrunk to fit <paramref name="area"/> and centered in it. Skips bosses without one.</summary>
		public static void DrawIcon(SpriteBatch sb, int npcType, Rectangle area)
		{
			int index = ContentSamples.NpcsByNetId[npcType].GetBossHeadTextureIndex();
			if (index < 0 || index >= TextureAssets.NpcHeadBoss.Length)
				return;
			Texture2D icon = TextureAssets.NpcHeadBoss[index].Value;
			DrawFitted(sb, icon, icon.Bounds, area);
		}

		/// <summary>Draws the item's inventory sprite (its first frame, if animated), shrunk to fit <paramref name="area"/> and centered in it.</summary>
		public static void DrawItemIcon(SpriteBatch sb, int itemType, Rectangle area)
		{
			Main.instance.LoadItem(itemType); // item textures load on first use
			Texture2D texture = TextureAssets.Item[itemType].Value;
			DrawFitted(sb, texture, Main.itemAnimations[itemType]?.GetFrame(texture) ?? texture.Bounds, area);
		}

		static void DrawFitted(SpriteBatch sb, Texture2D texture, Rectangle source, Rectangle area)
		{
			float scale = Math.Min(1f, Math.Min((float)area.Width / source.Width, (float)area.Height / source.Height));
			Vector2 size = new Vector2(source.Width, source.Height) * scale;
			sb.Draw(texture, area.Center.ToVector2() - size / 2f, source, Color.White, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
		}

		/// <summary>A checkmark filling <paramref name="area"/>: a short stroke down to the bottom, a long one up to the
		/// top-right corner. Drawn from lines rather than a texture, so it is sharp at any size.</summary>
		public static void DrawCheck(SpriteBatch sb, Rectangle area, Color color)
		{
			var left = new Vector2(area.Left, area.Top + area.Height * 0.55f);
			var bottom = new Vector2(area.Left + area.Width * 0.38f, area.Bottom);
			var right = new Vector2(area.Right, area.Top);
			Line(sb, left, bottom, color, Stroke);
			Line(sb, bottom, right, color, Stroke);
		}

		static void Line(SpriteBatch sb, Vector2 from, Vector2 to, Color color, float thickness)
		{
			Vector2 d = to - from;
			sb.Draw(TextureAssets.MagicPixel.Value, from, new Rectangle(0, 0, 1, 1), color, (float)Math.Atan2(d.Y, d.X),
				new Vector2(0f, 0.5f), new Vector2(d.Length(), thickness), SpriteEffects.None, 0f);
		}

		public static void Text(SpriteBatch sb, string text, Vector2 pos, Color color, float scale) =>
			sb.DrawString(Font, text, pos, color, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);

		/// <summary>
		/// Mouse position in UI space. Uses the real mouse, not Main.mouseX/Y,
		/// because auto-combat overwrites those to aim.
		/// </summary>
		public static Point UiMouse()
		{
			var realMouse = new Vector2(PlayerInput.MouseX, PlayerInput.MouseY);
			return Vector2.Transform(realMouse, Matrix.Invert(Main.UIScaleMatrix)).ToPoint();
		}
	}

	/// <summary>
	/// A panel's position and title bar. Press on the title bar to pick the panel up, move the mouse to drag it, release
	/// to drop it. A press and release that barely moves is a click and collapses or expands the panel instead. The eye at
	/// the right end of the title bar shows which: open while expanded, crossed out while collapsed (the game's accessory
	/// visibility icons).
	/// </summary>
	public sealed class DraggablePanel
	{
		const int DragThreshold = 4; // pixels the mouse may move during a click before it counts as a drag

		public Point Origin;
		public bool Collapsed;
		public bool Dragging { get; private set; }
		bool moved;
		Point grabOffset, start;

		public DraggablePanel(Point origin) => Origin = origin;

		/// <summary>A click inside the panel this frame, ignoring the press that starts a drag.</summary>
		public bool Clicked => Main.mouseLeft && Main.mouseLeftRelease && !Dragging;

		public void UpdateDrag(Point mouse, int width, int headerH)
		{
			var header = new Rectangle(Origin.X, Origin.Y, width, headerH);
			if (!Dragging && Main.mouseLeft && Main.mouseLeftRelease && header.Contains(mouse)) {
				Dragging = true;
				moved = false;
				start = mouse;
				grabOffset = new Point(mouse.X - Origin.X, mouse.Y - Origin.Y);
			}
			if (!Dragging)
				return;

			if (!Main.mouseLeft) { // dropped
				Dragging = false;
				if (!moved)
					Collapsed = !Collapsed;
				return;
			}

			if (Math.Abs(mouse.X - start.X) > DragThreshold || Math.Abs(mouse.Y - start.Y) > DragThreshold)
				moved = true;
			if (!moved)
				return;

			// Follow the mouse, but keep the whole title bar on screen so the panel can't be lost.
			int screenW = (int)(Main.screenWidth / Main.UIScale), screenH = (int)(Main.screenHeight / Main.UIScale);
			Origin = new Point(
				Math.Clamp(mouse.X - grabOffset.X, 0, Math.Max(0, screenW - width)),
				Math.Clamp(mouse.Y - grabOffset.Y, 0, Math.Max(0, screenH - headerH)));
		}

		static Texture2D EyeTexture(bool open) => (open ? TextureAssets.InventoryTickOn : TextureAssets.InventoryTickOff).Value;

		/// <summary>Where the eye sits: at its own size, at the right end of the title bar, centered vertically.</summary>
		Rectangle EyeRect(Rectangle header)
		{
			Texture2D eye = EyeTexture(!Collapsed);
			return new Rectangle(header.Right - PanelKit.Pad - eye.Width, header.Center.Y - eye.Height / 2, eye.Width, eye.Height);
		}

		/// <summary>
		/// Draws the background and title bar of a panel of this size, and keeps clicks on it from firing the held item.
		/// The title bar shows <paramref name="logo"/> if given, else <paramref name="title"/> as text, then the eye.
		/// </summary>
		public void DrawFrame(SpriteBatch sb, Rectangle box, int headerH, int radius, string title, float textScale, Point mouse,
			Texture2D logo = null)
		{
			PanelKit.Fill(sb, box, Color.Black * 0.6f, radius);
			if (Dragging || box.Contains(mouse))
				Main.LocalPlayer.mouseInterface = true;

			var header = new Rectangle(box.X, box.Y, box.Width, headerH);
			bool hover = Dragging || header.Contains(mouse);
			if (hover)
				PanelKit.Fill(sb, header, Color.White * (Dragging ? 0.25f : 0.15f), radius);
			if (logo != null)
				sb.Draw(logo, new Vector2(box.X + PanelKit.Pad, header.Center.Y - logo.Height / 2), Color.White);
			else
				PanelKit.Text(sb, title, new Vector2(box.X + PanelKit.Pad, box.Y + PanelKit.Pad), Color.Cyan, textScale);

			sb.Draw(EyeTexture(!Collapsed), EyeRect(header), hover ? Color.White : Color.White * 0.7f);
		}
	}
}
