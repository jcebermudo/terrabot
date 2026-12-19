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
	/// <summary>
	/// Collapsible, draggable panel (starts top-left): an auto-combat toggle, the enemy switch, one teleport button per
	/// saved arena, then one equip-and-spawn button per boss.
	/// Rows are rebuilt every frame, so new arenas show up immediately.
	/// </summary>
	public class ControlPanel : ModSystem
	{
		const float TextScale = 0.8f;
		const int Pad = 6;
		const int DragThreshold = 4; // pixels the mouse may move during a click before it counts as a drag
		const int IconSize = 26;
		const float CornerRatio = 0.35f; // button corner radius as a share of the button's height
		const int Stroke = 2;            // button outline width, in pixels
		static readonly Dictionary<(int radius, int stroke), Texture2D> roundedCache = new();
		static Point origin = new(10, 80);
		static readonly Color Idle = new(60, 70, 110);
		static readonly Color Active = new(40, 150, 60);
		static readonly Color Boss = new(80, 55, 115);

		static bool collapsed;

		// Dragging by the title bar.
		static bool dragging, dragMoved;
		static Point dragGrabOffset, dragStart;

		/// <summary>One line in the panel. A null OnClick makes it a plain text label. IconNpc, if set, draws that boss's map icon.</summary>
		record Row(string Label, Color Fill, Action OnClick, int IconNpc = -1);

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
			rows.Add(new("Spawn boss", Color.Transparent, null));
			foreach (BossLoadouts.Preset preset in BossLoadouts.Presets) {
				BossLoadouts.Preset p = preset;
				rows.Add(new(p.Name, Boss, () => BossLoadouts.Apply(p), p.IconNpc));
			}
			return rows;
		}

		// ---- Drawing ------------------------------------------------------------------------

		static void Draw(SpriteBatch sb)
		{
			DynamicSpriteFont font = FontAssets.MouseText.Value;
			float lineH = font.LineSpacing * TextScale;
			List<Row> rows = BuildRows();

			// Layout: a header row, then (when expanded) one row per entry, as wide as the longest label.
			float textWidth = font.MeasureString("Auto-combat: OFF").X * TextScale;
			int height = (int)lineH + Pad * 2;
			foreach (Row r in rows) {
				textWidth = Math.Max(textWidth, font.MeasureString(r.Label).X * TextScale + (r.IconNpc >= 0 ? IconSize + Pad : 0));
				if (!collapsed)
					height += RowHeight(r, lineH) + Pad;
			}
			int width = (int)textWidth + Pad * 4;

			Point mouse = UiMouse();
			int headerH = (int)lineH + Pad * 2;
			UpdateDrag(mouse, width, height, headerH);

			var box = new Rectangle(origin.X, origin.Y, width, height);
			// The panel's corners curve around the buttons' corners: its radius is a button's plus the gap between them.
			int panelRadius = ButtonRadius((int)lineH) + Pad;
			Fill(sb, box, Color.Black * 0.6f, panelRadius);

			bool clicked = Main.mouseLeft && Main.mouseLeftRelease && !dragging;
			if (dragging || box.Contains(mouse))
				Main.LocalPlayer.mouseInterface = true; // keep panel clicks from firing the held item

			DrawHeader(sb, font, box, lineH, mouse, panelRadius);
			if (collapsed)
				return;

			int y = box.Y + (int)lineH + Pad * 2;
			foreach (Row row in rows) {
				var rect = new Rectangle(box.X + Pad, y, box.Width - Pad * 2, RowHeight(row, lineH));
				DrawRow(sb, font, rect, row, mouse, clicked);
				y += rect.Height + Pad;
			}
		}

		static int ButtonRadius(int height) => (int)(height * CornerRatio);

		static int RowHeight(Row row, float lineH) => row.IconNpc >= 0 ? Math.Max((int)lineH, IconSize) : (int)lineH;

		/// <summary>
		/// Press on the title bar to pick the panel up, move the mouse to drag it, release to drop it. A press and
		/// release that barely moves is a click and collapses or expands the panel instead.
		/// </summary>
		static void UpdateDrag(Point mouse, int width, int height, int headerH)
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

			if (!Main.mouseLeft) { // dropped
				dragging = false;
				if (!dragMoved)
					collapsed = !collapsed;
				return;
			}

			if (Math.Abs(mouse.X - dragStart.X) > DragThreshold || Math.Abs(mouse.Y - dragStart.Y) > DragThreshold)
				dragMoved = true;
			if (!dragMoved)
				return;

			// Follow the mouse, but keep the whole title bar on screen so the panel can't be lost.
			int screenW = (int)(Main.screenWidth / Main.UIScale), screenH = (int)(Main.screenHeight / Main.UIScale);
			origin = new Point(
				Math.Clamp(mouse.X - dragGrabOffset.X, 0, Math.Max(0, screenW - width)),
				Math.Clamp(mouse.Y - dragGrabOffset.Y, 0, Math.Max(0, screenH - headerH)));
		}

		/// <summary>Title row. Dragging it moves the panel; clicking it collapses or expands the panel.</summary>
		static void DrawHeader(SpriteBatch sb, DynamicSpriteFont font, Rectangle box, float lineH, Point mouse, int panelRadius)
		{
			var header = new Rectangle(box.X, box.Y, box.Width, (int)lineH + Pad * 2);
			if (dragging || header.Contains(mouse))
				Fill(sb, header, Color.White * (dragging ? 0.25f : 0.15f), panelRadius);

			string title = collapsed ? "[+] TERRABOT" : "[-] TERRABOT";
			sb.DrawString(font, title, new Vector2(box.X + Pad, box.Y + Pad), Color.Cyan, 0f, Vector2.Zero, TextScale, SpriteEffects.None, 0f);
		}

		/// <summary>A button (filled, clickable) or a text label (no fill, no click).</summary>
		static void DrawRow(SpriteBatch sb, DynamicSpriteFont font, Rectangle rect, Row row, Point mouse, bool clicked)
		{
			bool isButton = row.OnClick != null;
			bool hover = isButton && rect.Contains(mouse);
			if (isButton) {
				int radius = ButtonRadius(rect.Height);
				Fill(sb, rect, row.Fill * (hover ? 1f : 0.75f), radius);
				Fill(sb, rect, Color.Lerp(row.Fill, Color.White, hover ? 0.6f : 0.35f), radius, Stroke);
			}

			Vector2 size = font.MeasureString(row.Label) * TextScale;
			Vector2 pos = isButton ? rect.Center.ToVector2() - size / 2f : new Vector2(rect.X, rect.Y);
			if (row.IconNpc >= 0) { // icon on the left, name right after it
				DrawIcon(sb, row.IconNpc, new Rectangle(rect.X + Pad, rect.Y, IconSize, rect.Height));
				pos = new Vector2(rect.X + Pad * 2 + IconSize, rect.Center.Y - size.Y / 2f);
			}
			Color color = isButton ? Color.White : Color.Gray;
			sb.DrawString(font, row.Label, pos, color, 0f, Vector2.Zero, TextScale, SpriteEffects.None, 0f);

			if (hover && clicked)
				row.OnClick();
		}

		/// <summary>
		/// Fills <paramref name="rect"/> with rounded corners, or with <paramref name="stroke"/> &gt; 0 draws only an outline
		/// that wide. Uses a small rounded square stretched like a 9-slice, so the corners keep their shape at any size.
		/// </summary>
		static void Fill(SpriteBatch sb, Rectangle rect, Color color, int radius, int stroke = 0)
		{
			radius = Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2);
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
