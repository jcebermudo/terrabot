using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	public static class Aimbot
	{
		public static bool Enabled;
		const int ThinkEveryTicks = 3; // Terraria runs at 60 ticks/s, so this re-targets at 20 Hz
		static Vector2? aimWorld;      // last chosen aim point; null = no valid target

		/// <summary>Re-targets every 3rd tick, then applies the last result every tick (the game resets the mouse each tick).</summary>
		public static void Update(Player player)
		{
			if (Main.GameUpdateCount % ThinkEveryTicks == 0)
				aimWorld = FindAim(player);

			if (aimWorld is not Vector2 aim) {
				player.controlUseItem = false; // no on-screen, reachable target: don't shoot
				return;
			}
			Vector2 screen = aim - Main.screenPosition;
			Main.mouseX = (int)Math.Clamp(screen.X, 0, Main.screenWidth - 1);
			Main.mouseY = (int)Math.Clamp(screen.Y, 0, Main.screenHeight - 1);
		}

		/// <summary>
		/// Hardcoded auto-aim at the nearest threat: any boss part (worm segments, Moon Lord eyes...) or hostile NPC.
		/// Only targets things on screen with a clear line from the player, so nothing behind blocks
		/// ("underground") is aimed at. Returns the world point to aim at, or null when there is no such target.
		/// </summary>
		static Vector2? FindAim(Player player)
		{
			NPC target = null;
			float nearestDistance = float.MaxValue;
			NPC middleEye = null;
			NPC heart = null;
			NPC nearestOpenHand = null;
			NPC nearestHand = null;
			float nearestOpenHandDistance = float.MaxValue;
			float nearestHandDistance = float.MaxValue;
			bool moonLordPresent = false;

			for (int i = 0; i < Main.maxNPCs; i++) {
				NPC part = Main.npc[i];
				if (!part.active)
					continue;

				float distance = Vector2.DistanceSquared(player.Center, part.Center);
				bool seen = IsShootable(player, part);
				switch (part.type) {
					case NPCID.MoonLordHead:
						moonLordPresent = true;
						if (seen)
							middleEye = part;
						continue;
					case NPCID.MoonLordCore:
						moonLordPresent = true;
						if (seen)
							heart = part;
						continue;
					case NPCID.MoonLordHand:
						moonLordPresent = true;
						if (!seen)
							continue;
						if (distance < nearestHandDistance) {
							nearestHandDistance = distance;
							nearestHand = part;
						}
						if (!part.dontTakeDamage && distance < nearestOpenHandDistance) {
							nearestOpenHandDistance = distance;
							nearestOpenHand = part;
						}
						continue;
				}

				if (!seen || !(BelongsToBoss(part) || (part.CanBeChasedBy() && part.damage > 0)))
					continue;
				if (distance < nearestDistance) {
					nearestDistance = distance;
					target = part;
				}
			}

			if (moonLordPresent) {
				// The forehead eye takes priority whenever its eye is open. Only target the
				// chest core after Terraria marks it vulnerable; otherwise use a hand eye.
				NPC moonLordTarget = middleEye != null && !middleEye.dontTakeDamage ? middleEye
					: heart != null && !heart.dontTakeDamage ? heart
					: nearestOpenHand ?? nearestHand;
				target = moonLordTarget ?? target;
			}

			if (target == null)
				return null;

			Vector2 point = target.Center;
			Item weapon = player.HeldItem;
			if (weapon.useAmmo == AmmoID.Arrow && weapon.shootSpeed > 0f) {
				// Arrow weapons arc downward. Aim above the target by the estimated drop
				// over the arrow's flight time; bullet weapons keep the direct aim point.
				Vector2 aimFromPlayer = target.Center - player.Center;
				float flightTicks = aimFromPlayer.Length() / weapon.shootSpeed;
				const float arrowGravity = 0.1f;
				float drop = Math.Min(48f, 0.3f * 0.5f * arrowGravity * flightTicks * (flightTicks + 1f));
				point.Y -= drop;
			}

			return point;
		}

		/// <summary>On screen and not behind tiles.</summary>
		static bool IsShootable(Player player, NPC npc)
		{
			var screen = new Rectangle((int)Main.screenPosition.X, (int)Main.screenPosition.Y, Main.screenWidth, Main.screenHeight);
			return screen.Contains(npc.Center.ToPoint())
				&& Collision.CanHitLine(player.position, player.width, player.height, npc.position, npc.width, npc.height);
		}

		/// <summary>Worm body and tail NPCs usually point realLife at their boss head.</summary>
		static bool BelongsToBoss(NPC npc)
		{
			// The Eater of Worlds is counted as a boss through NPCID.Sets, not NPC.boss,
			// and its segments do not consistently expose the head through realLife.
			if (npc.type == NPCID.EaterofWorldsHead || npc.type == NPCID.EaterofWorldsBody || npc.type == NPCID.EaterofWorldsTail)
				return true;

			if (npc.boss)
				return true;

			int owner = npc.realLife;
			for (int i = 0; i < Main.maxNPCs && owner >= 0 && owner < Main.maxNPCs; i++) {
				NPC root = Main.npc[owner];
				if (!root.active)
					return false;
				if (root.boss)
					return true;
				if (root.realLife == owner)
					return false;
				owner = root.realLife;
			}
			return false;
		}
	}

	public class AimbotPlayer : ModPlayer
	{
		public override void SetControls()
		{
			if (Player.whoAmI != Main.myPlayer || !Aimbot.Enabled)
				return;
			Aimbot.Update(Player);
		}
	}
}
