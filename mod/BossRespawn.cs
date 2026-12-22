using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Dying in a boss fight skips the "You were slain" screen: the player is back at the last arena's spawn point on
	/// the next tick, and the boss is gone. The chat line saying how the player died stays, since the game writes it.
	/// Deaths outside boss fights are unchanged. Singleplayer only, like the boss buttons.
	///
	/// The recorder isn't affected: it ends the fight at the end of the tick the player died on, before the respawn.
	/// </summary>
	public class BossRespawn : ModPlayer
	{
		bool diedToBoss;

		/// <summary>The game drops a tombstone on every death. One landing in the arena would fail the recorder's arena
		/// check, and every later fight there would be refused.</summary>
		public override void Load() => On_Player.DropTombstone += (orig, self, coins, text, direction) => {
			if (!self.GetModPlayer<BossRespawn>().diedToBoss)
				orig(self, coins, text, direction);
		};

		/// <summary>Runs after the game has set its own respawn time (10 seconds or more).</summary>
		public override void Kill(double damage, int hitDirection, bool pvp, PlayerDeathReason damageSource)
		{
			diedToBoss = Main.netMode == NetmodeID.SinglePlayer && (EnemyFilter.BossAlive() || BossLoop.FightOrAftermath);
			if (diedToBoss)
				Player.respawnTimer = 1;
		}

		/// <summary>
		/// Runs inside the game's Player.Spawn, after it has picked a spawn point and before it moves the player there.
		/// Setting the point here also gets past the game's own check, which can fall back to the world's spawn.
		/// </summary>
		public override void OnRespawn()
		{
			if (!diedToBoss)
				return;
			diedToBoss = false;
			BossLoop.ClearFight(); // the boss would otherwise go on attacking at the spawn point
			if (ArenaSystem.LastArena(Player) is Arena arena) {
				Player.SpawnX = arena.X;
				Player.SpawnY = arena.Y;
			}
		}
	}
}
