using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.UI;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Collapsible, draggable panel (starts top-left): the AI play and auto-combat toggles, the enemy switch, one teleport
	/// button per saved arena, one equip-and-spawn button per boss, the recorder toggle and folder, then the state viewer button.
	/// Rows are rebuilt every frame, so new arenas show up immediately.
	/// </summary>
	public class ControlPanel : ModSystem
	{
		const float TextScale = 0.8f;
		const int Pad = PanelKit.Pad;
		const int IconSize = 26;
		static readonly DraggablePanel panel = new(new Point(10, 80));
		static readonly Color Idle = new(60, 70, 110);
		static readonly Color Active = new(40, 150, 60);
		static readonly Color Boss = new(80, 55, 115);

		/// <summary>The Terrabot wordmark in the title bar (UI/Logo.png, 105 x 17, shrunk from the 1418 x 229 original by
		/// averaging). The asset system caches it after the first request.</summary>
		static Texture2D Logo => ModContent.Request<Texture2D>("TerrabotStateTracker/UI/Logo", AssetRequestMode.ImmediateLoad).Value;

		/// <summary>Accent color and item icon of each arena's teleport button, by arena name (any case). Arenas saved
		/// under other names keep the plain look.</summary>
		static readonly Dictionary<string, (Color Fill, int IconItem)> ArenaLooks = new(StringComparer.OrdinalIgnoreCase) {
			["Surface"] = (new(50, 115, 165), ItemID.Sunflower),          // sky blue
			["Corruption"] = (new(110, 50, 120), ItemID.VileMushroom),    // corrupt purple
			["Underworld"] = (new(155, 55, 30), ItemID.HellstoneBar),     // lava red
			["Jungle"] = (new(85, 125, 30), ItemID.JungleSpores),         // moss green
			["Temple"] = (new(150, 95, 35), ItemID.LihzahrdPowerCell),    // lihzahrd brick orange
		};

		/// <summary>One line in the panel. A null OnClick makes it a plain text label. IconNpc, if set, draws that boss's
		/// map icon; IconItem, if set, draws that item's sprite.</summary>
		record Row(string Label, Color Fill, Action OnClick, int IconNpc = -1, int IconItem = -1)
		{
			public bool HasIcon => IconNpc >= 0 || IconItem >= 0;
		}

		public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers) =>
			PanelKit.AddLayer(layers, "Control Panel", Draw);

		// ---- Content ------------------------------------------------------------------------

		static List<Row> BuildRows()
		{
			var rows = new List<Row> {
				new(AiPlay.Enabled ? "AI play: ON (" + (ActionTracker.HumanInControl ? "you're in control" : AiPlay.Status) + ")"
					: AiPlay.Status == "off" ? "AI play: OFF" : "AI play: OFF (" + AiPlay.Status + ")",
					AiPlay.Enabled ? Active : Idle, AiPlay.Toggle),
				new("AI model: " + System.IO.Path.GetFileName(AiPlay.CheckpointPath), Idle, AiPlay.PickCheckpoint),
				new(AiPlay.Enabled ? "Auto-combat: ON (AI)" : AutoCombat.Enabled ? "Auto-combat: ON" : "Auto-combat: OFF",
					(AiPlay.Enabled || AutoCombat.Enabled) ? Active : Idle,
					AiPlay.Enabled ? null : () => AutoCombat.Enabled = !AutoCombat.Enabled),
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
					var (fill, item) = ArenaLooks.GetValueOrDefault(a.Name, (Idle, -1));
					rows.Add(new(a.Name, fill, () => ArenaSystem.TeleportTo(Main.LocalPlayer, a), IconItem: item));
				}
			}
			rows.Add(new("Spawn boss", Color.Transparent, null));
			foreach (BossLoadouts.Preset preset in BossLoadouts.Presets) {
				BossLoadouts.Preset p = preset;
				rows.Add(new(p.Name, Boss, () => BossLoadouts.Apply(p), p.IconNpc));
			}
			rows.Add(new("Recording", Color.Transparent, null));
			rows.Add(new(Recorder.Enabled ? "Record during fight: ON" : "Record during fight: OFF", Recorder.Enabled ? Active : Idle,
				Recorder.Toggle));
			rows.Add(new("Recording path: " + ShortPath(RecorderConfig.Instance.Folder), Idle, Recorder.OpenFolder));
			rows.Add(new("State viewer", Color.Transparent, null));
			rows.Add(new(StatePanel.Visible ? "Hide state" : "Show state", StatePanel.Visible ? Active : Idle,
				() => StatePanel.Visible = !StatePanel.Visible));
			return rows;
		}

		/// <summary>The last two folders of a path, so the button stays narrow. Set the full path in Mod Configuration.</summary>
		static string ShortPath(string path)
		{
			string[] parts = path.TrimEnd('/', '\\').Split('/', '\\');
			return parts.Length <= 2 ? path : ".../" + string.Join("/", parts[^2..]);
		}

		// ---- Drawing ------------------------------------------------------------------------

		static void Draw(SpriteBatch sb)
		{
			float lineH = PanelKit.Font.LineSpacing * TextScale;
			List<Row> rows = BuildRows();

			// Layout: a header row, then (when expanded) one row per entry, as wide as the longest label.
			float textWidth = PanelKit.Font.MeasureString("Auto-combat: OFF").X * TextScale;
			int headerH = Math.Max((int)lineH, Logo.Height) + Pad * 2;
			int height = headerH;
			foreach (Row r in rows) {
				textWidth = Math.Max(textWidth, PanelKit.Font.MeasureString(r.Label).X * TextScale + (r.HasIcon ? IconSize + Pad : 0));
				if (!panel.Collapsed)
					height += RowHeight(r, lineH) + Pad;
			}
			int width = (int)textWidth + Pad * 4;

			Point mouse = PanelKit.UiMouse();
			panel.UpdateDrag(mouse, width, headerH);
			var box = new Rectangle(panel.Origin.X, panel.Origin.Y, width, height);
			// The panel's corners curve around the buttons' corners: its radius is a button's plus the gap between them.
			panel.DrawFrame(sb, box, headerH, PanelKit.ButtonRadius((int)lineH) + Pad, "TERRABOT", TextScale, mouse, Logo);
			if (panel.Collapsed)
				return;

			int y = box.Y + headerH;
			foreach (Row row in rows) {
				var rect = new Rectangle(box.X + Pad, y, box.Width - Pad * 2, RowHeight(row, lineH));
				DrawRow(sb, rect, row, mouse, panel.Clicked);
				y += rect.Height + Pad;
			}
		}

		static int RowHeight(Row row, float lineH) => row.HasIcon ? Math.Max((int)lineH, IconSize) : (int)lineH;

		/// <summary>A button (filled, outlined, clickable) or a text label (no fill, no click).</summary>
		static void DrawRow(SpriteBatch sb, Rectangle rect, Row row, Point mouse, bool clicked)
		{
			bool isButton = row.OnClick != null;
			bool hover = isButton && rect.Contains(mouse);
			if (isButton) {
				int radius = PanelKit.ButtonRadius(rect.Height);
				PanelKit.Fill(sb, rect, row.Fill * (hover ? 1f : 0.75f), radius);
				PanelKit.Fill(sb, rect, Color.Lerp(row.Fill, Color.White, hover ? 0.6f : 0.35f), radius, PanelKit.Stroke);
			}

			Vector2 size = PanelKit.Font.MeasureString(row.Label) * TextScale;
			Vector2 pos = isButton ? rect.Center.ToVector2() - size / 2f : new Vector2(rect.X, rect.Y);
			if (row.HasIcon) { // icon on the left, name right after it
				var iconArea = new Rectangle(rect.X + Pad, rect.Y, IconSize, rect.Height);
				if (row.IconNpc >= 0)
					PanelKit.DrawIcon(sb, row.IconNpc, iconArea);
				else
					PanelKit.DrawItemIcon(sb, row.IconItem, iconArea);
				pos = new Vector2(rect.X + Pad * 2 + IconSize, rect.Center.Y - size.Y / 2f);
			}
			PanelKit.Text(sb, row.Label, pos, isButton ? Color.White : Color.Gray, TextScale);

			if (hover && clicked)
				row.OnClick();
		}
	}
}
