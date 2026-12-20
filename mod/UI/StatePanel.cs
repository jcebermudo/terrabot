using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ModLoader;
using Terraria.UI;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Draggable viewer for the game's current state, read live every frame. Drawing only: the values come from the
	/// feature files in State/Features, one per section of notes/OBSERVATION_SPACE.md, shown in the files' numbered
	/// order. Opened with the "Show state" button.
	/// </summary>
	public class StatePanel : ModSystem
	{
		public static bool Visible;

		const float TextScale = 0.7f;
		const int Pad = PanelKit.Pad;
		const int Cell = 5;                // pixels per terrain tile
		// The panel shows only the 8 nearest entities and counts the rest, so it fits on screen.
		// The recording writes ALL of them (notes/DATA_PIPELINE.md, "step").
		const int MaxEntities = 8;
		const int EntityLineChars = 46;    // wrap entity fields at about this many characters
		static readonly DraggablePanel panel = new(new Point(240, 80));

		static readonly Color KeyColor = new(170, 180, 200);
		static readonly Color SectionColor = new(255, 220, 110);
		static readonly Color[] TerrainColors = {
			Color.Transparent,
			new(150, 115, 85),  // 1 safe solid
			new(25, 30, 45),    // 2 empty
			new(215, 180, 110), // 3 platform
			new(60, 120, 230),  // 4 water, honey or shimmer
			new(220, 60, 60),   // 5 damaging solid
			new(255, 130, 0),   // 6 lava
		};
		static readonly string[] TerrainNames = { "", "safe solid", "empty", "platform", "liquid", "damaging solid", "lava" };

		/// <summary>
		/// One text line: a section title, a key with a value, or plain text, optionally with a color swatch.
		/// A Grid line stands for the terrain grid and takes its height.
		/// </summary>
		record Line(string Key, string Value = null, Color? ValueColor = null, bool Section = false, Color? Swatch = null, bool Grid = false);

		public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers) =>
			PanelKit.AddLayer(layers, "State Panel", Draw);

		static void Draw(SpriteBatch sb)
		{
			if (!Visible)
				return;
			Player player = Main.LocalPlayer;
			float lineH = PanelKit.Font.LineSpacing * TextScale;
			int headerH = (int)(PanelKit.Font.LineSpacing * 0.8f) + Pad * 2;
			int gridSize = TerrainFeatures.Size * Cell;

			NPC target = CombatFeatures.SelectedTarget(player);
			List<Fields> entities = EntityFeatures.Read(player, target);
			List<Line>[] columns = BuildColumns(player, target, entities);
			int LineHeight(Line l) => l.Grid ? gridSize + Pad : (int)lineH;
			int[] keyWidths = columns.Select(KeyWidth).ToArray();
			int[] widths = columns.Select((c, i) => Math.Max(ColumnWidth(c, keyWidths[i]), c.Any(l => l.Grid) ? gridSize : 0)).ToArray();
			int[] heights = columns.Select(c => c.Sum(LineHeight)).ToArray();

			int width = widths.Sum() + Pad * 2 * (columns.Length + 1);
			int height = headerH + (panel.Collapsed ? 0 : heights.Max() + Pad * 2);
			Point mouse = PanelKit.UiMouse();
			panel.UpdateDrag(mouse, width, headerH);
			var box = new Rectangle(panel.Origin.X, panel.Origin.Y, width, height);
			panel.DrawFrame(sb, box, headerH, PanelKit.ButtonRadius((int)lineH) + Pad, "STATE", 0.8f, mouse);
			if (panel.Collapsed)
				return;

			int x = box.X + Pad * 2;
			for (int i = 0; i < columns.Length; i++) {
				int y = box.Y + headerH + Pad;
				foreach (Line line in columns[i]) {
					if (line.Grid)
						DrawTerrain(sb, TerrainFeatures.Read(player), new Point(x, y));
					else
						DrawLine(sb, line, x, y, keyWidths[i]);
					y += LineHeight(line);
				}
				x += widths[i] + Pad * 2;
			}
		}

		// ---- Content --------------------------------------------------------------------------------------------

		/// <summary>The sections in order, left to right: player, fight and surroundings, entities, terrain.</summary>
		static List<Line>[] BuildColumns(Player p, NPC target, List<Fields> entities)
		{
			var player = new List<Line>();
			AddSection(player, "Player physics and movement", MovementFeatures.Read(p));
			AddSection(player, "Survivability, buffs and debuffs", SurvivabilityFeatures.Read(p));

			var context = new List<Line>();
			AddSection(context, "Combat context", CombatFeatures.Read(p, target));
			AddSection(context, "Boss and encounter context", EncounterFeatures.Read());
			AddSection(context, "Environment context", EnvironmentFeatures.Read(p));
			AddSection(context, "Action (label, not a model input)", ActionTracker.Read());

			var entity = new List<Line> { new($"Entities ({entities.Count})", Section: true) };
			foreach (Fields e in entities.Take(MaxEntities))
				AddEntity(entity, e);
			if (entities.Count > MaxEntities)
				entity.Add(new($"... and {entities.Count - MaxEntities} more", ValueColor: Color.Gray));

			var terrain = new List<Line> { new("Terrain (33 x 33)", Section: true), new("", Grid: true) };
			for (int id = 1; id < TerrainColors.Length; id++)
				terrain.Add(new($"{id} {TerrainNames[id]}", Swatch: TerrainColors[id]));
			AddSection(terrain, "Debug (not model inputs)", DebugFeatures.Read(p));

			return new[] { player, context, entity, terrain };
		}

		static void AddSection(List<Line> lines, string title, Fields fields)
		{
			if (lines.Count > 0)
				lines.Add(new(""));
			lines.Add(new(title, Section: true));
			foreach ((string key, object value) in fields)
				lines.Add(new(key, Format(value), ValueColor(value)));
		}

		/// <summary>A title line (id, name, category, subtype), then every other field as "key value", wrapped.</summary>
		static void AddEntity(List<Line> lines, Fields entity)
		{
			object Get(string key) => entity.FirstOrDefault(f => f.Key == key).Value;
			bool target = Get("is_selected_target") is true;
			lines.Add(new($"#{Get("entity_id")} {Get("name")}  {Get("entity_category")}  {Get("entity_subtype")}{(target ? "  << target" : "")}",
				ValueColor: target ? Color.LightGreen : Color.White));

			string current = "  ";
			foreach ((string key, object value) in entity) {
				if (key is "entity_id" or "name" or "entity_category" or "entity_subtype")
					continue;
				string part = $"{key} {Format(value)}   ";
				if (current.Length + part.Length > EntityLineChars && current.Trim().Length > 0) {
					lines.Add(new(current.TrimEnd(), ValueColor: Color.Gray));
					current = "  ";
				}
				current += part;
			}
			if (current.Trim().Length > 0)
				lines.Add(new(current.TrimEnd(), ValueColor: Color.Gray));
		}

		static string Format(object value) => value switch {
			null => "n/a",
			bool b => b ? "true" : "false",
			float f => f.ToString("0.###"),
			double d => d.ToString("0.###"),
			string s => s,
			IEnumerable list => "[" + string.Join(", ", list.Cast<object>().Select(Format)) + "]",
			_ => value.ToString(),
		};

		static Color ValueColor(object value) => value switch {
			null => Color.DarkGray,
			true => Color.LightGreen,
			false => Color.Gray,
			_ => Color.White,
		};

		// ---- Drawing --------------------------------------------------------------------------------------------

		static float Measure(string text) => PanelKit.Font.MeasureString(text).X * TextScale;

		/// <summary>Values start after the widest key in the column, so they line up.</summary>
		static int KeyWidth(List<Line> lines) =>
			(int)lines.Where(l => l.Value != null).Select(l => Measure(l.Key)).DefaultIfEmpty(0).Max() + Pad * 2;

		static int ColumnWidth(List<Line> lines, int keyWidth) =>
			(int)lines.Select(l => l.Value != null ? keyWidth + Measure(l.Value) : Measure(l.Key) + (l.Swatch != null ? 14 : 0))
				.DefaultIfEmpty(0).Max();

		static void DrawLine(SpriteBatch sb, Line line, int x, int y, int keyWidth)
		{
			if (line.Swatch is Color swatch) {
				sb.Draw(TextureAssets.MagicPixel.Value, new Rectangle(x, y + 3, 10, 10), swatch);
				PanelKit.Text(sb, line.Key, new Vector2(x + 14, y), KeyColor, TextScale);
			}
			else if (line.Section)
				PanelKit.Text(sb, line.Key, new Vector2(x, y), SectionColor, TextScale);
			else if (line.Value == null)
				PanelKit.Text(sb, line.Key, new Vector2(x, y), line.ValueColor ?? Color.White, TextScale);
			else {
				PanelKit.Text(sb, line.Key, new Vector2(x, y), KeyColor, TextScale);
				PanelKit.Text(sb, line.Value, new Vector2(x + keyWidth, y), line.ValueColor ?? Color.White, TextScale);
			}
		}

		/// <summary>The 33 x 33 terrain window, one colored square per tile, with the player's tile outlined.</summary>
		static void DrawTerrain(SpriteBatch sb, byte[] terrain, Point origin)
		{
			Texture2D pixel = TextureAssets.MagicPixel.Value;
			int n = TerrainFeatures.Size;
			for (int row = 0; row < n; row++)
				for (int col = 0; col < n; col++)
					sb.Draw(pixel, new Rectangle(origin.X + col * Cell, origin.Y + row * Cell, Cell, Cell), TerrainColors[terrain[row * n + col]]);

			int c = n / 2 * Cell;
			var center = new Rectangle(origin.X + c - 1, origin.Y + c - 1, Cell + 2, Cell + 2);
			sb.Draw(pixel, new Rectangle(center.X, center.Y, center.Width, 1), Color.White);
			sb.Draw(pixel, new Rectangle(center.X, center.Bottom - 1, center.Width, 1), Color.White);
			sb.Draw(pixel, new Rectangle(center.X, center.Y, 1, center.Height), Color.White);
			sb.Draw(pixel, new Rectangle(center.Right - 1, center.Y, 1, center.Height), Color.White);
		}
	}
}
