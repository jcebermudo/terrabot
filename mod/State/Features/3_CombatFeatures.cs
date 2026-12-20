using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using static TerrabotStateTracker.Units;

namespace TerrabotStateTracker
{
	/// <summary>A.3 Combat context (notes/OBSERVATION_SPACE.md).</summary>
	public static class CombatFeatures
	{
		public static Fields Read(Player p, NPC target) => new() {
			{ "attack_damage",           p.GetWeaponDamage(p.HeldItem) },               // damage per hit, with all bonuses
			{ "projectile_speed",        ProjectileSpeed(p) },                          // tiles/tick, see helper
			{ "effective_weapon_range",  null },                                        // tiles; a fixed number per loadout, not set yet
			{ "attack_cooldown",         Math.Max(p.itemTime, p.itemAnimation) / Tps }, // seconds until the next use
			{ "ready_to_attack",         p.itemTime == 0 },
			{ "selected_target_rel_x",   TargetOffset(p, target).X },                   // tiles, 0 without a target
			{ "selected_target_rel_y",   TargetOffset(p, target).Y },                   // tiles, 0 without a target
			{ "has_valid_target",        HasTarget(target) },
			{ "line_of_sight_to_target", LineOfSight(p, target) },                      // see helper
		};

		/// <summary>What auto-combat is aiming at, or what it would pick when it is off.</summary>
		public static NPC SelectedTarget(Player p) => AutoCombat.Enabled ? AutoCombat.Target : TargetPicker.Pick(p);

		/// <summary>Weapon plus ammo knockback. Not a model input (bosses ignore knockback); shown for debugging.</summary>
		public static float Knockback(Player p) => Shot(p).Knockback;

		// ---- Helpers ----------------------------------------------------------------------------------------------

		static bool HasTarget(NPC target) => target != null && target.active;

		static Vector2 TargetOffset(Player p, NPC target) =>
			HasTarget(target) ? (target.Center - p.Center) / TileSize : Vector2.Zero;

		/// <summary>
		/// The game's own shot math (Player.PickAmmo), without using up ammo: weapon speed plus ammo speed, Archery and
		/// Magic Quiver, and the knockback. Projectile is a sample of what the weapon fires, or null if it fires nothing.
		/// </summary>
		static (Projectile Projectile, float Speed, float Knockback) Shot(Player p)
		{
			bool canShoot = p.PickAmmo(p.HeldItem, out int type, out float speed, out _, out float knockback, out _, dontConsume: true);
			Projectile sample = canShoot && type > 0 ? ContentSamples.ProjectilesByType[type] : null;
			return (sample, speed, knockback);
		}

		/// <summary>Shot speed in tiles/tick. A projectile with extra updates moves that many more steps per tick.</summary>
		static float ProjectileSpeed(Player p)
		{
			var shot = Shot(p);
			return shot.Projectile == null ? 0f : shot.Speed * (1 + shot.Projectile.extraUpdates) / TileSize;
		}

		/// <summary>
		/// Clear path from the player to the target. Shots that ignore tiles (Zenith) always reach. Channeled guns
		/// (Vortex Beater) fire a held projectile that ignores tiles while their bullets don't, so they still need a clear line.
		/// </summary>
		static bool LineOfSight(Player p, NPC target)
		{
			if (!HasTarget(target))
				return false;
			Projectile shot = Shot(p).Projectile;
			bool piercesWalls = shot != null && !shot.tileCollide && !p.HeldItem.channel;
			return piercesWalls || Collision.CanHitLine(p.position, p.width, p.height, target.position, target.width, target.height);
		}
	}
}
