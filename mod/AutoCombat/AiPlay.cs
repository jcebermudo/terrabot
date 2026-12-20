using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.Config;

namespace TerrabotStateTracker
{
	/// <summary>Local Python settings for the movement policy. Blank paths use the project defaults.</summary>
	public class AiPlayConfig : ModConfig
	{
		public override ConfigScope Mode => ConfigScope.ClientSide;
		public static AiPlayConfig Instance => ModContent.GetInstance<AiPlayConfig>();

		[DefaultValue("")] public string PythonExecutable = "";
		[DefaultValue("")] public string ServerScriptPath = "";
		[DefaultValue("")] public string CheckpointPath = "";
		[DefaultValue(5556)] public int Port = 5556;
	}

	/// <summary>Runs the trained movement policy through a loopback Python inference server.</summary>
	public static class AiPlay
	{
		const int DecisionTicks = 3;
		static readonly JsonSerializerOptions ObservationJson = new() {
			NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
		};

		static Process serverProcess;
		static int currentAction;
		static int requestInFlight;
		static long retryAfterTick;
		static int runGeneration;
		static string status = "off";
		static bool previousAutoCombat;

		public static bool Enabled { get; private set; }
		public static int CurrentAction => Volatile.Read(ref currentAction);
		public static string Status => Volatile.Read(ref status);

		public static void Toggle()
		{
			if (Enabled) {
				Interlocked.Increment(ref runGeneration);
				Enabled = false;
				AutoCombat.Enabled = previousAutoCombat;
				Volatile.Write(ref currentAction, 0);
				StopServer();
				Volatile.Write(ref status, "off");
				Main.NewText("AI play: OFF");
				return;
			}

			AiPlayConfig config = AiPlayConfig.Instance;
			string script = ExpandPath(string.IsNullOrWhiteSpace(config.ServerScriptPath)
				? Path.Combine(FindRepositoryRoot(), "ml", "ai_server.py") : config.ServerScriptPath);
			string checkpoint = ExpandPath(string.IsNullOrWhiteSpace(config.CheckpointPath)
				? Path.Combine(FindRepositoryRoot(), "ml", "checkpoints", "behavioral_cloning.pt") : config.CheckpointPath);
			if (!File.Exists(script)) {
				Volatile.Write(ref status, "server script missing");
				Main.NewText($"AI play: inference server not found: {script}");
				return;
			}
			if (!File.Exists(checkpoint)) {
				Volatile.Write(ref status, "model missing");
				Main.NewText($"AI play: trained model not found: {checkpoint}");
				return;
			}
			if (config.Port < 1 || config.Port > 65535) {
				Volatile.Write(ref status, "bad port");
				Main.NewText("AI play: configure a valid port in Mod Configuration.");
				return;
			}

			try {
				StartServer(config, script, checkpoint);
				previousAutoCombat = AutoCombat.Enabled;
				AutoCombat.Enabled = true;
				Volatile.Write(ref currentAction, 0);
				Interlocked.Increment(ref runGeneration);
				Enabled = true;
				Volatile.Write(ref retryAfterTick, 0);
				Volatile.Write(ref status, "connecting");
				Main.NewText("AI play: ON (movement policy starting; combat and healing remain active).");
			}
			catch (Exception error) {
				StopServer();
				Volatile.Write(ref status, "launch failed");
				Main.NewText($"AI play couldn't start Python: {error.Message}");
			}
		}

		/// <summary>Called from ActionTracker.SetControls so policy actions use the same three-tick cadence as demos.</summary>
		public static void Tick(Player player)
		{
			Apply(player, CurrentAction);
			if (Main.GameUpdateCount % DecisionTicks != 0 || Main.GameUpdateCount < (ulong)Math.Max(0, Volatile.Read(ref retryAfterTick)))
				return;
			if (Interlocked.CompareExchange(ref requestInFlight, 1, 0) != 0)
				return;

			string observation;
			try {
				observation = JsonSerializer.Serialize(Observation.Read(player), ObservationJson);
			}
			catch (Exception error) {
				Interlocked.Exchange(ref requestInFlight, 0);
				Volatile.Write(ref status, "observation error");
				ModContent.GetInstance<TerrabotStateTracker>().Logger.Error("AI play couldn't encode the observation", error);
				return;
			}
			_ = RequestAction(observation, Main.GameUpdateCount, Volatile.Read(ref runGeneration));
		}

		static async Task RequestAction(string observation, ulong submittedTick, int generation)
		{
			AiPlayConfig config = AiPlayConfig.Instance;
			try {
				using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
				using var client = new TcpClient();
				await client.ConnectAsync(IPAddress.Loopback, config.Port, timeout.Token).ConfigureAwait(false);
				using NetworkStream stream = client.GetStream();
				using var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
				using var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
				await writer.WriteLineAsync(observation).ConfigureAwait(false);
				string response = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
				if (string.IsNullOrWhiteSpace(response))
					throw new IOException("inference server closed without an action");
				using JsonDocument document = JsonDocument.Parse(response);
				JsonElement root = document.RootElement;
				if (!root.TryGetProperty("action", out JsonElement actionJson)
					|| !actionJson.TryGetInt32(out int action) || action < 0 || action > 8)
					throw new InvalidDataException(root.TryGetProperty("error", out JsonElement errorJson)
						? errorJson.GetString() : "inference server returned an invalid action");
				if (generation == Volatile.Read(ref runGeneration) && Enabled) {
					Volatile.Write(ref currentAction, action);
					Volatile.Write(ref status, "playing");
					Volatile.Write(ref retryAfterTick, 0);
				}
			}
			catch (Exception error) {
				if (generation == Volatile.Read(ref runGeneration)) {
					Volatile.Write(ref currentAction, 0); // Idle: don't keep holding the last move while the server is down
					Volatile.Write(ref status, "offline");
					Volatile.Write(ref retryAfterTick, (long)submittedTick + 120); // retry after two seconds
					ModContent.GetInstance<TerrabotStateTracker>().Logger.Warn($"AI inference unavailable: {error.Message}");
				}
			}
			finally {
				Interlocked.Exchange(ref requestInFlight, 0);
			}
		}

		static void Apply(Player player, int action)
		{
			player.controlLeft = action is 1 or 4 or 7;
			player.controlRight = action is 2 or 5 or 8;
			player.controlJump = action is 3 or 4 or 5;
			player.controlDown = action is 6 or 7 or 8;
		}

		static void StartServer(AiPlayConfig config, string script, string checkpoint)
		{
			if (serverProcess != null) {
				if (!serverProcess.HasExited)
					return;
				serverProcess.Dispose();
				serverProcess = null;
			}
			string python = string.IsNullOrWhiteSpace(config.PythonExecutable)
				? FindPythonExecutable() : ResolveExecutable(config.PythonExecutable);
			var start = new ProcessStartInfo {
				FileName = python,
				WorkingDirectory = Path.GetDirectoryName(script),
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
			};
			start.ArgumentList.Add(script);
			start.ArgumentList.Add("--checkpoint");
			start.ArgumentList.Add(checkpoint);
			start.ArgumentList.Add("--host");
			start.ArgumentList.Add("127.0.0.1");
			start.ArgumentList.Add("--port");
			start.ArgumentList.Add(config.Port.ToString());
			serverProcess = new Process { StartInfo = start, EnableRaisingEvents = true };
			serverProcess.OutputDataReceived += (_, args) => LogServerLine(args.Data, false);
			serverProcess.ErrorDataReceived += (_, args) => LogServerLine(args.Data, true);
			serverProcess.Exited += (_, _) => {
				if (Enabled) {
					Volatile.Write(ref currentAction, 0);
					Volatile.Write(ref status, "offline");
				}
			};
			if (!serverProcess.Start())
				throw new InvalidOperationException("Python process did not start");
			serverProcess.BeginOutputReadLine();
			serverProcess.BeginErrorReadLine();
		}

		static void LogServerLine(string line, bool error)
		{
			if (string.IsNullOrWhiteSpace(line))
				return;
			var logger = ModContent.GetInstance<TerrabotStateTracker>().Logger;
			if (error) logger.Warn("AI server: " + line); else logger.Info("AI server: " + line);
		}

		static void StopServer()
		{
			Process process = serverProcess;
			serverProcess = null;
			if (process == null)
				return;
			try {
				if (!process.HasExited)
					process.Kill(entireProcessTree: true);
			}
			catch { }
			process.Dispose();
		}

		static string FindPythonExecutable()
		{
			string venv = Path.Combine(FindRepositoryRoot(), "ml", ".venv");
			foreach (string local in new[] {
				Path.Combine(venv, "Scripts", "python.exe"), // Windows
				Path.Combine(venv, "bin", "python3"),        // macOS and Linux
				Path.Combine(venv, "bin", "python"),
			})
				if (File.Exists(local))
					return local;
			return OperatingSystem.IsWindows() ? "python" : "python3";
		}

		static string ResolveExecutable(string executable)
		{
			executable = Environment.ExpandEnvironmentVariables(executable.Trim());
			return Path.IsPathRooted(executable) || executable.Contains(Path.DirectorySeparatorChar)
				|| executable.Contains(Path.AltDirectorySeparatorChar) ? ExpandPath(executable) : executable;
		}

		static string FindRepositoryRoot()
		{
			string source = Path.Combine(Main.SavePath, "ModSources", "TerrabotStateTracker");
			var candidates = new System.Collections.Generic.List<string>();
			try {
				var info = new DirectoryInfo(source);
				string resolved = info.ResolveLinkTarget(true)?.FullName;
				if (!string.IsNullOrEmpty(resolved)) candidates.Add(resolved);
				candidates.Add(info.FullName);
			}
			catch { }
			candidates.Add(Environment.CurrentDirectory);
			foreach (string candidate in candidates) {
				for (DirectoryInfo directory = new(candidate); directory != null; directory = directory.Parent) {
					if (File.Exists(Path.Combine(directory.FullName, "ml", "ai_server.py")))
						return directory.FullName;
				}
			}
			return Path.Combine(Main.SavePath, "ModSources", "TerrabotStateTracker", "..");
		}

		static string ExpandPath(string path)
		{
			path = Environment.ExpandEnvironmentVariables(path.Trim());
			if (path == "~")
				return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			if (path.StartsWith("~\\") || path.StartsWith("~/"))
				return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
			return Path.GetFullPath(path);
		}

		public static void Shutdown()
		{
			Interlocked.Increment(ref runGeneration);
			Enabled = false;
			AutoCombat.Enabled = previousAutoCombat;
			StopServer();
		}
	}

	public class AiPlaySystem : ModSystem
	{
		public override void Unload() => AiPlay.Shutdown();
	}
}
