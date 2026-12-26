using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ModLoader;
using Terraria.Utilities;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Grades the 9 moves by playing ahead in the game itself: save the fight, play 2 seconds of a plan, put the fight back,
	/// and so on for every plan. A move's grade is that of the best plan that starts with it. Nothing here is about one boss.
	/// generator/README.md, "How a move is graded", explains the numbers; change both together.
	/// </summary>
	public static class Teacher
	{
		const int Moves = 9, Decisions = 40;
		const float HalfLife = 120f, TooClose = 10f, TooFar = 30f, DistanceCost = 10f, NoShotCost = 10f, ChangeCost = 0.05f;
		/// <summary>The numbers above, saved with every fight.</summary>
		internal static readonly Dictionary<string, object> Grading = new() { ["steps"] = Decisions, ["half_life"] = HalfLife,
			["too_close"] = TooClose, ["too_far"] = TooFar, ["distance"] = DistanceCost,
			["no_shot"] = NoShotCost, ["change"] = ChangeCost };
		/// <summary>Points behind the best move at which a move's exact grade no longer matters: its odds are e^(-5 / 0.25).</summary>
		internal const float Cutoff = 5;

		/// <summary>Ticks played ahead, to measure the speed.</summary>
		internal static long Ticks;

		static readonly byte[][] plans = Family();
		static readonly bool[][] branches = plans.Select((_, i) => Branches(i)).ToArray();
		static readonly Snapshot now = new();
		static readonly List<(int Depth, float Cost, Snapshot State)> saved = new();
		static readonly Stack<Snapshot> spare = new();
		static readonly UnifiedRandom random = new();
		static readonly byte[][] bestPlans = new byte[Moves][];
		static byte[] last;
		internal static byte[] LastPlan { get => last; set => last = value; }
		internal static int PlanCount => plans.Length + Moves; // see Continued

		// ---- Plans --------------------------------------------------------------------------

		/// <summary>Every plan that holds one move, then another, plus double jumps and drops through platforms. Plans that begin
		/// the same are next to each other, and of those, the one that keeps its move longest comes first. With the 9 of
		/// <see cref="Continued"/> they are exactly 200. Left out for that: dropping and then standing still, 7 plans that gave
		/// 1 in 4,000 of the grades that matter in 44 fights against all 11 bosses.</summary>
		static byte[][] Family()
		{
			var family = new List<byte[]>();
			void Add(IEnumerable<int> start, int after) =>
				family.Add(start.Concat(Enumerable.Repeat(after, Decisions)).Take(Decisions).Select(move => (byte)move).ToArray());
			for (int a = 0; a < Moves; a++)
				for (int b = 0; b < Moves; b++)
					foreach (int hold in a == b ? new[] { 0 } : (a, b) == (6, 0) ? new[] { 11 } : new[] { 4, 11 })
						Add(Enumerable.Repeat(a, hold), b);
			for (int side = 0; side < 3; side++) {
				foreach (int wait in new[] { 0, 3, 6 })
					for (int after = 0; after < 3; after++)
						Add(Enumerable.Repeat(side, wait).Concat(Enumerable.Repeat(side + 3, 5)).Append(side).Concat(Enumerable.Repeat(side + 3, 4)), after);
				foreach (int down in side == 0 ? new int[0] : new[] { 1, 2, 4 })
					foreach (int between in new[] { 4, 8 })
						Add(Enumerable.Repeat(Enumerable.Repeat(side + 6, down).Concat(Enumerable.Repeat(side, between)), 4).SelectMany(x => x), side);
			}
			family.Sort((x, y) => {
				int at = SharedStart(x, y);
				if (at == Decisions) return 0;
				if (at > 0 && x[at] == x[at - 1]) return -1;
				if (at > 0 && y[at] == y[at - 1]) return 1;
				return x[at] - y[at];
			});
			return family.Where((plan, i) => i == 0 || SharedStart(plan, family[i - 1]) < Decisions).ToArray();
		}

		static int SharedStart(byte[] a, byte[] b) => a.AsSpan().CommonPrefixLength(b);

		/// <summary>After which decisions of plan i a later plan goes another way, so the fight has to be saved there.</summary>
		static bool[] Branches(int i)
		{
			var at = new bool[Decisions];
			int start = Decisions;
			for (int k = i + 1; k < plans.Length && start > 0; k++) {
				start = Math.Min(start, SharedStart(plans[k], plans[k - 1]));
				at[start] = true;
			}
			at[0] = false; // that is "now"
			return at;
		}

		// ---- Grades -------------------------------------------------------------------------

		/// <summary>
		/// What each move costs, by the best plan that starts with it; 0 is perfect. seed: the dice for playing ahead, not those
		/// of the fight, which the teacher can't know. elapsed: decisions since the last call. A move more than
		/// <see cref="Cutoff"/> behind the best one gets a cost that is only known to be at least that far behind.
		/// </summary>
		public static float[] Costs(int seed, int elapsed = 1)
		{
			var best = new float[Moves];
			Array.Fill(best, float.PositiveInfinity);
			float least = float.PositiveInfinity;
			void Done(byte[] plan, float cost)
			{
				// Not >=, so that a cost that isn't a number never counts. The game makes one when Skeletron Prime spins to
				// exactly where the player is: it divides by the distance, and the boss is nowhere from then on.
				if (!(cost < best[plan[0]])) return;
				best[plan[0]] = cost;
				bestPlans[plan[0]] = plan;
				least = Math.Min(least, cost);
			}
			float Limit(byte[] plan) => Math.Min(best[plan[0]], least + Cutoff) - ChangeCost * Changes(plan);

			now.Save();
			(int move, int damage) = (Headless.Move, TeacherPlayer.Damage);
			Headless.Thinking = true;
			// Going on with the last plan is usually good, and a good plan early lets the others stop early.
			foreach (byte[] plan in Continued(last, elapsed)) {
				Roll(seed);
				float whole = Play(plan, 0, 0, Limit(plan), null);
				if (stoppedAt == 0)
					Done(plan, whole + ChangeCost * Changes(plan));
				now.Restore();
			}

			int played = 0; // the plan that the saved states belong to
			float cost = 0;
			stoppedAt = 0;
			for (int i = 0; i < plans.Length; i++) {
				int same = i == 0 ? 0 : SharedStart(plans[i], plans[played]);
				if (stoppedAt > 0 && same >= stoppedAt && cost >= Limit(plans[i]))
					continue; // the part they share already costs too much
				while (saved.Count > 0 && saved[^1].Depth > same) {
					spare.Push(saved[^1].State);
					saved.RemoveAt(saved.Count - 1);
				}
				(int from, float soFar, Snapshot state) = saved.Count > 0 ? saved[^1] : (0, 0f, now);
				if (soFar >= Limit(plans[i]))
					continue;
				state.Restore();
				if (from == 0)
					Roll(seed);
				cost = Play(plans[i], from, soFar, Limit(plans[i]), branches[i]);
				played = i;
				if (stoppedAt == 0)
					Done(plans[i], cost + ChangeCost * Changes(plans[i]));
			}
			foreach (var entry in saved)
				spare.Push(entry.State);
			saved.Clear();
			now.Restore();
			Headless.Thinking = false;
			(Headless.Move, TeacherPlayer.Damage) = (move, damage);
			for (int k = 0; k < Moves; k++)
				best[k] = Math.Min(best[k], least + Cutoff);
			return best;
		}

		/// <summary>The cheapest move. Keeping the move being held is one change less, so it wins when it is as good.</summary>
		public static int Choose(float[] costs, int held)
		{
			int choice = Enumerable.Range(0, Moves).MinBy(move => costs[move] + (move == held ? 0 : ChangeCost));
			last = bestPlans[choice];
			return choice;
		}

		/// <summary>What the plan chosen last does, a number of decisions after it was made.</summary>
		public static int Planned(int decision) => last[decision];

		/// <summary>After how many decisions the plan played last was stopped, or 0 when it was played to the end.</summary>
		static int stoppedAt;

		/// <summary>Every plan gets the same dice, so that luck doesn't decide between two plans.</summary>
		internal static void Roll(int seed)
		{
			random.SetSeed(seed);
			Main.rand = random;
		}

		/// <summary>The same without shared beginnings and early stops, to check that those don't change a grade.</summary>
		internal static float[] CostsTheLongWay(int seed, byte[] before)
		{
			var best = new float[Moves];
			Array.Fill(best, float.PositiveInfinity);
			foreach (byte[] plan in plans.Concat(Continued(before, 1))) {
				float cost = Cost(plan, seed);
				if (cost < best[plan[0]]) best[plan[0]] = cost;
			}
			return best;
		}

		/// <summary>What one plan costs when it is played from now to its end. The fight is put back afterwards.</summary>
		internal static float Cost(byte[] plan, int seed)
		{
			(int move, int damage) = (Headless.Move, TeacherPlayer.Damage);
			now.Save();
			Headless.Thinking = true;
			Roll(seed);
			float cost = Play(plan, 0, 0, float.PositiveInfinity, null) + ChangeCost * Changes(plan);
			now.Restore();
			Headless.Thinking = false;
			(Headless.Move, TeacherPlayer.Damage) = (move, damage);
			return cost;
		}

		/// <summary>What is left of the last best plan, behind each of the 9 moves. Its own next move comes first. A fight starts with standing still.</summary>
		static IEnumerable<byte[]> Continued(byte[] plan, int elapsed)
		{
			plan ??= new byte[Decisions];
			for (int k = 0; k < Moves; k++) {
				byte[] next = plan.Skip(elapsed).Concat(Enumerable.Repeat(plan[^1], elapsed)).ToArray();
				next[0] = (byte)((next[0] + k) % Moves);
				yield return next;
			}
		}

		static int Changes(byte[] plan)
		{
			int changes = 0;
			for (int i = 1; i < plan.Length; i++)
				if (plan[i] != plan[i - 1]) changes++;
			return changes;
		}

		/// <summary>Plays a plan on from a decision and returns its cost, or stops once that reaches the limit.</summary>
		static float Play(byte[] plan, int from, float cost, float limit, bool[] saveAt)
		{
			Player player = Main.LocalPlayer;
			stoppedAt = 0;
			for (int d = from; d < Decisions; d++) {
				if (d > from && saveAt != null && saveAt[d]) {
					Snapshot state = spare.Count > 0 ? spare.Pop() : new Snapshot();
					state.Save();
					saved.Add((d, cost, state));
				}
				for (int t = d * 3; t < d * 3 + 3; t++) {
					TeacherPlayer.Damage = 0;
					Step(plan[d]);
					cost += HealthLost(player) * 100f / player.statLifeMax2 * MathF.Pow(2f, -t / HalfLife)
						+ PositionPenalty(player) / (Decisions * 3);
				}
				if (!CanShoot(player))
					cost += NoShotCost / Decisions;
				if (cost >= limit) {
					stoppedAt = d + 1;
					return cost;
				}
			}
			return cost + UnfinishedFall(player) * 100f / player.statLifeMax2 * MathF.Pow(2f, -Decisions * 3 / HalfLife);
		}

		/// <summary>One tick of only the player, the enemies and the shots, in the game's own order (Main.DoUpdateInWorld).</summary>
		internal static void Step(int move)
		{
			Ticks++;
			Headless.Move = move;
			Main.LocalPlayer.Update(Main.myPlayer);
			Headless.TickCount++;
			for (int i = 0; i < Main.maxNPCs; i++)
				if (Main.npc[i].active && !Main.npc[i].townNPC)
					Main.npc[i].UpdateNPC(i);
			for (int i = 0; i < Shortcuts.ShotsEnd; i++) // grows when a shot is added
				if (Main.projectile[i].active) {
					Main.ProjectileUpdateLoopIndex = i;
					Main.projectile[i].Update(i);
				}
			Main.ProjectileUpdateLoopIndex = -1;
			Headless.Camera(Main.LocalPlayer);
		}

		/// <summary>The health this tick took: hits, and burning, poison and the like, which the game takes without a hit.
		/// lifeRegen counts in half health per second.</summary>
		internal static float HealthLost(Player player) => TeacherPlayer.Damage + Math.Max(-player.lifeRegen, 0) / 120f;

		/// <summary>The points for being near anything that hurts, and for being far from the boss.</summary>
		internal static float PositionPenalty(Player player)
		{
			Vector2 center = player.Center;
			float gap = float.MaxValue, sideways = float.MaxValue;
			void Near(Entity thing) => gap = Math.Min(gap, Math.Max(
				Math.Abs(thing.position.X + thing.width / 2f - center.X) - (thing.width + player.width) / 2f,
				Math.Abs(thing.position.Y + thing.height / 2f - center.Y) - (thing.height + player.height) / 2f));
			foreach (NPC npc in Main.npc) {
				if (!npc.active || npc.friendly)
					continue;
				if (npc.damage > 0)
					Near(npc);
				if (TargetPicker.IsBossPart(npc))
					sideways = Math.Min(sideways, Math.Abs(npc.position.X + npc.width / 2f - center.X));
			}
			for (int i = 0; i < Shortcuts.ShotsEnd; i++)
				if (Main.projectile[i] is { active: true, hostile: true, damage: > 0 } shot)
					Near(shot);
			float close = player.immuneTime > 0 ? 0 : Math.Max(1 - Math.Max(gap, 0) / 16 / TooClose, 0);
			float far = sideways == float.MaxValue ? 0 : Math.Max(sideways / 16 / TooFar - 1, 0);
			return DistanceCost * (close * close + far * far);
		}

		static int shootable; // the boss part that CanShoot found last

		/// <summary>Whether auto-combat could aim at any part of the boss: on the screen, with no blocks in between.</summary>
		internal static bool CanShoot(Player player)
		{
			bool boss = false;
			for (int i = -1; i < Main.maxNPCs; i++) {
				int slot = i < 0 ? shootable : i; // usually it is the same part as last time, which saves the search
				NPC npc = Main.npc[slot];
				if (!npc.active || !TargetPicker.IsBossPart(npc))
					continue;
				boss = true;
				if (TargetPicker.IsShootable(player, npc)) {
					shootable = slot;
					return true;
				}
			}
			return !boss;
		}

		/// <summary>What a fall that isn't over at the end of a plan would cost if the ground came now (Player.Update). It also
		/// counts when the player has just landed, with speed 0: the game takes the health one tick later.</summary>
		internal static float UnfinishedFall(Player player)
		{
			int tiles = (int)(player.position.Y / 16f) - player.fallStart - 25 - player.extraFall;
			return player.velocity.Y < 0 || tiles <= 0 || player.noFallDmg || player.equippedWings != null ? 0 : Math.Max(10 * tiles - player.statDefense / 2, 0);
		}
	}

	public class TeacherPlayer : ModPlayer
	{
		/// <summary>Damage the player took since this was last set to 0.</summary>
		internal static int Damage;

		public override void OnHurt(Player.HurtInfo info)
		{
			Damage += info.Damage;
			if (!Headless.Active || Headless.Thinking || Evaluation.Running)
				return;
			var source = info.DamageSource;
			string by = source.SourceNPCIndex >= 0 ? Lang.GetNPCNameValue(Main.npc[source.SourceNPCIndex].type)
				: source.SourceProjectileType > 0 ? Lang.GetProjectileName(source.SourceProjectileType).Value : "something else, such as a fall";
			Console.WriteLine($"T   hit for {info.Damage} by {by}, tick {Main.GameUpdateCount}");
		}
	}
}
