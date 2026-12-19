using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ModLoader;
using Terraria.UI;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Draws the on-screen panels, top-left: the Terrabot panel (aimbot toggle and arena teleports)
	/// with the Biomes panel (teleport buttons) to its right.
	/// </summary>
	public class PanelSystem : ModSystem
	{
		const int Gap = 10;
		static readonly Point Origin = new(10, 80);

		static readonly Panel TerrabotPanel = new("TERRABOT", TerrabotRows);
		static readonly Panel BiomesPanel = new("BIOMES", BiomeRows);

		public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
		{
			int index = layers.FindIndex(l => l.Name == "Vanilla: Mouse Text");
			if (index < 0)
				return;

			layers.Insert(index, new LegacyGameInterfaceLayer("TerrabotStateTracker: Panels", () => {
				if (!Main.gameMenu) {
					Rectangle first = TerrabotPanel.Draw(Main.spriteBatch, Origin);
					BiomesPanel.Draw(Main.spriteBatch, new Point(first.Right + Gap, first.Y));
				}
				return true;
			}, InterfaceScaleType.UI));
		}

		// ---- Panel contents -----------------------------------------------------------------

		static List<PanelRow> TerrabotRows()
		{
			var rows = new List<PanelRow> {
				new(Aimbot.Enabled ? "Aimbot: ON" : "Aimbot: OFF", Aimbot.Enabled ? Panel.Active : Panel.Idle,
					() => Aimbot.Enabled = !Aimbot.Enabled),
			};

			if (ArenaSystem.Arenas.Count > 0) {
				rows.Add(new("Teleport to arena", Color.Transparent, null));
				foreach (Arena arena in ArenaSystem.Arenas.ToArray()) {
					Arena a = arena;
					rows.Add(new(a.Name, Panel.Idle, () => ArenaSystem.TeleportTo(Main.LocalPlayer, a)));
				}
			}
			return rows;
		}

		static List<PanelRow> BiomeRows()
		{
			var rows = new List<PanelRow> { new("Teleport to biome", Color.Transparent, null) };
			foreach (Biome biome in Biome.All) {
				Biome b = biome;
				rows.Add(new(b.Name, Panel.Idle, () => BiomeFinder.TeleportTo(Main.LocalPlayer, b)));
			}
			return rows;
		}
	}
}
