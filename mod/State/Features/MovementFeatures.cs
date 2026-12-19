using System;
using Terraria;
using static TerrabotStateTracker.Units;

namespace TerrabotStateTracker
{
	/// <summary>
	/// A.1 Player physics and movement (notes/OBSERVATION_SPACE.md).
	/// Read after the player's update for the tick, so every stat already includes buffs, accessories and surfaces.
	/// </summary>
	public static class MovementFeatures
	{
		public static Fields Read(Player p) => new() {
			{ "vel_x",                 p.velocity.X / TileSize },                                  // tiles/tick, +X right
			{ "vel_y",                 p.velocity.Y / TileSize },                                  // tiles/tick, +Y down
			{ "frac_tile_x",           p.Center.X % TileSize / TileSize },                         // [0, 1) inside the center tile
			{ "frac_tile_y",           p.Center.Y % TileSize / TileSize },                         // [0, 1)
			{ "hitbox_width",          p.width / TileSize },                                       // tiles
			{ "hitbox_height",         p.height / TileSize },                                      // tiles
			{ "is_grounded",           IsGrounded(p) },                                            // see helper
			{ "is_on_platform",        IsOnPlatform(p) },                                          // see helper
			{ "jump_time_remaining",   p.jump / Tps },                                             // seconds of base-jump rise left
			{ "prev_jump_held",        !p.releaseJump },                                           // Jump held last tick
			{ "extra_jumps_available", CountExtraJumps(p) },                                       // see helper
			{ "has_aerial_flight",     FlightMax(p) > 0 },                                         // wings or rocket boots equipped
			{ "flight_time_fraction",  (p.wingTime + p.rocketTime) / Math.Max(1f, FlightMax(p)) }, // [0, 1] fuel left
			{ "max_flight_time",       FlightMax(p) / Tps },                                       // seconds of fuel when full
			{ "max_move_speed",        Math.Max(p.maxRunSpeed, p.accRunSpeed) / TileSize },        // tiles/tick, see note 1
			{ "move_acceleration",     p.runAcceleration / TileSize },                             // tiles/tick², see note 1
			{ "jump_capability",       Player.jumpSpeed * Player.jumpHeight / TileSize },          // tiles, see note 2
			{ "gravity_modifier",      p.gravity / Player.defaultGravity },                        // 1.0 = normal gravity
		};
		// Note 1: the game has already multiplied maxRunSpeed and runAcceleration by moveSpeed (Swiftness, Slow) and
		//         applied ice, sand, sticky and wing adjustments. accRunSpeed is the boots' top speed, which moveSpeed
		//         does not change.
		// Note 2: how high the base jump rises while Jump is held: rise speed (pixels/tick) times rise time (ticks).
		//         Player.jumpSpeed and jumpHeight are static, rebuilt every tick for the player being updated, and
		//         jumpSpeed already includes boosts (Frog Leg, Empress Brooch).

		// ---- Helpers ----------------------------------------------------------------------------------------------

		static int FlightMax(Player p) => p.wingTimeMax + p.rocketTimeMax;

		static int CountExtraJumps(Player p)
		{
			int count = 0;
			foreach (var jump in p.ExtraJumps)
				if (jump.Available)
					count++;
			return count;
		}

		/// <summary>
		/// Not rising, and a solid tile or platform in the tile row under the feet (2 pixels of slack).
		/// velocity.Y == 0 alone is not enough: it is also true at the top of a jump.
		/// </summary>
		static bool IsGrounded(Player p)
		{
			(bool solid, bool platform) = TilesUnderFeet(p);
			return solid || platform;
		}

		/// <summary>Grounded, and every tile under the feet is a platform, so Drop falls through.</summary>
		static bool IsOnPlatform(Player p)
		{
			(bool solid, bool platform) = TilesUnderFeet(p);
			return platform && !solid;
		}

		/// <summary>Whether the tiles directly under the feet include a solid tile, and whether they include a platform.</summary>
		static (bool solid, bool platform) TilesUnderFeet(Player p)
		{
			if (p.velocity.Y < 0f)
				return (false, false); // rising
			int row = (int)((p.position.Y + p.height + 2f) / TileSize);
			bool solid = false, platform = false;
			for (int x = (int)(p.position.X / TileSize); x <= (int)((p.position.X + p.width - 1) / TileSize); x++) {
				Tile tile = Framing.GetTileSafely(x, row);
				if (!tile.HasTile || tile.IsActuated)
					continue;
				if (Main.tileSolidTop[tile.TileType])
					platform = true;
				else if (Main.tileSolid[tile.TileType])
					solid = true;
			}
			return (solid, platform);
		}
	}
}
