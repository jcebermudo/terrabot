using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Auto-combat: lock the cursor onto the nearest valid target, then decide whether to attack.
	/// Runs every tick from <see cref="AutoCombatPlayer.SetControls"/>.
	///
	///   1. LOOK    every 3rd tick (20 Hz): pick the target (see <see cref="TargetPicker"/>).
	///   2. LOCK    every tick: put the cursor on the target. The game resets the cursor each tick, so this cannot be skipped.
	///   3. DECIDE  every tick: attack only if the cursor is locked on a target AND the held item is a weapon.
	///              Otherwise the use button is forced off, so nothing fires without a target.
	/// </summary>
	public static class AutoCombat
	{
		/// <summary>Flipped by the panel button. Off by default.</summary>
		public static bool Enabled;

		/// <summary>One line for the panel: what auto-combat is doing right now.</summary>
		public static string Status = "";

		/// <summary>Terraria runs at 60 ticks/s, so re-targeting every 3rd tick means 20 Hz.</summary>
		const int LookEveryTicks = 3;

		static NPC target;

		public static void Tick(Player player)
		{
			// 1. LOOK
			if (Main.GameUpdateCount % LookEveryTicks == 0)
				target = TargetPicker.Pick(player);
			if (target == null || !target.active) {
				target = null;
				Hold(player, false, "no target");
				return;
			}

			// 2. LOCK
			Vector2 aim = TargetPicker.AimPoint(player, target);
			Main.mouseX = (int)Math.Clamp(aim.X - Main.screenPosition.X, 0, Main.screenWidth - 1);
			Main.mouseY = (int)Math.Clamp(aim.Y - Main.screenPosition.Y, 0, Main.screenHeight - 1);

			// 3. DECIDE
			Item item = player.HeldItem;
			if (!IsWeapon(item)) {
				Hold(player, false, $"{target.FullName} (hold a weapon)");
				return;
			}
			// Weapons with auto-reuse, and channeled ones (Last Prism, Vortex Beater), work while the button is held. The rest need the button released
			// between uses (the game only starts a use when it sees a fresh press), so press on every other tick.
			Hold(player, item.autoReuse || item.channel || Main.GameUpdateCount % 2 == 0, target.FullName);
		}

		/// <summary>Sets the use button for this tick and records the status line.</summary>
		static void Hold(Player player, bool press, string status)
		{
			player.controlUseItem = press;
			if (press) {
				// The game blocks item use while the real mouse is over a UI panel (it sets delayUseItem every tick),
				// and only clears that once the use button is released. A held button never releases, so clear both
				// here. Without this, clicking our own panel would leave auto-attack blocked until the mouse moves away.
				player.mouseInterface = false;
				player.delayUseItem = false;
			}
			Status = status;
		}

		/// <summary>A held item that damages enemies. Tools (pickaxe, axe, hammer) and placeable blocks do not count.</summary>
		static bool IsWeapon(Item item) =>
			item.damage > 0 && item.useStyle != ItemUseStyleID.None
			&& item.pick == 0 && item.axe == 0 && item.hammer == 0
			&& item.createTile < 0 && item.createWall < 0;
	}
}
