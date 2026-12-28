using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.Utilities;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Makes a fight repeat exactly: the same start, and the same dice on every tick. <see cref="WindowCheck"/> uses it to compare
	/// a fight without a window with one in the normal game, and the teacher's checks use its dice (<see cref="Headless.Repeatable"/>).
	/// In any other game it does nothing.
	/// </summary>
	public class RepeatableFight : ModSystem
	{
		/// <summary>Fights start on a multiple of this, so "every Nth tick" rules line up between fights.</summary>
		internal const int AlignTicks = 360;
		/// <summary>From the reset to the boss, for the camera to come to rest at the arena.</summary>
		internal const int SettleTicks = 180;

		static int seed;
		static uint resetTick, scannedTick;
		static List<(FieldInfo Field, object Value)> playerStart;
		static Action restoreTime, restoreWeather;
		static readonly UnifiedRandom visuals = new();

		/// <summary>
		/// How many random numbers dust, gore and the numbers shown for a hit draw depends on what is on screen and how much of it
		/// there already is (without a window there are no such numbers), so in a repeatable fight they get their own generator. Otherwise they would change the dice of the boss that made them.
		/// </summary>
		public override void Load()
		{
			On_Dust.NewDust += (orig, position, width, height, type, speedX, speedY, alpha, color, scale) =>
				WithVisualRandom(() => orig(position, width, height, type, speedX, speedY, alpha, color, scale));
			On_Gore.NewGore_IEntitySource_Vector2_Vector2_int_float += (orig, source, position, velocity, type, scale) =>
				WithVisualRandom(() => orig(source, position, velocity, type, scale));
			On_CombatText.NewText_Rectangle_Color_string_bool_bool += (orig, location, color, text, dramatic, dot) => // the numbers when something is hit
				WithVisualRandom(() => orig(location, color, text, dramatic, dot));
		}

		static int WithVisualRandom(Func<int> make)
		{
			if (!WindowCheck.Fighting)
				return make();
			UnifiedRandom fight = Main.rand;
			Main.rand = visuals;
			int made = make();
			Main.rand = fight;
			return made;
		}

		internal static void RestoreWeather() => restoreWeather();

		/// <summary>Puts everything a fight depends on back to the same start.</summary>
		internal static void ResetFight(BossLoadouts.Preset boss, int number)
		{
			Player player = Main.LocalPlayer;
			(seed, resetTick) = (number, Main.GameUpdateCount);
			BossLoop.ClearFight();
			foreach (Item item in Main.item) // a heart left by the last fight would heal in this one
				item.active = false;

			foreach (var (field, value) in playerStart)
				field.SetValue(player, value is Array array ? array.Clone() : value);
			restoreTime();
			restoreWeather();
			foreach (NPC npc in Main.npc) // critters come and go, which would shift the slot the boss gets
				if (npc.CountsAsACritter)
					npc.active = false;
			ArenaSystem.GoToArenaOf(boss.Name, player, toSpawn: true);
			player.ForceUpdateBiomes(); // the last scan was where the last fight ended, maybe near other campfires
			BossLoop.ResetPlayer(player);
			ModContent.GetInstance<EncounterTracker>().ClearWorld();
			ModContent.GetInstance<BossStateTracker>().ClearWorld();
			BossLoadouts.GiveLoadout(player, boss); // now, so the ticks before the boss are the same in every fight too
		}

		/// <summary>
		/// Copies every plain value on the player (numbers, flags, vectors, and arrays of them): velocity, regeneration
		/// counters, cooldowns, jump state and so on. Items and other objects are left alone; Apply replaces the loadout.
		/// </summary>
		internal static void SaveStart(Player player)
		{
			playerStart = new();
			for (Type type = typeof(Player); type != typeof(object); type = type.BaseType)
				foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)) {
					Type value = field.FieldType.IsArray ? field.FieldType.GetElementType() : field.FieldType;
					if (field.IsInitOnly || !IsPlainValue(value))
						continue;
					object now = field.GetValue(player);
					playerStart.Add((field, now is Array array ? array.Clone() : now));
				}

			var (time, day, wind, windTarget) = (Main.time, Main.dayTime, Main.windSpeedCurrent, Main.windSpeedTarget);
			var (raining, rainTime, maxRaining, clouds) = (Main.raining, Main.rainTime, Main.maxRaining, Main.cloudAlpha);
			restoreTime = () => (Main.time, Main.dayTime) = (time, day);
			restoreWeather = () => {
				(Main.windSpeedCurrent, Main.windSpeedTarget) = (wind, windTarget);
				(Main.raining, Main.rainTime, Main.maxRaining, Main.cloudAlpha) = (raining, rainTime, maxRaining, clouds);
			};
		}

		static bool IsPlainValue(Type type) => type.IsValueType && !type.IsPointer && !type.IsByRefLike
			&& !(bool)typeof(RuntimeHelpers).GetMethod(nameof(RuntimeHelpers.IsReferenceOrContainsReferences))
				.MakeGenericMethod(type).Invoke(null, null);

		/// <summary>Called by FastForward before every update, at both speeds.</summary>
		internal static void BeforeUpdate()
		{
			if (!WindowCheck.Fighting)
				return;
			Main.gfxQuality = 1f;
			Star.starfallBoost = 0f;
			if (scannedTick != Main.GameUpdateCount) { // at normal speed most calls only wait for the next tick
				scannedTick = Main.GameUpdateCount;
				Main.LocalPlayer.ForceUpdateBiomes();
			}
			SeedRandom(0);
		}

		/// <summary>
		/// A fresh random stream for this tick and this player, NPC or projectile. Drawing and visual effects use the same
		/// generator, and fast mode draws less, so one stream for the whole fight would drift apart for no real reason.
		/// </summary>
		internal static void SeedRandom(int who)
		{
			if (!WindowCheck.Fighting && !Headless.Repeatable)
				return;
			uint h = unchecked((uint)seed * 73856093u ^ (Main.GameUpdateCount - resetTick) * 19349663u ^ (uint)who * 83492791u);
			h = unchecked((h ^ h >> 16) * 0x85ebca6bu);
			h = unchecked((h ^ h >> 13) * 0xc2b2ae35u);
			Main.rand = new UnifiedRandom((int)((h ^ h >> 16) & 0x7fffffff));
		}

		// The parts of an update that aren't one player, NPC or projectile. Dust in between draws a varying amount.
		public override void PreUpdateNPCs() => SeedRandom(2);
		public override void PreUpdateItems() => SeedRandom(3);
		public override void PreUpdateTime() => SeedRandom(4);
		public override void PreUpdateWorld() => SeedRandom(5);
	}

	/// <summary>Seeds each player, NPC and projectile update (<see cref="RepeatableFight.SeedRandom"/>). Does nothing outside a repeatable fight.</summary>
	public class RepeatableFightPlayer : ModPlayer
	{
		public override void PreUpdate() => RepeatableFight.SeedRandom(1);
	}

	public class RepeatableFightNpc : GlobalNPC
	{
		public override bool PreAI(NPC npc)
		{
			RepeatableFight.SeedRandom(1000 + npc.whoAmI);
			return true;
		}
	}

	public class RepeatableFightProjectile : GlobalProjectile
	{
		public override bool PreAI(Projectile projectile)
		{
			RepeatableFight.SeedRandom(10_000 + projectile.whoAmI * 100 + projectile.numUpdates + 1); // some move several times a tick
			return true;
		}
	}
}
