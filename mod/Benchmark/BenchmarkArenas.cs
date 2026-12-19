using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Carves the five benchmark arenas into a freshly generated world. Run it after every vanilla
	/// world-gen pass so nothing overwrites the result. Arena sizes and extras follow World Specs.md.
	///
	/// Coordinates: x grows right, y grows DOWN. "floorY" is the solid row the player stands on; the
	/// player's feet are in row floorY - 1. Rectangles passed to <see cref="ArenaCanvas"/> are relative
	/// to (centerX, floorY): (dx, up) is a rectangle's bottom-left tile, growing right and up.
	/// </summary>
	public static class BenchmarkArenas
	{
		public const int WorldWidth = 4200, WorldHeight = 1200;
		public const int EdgeMargin = 100;

		// Horizontal centers of the three cavern pockets, far enough apart that their biome scans never overlap.
		public const int CenterB = 900, CenterD = 2100, CenterE = 3300;

		const int GrayBrickBorder = 4;   // non-corruptible containment around B and D
		const int HeartLanternFallbackAnchor = 1;

		/// <summary>Notes about anything that did not go to plan (e.g. a lantern that needed a fallback). Goes into world_verify.json.</summary>
		public static readonly List<string> Notes = new();

		public static List<ArenaRecord> BuildAll()
		{
			Notes.Clear();
			CheckItemTiles();
			int cavernFloorY = CavernFloorY();
			return new List<ArenaRecord> {
				BuildA(), BuildB(cavernFloorY), BuildC(), BuildD(cavernFloorY), BuildE(cavernFloorY),
			};
		}

		/// <summary>The cavern pockets share one floor row: below the rock layer, with room under it before the Underworld.</summary>
		public static int CavernFloorY() => (int)Main.rockLayer + 190;

		// ---- Arena A: general-purpose surface -----------------------------------------------

		static ArenaRecord BuildA()
		{
			const int core = 400, margin = 175, air = 100, floorDepth = 8;
			int flat = core + margin * 2, left = -flat / 2;
			int cx = Main.maxTilesX / 2, floorY = SurfaceY(cx);
			var c = new ArenaCanvas(cx, floorY);

			var r = NewRecord("A", "General-purpose surface", cx, floorY,
				"Eye of Cthulhu", "Skeletron", "The Destroyer", "The Twins", "Skeletron Prime", "Lunatic Cultist", "Moon Lord");
			r.Footprint = new Rectangle(cx + left, floorY - air, flat, air + floorDepth + 60);
			r.Built = new Rectangle(cx + left, floorY - air, flat, air + floorDepth);
			Scrub(r.Footprint);

			// Flatten: empty everything above the floor, lay a solid stone floor, and fill any dip beneath it down to ground.
			c.Clear(left, 1, flat, air);
			c.Fill(TileID.Stone, left, -(floorDepth - 1), flat, floorDepth);
			FillDownToGround(cx + left, flat, floorY + floorDepth, TileID.Stone);

			int[] heights = { 6, 12, 24, 42 }, widths = { 380, 360, 340, 320 };
			Platforms(c, r, heights, widths, torchStep: 20, torchPhase: 5);
			c.TorchRow(-core / 2, core / 2, 1, 20, 5);

			Healing(c, r, heights[^1], new[] { -130, 0, 130 });

			r.MinX = cx - core / 2; r.MaxX = cx + core / 2 - 1; r.MinY = floorY - air; r.MaxY = floorY - 1;
			r.Spawn = new Point(cx, floorY - 1);
			return Finish(c, r);
		}

		// ---- Arena B: underground corruption ------------------------------------------------

		static ArenaRecord BuildB(int floorY)
		{
			const int w = 140, h = 50, shell = 20;
			var c = new ArenaCanvas(CenterB, floorY);
			var r = NewRecord("B", "Underground corruption", CenterB, floorY, "Eater of Worlds");
			PrepareRoom(c, r, TileID.Ebonstone, w, h, shell, GrayBrickBorder);

			int[] heights = { 6, 12, 18, 24 };
			Platforms(c, r, heights, Same(120, heights.Length), torchStep: 20, torchPhase: 10);
			ArenaParts.WallTorches(c, w / 2, 1, h, 15, 8);
			Healing(c, r, heights[^1], new[] { 0 });

			SetInterior(r, w, h);
			r.Spawn = new Point(CenterB, floorY - 1);
			return Finish(c, r);
		}

		// ---- Arena C: underworld runway -----------------------------------------------------

		static ArenaRecord BuildC()
		{
			const int length = 1500, clearance = 40, buffer = 30, gap = 4, lavaDepth = 14;
			int leftX = 2400, bridgeY = Main.maxTilesY - 110;
			var c = new ArenaCanvas(leftX, bridgeY);
			var r = NewRecord("C", "Underworld runway", leftX, bridgeY, "Wall of Flesh");
			r.Direction = "left"; // right half of the world: the Wall of Flesh starts on the right and moves toward -X

			int basinFloor = -(gap + lavaDepth + 1);      // up value of the ash floor: bridge, `gap` air rows, lava, then this
			int basinRows = gap + lavaDepth + 2;           // from the bridge row down to the basin floor, inclusive
			r.Footprint = new Rectangle(leftX - 1 - buffer, bridgeY - clearance, length + 2 + buffer * 2, clearance + basinRows);
			r.Built = new Rectangle(leftX - 1, bridgeY - clearance, length + 2, clearance + basinRows);
			Scrub(r.Footprint);

			c.Clear(-1 - buffer, 1, length + 2 + buffer * 2, clearance);                 // overhead air, plus the end buffers
			c.Clear(-1, basinFloor, length + 2, basinRows);                              // everything under the bridge
			c.Fill(TileID.Ash, 0, basinFloor, length, 1);                                // basin floor
			c.Fill(TileID.Ash, -1, basinFloor, 1, basinRows);                            // end caps hold the lava in
			c.Fill(TileID.Ash, length, basinFloor, 1, basinRows);
			c.Liquid(LiquidID.Lava, 0, basinFloor + 1, length, lavaDepth);               // pool, with `gap` air rows above it
			c.Fill(TileID.Ash, 0, 0, length, 1);                                         // the bridge: 1 tile thick, no gaps
			c.TorchRow(0, length - 1, 1, 25, 12);

			r.MinX = leftX; r.MaxX = leftX + length - 1; r.MinY = bridgeY - clearance; r.MaxY = bridgeY - 1;
			r.Spawn = new Point(leftX + length - 1 - 30, bridgeY - 1); // 30 tiles in from the right (starting) end
			return Finish(c, r);
		}

		// ---- Arena D: underground jungle ----------------------------------------------------

		static ArenaRecord BuildD(int floorY)
		{
			const int w = 120, h = 100, shell = 20, half = w / 2;
			var c = new ArenaCanvas(CenterD, floorY);
			var r = NewRecord("D", "Underground jungle", CenterD, floorY, "Plantera");
			PrepareRoom(c, r, TileID.Mud, w, h, shell, GrayBrickBorder);

			// Bare mud does not count as jungle: coat every inner surface with jungle grass.
			c.Fill(TileID.JungleGrass, -half - 1, 0, w + 2, 1);          // floor
			c.Fill(TileID.JungleGrass, -half - 1, h + 1, w + 2, 1);      // ceiling
			c.Fill(TileID.JungleGrass, -half - 1, 1, 1, h);              // left wall
			c.Fill(TileID.JungleGrass, half, 1, 1, h);                   // right wall

			// Buried strips of jungle grass deep inside the mud (unreachable from the arena), so the
			// jungle count stays high at every point inside, including the corners.
			foreach (int depth in new[] { 6, 12, 18 }) {
				c.Fill(TileID.JungleGrass, -half - shell, -depth, w + shell * 2, 1);              // below the floor
				c.Fill(TileID.JungleGrass, -half - shell, h + 1 + depth, w + shell * 2, 1);       // above the ceiling
				c.Fill(TileID.JungleGrass, -half - 1 - depth, -(shell - 1), 1, h + shell * 2);    // in the left wall
				c.Fill(TileID.JungleGrass, half + depth, -(shell - 1), 1, h + shell * 2);         // in the right wall
			}

			int[] heights = { 30, 55, 80 };
			Platforms(c, r, heights, Same(100, heights.Length), torchStep: 20, torchPhase: 10);
			ArenaParts.WallTorches(c, half, 1, h, 20, 10);
			Healing(c, r, heights[1], new[] { 0 });

			SetInterior(r, w, h);
			r.Spawn = new Point(CenterD, floorY - heights[0] - 1); // standing on the lowest platform
			return Finish(c, r);
		}

		// ---- Arena E: jungle temple ---------------------------------------------------------

		static ArenaRecord BuildE(int floorY)
		{
			const int w = 60, h = 40, shell = 15, half = w / 2;
			var c = new ArenaCanvas(CenterE, floorY);
			var r = NewRecord("E", "Jungle temple", CenterE, floorY, "Golem");
			PrepareRoom(c, r, TileID.LihzahrdBrick, w, h, shell, 0);

			c.PlaceItem(ItemID.LihzahrdAltar, 0, 1);
			r.Altar = new Point(CenterE, floorY - 1);

			int[] heights = { 14, 26 };
			Platforms(c, r, heights, Same(48, heights.Length), torchStep: 15, torchPhase: 7);
			c.TorchRow(-half, half - 1, 20, 15, 7);
			Healing(c, r, heights[0], new[] { 0 });

			// Walls last: placing a tile clears the wall behind it, and every interior tile must have one.
			c.Wall(WallID.LihzahrdBrickUnsafe, -half, 1, w, h);

			SetInterior(r, w, h);
			r.Spawn = new Point(CenterE - half + 10, floorY - 1);
			return Finish(c, r);
		}

		// ---- Shared pieces ------------------------------------------------------------------

		static ArenaRecord NewRecord(string id, string name, int cx, int floorY, params string[] bosses) =>
			new() { Id = id, Name = name, CenterX = cx, FloorY = floorY, Bosses = bosses };

		static int[] Same(int value, int count) => Enumerable.Repeat(value, count).ToArray();

		static void SetInterior(ArenaRecord r, int w, int h)
		{
			r.MinX = r.CenterX - w / 2; r.MaxX = r.CenterX + w / 2 - 1;
			r.MinY = r.FloorY - h; r.MaxY = r.FloorY - 1;
		}

		/// <summary>Hollow room: containment border (optional), solid shell, empty inside. Sets the footprint.</summary>
		static void PrepareRoom(ArenaCanvas c, ArenaRecord r, ushort shellTile, int w, int h, int shell, int border)
		{
			int total = shell + border;
			r.Footprint = new Rectangle(r.CenterX - w / 2 - total, r.FloorY - h - total, w + total * 2, h + total * 2);
			Scrub(r.Footprint);
			// Clear first so no wire, liquid, wall or furniture from the old terrain survives under the build.
			c.Clear(-w / 2 - total, -(total - 1), w + total * 2, h + total * 2);
			if (border > 0)
				c.Fill(TileID.GrayBrick, -w / 2 - total, -(total - 1), w + total * 2, h + total * 2);
			ArenaParts.Room(c, shellTile, w, h, shell);
		}

		/// <summary>Wood platform layers centered on the arena, with torches on top, recorded in the arena record.</summary>
		static void Platforms(ArenaCanvas c, ArenaRecord r, int[] heights, int[] widths, int torchStep, int torchPhase)
		{
			ArenaParts.PlatformsWithTorches(c, heights, widths, torchStep, torchPhase);
			r.PlatformHeights = heights;
			r.PlatformWidths = widths;
			r.PlatformYs = heights.Select(h => r.FloorY - h).ToList();
		}

		/// <summary>
		/// A campfire on top of the platform and a heart lantern hanging under it at each x (relative to the center).
		/// If the game refuses to hang a lantern directly under a platform, the one platform tile above it becomes
		/// a solid wood block and the lantern is retried. The fallback is logged.
		/// </summary>
		static void Healing(ArenaCanvas c, ArenaRecord r, int platformHeight, int[] xs)
		{
			foreach (int x in xs) {
				int worldX = r.CenterX + x;
				if (c.PlaceItem(ItemID.Campfire, x, platformHeight + 1))
					r.Campfires.Add(new Point(worldX, r.FloorY - platformHeight - 1));
				else
					Notes.Add($"Arena {r.Id}: campfire at x={worldX} was rejected");

				bool hung = c.PlaceItem(ItemID.HeartLantern, x, platformHeight - 1);
				if (!hung) {
					Notes.Add($"Arena {r.Id}: heart lantern directly under the platform at x={worldX} was rejected; " +
						$"replacing the {HeartLanternFallbackAnchor} platform tile above it with a wood block");
					c.Fill(TileID.WoodBlock, x, platformHeight, 1, 1);
					hung = c.PlaceItem(ItemID.HeartLantern, x, platformHeight - 1);
				}
				if (hung)
					r.HeartLanterns.Add(new Point(worldX, r.FloorY - platformHeight + 1));
				else
					Notes.Add($"Arena {r.Id}: heart lantern at x={worldX} could not be placed even with the fallback");
			}
		}

		/// <summary>Frames every tile around the arena (plus a 5-tile border) so shapes and multi-tile objects are valid.</summary>
		static ArenaRecord Finish(ArenaCanvas c, ArenaRecord r)
		{
			if (r.Built.IsEmpty)
				r.Built = r.Footprint;
			c.Finish();
			Rectangle f = r.Footprint;
			for (int x = f.Left - 5; x < f.Right + 5; x++) {
				for (int y = f.Top - 5; y < f.Bottom + 5; y++) {
					if (!WorldGen.InWorld(x, y, 5))
						continue;
					WorldGen.SquareTileFrame(x, y, true);
					WorldGen.SquareWallFrame(x, y, true);
				}
			}
			return r;
		}

		/// <summary>The first solid, non-tree row from the top of the world at this column.</summary>
		static int SurfaceY(int x)
		{
			for (int y = 50; y < Main.maxTilesY - 300; y++) {
				Tile t = Main.tile[x, y];
				if (t.HasTile && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType] && t.TileType != TileID.LeafBlock)
					return y;
			}
			throw new InvalidOperationException("No surface found at x=" + x);
		}

		/// <summary>Where the flat floor sits above a valley, fill the gap under it with stone down to solid ground.</summary>
		static void FillDownToGround(int left, int width, int fromY, ushort tileType)
		{
			for (int x = left; x < left + width; x++) {
				for (int y = fromY; y < fromY + 80 && y < Main.maxTilesY - 5; y++) {
					Tile t = Main.tile[x, y];
					if (t.HasTile && Main.tileSolid[t.TileType])
						break;
					t.ResetToType(tileType);
				}
			}
		}

		/// <summary>
		/// Forgets chests, signs and tile entities (item frames, mannequins...) inside a rectangle that is about to be
		/// cleared, so no saved object is left pointing at tiles that no longer exist.
		/// </summary>
		static void Scrub(Rectangle area)
		{
			for (int i = 0; i < Main.chest.Length; i++) {
				if (Main.chest[i] != null && area.Contains(Main.chest[i].x, Main.chest[i].y))
					Main.chest[i] = null;
			}
			for (int i = 0; i < Main.sign.Length; i++) {
				if (Main.sign[i] != null && area.Contains(Main.sign[i].x, Main.sign[i].y))
					Main.sign[i] = null;
			}
			foreach (TileEntity entity in TileEntity.ByPosition.Values.ToList()) {
				if (area.Contains(entity.Position.X, entity.Position.Y))
					TileEntity.ByID.Remove(entity.ID);
			}
			foreach (Point16 pos in TileEntity.ByPosition.Keys.ToList()) {
				if (area.Contains(pos.X, pos.Y))
					TileEntity.ByPosition.Remove(pos);
			}
		}

		/// <summary>Fails fast if the items we rely on no longer resolve to the tiles the arenas assume.</summary>
		static void CheckItemTiles()
		{
			void Expect(int itemId, int tile, int style)
			{
				Item item = ContentSamples.ItemsByType[itemId];
				if (item.createTile != tile || item.placeStyle != style)
					throw new InvalidOperationException($"{itemId} resolves to tile {item.createTile} style {item.placeStyle}, expected {tile} style {style}");
			}
			Expect(ItemID.WoodPlatform, TileID.Platforms, 0);
			Expect(ItemID.Campfire, TileID.Campfire, 0);
			Expect(ItemID.HeartLantern, TileID.HangingLanterns, ContentSamples.ItemsByType[ItemID.HeartLantern].placeStyle);
			Expect(ItemID.LihzahrdAltar, TileID.LihzahrdAltar, 0);
		}
	}
}
