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

		/// <summary>What auto-combat is aiming at, or null. Set only to put a fight back (<see cref="Snapshot"/>).</summary>
		public static NPC Target { get => target; internal set => target = value; }

		public static void Tick(Player player)
		{
			TryHeal(player);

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
			// Not clamped to the screen: the view box can reach past a small window, and a clamped cursor would aim off target.
			// Floor, because (int) rounds the other way left of and above the window, and the aim would depend on the window's size.
			Main.mouseX = (int)Math.Floor(aim.X - Main.screenPosition.X);
			Main.mouseY = (int)Math.Floor(aim.Y - Main.screenPosition.Y);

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

		/// <summary>Uses the highest-priority available potion whose health threshold has been reached.</summary>
		static void TryHeal(Player player)
		{
			int missingHealth = player.statLifeMax2 - player.statLife;
			if (missingHealth < 50 || player.potionDelay > 0 || player.noItems)
				return;

			if (missingHealth >= 150 && TryQuickHeal(player, ItemID.GreaterHealingPotion))
				return;
			if (missingHealth >= 100 && TryQuickHeal(player, ItemID.HealingPotion))
				return;
			if (missingHealth >= 50)
				TryQuickHeal(player, ItemID.LesserHealingPotion);
		}

		/// <summary>
		/// Runs Terraria's normal quick-heal behavior for the requested potion. Other healing potions are
		/// temporarily excluded so QuickHeal cannot choose a different tier than the threshold selected.
		/// </summary>
		static bool TryQuickHeal(Player player, int potionType)
		{
			int slot = Array.FindIndex(player.inventory, item => item.type == potionType && item.stack > 0);
			if (slot < 0)
				return false;

			bool[] potionFlags = new bool[player.inventory.Length];
			for (int i = 0; i < player.inventory.Length; i++) {
				Item item = player.inventory[i];
				potionFlags[i] = item.potion;
				if (i != slot && item.healLife > 0)
					item.potion = false;
			}

			int oldStack = player.inventory[slot].stack;
			player.QuickHeal();

			for (int i = 0; i < player.inventory.Length; i++) {
				if (!player.inventory[i].IsAir)
					player.inventory[i].potion = potionFlags[i];
			}

			return player.inventory[slot].stack < oldStack;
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
