using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ID;
using Terraria.Utilities;
using static TerrabotStateTracker.HeadlessJobs;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Is the teacher right? "headless.py check BOSS" runs these during a fight. generator/README.md, "Tests", says what each is for.
	/// </summary>
	static class TeacherChecks
	{
		static readonly Random pick = new(1);

		/// <summary>Gives the player full health and the boss a little less each time, so that all its phases come by.</summary>
		static void Weaken(int done, int count)
		{
			player.statLife = player.statLifeMax2;
			foreach (NPC npc in Main.npc)
				if (npc.active && !npc.friendly && !npc.dontTakeDamage)
					npc.life = Math.Min(npc.life, Math.Max(1, npc.lifeMax * (count - done) / count));
		}

		/// <summary>Plays the same 2 seconds with <see cref="Teacher.Step"/> and with the whole game, all through a fight.</summary>
		internal static void Same(int count, string boss)
		{
			int same = 0, done = 0;
			var start = new Snapshot();
			Headless.Repeatable = true;
			// What a play-ahead leaves out, on purpose, must not make the rest differ: falling stars, the town's NPCs, and the dice
			// of the work it skips.
			foreach (NPC npc in Main.npc) npc.active &= !npc.townNPC;
			SkippedWorkRollsItsOwnDice();
			int deaths = player.numberOfDeathsPVE;
			for (; done < count && BossAlive; done++) {
				Weaken(done, count);
				int[] moves = Enumerable.Range(0, 12).Select(_ => pick.Next(9)).ToArray();
				FightTrace a = new(), b = new();
				start.Save();
				Headless.Thinking = true; // with the shortcuts
				for (int t = 0; t < 120; t++) { Teacher.Step(moves[t / 10]); a.Add(player); }
				Headless.Thinking = false;
				start.Restore();
				for (int t = 0; t < 120; t++) { Star.starfallBoost = 0; Headless.Move = moves[t / 10]; Headless.Tick(); b.Add(player); }
				if (player.numberOfDeathsPVE > deaths)
					break; // playing ahead goes on past a death, on purpose
				if (FightTrace.FirstDifference(a, b) is { } difference)
					Say($"  window {done}: tick {difference.Tick}, {difference.What}");
				else same++;
			}
			Say($"same: {same} of {done}, hp {player.statLife}, boss {BossHealth}");
			if (done < count / 3) throw new Exception("the fight was over too soon to say much");
			// Known: the Wall of Flesh's death and a moment of the Moon Lord's arrival may differ.
			if (done - same > (boss is "wall-of-flesh" or "moon-lord" ? done / 10 : 0)) throw new Exception("playing ahead isn't like the game");
		}

		static void SkippedWorkRollsItsOwnDice()
		{
			var dice = new Stack<UnifiedRandom>();
			foreach (var (type, names) in new[] {
				(typeof(WorldGen), new[] { "KillTile", "TileFrame", "PlaceTile" }), (typeof(Item), new[] { "NewItem_Inner" }), (typeof(NPC), new[] { "NPCLoot" }),
				(typeof(Projectile), new[] { "UpdateEnchantmentVisuals" }),
				(typeof(Player), new[] { "GrabItems", "PlayerFrame", "UpdateDyes", "UpdateVisibleAccessories", "UpdateSocialShadow", "UpdatePet",
					"UpdatePetLight", "UpdateBiomes", "UpdateLuck", "PurgeDD2EnergyCrystals" }) })
				foreach (MethodInfo method in type.GetMethods((BindingFlags)60).Where(m => names.Contains(m.Name) && m.DeclaringType == type))
					hooks.Add(new ILHook(method, il => {
						var code = new ILCursor(il);
						code.EmitDelegate(() => { dice.Push(Main.rand); if (Headless.Repeatable) Main.rand = new UnifiedRandom(1); });
						while (code.TryGotoNext(MoveType.AfterLabel, i => i.MatchRet())) {
							code.EmitDelegate(() => { Main.rand = dice.Pop(); });
							code.Index++;
						}
					}));
		}
		static readonly List<ILHook> hooks = new(); // a hook that nothing holds is removed

		/// <summary>Shared beginnings and early stops must give the grades of playing every plan to its end.</summary>
		internal static void Exact(int count)
		{
			int wrong = 0, done = 0;
			double fast = 0, slow = 0;
			for (; done < count && !player.dead && BossAlive; done++) {
				Weaken(done, count);
				byte[] before = Teacher.LastPlan;
				int seed = pick.Next();
				var clock = Stopwatch.StartNew();
				float[] costs = Teacher.Costs(seed);
				fast += clock.Elapsed.TotalMilliseconds;
				clock.Restart();
				float[] all = Teacher.CostsTheLongWay(seed, before);
				slow += clock.Elapsed.TotalMilliseconds;
				float limit = all.Min() + Teacher.Cutoff;
				if (Enumerable.Range(0, 9).Any(m => Math.Abs(costs[m] - Math.Min(all[m], limit)) > 1e-3)) {
					wrong++;
					Say($"  {done}: {string.Join(" ", costs.Select(c => c.ToString("0.000")))} | {string.Join(" ", all.Select(c => c.ToString("0.000")))}");
				}
				Headless.Move = pick.Next(3) == 0 ? pick.Next(9) : Teacher.Choose(costs, Headless.Move); // some bad moves, for harder moments
				for (int t = 0; t < 120; t++) Headless.Tick(); // time for the boss to change its phase
			}
			Say($"exact: {wrong} of {done} wrong, {Teacher.PlanCount} plans, {fast / done:0} ms per decision against {slow / done:0} the long way");
			if (done < count / 3) throw new Exception("the fight was over too soon to say much");
			if (wrong > 0) throw new Exception("the fast grades are wrong");
			if (Teacher.PlanCount != 200) throw new Exception("the README says 200 plans");
		}

		/// <summary>The points must be as in generator/README.md, "How a move is graded": for distance, when the boss can't be shot,
		/// for falls and for burning, and for a whole plan with several of them.</summary>
		internal static void Grading()
		{
			NPC boss = Main.npc.First(n => n.active && TargetPicker.IsBossPart(n));
			foreach (NPC npc in Main.npc) npc.active = npc == boss;
			foreach (Projectile shot in Main.projectile) shot.active = false;
			boss.active = false;
			player.AddBuff(BuffID.CursedInferno, 120);
			(int full, float lost) = (player.statLife, 0);
			Headless.Thinking = true;
			for (int t = 0; t < 120; t++) {
				TeacherPlayer.Damage = 0;
				Teacher.Step(0);
				lost += Teacher.HealthLost(player);
			}
			Headless.Thinking = false;
			if (lost < 20 || Math.Abs(full - player.statLife - lost) > 1.1f) throw new Exception($"burning took {full - player.statLife} health and counts as {lost:0.0}");
			boss.active = true;
			Formula(boss);
			player.immuneTime = 0;
			boss.damage = 1; // the Moon Lord's body does none
			void Check(string what, float tiles, float left, float points)
			{
				boss.position = new Vector2(left, player.Center.Y - boss.height / 2f);
				float got = Teacher.PositionPenalty(player);
				if (Math.Abs(got - points) > 0.03f) throw new Exception($"{what} {tiles} tiles costs {got:0.00}, not {points}");
			}
			foreach (var (gap, points) in new[] { (10f, 0f), (7.5f, 0.6f), (5f, 2.5f), (2.5f, 5.6f), (0f, 10f) })
				Check("a gap of", gap, player.position.X + player.width + gap * 16, points);
			foreach (var (sideways, points) in new[] { (30f, 0f), (37.5f, 0.6f), (45f, 2.5f), (52.5f, 5.6f), (60f, 10f), (75f, 22.5f) })
				Check("being away", sideways, player.Center.X + sideways * 16 - boss.width / 2f, points);
			void Shot(string what, float right, float up, bool can)
			{
				boss.Center = player.Center + new Vector2(right, -up) * 16;
				if (Teacher.CanShoot(player) != can) throw new Exception($"a boss {what} counts as {(can ? "impossible" : "possible")} to shoot");
			}
			(int x, int y) = ((int)player.Center.X / 16, (int)player.Center.Y / 16);
			for (int i = 0; i < 40 * 30; i++) // a wall right next to the player also blocks the line of sight, as beside Golem's start
				Main.tile[x - 5 + i % 40, y - 20 + i / 40].ClearTile();
			Shot("in the open", 20, 5, true);
			Shot("beside the screen", 65, 5, false);
			Shot("above the screen", 20, 40, false);
			for (int i = -20; i < 10; i++) {
				Tile wall = Main.tile[x + 10, y + i];
				(wall.HasTile, wall.TileType) = (true, TileID.Stone);
			}
			Shot("behind a wall", 20, 5, false);
			(player.velocity.Y, player.fallStart, player.noFallDmg) = (1, (int)(player.position.Y / 16) - 40 - player.extraFall, false);
			foreach (var (wings, health) in new[] { ((Item)null, 150 - player.statDefense / 2), (new Item(), 0) }) {
				player.equippedWings = wings;
				if (Teacher.UnfinishedFall(player) != health) throw new Exception($"a fall of 40 tiles costs {Teacher.UnfinishedFall(player)} health, not {health}");
			}
			Say("grading: the points are those in the README");
		}

		/// <summary>The README's formula, written down again without <see cref="Teacher"/>'s numbers, against the cost of a plan: the player burns,
		/// is too far from a boss that can't be shot, and changes its move once.</summary>
		static void Formula(NPC boss)
		{
			byte[] plan = Enumerable.Range(0, 40).Select(decision => (byte)(decision < 20 ? 0 : 1)).ToArray();
			(boss.aiStyle, boss.velocity, boss.noGravity, boss.noTileCollide) = (0, Vector2.Zero, true, true); // it stays where it is
			boss.Center = player.Center + new Vector2(65 * 16, 0);
			player.statLife = player.statLifeMax2;
			player.AddBuff(BuffID.CursedInferno, 120);
			var start = new Snapshot();
			double hits = 0, distance = 0, noShot = 0;
			start.Save();
			Headless.Thinking = true;
			Teacher.Roll(1);
			for (int t = 0; t < 120; t++) {
				TeacherPlayer.Damage = 0;
				Teacher.Step(plan[t / 3]);
				hits += 100.0 * Teacher.HealthLost(player) / player.statLifeMax2 * Math.Pow(0.5, t / 60.0 / 2);
				distance += Teacher.PositionPenalty(player) / 120;
				if (t % 3 == 2 && !Teacher.CanShoot(player)) noShot += 10 / 40.0;
			}
			double fall = 100.0 * Teacher.UnfinishedFall(player) / player.statLifeMax2 * 0.5;
			start.Restore();
			Headless.Thinking = false;
			(double points, float cost) = (hits + distance + noShot + fall + 0.05, Teacher.Cost(plan, 1));
			string parts = $"hits {hits:0.00}, distance {distance:0.00}, no shot {noShot:0.00}, fall {fall:0.00}, 1 change";
			if (hits == 0 || distance == 0 || noShot == 0) throw new Exception("the formula wasn't tested: " + parts);
			if (Math.Abs(points - cost) > 0.01) throw new Exception($"a plan costs {cost:0.00}, but by the formula {points:0.00}: {parts}");
			Say($"  a plan costs {cost:0.00}: {parts}");
		}

		/// <summary>What planning a move leaves behind in the game, before the first plan ever, and in three phases of the fight.</summary>
		internal static void Leaks()
		{
			var found = new SortedSet<string>();
			for (int phase = 0; phase < 3 && BossAlive; phase++) {
				Weaken(phase, 3);
				for (int t = 0; t < 120 && phase > 0; t++) Headless.Tick();
				// Fallen stars: one to pick up, one about to land. They come at night, and a play-ahead must not keep them.
				Item.NewItem(player.GetSource_FromThis(), player.Hitbox, ItemID.FallenStar, noGrabDelay: true);
				Projectile.NewProjectile(player.GetSource_FromThis(), player.Center - new Vector2(160, 160), new Vector2(0, 10), ProjectileID.FallingStar, 1000, 10, player.whoAmI);
				var before = LeakCheck.Fingerprint();
				Teacher.Costs(phase);
				found.UnionWith(LeakCheck.Differences(before, LeakCheck.Fingerprint()));
			}
			foreach (string leak in found) Say("  " + leak);
			if (found.Count > 0) throw new Exception("planning a move changed the fight, see above");
			Say("leaks: none");
		}
	}
}
