// GameStateSnapshot.cs: reads the game and boils it down to numbers.
//
// StateDebugSystem calls Capture() once per tick. The result is used three ways:
// the HUD shows it (StateDebugOverlay), the recorders write it to CSV (DemoRecorder),
// and the AI server gets it inside each live row (AgentClient sends DemoRecorder.LiveRow).
// No drawing, no input, no networking here.

using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrabotStateTracker
{
	// ── 1. The small pieces of a snapshot ───────────────────────────────────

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
		public bool Visible;      // clear line from player to boss (no blocks in between)
	}

	/// <summary>Pure game-state reader: no drawing, no input, no networking.</summary>
	public class GameStateSnapshot
	{
		// ── 2. Sizes, column names and fields ───────────────────────────────

		public const int MaxThreats = 8;
		public const int PlayerFloats = 10;
		public const int BossFloats = 9;
		public const int FloatsPerThreat = 5;
		/// <summary>10 player + 9 boss + 8 threats * 5 = 59.</summary>
		public const int StateSize = PlayerFloats + BossFloats + MaxThreats * FloatsPerThreat;

		/// <summary>Side of the tile grid around the player, in tiles (16 px each).</summary>
		public const int TileGrid = 16;

		/// <summary>Tile kinds stored in Tiles. See CellKind for what counts as each.</summary>
		public const int SafeSolid = 1, Air = 2, Platform = 3, Water = 4, DangerousSolid = 5, DangerousLiquid = 6;

		/// <summary>Column names, in exactly the order ToFloatArray() writes values.</summary>
		public static readonly string[] FeatureNames = BuildFeatureNames();

		/// <summary>CSV column names for Tiles: tile_r{row}_c{col}, row 0 = top.</summary>
		public static readonly string[] TileNames = BuildTileNames();

		public PlayerState Player;
		public bool HasBoss;
		public BossState Boss;
		/// <summary>Index into Main.npc of the tracked boss, or -1.</summary>
		public int BossNpcIndex = -1;
		public readonly List<ThreatState> Threats = new(MaxThreats);

		/// <summary>What each cell of a 16x16 grid centered on the player is, row by row from the top-left:
		/// 1 safe solid, 2 air, 3 platform, 4 water,
		/// 5 dangerous solid, 6 dangerous liquid (lava). Recorded to CSV only, not part of ToFloatArray.</summary>
		public readonly int[] Tiles = new int[TileGrid * TileGrid];

		// ── 3. Reading the game ─────────────────────────────────────────────

		public static GameStateSnapshot Capture(Player player, Vector2 arenaCenter, float arenaHalfWidth = 1600f, float arenaHalfHeight = 900f)
		{
			var s = new GameStateSnapshot();
			s.Player = ReadPlayer(player, arenaCenter, arenaHalfWidth, arenaHalfHeight);
			s.ReadBoss(player);
			s.ReadThreats(player);
			s.ReadTiles(player);
			return s;
		}

		static PlayerState ReadPlayer(Player player, Vector2 arenaCenter, float arenaHalfWidth, float arenaHalfHeight)
		{
			Vector2 rel = player.Center - arenaCenter;
			return new PlayerState {
				PosX = rel.X / arenaHalfWidth,
				PosY = rel.Y / arenaHalfHeight,
				VelX = player.velocity.X / 15f,
				VelY = player.velocity.Y / 15f,
				HpRatio = player.statLifeMax2 > 0 ? (float)player.statLife / player.statLifeMax2 : 0f,
				WingRatio = player.wingTimeMax > 0 ? player.wingTime / player.wingTimeMax : 0f,
				DashDelay = Math.Clamp(player.dashDelay / 30f, -1f, 1f),
				Grounded = player.velocity.Y == 0f && player.jump == 0
					&& Collision.SolidCollision(player.position + new Vector2(0f, player.height), player.width, 2, true),
				Immune = player.immuneTime > 0,
				WeaponReady = player.itemAnimation == 0,
			};
		}

		/// <summary>Tracks the first active boss in Main.npc, if any.</summary>
		void ReadBoss(Player player)
		{
			for (int i = 0; i < Main.maxNPCs; i++) {
				NPC boss = Main.npc[i];
				if (!boss.active || !boss.boss)
					continue;

				Vector2 d = (boss.Center - player.Center) / 1000f;
				Vector2 v = boss.velocity / 20f;
				HasBoss = true;
				BossNpcIndex = i;
				Boss = new BossState {
					Name = boss.GivenOrTypeName,
					Dx = d.X, Dy = d.Y,
					Vx = v.X, Vy = v.Y,
					HpRatio = boss.lifeMax > 0 ? (float)boss.life / boss.lifeMax : 0f,
					Ai0 = boss.ai[0],
					Ai1 = boss.ai[1],
					Direction = boss.direction,
					// False when the boss is inside blocks (the Eye burrows) or behind a wall: bullets would hit terrain.
					Visible = Collision.CanHitLine(player.position, player.width, player.height, boss.position, boss.width, boss.height),
				};
				return;
			}
		}

		/// <summary>Keeps the 8 nearest threats: hostile projectiles and non-boss hostile NPCs.</summary>
		void ReadThreats(Player player)
		{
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
				Threats.Add(found[i].threat);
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

		void ReadTiles(Player player)
		{
			// The player's tile sits at row 8, col 8 (16 is even, so it's just right of / below the
			// exact middle). GetTileSafely handles cells outside the world.
			int left = (int)(player.Center.X / 16f) - TileGrid / 2;
			int top = (int)(player.Center.Y / 16f) - TileGrid / 2;
			for (int r = 0; r < TileGrid; r++)
				for (int c = 0; c < TileGrid; c++) {
					Tile t = Framing.GetTileSafely(left + c, top + r);
					Tiles[r * TileGrid + c] = CellKind(t);
				}
		}

		/// <summary>How a cell behaves. When it's several at once, the first match wins.</summary>
		static int CellKind(Tile t)
		{
			bool block = t.HasUnactuatedTile; // actuated blocks can be walked through
			bool wet = t.LiquidAmount > 0;
			if (block && (TileID.Sets.TouchDamageImmediate[t.TileType] > 0 || TileID.Sets.TouchDamageHot[t.TileType]))
				return DangerousSolid;   // spikes, hellstone, meteorite; also thorns and cactus (hurt, not solid)
			if (wet && t.LiquidType == LiquidID.Lava)
				return DangerousLiquid;
			if (block && Main.tileSolidTop[t.TileType])
				return Platform;         // platforms, tables, workbenches (stand on top, not solid from below)
			if (block && Main.tileSolid[t.TileType])
				return SafeSolid;        // dirt, stone
			if (wet)
				return Water;            // water, honey, shimmer
			return Air;                  // empty, or something you pass through (torches, grass, furniture)
		}

		// ── 4. The model's input: 59 numbers ────────────────────────────────

		/// <summary>Flat model input: player, boss (zeros if none), then threats nearest-first, zero-padded to 8 slots.</summary>
		public float[] ToFloatArray()
		{
			var f = new float[StateSize];
			int k = 0;

			PlayerState p = Player;
			f[k++] = p.PosX; f[k++] = p.PosY;
			f[k++] = p.VelX; f[k++] = p.VelY;
			f[k++] = p.HpRatio;
			f[k++] = p.WingRatio;
			f[k++] = p.DashDelay;
			f[k++] = p.Grounded ? 1f : 0f;
			f[k++] = p.Immune ? 1f : 0f;
			f[k++] = p.WeaponReady ? 1f : 0f;

			if (HasBoss) {
				BossState b = Boss;
				f[k++] = b.Dx; f[k++] = b.Dy;
				f[k++] = b.Vx; f[k++] = b.Vy;
				f[k++] = b.HpRatio;
				f[k++] = SignedLog(b.Ai0); f[k++] = SignedLog(b.Ai1);
				f[k++] = b.Direction;
				f[k++] = b.Visible ? 1f : 0f;
			}
			else {
				k += BossFloats;
			}

			for (int i = 0; i < MaxThreats; i++) {
				if (i < Threats.Count) {
					ThreatState t = Threats[i];
					f[k++] = t.IsProjectile ? 1f : 0f;
					f[k++] = t.Dx; f[k++] = t.Dy;
					f[k++] = t.Vx; f[k++] = t.Vy;
				}
				else {
					k += FloatsPerThreat;
				}
			}
			return f;
		}

		/// <summary>sign(x) * log(1+|x|) / log(1001), clamped to -1..1. Keeps small enum-like values distinct and tames timers up to ~1000.</summary>
		static float SignedLog(float x) => MathF.Sign(x) * MathF.Min(1f, MathF.Log(1f + MathF.Abs(x)) / MathF.Log(1001f));

		// ── 5. Building the column-name lists ───────────────────────────────

		static string[] BuildFeatureNames()
		{
			var names = new List<string> {
				"p_pos_x", "p_pos_y", "p_vel_x", "p_vel_y", "p_hp", "p_wing", "p_dash_delay", "p_grounded", "p_immune", "p_weapon_ready",
				"b_dx", "b_dy", "b_vx", "b_vy", "b_hp", "b_ai0", "b_ai1", "b_dir", "b_visible",
			};
			for (int i = 0; i < MaxThreats; i++)
				foreach (string c in new[] { "is_proj", "dx", "dy", "vx", "vy" })
					names.Add($"t{i}_{c}");
			return names.ToArray();
		}

		static string[] BuildTileNames()
		{
			var names = new string[TileGrid * TileGrid];
			for (int r = 0; r < TileGrid; r++)
				for (int c = 0; c < TileGrid; c++)
					names[r * TileGrid + c] = $"tile_r{r}_c{c}";
			return names;
		}
	}
}
