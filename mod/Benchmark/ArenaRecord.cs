using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria.ModLoader.IO;

namespace TerrabotStateTracker
{
	/// <summary>Everything we know about one benchmark arena after it is built: where it is and what is in it.</summary>
	public class ArenaRecord
	{
		public string Id, Name;

		/// <summary>Short name shown on the teleport panel.</summary>
		public string Label => Id switch { "A" => "Surface", "B" => "Corruption", "C" => "Underworld", "D" => "Jungle", "E" => "Temple", _ => Id };
		public string[] Bosses;
		public string Direction = "any";   // the way the boss moves: "left" for C, "any" otherwise

		public int CenterX, FloorY;        // floor row = the solid row you stand on
		public int MinX, MaxX, MinY, MaxY; // interior (air) bounds, inclusive
		public Point Spawn;                // bottom-left tile of the player's 2x3 hitbox, i.e. the air tile at the feet

		public List<int> PlatformYs = new();
		public List<Point> Campfires = new(), HeartLanterns = new();
		public Point? Altar;

		// Not saved: what the verifier checks the finished arena against.
		public Rectangle Footprint;        // everything the build touched or framed (shell, border, flanks, buffers)
		public Rectangle Built;            // only the tiles the build wrote; natural terrain beside or below it is excluded
		public int[] PlatformHeights = System.Array.Empty<int>(), PlatformWidths = System.Array.Empty<int>();

		// ---- Saved with the world (.twld) ---------------------------------------------------

		public TagCompound ToTag() => new() {
			["id"] = Id, ["name"] = Name, ["bosses"] = Bosses.ToList(), ["direction"] = Direction,
			["bounds"] = new[] { MinX, MaxX, MinY, MaxY },
			["spawn"] = new[] { Spawn.X, Spawn.Y },
			["platformYs"] = PlatformYs,
			["campfires"] = Flat(Campfires), ["lanterns"] = Flat(HeartLanterns),
			["altar"] = Altar is Point a ? new[] { a.X, a.Y } : new int[0],
			// Not in the manifest: kept so the layout can be re-verified after the world is loaded again.
			["center"] = new[] { CenterX, FloorY },
			["footprint"] = Rect(Footprint), ["built"] = Rect(Built),
			["platformHeights"] = PlatformHeights, ["platformWidths"] = PlatformWidths,
		};

		public static ArenaRecord FromTag(TagCompound t)
		{
			int[] b = t.GetIntArray("bounds"), s = t.GetIntArray("spawn"), altar = t.GetIntArray("altar"), c = t.GetIntArray("center");
			int[] fp = t.GetIntArray("footprint"), bt = t.GetIntArray("built");
			return new ArenaRecord {
				Id = t.GetString("id"), Name = t.GetString("name"), Bosses = t.GetList<string>("bosses").ToArray(),
				Direction = t.GetString("direction"),
				MinX = b[0], MaxX = b[1], MinY = b[2], MaxY = b[3], Spawn = new Point(s[0], s[1]),
				PlatformYs = t.GetList<int>("platformYs").ToList(),
				Campfires = Unflat(t.GetIntArray("campfires")), HeartLanterns = Unflat(t.GetIntArray("lanterns")),
				Altar = altar.Length == 2 ? new Point(altar[0], altar[1]) : null,
				CenterX = c[0], FloorY = c[1],
				Footprint = new Rectangle(fp[0], fp[1], fp[2], fp[3]), Built = new Rectangle(bt[0], bt[1], bt[2], bt[3]),
				PlatformHeights = t.GetIntArray("platformHeights"), PlatformWidths = t.GetIntArray("platformWidths"),
			};
		}

		static int[] Rect(Rectangle r) => new[] { r.X, r.Y, r.Width, r.Height };

		static int[] Flat(List<Point> points) => points.SelectMany(p => new[] { p.X, p.Y }).ToArray();

		static List<Point> Unflat(int[] flat) =>
			Enumerable.Range(0, flat.Length / 2).Select(i => new Point(flat[i * 2], flat[i * 2 + 1])).ToList();

		// ---- arenas_manifest.json -----------------------------------------------------------

		public Dictionary<string, object> ToManifest() => new() {
			["arena_id"] = Id, ["name"] = Name, ["bosses"] = Bosses,
			["interior_bounds"] = new { min_x = MinX, max_x = MaxX, min_y = MinY, max_y = MaxY },
			["spawn_tile"] = new { x = Spawn.X, y = Spawn.Y },
			["platform_ys"] = PlatformYs,
			["campfire_tiles"] = Campfires.Select(Xy).ToList(),
			["heart_lantern_tiles"] = HeartLanterns.Select(Xy).ToList(),
			["altar_tile"] = Altar is Point a ? Xy(a) : null,
			["movement_direction"] = Direction,
		};

		static object Xy(Point p) => new { x = p.X, y = p.Y };
	}
}
