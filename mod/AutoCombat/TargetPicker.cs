using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Chooses what auto-combat attacks: the nearest threat that is inside the view box and in line of sight.
	/// A threat is a boss part or a hostile NPC that can damage the player.
	/// </summary>
	public static class TargetPicker
	{
		// The area a 1920 x 1080 screen shows at zoom 1 (120 x 67.5 tiles), centered on the player.
		// A fixed box instead of the real screen, so window size and zoom don't change what gets targeted.
		public const int ViewWidth = 1920, ViewHeight = 1080;

		/// <summary>The nearest valid target, or null when there is none.</summary>
		public static NPC Pick(Player player)
		{
			NPC nearest = null;
			float nearestDistance = float.MaxValue;
			var moonLord = new MoonLordParts();

			foreach (NPC npc in Main.npc) {
				if (!npc.active)
					continue;

				float distance = Vector2.DistanceSquared(player.Center, npc.Center);

				// Moon Lord's parts have their own priority, so they skip the "nearest" rule.
				if (npc.type is NPCID.MoonLordHead or NPCID.MoonLordCore or NPCID.MoonLordHand) {
					moonLord.Track(npc, IsShootable(player, npc), distance);
					continue;
				}

				// The line of sight is slow to check, so it comes last.
				if (distance < nearestDistance && IsThreat(npc) && IsShootable(player, npc)) {
					nearest = npc;
					nearestDistance = distance;
				}
			}
			// Moon Lord wins whenever one of its parts is usable; otherwise the nearest threat.
			return moonLord.Choose() ?? nearest;
		}

		/// <summary>Where to put the cursor for this target. Arrow weapons aim higher to offset the arrow's drop.</summary>
		public static Vector2 AimPoint(Player player, NPC target)
		{
			Item weapon = player.HeldItem;
			if (weapon.useAmmo != AmmoID.Arrow || weapon.shootSpeed <= 0f)
				return target.Center;

			const float arrowGravity = 0.1f, maxDrop = 48f;
			float flightTicks = (target.Center - player.Center).Length() / weapon.shootSpeed;
			float drop = Math.Min(maxDrop, 0.3f * 0.5f * arrowGravity * flightTicks * (flightTicks + 1f));
			return new Vector2(target.Center.X, target.Center.Y - drop);
		}

		/// <summary>A boss part, or a hostile that can actually hurt the player.</summary>
		static bool IsThreat(NPC npc) =>
			IsBossPart(npc) || (npc.CanBeChasedBy() && npc.damage > 0);

		/// <summary>Inside the view box and not behind tiles, so bosses tunnelling underground are ignored.</summary>
		internal static bool IsShootable(Player player, NPC npc)
		{
			Vector2 offset = npc.Center - player.Center;
			return Math.Abs(offset.X) <= ViewWidth / 2 && Math.Abs(offset.Y) <= ViewHeight / 2
				&& Collision.CanHitLine(player.position, player.width, player.height, npc.position, npc.width, npc.height);
		}

		/// <summary>True for boss NPCs and for the body parts that belong to one (worm segments etc.).</summary>
		public static bool IsBossPart(NPC npc)
		{
			// Eater of Worlds counts as a boss through NPCID.Sets, not NPC.boss, and its segments
			// don't reliably expose the head through realLife.
			if (npc.type == NPCID.EaterofWorldsHead || npc.type == NPCID.EaterofWorldsBody || npc.type == NPCID.EaterofWorldsTail)
				return true;
			if (npc.boss)
				return true;

			// Body and tail segments usually point realLife at their boss head. Follow the chain
			// (bounded, in case of a cycle) until we reach a boss or run out of owners.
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

		/// <summary>
		/// Collects the shootable Moon Lord parts during the NPC scan, then picks one:
		/// forehead eye if open, else the core if vulnerable, else a hand eye (open ones first).
		/// </summary>
		sealed class MoonLordParts
		{
			bool present;
			NPC eye, core, openHand, anyHand;
			float openHandDistance = float.MaxValue, anyHandDistance = float.MaxValue;

			/// <summary>Records a Moon Lord part, even an unshootable one.</summary>
			public void Track(NPC npc, bool shootable, float distance)
			{
				switch (npc.type) {
					case NPCID.MoonLordHead:
						present = true;
						if (shootable)
							eye = npc;
						return;
					case NPCID.MoonLordCore:
						present = true;
						if (shootable)
							core = npc;
						return;
					case NPCID.MoonLordHand:
						present = true;
						if (!shootable)
							return;
						if (distance < anyHandDistance) {
							anyHandDistance = distance;
							anyHand = npc;
						}
						if (!npc.dontTakeDamage && distance < openHandDistance) {
							openHandDistance = distance;
							openHand = npc;
						}
						return;
				}
			}

			/// <summary>The part to shoot, or null when Moon Lord is absent or nothing is shootable.</summary>
			public NPC Choose()
			{
				if (!present)
					return null;
				// dontTakeDamage is how Terraria marks a closed eye / protected core.
				if (eye != null && !eye.dontTakeDamage)
					return eye;
				if (core != null && !core.dontTakeDamage)
					return core;
				return openHand ?? anyHand;
			}
		}
	}
}
