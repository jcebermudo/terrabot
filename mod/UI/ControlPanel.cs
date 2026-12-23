using System;
using System.Collections.Generic;
using System.Linq;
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
	/// button per saved arena, one equip-and-spawn button per boss with the boss loop, the recorder toggle and folder,
	/// the state viewer button, then the window size button.
	/// Rows are rebuilt every frame, so new arenas show up immediately.
	/// </summary>
	public class ControlPanel : ModSystem
	{
		const float TextScale = 0.8f;
		const int Pad = PanelKit.Pad;
		const int IconSize = 26;
		const int CheckSize = 10; // the checkmark on a toggle that is on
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

		/// <summary>One entry in the panel. A null OnClick makes it a plain text label. IconNpc, if set, draws that boss's
		/// map icon; IconItem, if set, draws that item's sprite. InGrid entries sit two to a line, in equal columns.
		/// An Inline entry sits at the right end of the line of the entry before it, as wide as its own content.
		/// Checked draws a checkmark before the label: the toggle is on.</summary>
		record Row(string Label, Color Fill, Action OnClick, int IconNpc = -1, int IconItem = -1, bool InGrid = false,
			bool Checked = false, bool Inline = false)
		{
			public bool HasIcon => IconNpc >= 0 || IconItem >= 0;

			/// <summary>The label, icon and checkmark, plus a Pad on each side.</summary>
			public int Width => (int)(PanelKit.Font.MeasureString(Label).X * TextScale) + (HasIcon ? IconSize + Pad : 0)
				+ (Checked ? CheckSize + Pad : 0) + Pad * 2;
		}

		public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers) =>
			PanelKit.AddLayer(layers, "Control Panel", Draw);

		// ---- Content ------------------------------------------------------------------------

		static List<Row> BuildRows()
		{
			var rows = new List<Row> {
				Toggle(AiPlay.Enabled ? "AI play (" + (ActionTracker.HumanInControl ? "you're in control" : AiPlay.Status) + ")"
					: AiPlay.Status == "off" ? "AI play" : "AI play (" + AiPlay.Status + ")",
					AiPlay.Enabled, AiPlay.Toggle),
				new("AI model: " + System.IO.Path.GetFileName(AiPlay.CheckpointPath), Idle, AiPlay.PickCheckpoint),
				// AI play needs auto-combat, so while it runs this shows on and can't be clicked.
				AiPlay.Enabled ? new("Auto-combat (AI)", Active, null, Checked: true)
					: Toggle("Auto-combat", AutoCombat.Enabled, () => AutoCombat.Enabled = !AutoCombat.Enabled),
				// Shows what auto-combat is looking at, so a missing attack can be told apart from a missing target.
				AutoCombat.Enabled
					? new("Target: " + AutoCombat.Status, Color.Transparent, null)
					: null,
				Toggle("Enemies", EnemyFilter.EnemiesOn, Evaluation.Locked(() => EnemyFilter.EnemiesOn = !EnemyFilter.EnemiesOn)),
			};

			rows.RemoveAll(r => r == null);
			if (ArenaSystem.Arenas.Count > 0) {
				rows.Add(new("Teleport to arena", Color.Transparent, null));
				foreach (Arena arena in ArenaSystem.Arenas.ToArray()) {
					Arena a = arena;
					var (fill, item) = ArenaLooks.GetValueOrDefault(a.Name, (Idle, -1));
					rows.Add(new(a.Name, fill, Evaluation.Locked(() => ArenaSystem.TeleportTo(Main.LocalPlayer, a)), IconItem: item, InGrid: true));
				}
			}
			rows.Add(new("Spawn boss", Color.Transparent, null));
			rows.Add(Toggle("Loop", BossLoop.Enabled, BossLoop.Toggle) with { Inline = true });
			foreach (BossLoadouts.Preset preset in BossLoadouts.Presets) {
				BossLoadouts.Preset p = preset;
				rows.Add(new(p.Name, Boss, Evaluation.Locked(() => Evaluation.BossClicked(p)), p.IconNpc, InGrid: true));
			}
			rows.Add(new("Evaluate the AI model", Color.Transparent, null));
			rows.Add(Toggle(Evaluation.Label, Evaluation.Armed || Evaluation.Running,
				FastCheck.Running ? Evaluation.Locked(Evaluation.Toggle) : Evaluation.Toggle));
			rows.Add(Toggle("Fast", Evaluation.Fast, Evaluation.ToggleFast) with { Inline = true });
			if (Evaluation.Running)
				rows.Add(new(Evaluation.Progress, Color.Transparent, null));
			rows.Add(Toggle(FastCheck.Label, FastCheck.Running, FastCheck.Running ? FastCheck.Toggle : Evaluation.Locked(FastCheck.Toggle)));
			if (FastCheck.Running)
				rows.Add(new(FastCheck.Progress, Color.Transparent, null));
			rows.Add(new("Recording", Color.Transparent, null));
			rows.Add(Toggle("Record during fight", Recorder.Enabled, Recorder.Toggle));
			rows.Add(new("Recording path: " + ShortPath(RecorderConfig.Instance.Folder), Idle, Recorder.OpenFolder));
			rows.Add(new("State viewer", Color.Transparent, null));
			rows.Add(Toggle("Show state", StatePanel.Visible, () => StatePanel.Visible = !StatePanel.Visible));
			rows.Add(new($"Window size: {Main.screenWidth} x {Main.screenHeight}", Color.Transparent, null));
			rows.Add(Toggle($"Set {TargetPicker.ViewWidth} x {TargetPicker.ViewHeight}",
				Main.screenWidth == TargetPicker.ViewWidth && Main.screenHeight == TargetPicker.ViewHeight, SetWindowSize) with { Inline = true });
			return rows;
		}

		/// <summary>Resizes the window (leaving fullscreen) to the area auto-combat targets, so the player sees all of it.
		/// Queued, because resizing recreates the render targets and this is called in the middle of drawing.</summary>
		static void SetWindowSize() => Main.QueueMainThreadAction(() =>
			Main.SetDisplayMode(TargetPicker.ViewWidth, TargetPicker.ViewHeight, fullscreen: false));

		/// <summary>An on/off button: green with a checkmark while on, plain while off.</summary>
		static Row Toggle(string label, bool on, Action onClick) => new(label, on ? Active : Idle, onClick, Checked: on);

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
			List<List<Row>> lines = Lines(BuildRows());

			// Layout: a header, then (when expanded) one line per entry, or two grid entries side by side. The panel is
			// as wide as its widest line: a lone entry needs its content plus a Pad on each side, a grid line two equal
			// columns of the widest grid entry with a Pad between them.
			float inner = PanelKit.Font.MeasureString("Auto-combat (AI)").X * TextScale + CheckSize + Pad * 3;
			int headerH = Math.Max((int)lineH, Logo.Height) + Pad * 2;
			int height = headerH;
			foreach (List<Row> line in lines) {
				inner = Math.Max(inner, line[0].InGrid ? line.Max(r => r.Width) * 2 + Pad : line.Sum(r => r.Width) + (line.Count - 1) * Pad);
				if (!panel.Collapsed)
					height += LineHeight(line, lineH) + Pad;
			}
			int width = (int)inner + Pad * 2;

			Point mouse = PanelKit.UiMouse();
			panel.UpdateDrag(mouse, width, headerH);
			var box = new Rectangle(panel.Origin.X, panel.Origin.Y, width, height);
			// The panel's corners curve around the buttons' corners: its radius is a button's plus the gap between them.
			panel.DrawFrame(sb, box, headerH, PanelKit.ButtonRadius((int)lineH) + Pad, "TERRABOT", TextScale, mouse, Logo);
			if (panel.Collapsed)
				return;

			int y = box.Y + headerH;
			foreach (List<Row> line in lines) {
				int innerW = box.Width - Pad * 2;
				int h = LineHeight(line, lineH);
				int x = box.X + Pad;
				foreach (Row r in line) {
					int cellW = r.InGrid ? (innerW - Pad) / 2 : line.Count > 1 ? r.Width : innerW;
					if (r.Inline) // at the right edge of the panel
						x = box.X + Pad + innerW - cellW;
					DrawRow(sb, new Rectangle(x, y, cellW, h), r, mouse, panel.Clicked);
					x += cellW + Pad;
				}
				y += h + Pad;
			}
		}

		/// <summary>Rows grouped into lines: grid rows two to a line (an odd one out sits alone in the left column),
		/// inline rows join the line before them, and every other row gets a line of its own.</summary>
		static List<List<Row>> Lines(List<Row> rows)
		{
			var lines = new List<List<Row>>();
			foreach (Row r in rows) {
				if (r.Inline || r.InGrid && lines.Count > 0 && lines[^1].Count == 1 && lines[^1][0].InGrid)
					lines[^1].Add(r);
				else
					lines.Add(new List<Row> { r });
			}
			return lines;
		}

		static int LineHeight(List<Row> line, float lineH) =>
			line.Max(row => row.HasIcon ? Math.Max((int)lineH, IconSize) : (int)lineH);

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
			if (row.Checked) { // the checkmark and the label are centered together, the checkmark first
				pos.X += (CheckSize + Pad) / 2f;
				PanelKit.DrawCheck(sb, new Rectangle((int)pos.X - Pad - CheckSize, rect.Center.Y - CheckSize / 2, CheckSize, CheckSize), Color.White);
			}
			PanelKit.Text(sb, row.Label, pos, isButton ? Color.White : Color.Gray, TextScale);

			if (hover && clicked)
				row.OnClick();
		}
	}
}
