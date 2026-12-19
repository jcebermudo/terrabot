using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>Draws an arena as a text grid so its shape can be checked without opening Terraria.</summary>
	public static class ArenaAscii
	{
		const string Legend =
			"legend: @ spawn  c campfire  h heart lantern  A altar  t torch  = platform  ~ lava  w water\n" +
			"        # stone  E ebonstone  M mud  J jungle grass  L lihzahrd brick  G gray brick  a ash  X other solid\n" +
			"        , empty with a background wall  . empty air   (each character covers several columns if the arena is wide; the strongest symbol wins)\n";

		public static void Write(string path, ArenaRecord r)
		{
			Rectangle f = r.Footprint;
			int step = (f.Width + 399) / 400; // keep lines under ~400 characters
			var sb = new StringBuilder();
			sb.AppendLine($"Arena {r.Id}: {r.Name}   x {f.Left}..{f.Right - 1}, y {f.Top}..{f.Bottom - 1}, 1 char = {step} column(s) x 1 row");
			sb.Append(Legend);

			for (int y = f.Top; y < f.Bottom; y++) {
				for (int x = f.Left; x < f.Right; x += step) {
					char best = '.'; int bestRank = -1;
					for (int xx = x; xx < System.Math.Min(x + step, f.Right); xx++) {
						(char ch, int rank) = Symbol(xx, y, r);
						if (rank > bestRank) { best = ch; bestRank = rank; }
					}
					sb.Append(best);
				}
				sb.AppendLine();
			}
			File.WriteAllText(path, sb.ToString());
		}

		/// <summary>The symbol for one tile and how strongly it should win when several tiles share a character.</summary>
		static (char, int) Symbol(int x, int y, ArenaRecord r)
		{
			if (x >= r.Spawn.X && x <= r.Spawn.X + 1 && y >= r.Spawn.Y - 2 && y <= r.Spawn.Y) return ('@', 10);
			Tile t = Main.tile[x, y];
			if (t.HasTile) {
				switch (t.TileType) {
					case TileID.Campfire: return ('c', 9);
					case TileID.HangingLanterns: return ('h', 9);
					case TileID.LihzahrdAltar: return ('A', 9);
					case TileID.Torches: return ('t', 8);
					case TileID.Platforms: return ('=', 7);
					case TileID.Stone: return ('#', 3);
					case TileID.Ebonstone: return ('E', 3);
					case TileID.Mud: return ('M', 3);
					case TileID.JungleGrass: return ('J', 3);
					case TileID.LihzahrdBrick: return ('L', 3);
					case TileID.GrayBrick: return ('G', 3);
					case TileID.Ash: return ('a', 3);
				}
				return Main.tileSolid[t.TileType] ? ('X', 3) : ('x', 2);
			}
			if (t.LiquidAmount > 0) return (t.LiquidType == LiquidID.Lava ? '~' : 'w', 6);
			return t.WallType != WallID.None ? (',', 1) : ('.', 0);
		}
	}
}
