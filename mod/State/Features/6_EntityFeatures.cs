using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using static TerrabotStateTracker.Units;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Entities. Spec: "Variable entities" in notes/OBSERVATION_SPACE.md.
	/// Every boss, boss part, hostile NPC and hostile projectile, nearest first. Each gets only the features that apply to it.
	/// </summary>
	public static class EntityFeatures
	{
		/// <summary>Projectiles that hit along a line instead of a box. Only the Moon Lord deathray for now.</summary>
		static readonly HashSet<int> BeamProjectiles = new() { ProjectileID.PhantasmalDeathray };

		public static List<Fields> Read(Player p, NPC target)
		{
			var entities = new List<(float Distance, Fields Fields)>();
			foreach (NPC npc in Main.npc)
				if (IsEntity(npc))
					entities.Add((Vector2.Distance(p.Center, npc.Center), ReadNpc(p, npc, npc == target)));
			foreach (Projectile proj in Main.projectile)
				if (proj.active && proj.hostile)
					entities.Add((Vector2.Distance(p.Center, proj.Center), ReadProjectile(p, proj)));
			return entities.OrderBy(e => e.Distance).Select(e => e.Fields).ToList();
		}

		static Fields ReadNpc(Player p, NPC npc, bool isTarget)
		{
			var f = new Fields();
			// Every entity
			f.Add("rel_x",              (npc.Center.X - p.Center.X) / TileSize); // tiles, + is right
			f.Add("rel_y",              (npc.Center.Y - p.Center.Y) / TileSize); // tiles, + is down
			f.Add("vel_x",              npc.velocity.X / TileSize);              // tiles/tick
			f.Add("vel_y",              npc.velocity.Y / TileSize);              // tiles/tick
			f.Add("hitbox_width",       npc.width / TileSize);                   // tiles
			f.Add("hitbox_height",      npc.height / TileSize);                  // tiles
			f.Add("damage",             npc.damage);                             // contact damage
			f.Add("rotation",           npc.rotation);                           // radians; Python turns it into sin and cos
			f.Add("is_hostile",         npc.damage > 0);
			f.Add("is_selected_target", isTarget);
			f.Add("entity_category",    NpcCategory(npc));                       // boss, boss_part or minion
			f.Add("entity_subtype",     "npc:" + npc.type);
			// NPCs only
			f.Add("hp_fraction",        HpFraction(npc));                        // 0 to 1; parts that share HP read it from the owner
			f.Add("is_damageable",      npc.CanBeChasedBy());
			// Bosses and boss parts only, decoded in State/Bosses
			if (BossStateTracker.Get(npc) is { } boss) {
				f.Add("individual_phase",     boss.Phase);
				f.Add("attack_state",         boss.Attack);
				f.Add("attack_state_timer",   boss.Timer);                             // seconds since attack_state last changed
			}
			// Debug only, not model inputs
			f.Add("entity_id",          npc.whoAmI);
			f.Add("name",               npc.FullName);
			f.Add("raw_ai",             new[] { npc.ai[0], npc.ai[1], npc.ai[2], npc.ai[3] });
			return f;
		}

		static Fields ReadProjectile(Player p, Projectile proj)
		{
			var f = new Fields();
			int steps = proj.MaxUpdates; // the game moves some shots, such as lasers, several times per tick
			// Every entity
			f.Add("rel_x",              (proj.Center.X - p.Center.X) / TileSize); // tiles, + is right
			f.Add("rel_y",              (proj.Center.Y - p.Center.Y) / TileSize); // tiles, + is down
			f.Add("vel_x",              proj.velocity.X * steps / TileSize);      // tiles/tick
			f.Add("vel_y",              proj.velocity.Y * steps / TileSize);      // tiles/tick
			f.Add("hitbox_width",       proj.width / TileSize);                   // tiles
			f.Add("hitbox_height",      proj.height / TileSize);                  // tiles
			f.Add("damage",             proj.damage);
			f.Add("rotation",           proj.rotation);                           // radians
			f.Add("is_hostile",         true);                                    // only hostile projectiles are read
			f.Add("is_selected_target", false);                                   // targets are always NPCs
			f.Add("entity_category",    IsBeam(proj) ? "hazard" : "projectile");
			f.Add("entity_subtype",     "proj:" + proj.type);
			// Projectiles only
			f.Add("remaining_lifetime", proj.timeLeft / Tps / steps);             // seconds
			// Beams only
			if (IsBeam(proj)) {
				f.Add("collision_shape", "beam");
				f.Add("beam_length",     proj.localAI[1] / TileSize);                // tiles; the game's own hit test uses this length
				f.Add("beam_thickness",  proj.width * proj.scale / TileSize);        // tiles
			}
			// Debug only, not model inputs
			f.Add("entity_id",          Main.maxNPCs + proj.whoAmI);              // numbered after the NPC slots so IDs never clash
			f.Add("name",               Lang.GetProjectileName(proj.type).Value);
			return f;
		}

		// ---- Helpers ----------------------------------------------------------------------------------------------

		/// <summary>Bosses, boss parts and any other hostile NPC with contact damage. Skips town NPCs and critters.</summary>
		static bool IsEntity(NPC npc) =>
			npc.active && !npc.friendly && !npc.townNPC && (TargetPicker.IsBossPart(npc) || npc.damage > 0);

		static string NpcCategory(NPC npc) =>
			npc.boss || NPCID.Sets.ShouldBeCountedAsBoss[npc.type] ? "boss"
			: TargetPicker.IsBossPart(npc) ? "boss_part"
			: "minion";

		/// <summary>
		/// Parts that share health (worm segments, Wall of Flesh eyes) store it on the owner NPC, found through realLife.
		/// A destroyed Moon Lord part reads 0, because the game refills its life.
		/// </summary>
		static float HpFraction(NPC npc)
		{
			NPC owner = npc.realLife >= 0 ? Main.npc[npc.realLife] : npc;
			return MoonLordState.IsDestroyed(owner) ? 0f : (float)Math.Max(0, owner.life) / Math.Max(1, owner.lifeMax);
		}

		static bool IsBeam(Projectile proj) => BeamProjectiles.Contains(proj.type);
	}
}
