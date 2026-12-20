using Terraria;
using Terraria.DataStructures;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Removes every drop from a boss and its parts (items, boss bags, coins, healing potions, hearts), and from anything
	/// killed while a boss is alive. Hearts from minions such as the Servants of Cthulhu would otherwise heal the player
	/// mid-fight, so the HP the recording sees would depend on lucky drops. Checking the item's source when it spawns
	/// catches every kind of drop, including the ones that don't go through the loot tables. Kill tracking
	/// (<see cref="BossKills"/>) is not affected: the NPC still dies normally.
	/// </summary>
	public class NoBossLoot : GlobalItem
	{
		public override void OnSpawn(Item item, IEntitySource source)
		{
			if (source is EntitySource_Loot { Entity: NPC npc } && (TargetPicker.IsBossPart(npc) || EnemyFilter.BossAlive()))
				item.active = false;
		}
	}
}
