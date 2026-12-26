using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Terraria;
using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Everything that matters in one fight, tick by tick: the player, the boss and other enemies, and every projectile.
	/// Values are kept as exact bits, so two fights only match if they are identical, not just close.
	/// </summary>
	public sealed class FightTrace
	{
		static readonly string[] PlayerFields = {
			"x", "y", "speed x", "speed y", "health", "mana", "AI move", "potion cooldown", "immunity", "flight time",
			"weapon animation", "direction",
		};
		static readonly string[] EntityFields = {
			"type", "slot", "x", "y", "speed x", "speed y", "health or time left", "ai 0", "ai 1", "ai 2",
		};

		readonly List<int> values = new();
		readonly List<int> starts = new(); // where each tick begins in values
		public string Outcome;
		public int Ticks => starts.Count;

		public void Add(Player player)
		{
			starts.Add(values.Count);
			Put(player.position.X, player.position.Y, player.velocity.X, player.velocity.Y, player.statLife, player.statMana,
				ActionTracker.LastAction, player.potionDelay, player.immuneTime, player.wingTime, player.itemAnimation, player.direction);

			int count = values.Count;
			values.Add(0);
			foreach (NPC npc in Main.npc)
				if (npc.active && !npc.townNPC && !npc.CountsAsACritter && npc.type != NPCID.TargetDummy) {
					Put(npc.type, npc.whoAmI, npc.position.X, npc.position.Y, npc.velocity.X, npc.velocity.Y, npc.life, npc.ai[0], npc.ai[1], npc.ai[2]);
					values[count]++;
				}
			count = values.Count;
			values.Add(0);
			foreach (Projectile shot in Main.projectile)
				if (shot.active) {
					Put(shot.type, shot.whoAmI, shot.position.X, shot.position.Y, shot.velocity.X, shot.velocity.Y, shot.timeLeft, shot.ai[0], shot.ai[1], shot.ai[2]);
					values[count]++;
				}
		}

		public void Write(BinaryWriter file)
		{
			file.Write(Outcome);
			foreach (List<int> list in new[] { starts, values }) {
				file.Write(list.Count);
				file.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(list)));
			}
		}

		public static FightTrace Read(BinaryReader file)
		{
			var trace = new FightTrace { Outcome = file.ReadString() };
			foreach (List<int> list in new[] { trace.starts, trace.values })
				list.AddRange(MemoryMarshal.Cast<byte, int>(file.ReadBytes(file.ReadInt32() * sizeof(int))));
			return trace;
		}

		void Put(params float[] row)
		{
			foreach (float value in row)
				values.Add(BitConverter.SingleToInt32Bits(value));
		}

		ReadOnlySpan<int> Tick(int tick) =>
			CollectionsMarshal.AsSpan(values)[starts[tick]..(tick + 1 < Ticks ? starts[tick + 1] : values.Count)];

		/// <summary>The first tick where the fights differ and what differed, or null when they are identical.</summary>
		public static (int Tick, string What)? FirstDifference(FightTrace a, FightTrace b)
		{
			int shared = Math.Min(a.Ticks, b.Ticks);
			for (int tick = 0; tick < shared; tick++) {
				ReadOnlySpan<int> x = a.Tick(tick), y = b.Tick(tick);
				int same = x.CommonPrefixLength(y);
				if (same < x.Length || same < y.Length)
					return (tick, Describe(x, y, same));
			}
			if (a.Ticks != b.Ticks)
				return (shared, $"one fight ended here, the other went on ({a.Ticks} and {b.Ticks} ticks)");
			return a.Outcome == b.Outcome ? null : (shared, $"the result ({a.Outcome} and {b.Outcome})");
		}

		static string Describe(ReadOnlySpan<int> x, ReadOnlySpan<int> y, int at)
		{
			if (at < PlayerFields.Length)
				return $"player {PlayerFields[at]}: {Number(x[at])} and {Number(y[at])}";
			int i = at - PlayerFields.Length, npcs = x[PlayerFields.Length];
			if (i == 0)
				return $"enemies: {Types(x, at)} and {Types(y, at)}";
			i--;
			string kind = "enemy";
			if (i >= npcs * EntityFields.Length) {
				i -= npcs * EntityFields.Length;
				if (i == 0)
					return $"projectiles: {Types(x, at)} and {Types(y, at)}";
				i--;
				kind = "projectile";
			}
			int type = x[at - i % EntityFields.Length];
			return $"{kind} of type {Number(type)}, {EntityFields[i % EntityFields.Length]}: {Number(x[at])} and {Number(y[at])}";
		}

		/// <summary>A list's length and the type of each entry. at: where the list's length is.</summary>
		static string Types(ReadOnlySpan<int> row, int at)
		{
			var types = new List<string>();
			for (int i = 0; i < row[at]; i++)
				types.Add(Number(row[at + 1 + i * EntityFields.Length]));
			return row[at] == 0 ? "none" : $"{row[at]} (types {string.Join(", ", types)})";
		}

		/// <summary>The first tick where the player's own values differ, or null. Later than the first difference, or never,
		/// when what differed didn't reach the player.</summary>
		public static int? PlayerDifference(FightTrace a, FightTrace b)
		{
			for (int tick = 0; tick < Math.Min(a.Ticks, b.Ticks); tick++)
				if (!a.Tick(tick)[..PlayerFields.Length].SequenceEqual(b.Tick(tick)[..PlayerFields.Length]))
					return tick;
			return null;
		}

		static string Number(int bits) =>
			BitConverter.Int32BitsToSingle(bits).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
	}
}
