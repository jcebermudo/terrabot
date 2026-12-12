using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrabotStateTracker.Items
{
	/// <summary>Sets the arena center to where the player is standing when used.</summary>
	public class Recenter : ModItem
	{
		public override void SetDefaults()
		{
			Item.width = 24;
			Item.height = 24;
			Item.maxStack = 1;
			Item.useStyle = ItemUseStyleID.HoldUp;
			Item.useTime = 20;
			Item.useAnimation = 20;
			Item.rare = ItemRarityID.Blue;
			Item.UseSound = SoundID.Item4;
		}

		public override bool? UseItem(Player player)
		{
			if (player.whoAmI == Main.myPlayer)
				ModContent.GetInstance<StateDebugSystem>().SetArenaCenter(player.Center);
			return true;
		}
	}
}
