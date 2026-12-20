using Terraria;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Plugs auto-combat into the local player's control step. <c>SetControls</c> runs after the game has read the
	/// keyboard and mouse for this tick and before it uses the held item, so whatever we set here is what the
	/// player "pressed". It is only called on the local client.
	/// </summary>
	public class AutoCombatPlayer : ModPlayer
	{
		public override void SetControls()
		{
			if (AutoCombat.Enabled || AiPlay.Enabled)
				AutoCombat.Tick(Player);
		}
	}
}
