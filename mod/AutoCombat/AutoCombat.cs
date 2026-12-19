using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Toggleable auto-combat. Target selection lives in <see cref="AimTargeting"/>; this class only
	/// schedules it, moves the mouse and attacks: it holds fire while the nearest target is valid and releases it otherwise.
	/// </summary>
	public static class AutoCombat
	{
		/// <summary>Flipped by the panel button. Off by default.</summary>
		public static bool Enabled;

		/// <summary>Terraria runs at 60 ticks/s, so re-targeting every 3rd tick means 20 Hz.</summary>
		const int ThinkEveryTicks = 3;

		/// <summary>Last chosen aim point in world space. Null means there is no valid target.</summary>
		static Vector2? aim;

		/// <summary>Called once per tick while auto-combat is on.</summary>
		public static void Update(Player player)
		{
			// Think: pick a new target only every few ticks.
			if (Main.GameUpdateCount % ThinkEveryTicks == 0)
				aim = AimTargeting.FindAimPoint(player);

			// Act: apply the last result every tick, because the game resets the mouse each tick.
			if (aim is not Vector2 point) {
				player.controlUseItem = false; // nothing on screen and reachable: don't shoot
				return;
			}
			MoveMouseTo(point);
			player.controlUseItem = true; // attack: hold the held item's use button while a target is valid
		}

		/// <summary>Points the in-game cursor at a world position, clamped to the screen.</summary>
		static void MoveMouseTo(Vector2 worldPoint)
		{
			Vector2 screen = worldPoint - Main.screenPosition;
			Main.mouseX = (int)Math.Clamp(screen.X, 0, Main.screenWidth - 1);
			Main.mouseY = (int)Math.Clamp(screen.Y, 0, Main.screenHeight - 1);
		}
	}

	/// <summary>Hooks auto-combat into the player's control step.</summary>
	public class AutoCombatPlayer : ModPlayer
	{
		public override void SetControls()
		{
			if (Player.whoAmI == Main.myPlayer && AutoCombat.Enabled)
				AutoCombat.Update(Player);
		}
	}
}
