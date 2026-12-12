using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrabotStateTracker
{
	/// <summary>One nearby hostile thing (projectile or non-boss NPC), already normalized.</summary>
	public struct ThreatState
	{
		public bool IsProjectile; // false = hostile NPC / minion
		public float Dx, Dy;      // (threat.Center - player.Center) / 1000
		public float Vx, Vy;      // threat.velocity / 20
	}

	public struct PlayerState
	{
		public float PosX, PosY;  // (player.Center - arenaCenter) / arenaHalfSize
		public float VelX, VelY;  // player.velocity / 15
		public float HpRatio;
		public float WingRatio;
		public float DashDelay;   // clamped to [-1, 1]
		public bool Grounded;
		public bool Immune;
		public bool WeaponReady;
	}

	public struct BossState
	{
		public string Name;
		public float Dx, Dy;      // (boss.Center - player.Center) / 1000
		public float Vx, Vy;      // boss.velocity / 20
		public float HpRatio;
		public float Ai0, Ai1;
		public int Direction;
	}

	/// <summary>
	/// Pure game-state reader: no drawing, no input, no networking.
	/// Add a ToFloatArray() here later to feed a model.
	/// </summary>
	public class GameStateSnapshot
	{
		public const int MaxThreats = 8;

		public PlayerState Player;
		public bool HasBoss;
		public BossState Boss;
		public readonly List<ThreatState> Threats = new(MaxThreats);

		public static GameStateSnapshot Capture(Player player, Vector2 arenaCenter, float arenaHalfWidth = 1600f, float arenaHalfHeight = 900f)
		{
			var s = new GameStateSnapshot();

			Vector2 rel = player.Center - arenaCenter;
			s.Player = new PlayerState {
				PosX = rel.X / arenaHalfWidth,
				PosY = rel.Y / arenaHalfHeight,
				VelX = player.velocity.X / 15f,
				VelY = player.velocity.Y / 15f,
				HpRatio = player.statLifeMax2 > 0 ? (float)player.statLife / player.statLifeMax2 : 0f,
				WingRatio = player.wingTimeMax > 0 ? player.wingTime / player.wingTimeMax : 0f,
				DashDelay = Math.Clamp(player.dashDelay / 30f, -1f, 1f),
				Grounded = player.velocity.Y == 0f,
				Immune = player.immuneTime > 0,
				WeaponReady = player.itemAnimation == 0,
			};

			// First active boss.
			for (int i = 0; i < Main.maxNPCs; i++) {
				NPC boss = Main.npc[i];
				if (!boss.active || !boss.boss)
					continue;

				Vector2 d = (boss.Center - player.Center) / 1000f;
				Vector2 v = boss.velocity / 20f;
				s.HasBoss = true;
				s.Boss = new BossState {
					Name = boss.GivenOrTypeName,
					Dx = d.X, Dy = d.Y,
					Vx = v.X, Vy = v.Y,
					HpRatio = boss.lifeMax > 0 ? (float)boss.life / boss.lifeMax : 0f,
					Ai0 = boss.ai[0],
					Ai1 = boss.ai[1],
					Direction = boss.direction,
				};
				break;
			}

			// Nearest threats: hostile projectiles + non-boss hostile NPCs.
			var found = new List<(float distSq, ThreatState threat)>();
			for (int i = 0; i < Main.maxProjectiles; i++) {
				Projectile p = Main.projectile[i];
				if (p.active && p.hostile && p.damage > 0)
					found.Add(MakeThreat(player, p.Center, p.velocity, true));
			}
			for (int i = 0; i < Main.maxNPCs; i++) {
				NPC n = Main.npc[i];
				if (n.active && !n.friendly && !n.boss && n.damage > 0)
					found.Add(MakeThreat(player, n.Center, n.velocity, false));
			}

			found.Sort((a, b) => a.distSq.CompareTo(b.distSq));
			for (int i = 0; i < found.Count && i < MaxThreats; i++)
				s.Threats.Add(found[i].threat);

			return s;
		}

		static (float, ThreatState) MakeThreat(Player player, Vector2 center, Vector2 velocity, bool isProjectile)
		{
			Vector2 d = (center - player.Center) / 1000f;
			Vector2 v = velocity / 20f;
			return (Vector2.DistanceSquared(center, player.Center), new ThreatState {
				IsProjectile = isProjectile,
				Dx = d.X, Dy = d.Y,
				Vx = v.X, Vy = v.Y,
			});
		}
	}
}
