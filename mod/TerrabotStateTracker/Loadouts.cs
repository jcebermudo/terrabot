using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Default;

namespace TerrabotStateTracker
{
	/// <summary>A fixed set of stats and gear, so every fight against one boss starts the same.</summary>
	/// <param name="Armor">Head, body, legs.</param>
	/// <param name="Extras">Other items and their stack sizes, placed in the hotbar after the weapon.</param>
	public record Loadout(string Name, int MaxLife, int MaxMana, int Weapon, int Ammo, int[] Armor, int[] Accessories,
		(int Type, int Stack)[] Extras);

	public static class Loadouts
	{
		public static readonly Loadout[] All = {
			new("Eye of Cthulhu", 100, 1, ItemID.GoldBow, ItemID.FlamingArrow,
				new int[] { ItemID.GoldHelmet, ItemID.GoldChainmail, ItemID.GoldGreaves },
				new int[] { ItemID.HermesBoots, ItemID.CloudinaBottle, ItemID.Shackle, ItemID.BandofRegeneration },
				new (int, int)[] { (ItemID.SuspiciousLookingEye, 9999) }),           // to summon the boss
		};

		/// <summary>The set applied last, or null (reset when leaving the world). Its ammo is never used up,
		/// and LoadoutPlayer holds max HP and mana at its values.</summary>
		public static Loadout Active;

		/// <summary>Wipes the inventory and equipment, then gives exactly this set, at full health.</summary>
		public static void Apply(Player p, Loadout l)
		{
			foreach (Item[] slots in new[] { p.inventory, p.armor, p.dye, p.miscEquips, p.miscDyes })
				foreach (Item i in slots) i.TurnToAir();
			// Extra accessory slots added by other mods.
			var slotLoader = LoaderManager.Get<AccessorySlotLoader>();
			for (int k = 0; k < p.GetModPlayer<ModAccessorySlotPlayer>().SlotCount; k++) {
				ModAccessorySlot slot = slotLoader.Get(k, p);
				slot.FunctionalItem.TurnToAir();
				slot.VanityItem.TurnToAir();
				slot.DyeItem.TurnToAir();
			}

			p.inventory[0].SetDefaults(l.Weapon);                // hotbar slot 1
			p.inventory[54].SetDefaults(l.Ammo);                 // first ammo slot
			p.inventory[54].stack = p.inventory[54].maxStack;
			for (int k = 0; k < l.Extras.Length; k++) {
				p.inventory[1 + k].SetDefaults(l.Extras[k].Type);  // hotbar slots 2, 3, ...
				p.inventory[1 + k].stack = l.Extras[k].Stack;
			}
			for (int k = 0; k < l.Armor.Length; k++)
				p.armor[k].SetDefaults(l.Armor[k]);              // armor slots 0-2
			for (int k = 0; k < l.Accessories.Length; k++)
				p.armor[3 + k].SetDefaults(l.Accessories[k]);    // accessory slots start at 3; 5 are always unlocked
			p.selectedItem = 0;

			p.statLife = l.MaxLife;
			p.statMana = l.MaxMana;
			Active = l;
			Main.NewText($"Loadout: {l.Name} ({l.MaxLife} HP, {l.MaxMana} mana)", Color.LightGreen);
		}
	}

	public class LoadoutPlayer : ModPlayer
	{
		// Infinite ammo and mana (a deliberate limitation: the AI never has to manage either).
		public override bool CanConsumeAmmo(Item weapon, Item ammo) => Loadouts.Active?.Ammo != ammo.type;

		// Spells cost nothing, whatever the loadout's max mana (refilling to a max of 1 wouldn't cover a 10-mana spell).
		public override void ModifyManaCost(Item item, ref float reduce, ref float mult)
		{
			if (Loadouts.Active != null)
				mult = 0f;
		}

		// Fixed max HP and mana, whatever crystals this character has used. The game rebuilds max stats every
		// tick from the crystals, so the offset is applied here each time instead of set once.
		public override void ModifyMaxStats(out StatModifier health, out StatModifier mana)
		{
			health = StatModifier.Default;
			mana = StatModifier.Default;
			if (Loadouts.Active is not { } l)
				return;
			health.Base = l.MaxLife - Player.statLifeMax;
			mana.Base = l.MaxMana - Player.statManaMax;
		}
	}
}
