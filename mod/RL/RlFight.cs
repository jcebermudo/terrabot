using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Terraria;
using static TerrabotStateTracker.HeadlessJobs;

namespace TerrabotStateTracker
{
	/// <summary>
	/// One fight for Phase 2 (reinforcement learning), in a game without a window. Python decides every move and the game waits for it.
	/// The other side is rl/env.py. A fight starts and plays exactly like one of the generator's.
	///
	///   the game sends   one line of JSON per decision: {"observation": {...}, "lost": 0.04, "hits": 1, "outcome": null}
	///                    lost: health lost during the last move, as a part of full health. outcome: "victory", "player_death",
	///                    "boss_despawn" or "timeout" on the last line, which has no observation
	///   Python sends     one byte per decision: the move, 0 to 8
	/// </summary>
	static class RlFight
	{
		static NetworkStream python; // stays open for this game's next fights

		public static void Run(BossLoadouts.Preset preset, int seed, string socketPath)
		{
			if (python == null) {
				Socket socket;
				if (socketPath.StartsWith("tcp://", StringComparison.Ordinal)) {
					var address = new Uri(socketPath);
					socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
					socket.Connect(IPAddress.Loopback, address.Port);
				}
				else {
					socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
					socket.Connect(new UnixDomainSocketEndPoint(socketPath));
				}
				python = new NetworkStream(socket, ownsSocket: true);
			}
			string boss = Recorder.BossId(preset), outcome = null;
			uint start = StartFight(preset, new Random(seed));
			int hits = 0;
			double lost = 0;
			for (int decisions = 0; outcome == null; decisions++) {
				Send(new() { ["observation"] = Observation.Read(player), ["lost"] = lost, ["hits"] = hits, ["outcome"] = null });
				int move = python.ReadByte();
				if (move < 0) throw new Exception("Python closed the connection");
				int before = player.statLife, damage = 0;
				hits = 0;
				outcome = Play(move, start, boss, ref hits, ref damage);
				// Burning and poison aren't hits, and a potion can hide a hit in the same move: whichever shows more.
				// The last hit takes only the health that was left, however hard it is.
				lost = (double)(outcome == FightOutcome.PlayerDeath ? before : Math.Max(damage, before - player.statLife)) / player.statLifeMax2;
				if (outcome == null && decisions + 1 == LongestFight) outcome = "timeout";
			}
			Send(new() { ["lost"] = lost, ["hits"] = hits, ["outcome"] = outcome });
		}

		static void Send(Dictionary<string, object> message)
		{
			byte[] json = JsonSerializer.SerializeToUtf8Bytes(message, EpisodeFile.Json), line = new byte[json.Length + 1];
			json.CopyTo(line, 0);
			line[^1] = (byte)'\n';
			python.Write(line);
		}
	}
}
