using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// The panel's Loop button: when a boss fight ends (win, death or despawn), put the player back at the arena's spawn
	/// point, wait 2 seconds and start the same boss again, until Stop loop is pressed. Each new fight goes through
	/// <see cref="BossLoadouts.Apply"/>, the same path as a boss button, so with recording on every fight gets its own file.
	/// </summary>
	public class BossLoop : ModSystem
	{
		/// <summary>Time to read the chat, and for the recorder to close the last file, before the next fight.</summary>
		const int PauseTicks = 120;

		/// <summary>The Loop button. Turning it off lets the current fight finish.</summary>
		public static bool Enabled { get; private set; }

		/// <summary>True from the boss button until the fight ends, and through the pauses while looping.</summary>
		public static bool Running => preset != null;

		static BossLoadouts.Preset preset;
		static uint startTick;
		static bool bossSeen;
		static int pause; // ticks until the next fight; 0 while a fight is on
		static bool goBack; // the player survived, so no respawn moves them to the spawn point

		const int AftermathTicks = 300;
		static long endTick = -AftermathTicks;

		/// <summary>True during a fight, a loop pause, and 5 seconds after a fight, when a leftover shot or debuff can still kill.</summary>
		public static bool FightOrAftermath => Running || Main.GameUpdateCount - endTick < AftermathTicks;

		public static void Toggle()
		{
			if (Enabled) {
				Stop();
				return;
			}
			Enabled = true;
			RecorderChat.Ok(Running ? "Boss loop: ON. This fight will repeat when it ends." : "Boss loop: ON. Press a boss button to start.");
		}

		public static void Stop()
		{
			if (!Enabled)
				return;
			Enabled = false;
			bool fighting = Running && pause == 0;
			if (!fighting) {
				preset = null;
				pause = 0;
			}
			RecorderChat.Warn(fighting ? "Boss loop: OFF. This fight is the last one." : "Boss loop: OFF");
		}

		/// <summary>Called by BossLoadouts.Apply when a fight starts, from a button or from the loop.</summary>
		internal static void Started(BossLoadouts.Preset started)
		{
			preset = started;
			startTick = Main.GameUpdateCount;
			bossSeen = false;
			pause = 0;
		}

		/// <summary>Notices the end of the fight, by the same rules as <see cref="FightOutcome.Check"/>, on the same tick.</summary>
		public override void PostUpdateEverything()
		{
			if (!Running || pause > 0)
				return;
			bool alive = BossKills.AnyAlive(Recorder.BossId(preset));
			bossSeen |= alive;
			bool over = bossSeen ? !alive || Main.LocalPlayer.dead : Main.GameUpdateCount - startTick > FightOutcome.BossWaitTicks;
			if (!over)
				return;
			endTick = Main.GameUpdateCount;
			if (Enabled && !bossSeen) {
				Enabled = false;
				RecorderChat.Error("Boss loop stopped: the boss didn't appear.");
			}
			if (Enabled) {
				pause = PauseTicks;
				goBack = !Main.LocalPlayer.dead;
			}
			else
				preset = null;
		}

		/// <summary>
		/// Starts the next fight before anything moves this tick, the same point in the update order as a button click. The
		/// first recorded state is then one full update later, as in fights started by hand.
		/// </summary>
		public override void PreUpdateEntities()
		{
			Player player = Main.LocalPlayer;
			if (pause == 0 || player.dead)
				return;
			// At the start of the pause, so the player can move before the next fight, as between fights started by hand.
			if (goBack && ArenaSystem.LastArena(player) is Arena arena)
				ArenaSystem.TeleportTo(player, arena);
			goBack = false;
			if (--pause > 0)
				return;

			if (!BossLoadouts.Apply(preset)) { // the recorder refused and said why in chat
				preset = null;
				Enabled = false;
				RecorderChat.Error("Boss loop stopped: the next fight couldn't start.");
			}
		}

		/// <summary>
		/// Removes the boss, its minions, other hostile NPCs, and every projectile. Not only the ones that do damage: the
		/// Lunatic Cultist's ritual does none, but summons a dragon on its own timer even after the cultist is gone.
		/// </summary>
		internal static void ClearFight()
		{
			foreach (NPC npc in Main.npc)
				if (npc.active && !npc.townNPC && !npc.friendly && npc.catchItem == 0 && npc.type != NPCID.TargetDummy)
					npc.active = false;
			Main.wofNPCIndex = -1; // the game clears this a tick later, and refuses a new Wall of Flesh until then
			foreach (Projectile projectile in Main.projectile)
				projectile.active = false;
		}

		/// <summary>
		/// Clears what an earlier fight left on the player: Potion Sickness and other buffs, and the 3 seconds of immunity
		/// after a respawn. The first recordings all began with none of these. Apply restores full health and the loadout.
		/// </summary>
		internal static void ResetPlayer(Player player)
		{
			for (int i = 0; i < Player.MaxBuffs; i++) {
				player.buffType[i] = 0;
				player.buffTime[i] = 0;
			}
			player.potionDelay = 0;
			player.immune = false;
			player.immuneTime = 0;
			System.Array.Clear(player.hurtCooldowns); // separate immunity timers some boss attacks use
			player.immuneNoBlink = false;
		}

		public override void ClearWorld()
		{
			Enabled = false;
			preset = null;
			pause = 0;
			endTick = -AftermathTicks; // the tick counter can start over with the next world
		}
	}
}
