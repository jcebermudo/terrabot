using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using Terraria;
using Terraria.Utilities;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Everything a play-ahead (<see cref="Teacher.Step"/>) can change, saved so that the fight can be put back exactly:
	/// the player with the loadout, every NPC and projectile, and the few loose values below.
	/// The check in <see cref="LeakCheck"/> lists anything this misses.
	/// </summary>
	public sealed class Snapshot
	{
		readonly Saved<Player> player = new();
		readonly Saved<NPC>[] npcs = Make<NPC>(Main.maxNPCs);
		readonly Saved<Projectile>[] shots = Make<Projectile>(Main.maxProjectiles);
		readonly int[] directions = new int[Main.maxProjectiles]; // a new shot starts with that of the last one in its slot
		readonly Saved<Item>[] items = Make<Item>(20);
		readonly Saved<UnifiedRandom> random = new();
		Microsoft.Xna.Framework.Point[] touched; // the tiles the player touches. Some hurt, and the game looks at them before it fills the list again
		int itemCount, shotsEnd;
		NPC aimedAt;
		uint tick;
		bool noSpawnCycle;
		(int, int) mouse;
		Microsoft.Xna.Framework.Vector2 screen;
		(int, int, int, int, int) bosses;

		static Saved<T>[] Make<T>(int count) where T : class => Enumerable.Range(0, count).Select(_ => new Saved<T>()).ToArray();

		public void Save()
		{
			player.Save(Main.LocalPlayer);
			touched = Main.LocalPlayer.TouchedTiles.ToArray();
			for (int i = 0; i < npcs.Length; i++)
				npcs[i].SaveIf(Main.npc[i], Main.npc[i].active);
			while (Shortcuts.ShotsEnd > 0 && !Main.projectile[Shortcuts.ShotsEnd - 1].active)
				Shortcuts.ShotsEnd--;
			shotsEnd = Shortcuts.ShotsEnd;
			for (int i = 0; i < shotsEnd; i++)
				shots[i].SaveIf(Main.projectile[i], Main.projectile[i].active);
			for (int i = 0; i < directions.Length; i++)
				directions[i] = Main.projectile[i].direction;
			itemCount = 0;
			foreach (Item item in Main.LocalPlayer.inventory)
				if (!item.IsAir)
					items[itemCount++].Save(item);
			random.Save(Main.rand);
			(aimedAt, tick, mouse, screen) = (AutoCombat.Target, Main.GameUpdateCount, (Main.mouseX, Main.mouseY), Main.screenPosition);
			noSpawnCycle = Headless.NoSpawnCycle(null); // an enemy that dies in a play-ahead sets it
			bosses = (Main.wofNPCIndex, Main.wofDrawAreaTop, Main.wofDrawAreaBottom, NPC.golemBoss, NPC.plantBoss); // the Wall of Flesh steers by its top and bottom
		}

		public void Restore()
		{
			player.Restore();
			Main.LocalPlayer.TouchedTiles.Clear();
			Main.LocalPlayer.TouchedTiles.AddRange(touched);
			for (int i = 0; i < npcs.Length; i++) {
				Main.npc[i] = npcs[i].Live;
				if (npcs[i].Full) npcs[i].Restore();
				else Main.npc[i].active = false;
			}
			for (int i = 0; i < Math.Max(shotsEnd, Shortcuts.ShotsEnd); i++) // the game keeps the same 1000 objects
				if (i < shotsEnd && shots[i].Full) shots[i].Restore();
				else Main.projectile[i].active = false;
			for (int i = 0; i < directions.Length; i++)
				Main.projectile[i].direction = directions[i];
			Shortcuts.ShotsEnd = shotsEnd;
			for (int i = 0; i < itemCount; i++)
				items[i].Restore();
			random.Restore();
			Main.rand = random.Live;
			(AutoCombat.Target, Headless.TickCount, (Main.mouseX, Main.mouseY), Main.screenPosition) = (aimedAt, tick, mouse, screen);
			(Main.wofNPCIndex, Main.wofDrawAreaTop, Main.wofDrawAreaBottom, NPC.golemBoss, NPC.plantBoss) = bosses;
			Headless.NoSpawnCycle(null) = noSpawnCycle;
		}

		/// <summary>A copy of one object: all its fields, and the contents of its arrays of plain values.</summary>
		sealed class Saved<T> where T : class
		{
			static readonly FieldInfo[] Fields = FieldsOf(typeof(T)).ToArray();
			static readonly FieldInfo[] Arrays = Fields.Where(f => f.FieldType.IsArray && f.FieldType.GetArrayRank() == 1
				&& f.FieldType.GetElementType().IsValueType).ToArray();
			static readonly Func<T, T> Clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)
				.CreateDelegate<Func<object, object>>() is { } clone ? o => (T)clone(o) : null;
			static readonly Action<T, T> CopyFields = BuildCopyFields();
			static readonly Action<T, Array[]> Keep = BuildArrays(nameof(KeepArray)), PutBack = BuildArrays(nameof(PutArray));

			public T Live { get; private set; }
			public bool Full { get; private set; }
			T copy;
			readonly Array[] arrays = new Array[Arrays.Length];

			public void SaveIf(T live, bool full)
			{
				if (full) Save(live);
				else (Live, Full) = (live, false);
			}

			public void Save(T live)
			{
				(Live, Full) = (live, true);
				if (copy == null) copy = Clone(live);
				else CopyFields(live, copy);
				Keep(live, arrays);
			}

			public void Restore()
			{
				CopyFields(copy, Live);
				PutBack(Live, arrays);
			}

			static Action<T, T> BuildCopyFields()
			{
				var (from, to) = (Expression.Parameter(typeof(T)), Expression.Parameter(typeof(T)));
				var copies = Fields.Where(f => !f.IsInitOnly).Select(f => (Expression)Expression.Assign(Expression.Field(to, f), Expression.Field(from, f)));
				return Expression.Lambda<Action<T, T>>(Expression.Block(copies), from, to).Compile();
			}

			static Action<T, Array[]> BuildArrays(string method)
			{
				var (live, kept) = (Expression.Parameter(typeof(T)), Expression.Parameter(typeof(Array[])));
				var calls = Arrays.Select((f, i) => (Expression)Expression.Call(typeof(Snapshot), method, new[] { f.FieldType.GetElementType() },
					Expression.Field(live, f), Expression.ArrayAccess(kept, Expression.Constant(i))));
				return Expression.Lambda<Action<T, Array[]>>(Expression.Block(calls.Append(Expression.Empty())), live, kept).Compile();
			}
		}

		static void KeepArray<E>(E[] live, ref Array kept)
		{
			if (live == null)
				return;
			if (kept is not E[] copy || copy.Length != live.Length)
				kept = copy = new E[live.Length];
			live.AsSpan().CopyTo(copy);
		}

		static void PutArray<E>(E[] live, ref Array kept)
		{
			if (live != null)
				((E[])kept).AsSpan().CopyTo(live);
		}

		internal static IEnumerable<FieldInfo> FieldsOf(Type type)
		{
			for (; type != null && type != typeof(object); type = type.BaseType)
				foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
					yield return field;
		}
	}
}
