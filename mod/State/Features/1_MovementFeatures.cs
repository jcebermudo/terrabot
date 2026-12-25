using System;
using Terraria;
using static TerrabotStateTracker.Units;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Player physics and movement. Spec: "Player physics and movement" in notes/OBSERVATION_SPACE.md.
	/// Read after the player's update for the tick, so the stats already include buffs, gear and the ground underfoot.
	/// </summary>
	public static class MovementFeatures
	{
		public static Fields Read(Player p) => new() {
			{ "vel_x",                 p.velocity.X / TileSize },                                  // tiles/tick, + is right
			{ "vel_y",                 p.velocity.Y / TileSize },                                  // tiles/tick, + is down
			{ "frac_tile_x",           p.Center.X % TileSize / TileSize },                         // 0 to 1, position inside the center tile
			{ "frac_tile_y",           p.Center.Y % TileSize / TileSize },                         // 0 to 1, same for y
			{ "hitbox_width",          p.width / TileSize },                                       // tiles
			{ "hitbox_height",         p.height / TileSize },                                      // tiles
			{ "is_grounded",           IsGrounded(p) },                                            // on a block or platform
			{ "is_on_platform",        IsOnPlatform(p) },                                          // on platforms only
			{ "jump_time_remaining",   p.jump / Tps },                                             // seconds of jump rise left
			{ "prev_jump_held",        !p.releaseJump },                                           // Jump was held last tick
			{ "extra_jumps_available", CountExtraJumps(p) },                                       // double jumps not used yet
			{ "has_aerial_flight",     FlightMax(p) > 0 },                                         // wings or rocket boots equipped
			{ "flight_time_fraction",  Math.Min(1f, Flight(p, p.wingTime, p.rocketTime) / Math.Max(1f, FlightMax(p))) }, // 0 to 1, flight time left
			{ "max_flight_time",       FlightMax(p) / Tps },                                       // seconds of flight when full
			{ "max_move_speed",        Math.Max(p.maxRunSpeed, p.accRunSpeed) / TileSize },        // tiles/tick, see note 1
			{ "move_acceleration",     p.runAcceleration / TileSize },                             // tiles/tick², see note 1
			{ "jump_capability",       Player.jumpSpeed * Player.jumpHeight / TileSize },          // tiles, see note 2
			{ "gravity_modifier",      p.gravity / Player.defaultGravity },                        // 1 = normal gravity
		};
		// Note 1: maxRunSpeed and runAcceleration already include moveSpeed (Swiftness, Slow) and the ice, sand, sticky
		//         and wing changes. accRunSpeed is the boots' top speed; moveSpeed does not change it.
		// Note 2: how high a held jump rises: rise speed (pixels/tick) times rise time (ticks). Player.jumpSpeed and
		//         jumpHeight are static; the game resets them each tick for the player it is updating. jumpSpeed already
		//         includes boosts such as Frog Leg and Empress Brooch.

		// ---- Helpers ----------------------------------------------------------------------------------------------

		static float FlightMax(Player p) => Flight(p, p.wingTimeMax, p.rocketTimeMax);

		/// <summary>Ticks of flight. With wings on, the game turns each one left in the rocket boots into 6 more for the wings, up
		/// to <see cref="FlightMax"/>.</summary>
		static float Flight(Player p, float wings, int boots) => wings + boots * (p.wingsLogic > 0 ? 6 : 1);

		static int CountExtraJumps(Player p)
		{
			int count = 0;
			foreach (var jump in p.ExtraJumps)
				if (jump.Available)
					count++;
			return count;
		}

		/// <summary>
		/// Not moving up, with a block or platform in the tile row 2 pixels below the feet.
		/// velocity.Y == 0 alone would also be true at the top of a jump.
		/// </summary>
		static bool IsGrounded(Player p)
		{
			(bool solid, bool platform) = TilesUnderFeet(p);
			return solid || platform;
		}

		/// <summary>Grounded on platforms only, so Drop falls through.</summary>
		static bool IsOnPlatform(Player p)
		{
			(bool solid, bool platform) = TilesUnderFeet(p);
			return platform && !solid;
		}

		/// <summary>Whether the tiles under the feet include a solid block, and whether they include a platform.</summary>
		static (bool solid, bool platform) TilesUnderFeet(Player p)
		{
			if (p.velocity.Y < 0f)
				return (false, false); // moving up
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
