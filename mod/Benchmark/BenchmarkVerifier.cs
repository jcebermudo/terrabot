using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrabotStateTracker
{
	public record Check(string Arena, string Name, bool Passed, string Detail);

	/// <summary>Audits the finished world against World Specs.md. Every requirement becomes one pass/fail line.</summary>
	public class BenchmarkVerifier
	{
		// Terraria counts biome tiles in a 170x125 box around the player.
		const int ScanHalfW = 85, ScanHalfH = 62;
		const int SampleInset = 5;

		public readonly List<Check> Checks = new();
		public readonly Dictionary<string, object> Metrics = new();
		public bool Passed => Checks.All(c => c.Passed);

		readonly List<ArenaRecord> arenas;

		public BenchmarkVerifier(List<ArenaRecord> arenas) => this.arenas = arenas;

		public void Run()
		{
			CheckWorld();
			CheckPlacement();
			foreach (ArenaRecord r in arenas) {
				CheckSpawn(r);
				CheckInterior(r);
				CheckFootprintClean(r);
				CheckPlatforms(r);
				CheckFurniture(r);
			}
			foreach (ArenaRecord r in arenas) {
				Arena listed = ArenaSystem.Arenas.FirstOrDefault(a => a.Name == r.Label);
				Add(r.Id, "listed in the teleport panel at its spawn", listed != null && listed.X == r.Spawn.X && listed.Y == r.Spawn.Y + 1,
					listed == null ? "missing from ArenaSystem" : $"({listed.X},{listed.Y})");
			}
			CheckA(Get("A"));
			CheckB(Get("B"));
			CheckC(Get("C"));
			CheckD(Get("D"));
			CheckE(Get("E"));
		}

		/// <summary>
		/// Only the checks for one arena, for the recorder before a fight. Skips the world-wide checks, which scan every
		/// tile and need all five arenas.
		/// </summary>
		public void RunArena(ArenaRecord r)
		{
			CheckSpawn(r);
			CheckInterior(r);
			CheckFootprintClean(r);
			CheckPlatforms(r);
			CheckFurniture(r);
			switch (r.Id) {
				case "A": CheckA(r); break;
				case "B": CheckB(r); break;
				case "C": CheckC(r); break;
				case "D": CheckD(r); break;
				case "E": CheckE(r); break;
			}
		}

		ArenaRecord Get(string id) => arenas.First(a => a.Id == id);

		void Add(string arena, string name, bool passed, string detail = "") =>
			Checks.Add(new Check(arena, name, passed, detail));

		// ---- Tile helpers -------------------------------------------------------------------

		static Tile T(int x, int y) => Main.tile[x, y];

		static bool IsSolid(Tile t) => t.HasTile && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType];
		static bool IsPlatform(Tile t) => t.HasTile && t.TileType == TileID.Platforms;
		static bool IsStandable(Tile t) => IsSolid(t) || IsPlatform(t);
		static bool Blocks(Tile t) => t.HasTile && (Main.tileSolid[t.TileType] || Main.tileSolidTop[t.TileType]);
		static bool HasWire(Tile t) => t.RedWire || t.BlueWire || t.GreenWire || t.YellowWire || t.HasActuator;

		static readonly HashSet<int> TrapTiles = new() {
			TileID.Traps, TileID.PressurePlates, TileID.Spikes, TileID.WoodenSpikes, TileID.GeyserTrap, TileID.Boulder,
		};

		/// <summary>Counts tiles in a rectangle for which the test is true.</summary>
		static int Count(Rectangle area, Func<Tile, bool> test)
		{
			int n = 0;
			for (int x = area.Left; x < area.Right; x++)
				for (int y = area.Top; y < area.Bottom; y++)
					if (test(T(x, y)))
						n++;
			return n;
		}

		static Rectangle Interior(ArenaRecord r) => new(r.MinX, r.MinY, r.MaxX - r.MinX + 1, r.MaxY - r.MinY + 1);

		// ---- World-level checks -------------------------------------------------------------

		void CheckWorld()
		{
			Add("world", "size is 4200x1200 (Small)", Main.maxTilesX == BenchmarkArenas.WorldWidth && Main.maxTilesY == BenchmarkArenas.WorldHeight,
				$"{Main.maxTilesX}x{Main.maxTilesY}");
			int expectedMode = int.TryParse(Environment.GetEnvironmentVariable("TERRABOT_GAMEMODE"), out int m) ? m : GameModeID.Normal;
			Add("world", "difficulty matches the requested mode (0 Classic, 3 Journey)", Main.GameMode == expectedMode, $"GameMode={Main.GameMode}, expected {expectedMode}");
			Add("world", "evil is Corruption, not Crimson", !WorldGen.crimson, $"crimson={WorldGen.crimson}");

			int corrupt = 0;
			for (int x = 0; x < Main.maxTilesX; x++)
				for (int y = 0; y < Main.maxTilesY; y++)
					if (T(x, y).HasTile && TileID.Sets.Corrupt[T(x, y).TileType])
						corrupt++;
			Metrics["world_corruption_tiles"] = corrupt;
			Add("world", "world contains Corruption", corrupt > 0, $"{corrupt} corrupt tiles");
		}

		/// <summary>Layers, spacing and distance from the world edge.</summary>
		void CheckPlacement()
		{
			foreach (ArenaRecord r in arenas) {
				Rectangle f = r.Footprint;
				bool inside = f.Left >= BenchmarkArenas.EdgeMargin && f.Right <= Main.maxTilesX - BenchmarkArenas.EdgeMargin;
				Add(r.Id, "at least 100 tiles from the world edges", inside, $"x {f.Left}..{f.Right - 1}");
			}

			foreach (string id in new[] { "B", "D", "E" }) {
				ArenaRecord r = Get(id);
				bool ok = r.Footprint.Top > Main.rockLayer + 20 && r.Footprint.Bottom < Main.maxTilesY - 250;
				Add(id, "in the Cavern layer", ok, $"rows {r.Footprint.Top}..{r.Footprint.Bottom - 1}, rockLayer={Main.rockLayer:F0}, limit {Main.maxTilesY - 250}");
			}

			ArenaRecord[] caverns = { Get("B"), Get("D"), Get("E") };
			int minGap = int.MaxValue;
			for (int i = 0; i < caverns.Length; i++)
				for (int j = i + 1; j < caverns.Length; j++)
					minGap = Math.Min(minGap, Math.Abs(caverns[i].CenterX - caverns[j].CenterX));
			Add("B/D/E", "cavern arenas at least 400 tiles apart", minGap >= 400, $"smallest gap {minGap}");

			ArenaRecord a = Get("A");
			Add("A", "on the surface, above the underground line", a.FloorY < Main.worldSurface, $"floorY={a.FloorY}, worldSurface={Main.worldSurface:F0}");
			Add("A", "clear of space (100+ rows of sky above the floor)", a.FloorY - 100 > 60, $"top row {a.FloorY - 100}");
		}

		// ---- Per-arena checks ---------------------------------------------------------------

		void CheckSpawn(ArenaRecord r)
		{
			int x = r.Spawn.X, y = r.Spawn.Y;
			int solid = 0, liquid = 0;
			for (int dx = 0; dx <= 1; dx++) {
				for (int dy = -2; dy <= 0; dy++) {
					Tile t = T(x + dx, y + dy);
					if (Blocks(t)) solid++;
					if (t.LiquidAmount > 0) liquid++;
				}
			}
			bool floor = IsStandable(T(x, y + 1)) && IsStandable(T(x + 1, y + 1));
			Add(r.Id, "spawn hitbox (2x3) has no solid tiles or liquid", solid == 0 && liquid == 0, $"solid={solid}, liquid={liquid} at ({x},{y})");
			Add(r.Id, "spawn stands on solid or platform", floor, $"tiles under feet: {T(x, y + 1).TileType}, {T(x + 1, y + 1).TileType}");
		}

		/// <summary>The inside of the arena is empty: no solids (except platforms), no liquid, no wires, no traps.</summary>
		void CheckInterior(ArenaRecord r)
		{
			Rectangle inside = Interior(r);
			int solid = Count(inside, IsSolid);
			int liquid = Count(inside, t => t.LiquidAmount > 0);
			Add(r.Id, "interior has no solid blocks", solid == 0, $"{solid} solid tiles in {inside.Width}x{inside.Height}");
			Add(r.Id, "interior has no liquid", liquid == 0, $"{liquid} liquid tiles");
		}

		/// <summary>No wires, actuators, traps or sunflowers, slopes or half blocks anywhere the build wrote.</summary>
		void CheckFootprintClean(ArenaRecord r)
		{
			Rectangle f = r.Built;
			Add(r.Id, "no wires or actuators", Count(f, HasWire) == 0, $"{Count(f, HasWire)} found");
			Add(r.Id, "no traps or pressure plates", Count(f, t => t.HasTile && TrapTiles.Contains(t.TileType)) == 0);
			Add(r.Id, "no sunflowers", Count(f, t => t.HasTile && t.TileType == TileID.Sunflower) == 0);
			int odd = Count(f, t => t.HasTile && (t.IsHalfBlock || t.Slope != SlopeType.Solid));
			Add(r.Id, "no slopes or half blocks", odd == 0, $"{odd} found");
		}

		/// <summary>Each platform layer exists at the exact height and width, and not one tile longer.</summary>
		void CheckPlatforms(ArenaRecord r)
		{
			for (int i = 0; i < r.PlatformHeights.Length; i++) {
				int y = r.FloorY - r.PlatformHeights[i], width = r.PlatformWidths[i], left = r.CenterX - width / 2;
				// A wood block under a lantern (the documented fallback) is part of the platform.
				int missing = 0;
				for (int x = left; x < left + width; x++)
					if (!IsPlatform(T(x, y)) && !(T(x, y).HasTile && T(x, y).TileType == TileID.WoodBlock))
						missing++;
				bool exact = !IsPlatform(T(left - 1, y)) && !IsPlatform(T(left + width, y));
				Add(r.Id, $"platform h={r.PlatformHeights[i]} width {width}", missing == 0 && exact, $"y={y}, missing={missing}, exact ends={exact}");
			}
		}

		void CheckFurniture(ArenaRecord r)
		{
			foreach (Point p in r.Campfires)
				Add(r.Id, $"campfire at ({p.X},{p.Y})", T(p.X, p.Y).HasTile && T(p.X, p.Y).TileType == TileID.Campfire);
			foreach (Point p in r.HeartLanterns)
				Add(r.Id, $"heart lantern at ({p.X},{p.Y})", T(p.X, p.Y).HasTile && T(p.X, p.Y).TileType == TileID.HangingLanterns);
		}

		// ---- Arena-specific checks ----------------------------------------------------------

		void CheckA(ArenaRecord r)
		{
			Add("A", "3 campfires and 3 heart lanterns", r.Campfires.Count == 3 && r.HeartLanterns.Count == 3,
				$"{r.Campfires.Count} campfires, {r.HeartLanterns.Count} lanterns");
			Add("A", "platform heights are 6, 12, 24, 42", r.PlatformHeights.SequenceEqual(new[] { 6, 12, 24, 42 }));
			Rectangle flat = new(r.CenterX - 375, r.FloorY - 100, 750, 100);
			Add("A", "400x100 core and both 175-tile flanks are clear of solid blocks (platforms aside)", Count(flat, IsSolid) == 0,
				$"{Count(flat, IsSolid)} solid tiles in {flat.Width}x{flat.Height}");
			bool flatFloor = Enumerable.Range(flat.Left, flat.Width).All(x => IsSolid(T(x, r.FloorY)) && IsSolid(T(x, r.FloorY + 5)));
			Add("A", "floor is flat and at least 6 deep across the full width", flatFloor);
		}

		void CheckB(ArenaRecord r)
		{
			Add("B", "interior is 140x50", r.MaxX - r.MinX + 1 == 140 && r.MaxY - r.MinY + 1 == 50);
			Add("B", "1 campfire and 1 heart lantern", r.Campfires.Count == 1 && r.HeartLanterns.Count == 1);
			AuditBiome(r, "corruption", t => TileID.Sets.Corrupt[t.TileType], 300, 500, requireNoSunflowers: true);
		}

		void CheckC(ArenaRecord r)
		{
			int bridgeY = r.FloorY, left = r.CenterX, length = 1500;
			int gaps = 0, thick = 0, noLava = 0;
			for (int x = left; x < left + length; x++) {
				Tile t = T(x, bridgeY);
				if (!(t.HasTile && t.TileType == TileID.Ash)) gaps++;
				if (IsSolid(T(x, bridgeY - 1)) || IsSolid(T(x, bridgeY + 1))) thick++;
				bool lava = false;
				for (int dy = 5; dy < 19; dy++)
					if (T(x, bridgeY + dy).LiquidAmount > 0 && T(x, bridgeY + dy).LiquidType == LiquidID.Lava) lava = true;
				if (!lava) noLava++;
			}
			Add("C", "bridge is 1,500 tiles of ash with no gaps", gaps == 0, $"{gaps} gaps");
			Add("C", "bridge is exactly 1 tile thick", thick == 0, $"{thick} columns have a solid tile above or below");

			Rectangle overhead = new(left - 30, bridgeY - 40, length + 60, 40);
			Add("C", "40 rows overhead are clear of solid blocks (+30 buffer each end)", Count(overhead, Blocks) == 0, $"{Count(overhead, Blocks)} solid tiles");
			Add("C", "overhead has no liquid, wires or traps", Count(overhead, t => t.LiquidAmount > 0 || HasWire(t) || (t.HasTile && TrapTiles.Contains(t.TileType))) == 0);

			Rectangle gap = new(left, bridgeY + 1, length, 4);
			Add("C", "4-tile air gap under the bridge", Count(gap, t => t.HasTile || t.LiquidAmount > 0) == 0);
			Add("C", "lava pool under the whole bridge", noLava == 0, $"{noLava} columns without lava");

			Add("C", "in the Underworld", bridgeY >= Main.maxTilesY - 200, $"bridge row {bridgeY}, limit {Main.maxTilesY - 200}");
			Add("C", "entirely in the right half of the world", left > Main.maxTilesX / 2 && r.Spawn.X > Main.maxTilesX / 2, $"bridge starts at x={left}, spawn x={r.Spawn.X}, half={Main.maxTilesX / 2}");
			Add("C", "spawn is 30 tiles from the right end", r.Spawn.X == left + length - 1 - 30, $"x={r.Spawn.X}");
			Add("C", "no campfires or lanterns", r.Campfires.Count == 0 && r.HeartLanterns.Count == 0);
			Metrics["C_torches_on_bridge"] = Count(new Rectangle(left, bridgeY - 1, length, 1), t => t.HasTile && t.TileType == TileID.Torches);
		}

		void CheckD(ArenaRecord r)
		{
			Add("D", "interior is 120x100", r.MaxX - r.MinX + 1 == 120 && r.MaxY - r.MinY + 1 == 100);
			Add("D", "1 campfire and 1 heart lantern", r.Campfires.Count == 1 && r.HeartLanterns.Count == 1);
			AuditBiome(r, "jungle (bare mud excluded)", IsJungle, 140, 250);
		}

		void CheckE(ArenaRecord r)
		{
			Add("E", "interior is 60x40", r.MaxX - r.MinX + 1 == 60 && r.MaxY - r.MinY + 1 == 40);
			Add("E", "1 campfire and 1 heart lantern", r.Campfires.Count == 1 && r.HeartLanterns.Count == 1);

			Rectangle inside = Interior(r);
			int wrongWall = Count(inside, t => t.WallType != WallID.LihzahrdBrickUnsafe);
			Add("E", "every interior tile has the unsafe Lihzahrd wall", wrongWall == 0, $"{wrongWall} tiles without it");

			bool altar = r.Altar is Point a && T(a.X, a.Y).HasTile && T(a.X, a.Y).TileType == TileID.LihzahrdAltar && a.X == r.CenterX && a.Y == r.FloorY - 1;
			Add("E", "Lihzahrd altar at the center, on the floor", altar);
			Add("E", "spawn is 10 tiles from the left inner wall", r.Spawn.X == r.MinX + 10, $"spawn x={r.Spawn.X}, left={r.MinX}");
			AuditBiome(r, "Lihzahrd brick", t => t.TileType == TileID.LihzahrdBrick, 140, 140);
		}

		// ---- Biome audit --------------------------------------------------------------------

		static bool IsJungle(Tile t) =>
			t.TileType == TileID.JungleGrass || t.TileType == TileID.JungleVines || t.TileType == TileID.JunglePlants ||
			t.TileType == TileID.JunglePlants2 || t.TileType == TileID.LihzahrdBrick || t.TileType == TileID.Hive;

		/// <summary>Counts matching tiles in the 170x125 scan box at the center and at all four interior corners (inset by 5).</summary>
		void AuditBiome(ArenaRecord r, string label, Func<Tile, bool> counts, int required, int target, bool requireNoSunflowers = false)
		{
			var points = new (string, int, int)[] {
				("center", (r.MinX + r.MaxX) / 2, (r.MinY + r.MaxY) / 2),
				("top-left", r.MinX + SampleInset, r.MinY + SampleInset),
				("top-right", r.MaxX - SampleInset, r.MinY + SampleInset),
				("bottom-left", r.MinX + SampleInset, r.MaxY - SampleInset),
				("bottom-right", r.MaxX - SampleInset, r.MaxY - SampleInset),
			};

			var perPoint = new Dictionary<string, int>();
			int worst = int.MaxValue, sunflowers = 0;
			foreach ((string name, int px, int py) in points) {
				var box = new Rectangle(px - ScanHalfW, py - ScanHalfH, ScanHalfW * 2 + 1, ScanHalfH * 2 + 1);
				int n = Count(box, t => t.HasTile && counts(t));
				perPoint[name] = n;
				worst = Math.Min(worst, n);
				sunflowers += Count(box, t => t.HasTile && t.TileType == TileID.Sunflower);
			}
			Metrics[$"{r.Id}_{label}_tiles_per_sample_point"] = perPoint;
			Add(r.Id, $"{label} tiles >= {required} at all 5 sample points", worst >= required, $"lowest {worst}: " + string.Join(", ", perPoint.Select(p => $"{p.Key}={p.Value}")));
			Add(r.Id, $"{label} tiles reach the target of {target} at all 5 points", worst >= target, $"lowest {worst}");
			if (requireNoSunflowers)
				Add(r.Id, "no sunflowers in any scan box", sunflowers == 0, $"{sunflowers} found");
		}
	}
}
