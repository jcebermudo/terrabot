using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// TCP client for ml/server.py. Every DemoRecorder.SampleEveryTicks ticks (15 Hz, same as the demos)
	/// it sends the 59-float snapshot and receives 6 action floats:
	/// move_x, jump, dash, attack, aim_dx, aim_dy. The network call runs on a background task,
	/// so the game never waits; the last received action is held until the next one arrives.
	/// Floats go over the wire in machine byte order, which is little-endian on every platform tML runs on.
	/// </summary>
	public static class AgentClient
	{
		const string Host = "127.0.0.1";
		const int Port = 5555;
		static readonly float[] Idle = { 0f, 0f, 0f, 0f, 1f, 0f };

		public static bool Enabled { get; private set; }

		/// <summary>Records every AI run to ai_&lt;timestamp&gt;.csv (same columns as the demos), saved when the AI stops.</summary>
		public static readonly DemoRecorder Log = new("ai", "AI run");

		/// <summary>
		/// Take-over recording: you grab control from the AI (or just start playing) and your play is saved to
		/// tkover_&lt;timestamp&gt;.csv when you stop. These teach the AI how to recover from the spots it gets
		/// itself into, so clean.py trains on them like demos.
		/// </summary>
		public static readonly DemoRecorder Takeover = new("tkover", "Take-over");

		static TcpClient client;
		static NetworkStream stream;
		static int inFlight;       // 1 while a background request is running
		static volatile bool lost; // set by the background task, reported on the main thread
		static int ticks;
		static bool heldAttack;
		static readonly float[] action = (float[])Idle.Clone();
		static readonly object actionLock = new();

		public static void Toggle()
		{
			if (Enabled) {
				Disconnect();
				Main.NewText("AI agent off", Color.Yellow);
				return;
			}

			try {
				client = new TcpClient { NoDelay = true, ReceiveTimeout = 500, SendTimeout = 500 };
				client.Connect(Host, Port);
				stream = client.GetStream();
				lock (actionLock)
					Array.Copy(Idle, action, Idle.Length);
				ticks = 0;
				lost = false;
				Log.Start();
				Enabled = true;
				Main.NewText($"AI agent on ({Host}:{Port})", Color.LimeGreen);
			}
			catch (SocketException) {
				Disconnect();
				Main.NewText("AI agent: can't connect. Start ml/server.py first.", Color.OrangeRed);
			}
		}

		/// <summary>HUD Take Over button: first click stops the AI and starts recording you, second click saves.</summary>
		public static void ToggleTakeover()
		{
			if (Takeover.IsRecording) {
				StopTakeover();
				return;
			}
			if (Enabled) {
				Disconnect(); // also saves the AI run up to this moment
				Main.NewText("AI agent off: you have control", Color.Yellow);
			}
			Takeover.Start();
		}

		/// <summary>Stop the take-over recording (if any) and save it.</summary>
		public static void StopTakeover()
		{
			if (!Takeover.IsRecording)
				return;
			Takeover.Stop();
			Takeover.ExtractToCsv();
		}

		public static void Disconnect()
		{
			Enabled = false;
			if (Log.IsRecording) {
				Log.Stop();
				Log.ExtractToCsv();
			}
			stream?.Dispose();
			client?.Dispose();
			stream = null;
			client = null;
		}

		/// <summary>Called every tick from AgentPlayer.SetControls for the local player.</summary>
		public static void Tick(Player player)
		{
			if (lost) {
				Disconnect();
				Main.NewText("AI agent: lost connection to the server", Color.OrangeRed);
				return;
			}

			if (++ticks % DemoRecorder.SampleEveryTicks == 0 && Interlocked.CompareExchange(ref inFlight, 1, 0) == 0) {
				float[] state = StateDebugSystem.Snapshot.ToFloatArray();
				NetworkStream s = stream;
				Task.Run(() => Exchange(s, state));
			}

			float[] a;
			lock (actionLock)
				a = (float[])action.Clone();

			player.controlLeft = a[0] < -0.5f;
			player.controlRight = a[0] > 0.5f;
			player.controlJump = a[1] > 0.5f;
			// AI runs showed the weapon fires right after a fresh press, then sits idle while attack stays held.
			// So when the weapon is idle and attack was already held, release for one tick to re-press.
			// Aim is fixed to the nearest visible threat. The model does not get to steer attacks.
			// With no on-screen, reachable target, don't shoot at all.
			bool hasTarget = AimAtBoss(player);
			bool attack = hasTarget;
			if (attack && heldAttack && player.itemAnimation == 0)
				attack = false;
			heldAttack = attack;
			player.controlUseItem = attack;
			// Clicking a UI element (like the AI Play button) sets delayUseItem, which blocks item use until
			// attack is released. The AI holds attack, so clear it or the player never fires.
			player.delayUseItem = false;
			// a[2] (dash) is ignored: the demos never dash and the server always sends 0.
		}

		/// <summary>Quick-heal at 50 missing life, checking stronger potion tiers at their higher thresholds.</summary>
		public static void AutoHeal(Player player)
		{
			int missingLife = player.statLifeMax2 - player.statLife;
			// Prefer each requested tier once its threshold is reached. QuickHeal preserves
			// Terraria's normal potion use and cooldown behavior.
			if (missingLife >= 150 && player.CountItem(ItemID.GreaterHealingPotion) > 0) {
				player.QuickHeal();
				return;
			}

			if (missingLife >= 100 && player.CountItem(ItemID.HealingPotion) > 0) {
				player.QuickHeal();
				return;
			}

			if (missingLife >= 50 && player.CountItem(ItemID.LesserHealingPotion) > 0)
				player.QuickHeal();
		}

		/// <summary>
		/// Hardcoded auto-aim at the nearest threat: any boss part (worm segments, Moon Lord eyes...) or hostile NPC.
		/// Only targets things on screen with a clear line from the player, so nothing behind blocks
		/// ("underground") is aimed at. Returns false when there is no such target.
		/// </summary>
		public static bool AimAtBoss(Player player)
		{
			NPC target = null;
			float nearestDistance = float.MaxValue;
			NPC middleEye = null;
			NPC heart = null;
			NPC nearestOpenHand = null;
			NPC nearestHand = null;
			float nearestOpenHandDistance = float.MaxValue;
			float nearestHandDistance = float.MaxValue;
			bool moonLordPresent = false;

			for (int i = 0; i < Main.maxNPCs; i++) {
				NPC part = Main.npc[i];
				if (!part.active)
					continue;

				float distance = Vector2.DistanceSquared(player.Center, part.Center);
				bool seen = IsShootable(player, part);
				switch (part.type) {
					case NPCID.MoonLordHead:
						moonLordPresent = true;
						if (seen)
							middleEye = part;
						continue;
					case NPCID.MoonLordCore:
						moonLordPresent = true;
						if (seen)
							heart = part;
						continue;
					case NPCID.MoonLordHand:
						moonLordPresent = true;
						if (!seen)
							continue;
						if (distance < nearestHandDistance) {
							nearestHandDistance = distance;
							nearestHand = part;
						}
						if (!part.dontTakeDamage && distance < nearestOpenHandDistance) {
							nearestOpenHandDistance = distance;
							nearestOpenHand = part;
						}
						continue;
				}

				if (!seen || !(BelongsToBoss(part) || (part.CanBeChasedBy() && part.damage > 0)))
					continue;
				if (distance < nearestDistance) {
					nearestDistance = distance;
					target = part;
				}
			}

			if (moonLordPresent) {
				// The forehead eye takes priority whenever its eye is open. Only target the
				// chest core after Terraria marks it vulnerable; otherwise use a hand eye.
				NPC moonLordTarget = middleEye != null && !middleEye.dontTakeDamage ? middleEye
					: heart != null && !heart.dontTakeDamage ? heart
					: nearestOpenHand ?? nearestHand;
				target = moonLordTarget ?? target;
			}

			if (target == null)
				return false;

			Vector2 aimWorld = target.Center;
			Item weapon = player.HeldItem;
			if (weapon.useAmmo == AmmoID.Arrow && weapon.shootSpeed > 0f) {
				// Arrow weapons arc downward. Aim above the target by the estimated drop
				// over the arrow's flight time; bullet weapons keep the direct aim point.
				Vector2 aimFromPlayer = target.Center - player.Center;
				float flightTicks = aimFromPlayer.Length() / weapon.shootSpeed;
				const float arrowGravity = 0.1f;
				float drop = Math.Min(48f, 0.3f * 0.5f * arrowGravity * flightTicks * (flightTicks + 1f));
				aimWorld.Y -= drop;
			}

			Vector2 screen = aimWorld - Main.screenPosition;
			Main.mouseX = (int)Math.Clamp(screen.X, 0, Main.screenWidth - 1);
			Main.mouseY = (int)Math.Clamp(screen.Y, 0, Main.screenHeight - 1);
			return true;
		}

		/// <summary>On screen and not behind tiles.</summary>
		static bool IsShootable(Player player, NPC npc)
		{
			var screen = new Rectangle((int)Main.screenPosition.X, (int)Main.screenPosition.Y, Main.screenWidth, Main.screenHeight);
			return screen.Contains(npc.Center.ToPoint())
				&& Collision.CanHitLine(player.position, player.width, player.height, npc.position, npc.width, npc.height);
		}

		/// <summary>Worm body and tail NPCs usually point realLife at their boss head.</summary>
		static bool BelongsToBoss(NPC npc)
		{
			// The Eater of Worlds is counted as a boss through NPCID.Sets, not NPC.boss,
			// and its segments do not consistently expose the head through realLife.
			if (npc.type == NPCID.EaterofWorldsHead || npc.type == NPCID.EaterofWorldsBody || npc.type == NPCID.EaterofWorldsTail)
				return true;

			if (npc.boss)
				return true;

			int owner = npc.realLife;
			for (int i = 0; i < Main.maxNPCs && owner >= 0 && owner < Main.maxNPCs; i++) {
				NPC root = Main.npc[owner];
				if (!root.active)
					return false;
				if (root.boss)
					return true;
				if (root.realLife == owner)
					return false;
				owner = root.realLife;
			}
			return false;
		}

		static void Exchange(NetworkStream s, float[] state)
		{
			try {
				var send = new byte[state.Length * sizeof(float)];
				Buffer.BlockCopy(state, 0, send, 0, send.Length);
				s.Write(send, 0, send.Length);

				var reply = new byte[6 * sizeof(float)];
				s.ReadExactly(reply, 0, reply.Length);
				var a = new float[6];
				Buffer.BlockCopy(reply, 0, a, 0, reply.Length);
				lock (actionLock)
					Array.Copy(a, action, 6);
			}
			catch (Exception) {
				// Only report if this is still the live connection (not one we closed on purpose).
				if (s == stream)
					lost = true;
			}
			finally {
				Interlocked.Exchange(ref inFlight, 0);
			}
		}
	}

	public class AgentPlayer : ModPlayer
	{
		public override void SetControls()
		{
			if (Player.whoAmI != Main.myPlayer)
				return;
			AgentClient.AimAtBoss(Player);
			AgentClient.AutoHeal(Player);
			if (AgentClient.Enabled)
				AgentClient.Tick(Player);
		}
	}
}
