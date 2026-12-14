// AgentClient.cs: lets the trained AI play.
//
// It talks to the Python server (ml/server.py) over a local TCP connection.
// On connect it sends the CSV header line. Every few ticks it sends the current state as one CSV row
// (DemoRecorder.LiveRow, the same columns as the recordings) and gets back 7 numbers saying what to press. It then presses those buttons for the player.
//
// It also owns two recorders (DemoRecorder): one logs every AI run, the other logs your play
// when you take over from the AI. StateDebugSystem ticks them; StateDebugOverlay has the buttons.

using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>
	/// TCP client for ml/server.py. Every DemoRecorder.SampleEveryTicks ticks (15 Hz, same as the demos)
	/// it sends one CSV row (text, ending in a newline) and receives 7 action floats:
	/// move_x, jump, dash, attack, aim_dx, aim_dy, heal. The network call runs on a background task,
	/// so the game never waits; the last received action is held until the next one arrives.
	/// Floats go over the wire in machine byte order, which is little-endian on every platform tML runs on.
	/// </summary>
	public static class AgentClient
	{
		// ── 1. Settings and state ───────────────────────────────────────────

		const string Host = "127.0.0.1";
		const int Port = 5555;
		const int ActionSize = 7;
		/// <summary>Do nothing, aim right. Used until the first reply arrives.</summary>
		static readonly float[] Idle = { 0f, 0f, 0f, 0f, 1f, 0f, 0f };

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
		static int requestInFlight;      // 1 while a background request is running (used with Interlocked)
		static volatile bool connectionLost; // set by the background task, reported on the main thread
		static int ticks;
		static bool attackHeldLastTick;
		// The latest action from the server. Written by the background task, read by the game thread.
		static readonly float[] action = (float[])Idle.Clone();
		static readonly object actionLock = new();

		// ── 2. Turning the AI on and off ────────────────────────────────────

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
				byte[] header = System.Text.Encoding.UTF8.GetBytes(DemoRecorder.Header() + "\n");
				stream.Write(header, 0, header.Length);
				lock (actionLock)
					Array.Copy(Idle, action, Idle.Length);
				ticks = 0;
				connectionLost = false;
				Log.Start();
				Enabled = true;
				Main.NewText($"AI agent on ({Host}:{Port})", Color.LimeGreen);
			}
			catch (Exception e) when (e is SocketException or System.IO.IOException) {
				Disconnect();
				Main.NewText("AI agent: can't connect. Start ml/server.py first.", Color.OrangeRed);
			}
		}

		/// <summary>Turns the AI off, saves its run log, and closes the connection.</summary>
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

		// ── 3. Take-over recording ──────────────────────────────────────────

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

		// ── 4. Every tick: ask the server, then press the buttons ───────────

		/// <summary>Called every tick from AgentPlayer.SetControls for the local player.</summary>
		public static void Tick(Player player)
		{
			if (connectionLost) {
				Disconnect();
				Main.NewText("AI agent: lost connection to the server", Color.OrangeRed);
				return;
			}

			// Only one request at a time: if the last one hasn't answered yet, skip this sample.
			if (++ticks % DemoRecorder.SampleEveryTicks == 0 && Interlocked.CompareExchange(ref requestInFlight, 1, 0) == 0) {
				string row = DemoRecorder.LiveRow(player, StateDebugSystem.Snapshot);
				NetworkStream currentStream = stream;
				Task.Run(() => Exchange(currentStream, row));
			}

			float[] a;
			lock (actionLock)
				a = (float[])action.Clone();
			ApplyAction(player, a);
		}

		/// <summary>Turns the 7 action numbers into the player's controls and cursor position.</summary>
		static void ApplyAction(Player player, float[] a)
		{
			player.controlLeft = a[0] < -0.5f;
			player.controlRight = a[0] > 0.5f;
			player.controlJump = a[1] > 0.5f;
			// AI runs showed the weapon fires right after a fresh press, then sits idle while attack stays held.
			// So when the weapon is idle and attack was already held, release for one tick to re-press.
			bool attack = a[3] > 0.5f;
			if (attack && attackHeldLastTick && player.itemAnimation == 0)
				attack = false;
			attackHeldLastTick = attack;
			player.controlUseItem = attack;
			// Clicking a UI element (like the AI Play button) sets delayUseItem, which blocks item use until
			// attack is released. The AI holds attack, so clear it or the player never fires.
			player.delayUseItem = false;
			// a[2] (dash) is ignored: the demos never dash and the server always sends 0.
			// Quick Heal drinks a potion on the press, not while held, and potion sickness blocks spamming anyway.
			player.controlQuickHeal = a[6] > 0.5f;

			// Point the cursor 200 px from the player along the aim vector (same direction the recorder logs).
			Vector2 aim = player.Center - Main.screenPosition + new Vector2(a[4], a[5]) * 200f;
			Main.mouseX = (int)Math.Clamp(aim.X, 0, Main.screenWidth - 1);
			Main.mouseY = (int)Math.Clamp(aim.Y, 0, Main.screenHeight - 1);
		}

		// ── 5. The network exchange (runs on a background task) ─────────────

		/// <summary>Sends the state row, waits for 7 action floats, and stores them as the new action.</summary>
		static void Exchange(NetworkStream s, string row)
		{
			try {
				byte[] send = System.Text.Encoding.UTF8.GetBytes(row + "\n");
				s.Write(send, 0, send.Length);

				var reply = new byte[ActionSize * sizeof(float)];
				s.ReadExactly(reply, 0, reply.Length);
				var received = new float[ActionSize];
				Buffer.BlockCopy(reply, 0, received, 0, reply.Length);
				lock (actionLock)
					Array.Copy(received, action, ActionSize);
			}
			catch (Exception) {
				// Only report if this is still the live connection (not one we closed on purpose).
				if (s == stream)
					connectionLost = true;
			}
			finally {
				Interlocked.Exchange(ref requestInFlight, 0);
			}
		}
	}

	/// <summary>Hooks AgentClient into the game's per-tick control step.</summary>
	public class AgentPlayer : ModPlayer
	{
		public override void SetControls()
		{
			if (AgentClient.Enabled && Player.whoAmI == Main.myPlayer)
				AgentClient.Tick(Player);
		}
	}
}
