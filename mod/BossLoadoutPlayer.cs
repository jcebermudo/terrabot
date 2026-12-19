using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>Applies the selected boss preset's exact maximum health.</summary>
	public class BossLoadoutPlayer : ModPlayer
	{
		int loadoutMaxHealth;

		public void SetMaxHealth(int health) => loadoutMaxHealth = health;

		public override void ModifyMaxStats(out StatModifier health, out StatModifier mana)
		{
			base.ModifyMaxStats(out health, out mana);
			if (loadoutMaxHealth > 0)
				health = new StatModifier(0f, 0f, loadoutMaxHealth);
		}
	}
}
