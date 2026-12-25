using System;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>Single-player boss presets: replace the player's gear, then start the encounter.</summary>
	internal static class BossLoadouts
	{
		internal sealed record Preset(
			string Name,
			int IconNpc,
			int Head,
			int Body,
			int Legs,
			int Weapon,
			int Ammo,
			int Healing,
			int MaxHealth,
			int[] Accessories,
			Action<Player> Spawn);

		static readonly int[] EarlyAccessories = {
			ItemID.HermesBoots, ItemID.AnkletoftheWind, ItemID.CloudinaBottle,
			ItemID.Shackle, ItemID.BandofRegeneration
		};
		static readonly int[] WormAccessories = {
			ItemID.HermesBoots, ItemID.AnkletoftheWind, ItemID.CloudinaBottle,
			ItemID.WormScarf, ItemID.BandofRegeneration
		};
		static readonly int[] MechanicalAccessories = {
			ItemID.LightningBoots, ItemID.RangerEmblem, ItemID.HarpyWings,
			ItemID.WormScarf, ItemID.MagicQuiver
		};
		static readonly int[] PlanteraAccessories = {
			ItemID.LightningBoots, ItemID.RangerEmblem, ItemID.HarpyWings,
			ItemID.WormScarf, ItemID.BandofRegeneration
		};
		static readonly int[] LateAccessories = {
			ItemID.LightningBoots, ItemID.RangerEmblem, ItemID.BatWings,
			ItemID.WormScarf, ItemID.BandofRegeneration
		};

		internal static readonly Preset[] Presets = {
			new("Eye of Cthulhu", NPCID.EyeofCthulhu, ItemID.FossilHelm, ItemID.FossilShirt, ItemID.FossilPants,
				ItemID.GoldBow, ItemID.FlamingArrow, ItemID.LesserHealingPotion, 100, EarlyAccessories,
				p => SpawnAtNight(p, target => NPC.SpawnOnPlayer(target.whoAmI, NPCID.EyeofCthulhu))),
			new("Eater of Worlds", NPCID.EaterofWorldsHead, ItemID.FossilHelm, ItemID.FossilShirt, ItemID.FossilPants,
				ItemID.TendonBow, ItemID.FlamingArrow, ItemID.LesserHealingPotion, 100, EarlyAccessories,
				p => NPC.SpawnOnPlayer(p.whoAmI, NPCID.EaterofWorldsHead)),
			new("Skeletron", NPCID.SkeletronHead, ItemID.ShadowHelmet, ItemID.ShadowScalemail, ItemID.ShadowGreaves,
				ItemID.MoltenFury, ItemID.WoodenArrow, ItemID.HealingPotion, 300, WormAccessories,
				p => SpawnAtNight(p, SpawnSkeletron)),
			new("Wall of Flesh", NPCID.WallofFlesh, ItemID.NecroHelmet, ItemID.NecroBreastplate, ItemID.NecroGreaves,
				ItemID.HellwingBow, ItemID.WoodenArrow, ItemID.HealingPotion, 400, WormAccessories,
				p => NPC.SpawnWOF(p.Center)),
			new("The Twins", NPCID.Retinazer, ItemID.TitaniumHelmet, ItemID.TitaniumBreastplate, ItemID.TitaniumLeggings,
				ItemID.DaedalusStormbow, ItemID.HolyArrow, ItemID.HealingPotion, 400, MechanicalAccessories,
				SpawnTwinsAtNight),
			new("The Destroyer", NPCID.TheDestroyer, ItemID.TitaniumHelmet, ItemID.TitaniumBreastplate, ItemID.TitaniumLeggings,
				ItemID.DaedalusStormbow, ItemID.HolyArrow, ItemID.HealingPotion, 400, MechanicalAccessories,
				p => SpawnAtNight(p, target => NPC.SpawnOnPlayer(target.whoAmI, NPCID.TheDestroyer))),
			new("Skeletron Prime", NPCID.SkeletronPrime, ItemID.TitaniumHelmet, ItemID.TitaniumBreastplate, ItemID.TitaniumLeggings,
				ItemID.DaedalusStormbow, ItemID.HolyArrow, ItemID.HealingPotion, 400, MechanicalAccessories,
				p => SpawnAtNight(p, target => NPC.SpawnOnPlayer(target.whoAmI, NPCID.SkeletronPrime))),
			new("Plantera", NPCID.Plantera, ItemID.HallowedHelmet, ItemID.HallowedPlateMail, ItemID.HallowedGreaves,
				ItemID.Megashark, ItemID.ChlorophyteBullet, ItemID.GreaterHealingPotion, 450, PlanteraAccessories,
				p => NPC.SpawnOnPlayer(p.whoAmI, NPCID.Plantera)),
			new("Golem", NPCID.GolemHead, ItemID.ShroomiteMask, ItemID.ShroomiteBreastplate, ItemID.ShroomiteLeggings,
				ItemID.VenusMagnum, ItemID.ChlorophyteBullet, ItemID.GreaterHealingPotion, 500, LateAccessories,
				SpawnGolem),
			new("Lunatic Cultist", NPCID.CultistBoss, ItemID.ShroomiteMask, ItemID.ShroomiteBreastplate, ItemID.ShroomiteLeggings,
				ItemID.Xenopopper, ItemID.ChlorophyteBullet, ItemID.GreaterHealingPotion, 500, LateAccessories,
				p => NPC.SpawnOnPlayer(p.whoAmI, NPCID.CultistBoss)),
			new("Moon Lord", NPCID.MoonLordHead, ItemID.ShroomiteMask, ItemID.ShroomiteBreastplate, ItemID.ShroomiteLeggings,
				ItemID.VortexBeater, ItemID.ChlorophyteBullet, ItemID.GreaterHealingPotion, 500, LateAccessories,
				p => NPC.SpawnOnPlayer(p.whoAmI, NPCID.MoonLordCore)),
		};

		/// <summary>Gives the loadout and spawns the boss. False if the fight didn't start; the reason is in chat.</summary>
		internal static bool Apply(Preset preset)
		{
			if (Main.netMode != NetmodeID.SinglePlayer) {
				Main.NewText("Boss loadouts currently work in single-player only.", Microsoft.Xna.Framework.Color.Orange);
				return false;
			}

			Player player = Main.LocalPlayer;
			// With recording on, the recorder checks the arena first and opens the file. If it refuses, nothing spawns.
			if (Recorder.Enabled && !Recorder.TryStart(preset))
				return false;

			ArenaSystem.GoToArenaOf(preset.Name, player, toSpawn: Evaluation.Running); // between two fights the AI has moved on
			// Every fight starts clean, whether a button or the loop starts it. The trackers would otherwise carry on the
			// timers of a boss of the same type that was still alive.
			BossLoop.ClearFight();
			BossLoop.ResetPlayer(player);
			ModContent.GetInstance<EncounterTracker>().ClearWorld();
			ModContent.GetInstance<BossStateTracker>().ClearWorld();

			GiveLoadout(player, preset);

			preset.Spawn(player);
			BossLoop.Started(preset);
			Main.NewText($"Equipped {preset.Name} loadout and started the encounter.", Microsoft.Xna.Framework.Color.LightGreen);
			return true;
		}

		/// <summary>Replaces the player's gear with the preset's, at full health.</summary>
		internal static void GiveLoadout(Player player, Preset preset)
		{
			Clear(player);
			Equip(player, 0, preset.Head);
			Equip(player, 1, preset.Body);
			Equip(player, 2, preset.Legs);
			for (int i = 0; i < preset.Accessories.Length; i++)
				Equip(player, 3 + i, preset.Accessories[i]);

			Give(player, 0, preset.Weapon, 1);
			Give(player, 1, ItemID.Zenith, 1); // Backup for an easy kill, as requested.
			Give(player, 2, preset.Ammo, 9999);
			Give(player, 3, preset.Healing, 9999);
			player.selectedItem = 0;
			player.GetModPlayer<BossLoadoutPlayer>().SetMaxHealth(preset.MaxHealth);
			player.statLife = preset.MaxHealth;
		}

		static void SpawnTwinsAtNight(Player player)
		{
			SetNight();
			NPC.SpawnOnPlayer(player.whoAmI, NPCID.Retinazer);
			NPC.SpawnOnPlayer(player.whoAmI, NPCID.Spazmatism);
		}

		/// <summary>
		/// Vanilla's NPC.SpawnOnPlayer only spawns Golem within 20 tiles of a Lihzahrd Altar, which sits in the Jungle
		/// Temple that only opens after Plantera. Spawning it directly skips that, so Golem works anywhere.
		/// </summary>
		static void SpawnGolem(Player player)
		{
			if (NPC.AnyNPCs(NPCID.Golem))
				return;
			NPC.SpawnBoss((int)player.Center.X, (int)player.Bottom.Y, NPCID.Golem, player.whoAmI);
		}

		static void SpawnSkeletron(Player player)
		{
			if (NPC.AnyNPCs(NPCID.SkeletronHead))
				return;
			NPC.SpawnBoss((int)player.Center.X, (int)player.Bottom.Y, NPCID.SkeletronHead, player.whoAmI);
		}

		static void SpawnAtNight(Player player, Action<Player> spawn)
		{
			SetNight();
			spawn(player);
		}

		static void SetNight()
		{
			Main.dayTime = false;
			Main.time = 0;
		}

		static void Clear(Player player)
		{
			foreach (Item item in player.inventory)
				item.TurnToAir();
			foreach (Item item in player.armor)
				item.TurnToAir();
		}

		static void Equip(Player player, int slot, int type)
		{
			player.armor[slot].SetDefaults(type);
		}

		static void Give(Player player, int slot, int type, int stack)
		{
			Item item = player.inventory[slot];
			item.SetDefaults(type);
			// These presets explicitly request 9,999 shots and healing items, even for item
			// types whose normal stack limit is lower.
			item.maxStack = Math.Max(item.maxStack, stack);
			item.stack = stack;
		}
	}
}
