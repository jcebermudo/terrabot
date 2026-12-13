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
			bool attack = a[3] > 0.5f;
			if (attack && heldAttack && player.itemAnimation == 0)
				attack = false;
			heldAttack = attack;
			player.controlUseItem = attack;
			// Clicking a UI element (like the AI Play button) sets delayUseItem, which blocks item use until
			// attack is released. The AI holds attack, so clear it or the player never fires.
			player.delayUseItem = false;
			// a[2] (dash) is ignored: the demos never dash and the server always sends 0.

			// Point the cursor 200 px from the player along the aim vector (same direction the recorder logs).
			Vector2 aim = player.Center - Main.screenPosition + new Vector2(a[4], a[5]) * 200f;
			Main.mouseX = (int)Math.Clamp(aim.X, 0, Main.screenWidth - 1);
			Main.mouseY = (int)Math.Clamp(aim.Y, 0, Main.screenHeight - 1);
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
			if (AgentClient.Enabled && Player.whoAmI == Main.myPlayer)
				AgentClient.Tick(Player);
		}
	}
}
