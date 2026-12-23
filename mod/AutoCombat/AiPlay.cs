using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.Config;
using Terraria.Utilities.FileBrowser;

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
		[DefaultValue(1f)] [Range(0f, 2f)] [Increment(0.1f)] public float Temperature = 1f;
	}

	/// <summary>
	/// Runs the trained movement policy in a Python process (model/ai_server.py). Every decision, the observation goes
	/// to the process's standard input as one JSON line, and the move comes back as one line on its standard output.
	/// One request is in flight at a time, so the pipe never holds more than one observation.
	/// </summary>
	public static class AiPlay
	{
		const int DecisionTicks = 3;
		/// <summary>With no reply for this long (1 s), the player stops moving until one arrives.</summary>
		const ulong StallTicks = 60;
		static readonly JsonSerializerOptions ObservationJson = new() {
			NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
		};

		static Process python;
		static Reply current = Reply.Idle;
		static int requestInFlight;
		static int pythonGone;
		static long sentTick;
		static string status = "off";
		static Task lastWrite = Task.CompletedTask;
		static bool previousAutoCombat;

		public static bool Enabled { get; private set; }

		/// <summary>
		/// The running policy, for episode_meta (notes/TAKEOVER_NOTES.md): the model file's name, the first 16 hex digits
		/// of its SHA-256 (a retrain overwrites the same file name), and Move Randomness. Set when AI play starts.
		/// </summary>
		public static Dictionary<string, object> PolicyInfo { get; private set; } = new();
		/// <summary>A move from the policy and the tick of the observation it answers (-1 for the idle fallback).</summary>
		public sealed record Reply(int Action, long FromTick)
		{
			public static readonly Reply Idle = new(0, -1);
		}

		/// <summary>The latest move. One object, so the action and its tick are always read together.</summary>
		public static Reply Current => Volatile.Read(ref current);
		public static int CurrentAction => Current.Action;
		public static string Status => Volatile.Read(ref status);
		/// <summary>The model is loaded and its last reply was a valid move.</summary>
		public static bool Playing => Status == "playing";

		/// <summary>The model AI play loads: the configured path, or model/checkpoints/behavioral_cloning.pt when blank.</summary>
		public static string CheckpointPath
		{
			get {
				string configured = AiPlayConfig.Instance.CheckpointPath;
				return ExpandPath(string.IsNullOrWhiteSpace(configured)
					? Path.Combine(FindRepositoryRoot(), "model", "checkpoints", "behavioral_cloning.pt") : configured);
			}
		}

		/// <summary>
		/// Opens the system file picker (Finder on a Mac) to choose a .pt model, and saves the choice to Mod Configuration.
		/// A running AI play keeps its model until it is turned off and on again.
		/// </summary>
		public static void PickCheckpoint()
		{
			string picked = FileBrowser.OpenFilePanel("Choose a trained model", new[] { new ExtensionFilter("Trained model", "pt") });
			if (string.IsNullOrEmpty(picked))
				return;
			AiPlayConfig config = AiPlayConfig.Instance;
			config.CheckpointPath = picked;
			config.SaveChanges();
			Main.NewText($"AI play model: {Path.GetFileName(picked)}" + (Enabled ? " (turn AI play off and on to load it)" : ""));
		}

		public static void Toggle()
		{
			if (Enabled) {
				Stop();
				Main.NewText("AI play: OFF");
				return;
			}

			AiPlayConfig config = AiPlayConfig.Instance;
			string script = ExpandPath(string.IsNullOrWhiteSpace(config.ServerScriptPath)
				? Path.Combine(FindRepositoryRoot(), "model", "ai_server.py") : config.ServerScriptPath);
			string checkpoint = CheckpointPath;
			if (!File.Exists(script)) {
				Volatile.Write(ref status, "server script missing");
				Main.NewText($"AI play: inference script not found: {script}");
				return;
			}
			if (!File.Exists(checkpoint)) {
				Volatile.Write(ref status, "model missing");
				Main.NewText($"AI play: trained model not found: {checkpoint}");
				return;
			}

			try {
				StartPython(config, script, checkpoint);
			}
			catch (Exception error) {
				StopPython();
				Volatile.Write(ref status, "launch failed");
				Main.NewText($"AI play couldn't start Python: {error.Message}");
				return;
			}
			PolicyInfo = new() {
				["policy_checkpoint"] = Path.GetFileName(checkpoint),
				["policy_sha256"] = Sha256Prefix(checkpoint),
				["policy_temperature"] = config.Temperature,
			};
			previousAutoCombat = AutoCombat.Enabled;
			AutoCombat.Enabled = true;
			Volatile.Write(ref current, Reply.Idle);
			Volatile.Write(ref requestInFlight, 0);
			Volatile.Write(ref status, "starting");
			Enabled = true;
			Main.NewText("AI play: ON (movement policy starting; combat and healing remain active).");
		}

		/// <summary>
		/// Called from ActionTracker.SetControls before it locks in <see cref="Current"/> on decision ticks. With no reply for
		/// StallTicks, the player stops moving until one arrives (the first reply also waits for the model to load).
		/// </summary>
		public static void Tick(Player player)
		{
			if (Volatile.Read(ref requestInFlight) == 1 && (long)Main.GameUpdateCount - Volatile.Read(ref sentTick) > (long)StallTicks && CurrentAction != 0) {
				Volatile.Write(ref current, Reply.Idle);
				Volatile.Write(ref status, "waiting for Python");
			}
		}

		/// <summary>
		/// Sends s_t to Python on decision ticks. Called from PostUpdateEverything, the same point where the recorder
		/// captures s_t: in SetControls the player's stats (max run speed, wing time, defense, regen) are still being
		/// rebuilt, so the policy would see values it never saw in training.
		/// </summary>
		internal static void Send(Player player)
		{
			Process process = python;
			if (process == null || Volatile.Read(ref pythonGone) == 1 || Main.GameUpdateCount % DecisionTicks != 0
				|| Volatile.Read(ref requestInFlight) == 1)
				return;

			string observation;
			try {
				observation = JsonSerializer.Serialize(Observation.Read(player), ObservationJson);
			}
			catch (Exception error) {
				Volatile.Write(ref current, Reply.Idle);
				if (Volatile.Read(ref status) != "observation error")
					ModContent.GetInstance<TerrabotStateTracker>().Logger.Warn("AI play couldn't read the observation", error);
				Volatile.Write(ref status, "observation error");
				return;
			}
			Volatile.Write(ref requestInFlight, 1);
			Volatile.Write(ref sentTick, (long)Main.GameUpdateCount);
			lastWrite = WriteLine(process, observation);
		}

		/// <summary>Restarts the policy's random choices from a seed, so a fight can be repeated (<see cref="FastCheck"/>).
		/// Waits for the reply in flight first. False if Python isn't answering.</summary>
		internal static bool Reseed(int seed, int limitMs)
		{
			if (!WaitForReply(limitMs) || !lastWrite.Wait(limitMs))
				return false;
			Volatile.Write(ref current, Reply.Idle);
			lastWrite = WriteLine(python, $"{{\"seed\":{seed}}}"); // Python sends no reply to this
			return lastWrite.Wait(limitMs) && Volatile.Read(ref pythonGone) == 0;
		}

		/// <summary>
		/// Blocks until the request in flight is answered. False if Python is gone, answered with an error, or took longer
		/// than the limit. Only for evaluations: in normal play a slow reply must not freeze the game.
		/// </summary>
		internal static bool WaitForReply(int limitMs)
		{
			var clock = Stopwatch.StartNew();
			var spin = new SpinWait();
			while (Volatile.Read(ref requestInFlight) == 1 && Volatile.Read(ref pythonGone) == 0) {
				if (clock.ElapsedMilliseconds > limitMs)
					return false;
				spin.SpinOnce(sleep1Threshold: -1); // never sleep: a sleep lasts longer than the reply takes
			}
			return Playing;
		}

		/// <summary>
		/// Writes off the game thread: a large observation can be bigger than the pipe's buffer, and while Python is
		/// still loading (or if it hangs) a blocking write would freeze the game.
		/// </summary>
		static async Task WriteLine(Process process, string line)
		{
			try {
				await process.StandardInput.WriteLineAsync(line).ConfigureAwait(false); // AutoFlush sends it now
			}
			catch (Exception error) {
				PythonGone(process, () => $"couldn't send to Python: {error.Message}");
			}
		}

		/// <summary>Python exited or its pipe broke: stop sending, stop moving, and log it once.</summary>
		/// <remarks>
		/// Runs on a thread-pool thread, where an exception can end the game. reason is built only after the stale
		/// check: StopPython disposes the process, and reading ExitCode after that throws.
		/// </remarks>
		static void PythonGone(Process process, Func<string> reason)
		{
			if (process != python || Interlocked.Exchange(ref pythonGone, 1) == 1)
				return;
			Volatile.Write(ref current, Reply.Idle);
			Volatile.Write(ref status, "Python exited, see log");
			string why;
			try { why = reason(); } catch { why = "Python exited"; }
			ModContent.GetInstance<TerrabotStateTracker>().Logger.Warn($"AI play: {why}. Toggle AI play to restart it.");
		}

		/// <summary>One reply line from Python. Runs on a thread-pool thread.</summary>
		static void OnReply(Process process, string line)
		{
			if (line == null || process != python || Volatile.Read(ref pythonGone) == 1)
				return; // end of output, a late line from a stopped process, or one that came after Python exited
			try {
				using JsonDocument document = JsonDocument.Parse(line);
				JsonElement root = document.RootElement;
				if (!root.TryGetProperty("action", out JsonElement actionJson)
					|| !actionJson.TryGetInt32(out int action) || action < 0 || action > 8)
					throw new InvalidDataException(root.TryGetProperty("error", out JsonElement errorJson)
						? errorJson.GetString() : "invalid action");
				Volatile.Write(ref current, new Reply(action, Volatile.Read(ref sentTick))); // one request in flight, so this answers it
				Volatile.Write(ref status, "playing");
				if (Volatile.Read(ref pythonGone) == 1) { // Python exited while this reply was being handled
					Volatile.Write(ref current, Reply.Idle);
					Volatile.Write(ref status, "Python exited, see log");
				}
			}
			catch (Exception error) {
				Volatile.Write(ref current, Reply.Idle); // Idle: don't keep holding the last move after a bad reply
				if (Volatile.Read(ref status) != "policy error") // log the first bad reply of a run, not 20 a second
					ModContent.GetInstance<TerrabotStateTracker>().Logger.Warn($"AI play: bad reply from Python ({error.Message}): {line}");
				Volatile.Write(ref status, "policy error");
			}
			finally {
				Volatile.Write(ref requestInFlight, 0);
			}
		}

		static void StartPython(AiPlayConfig config, string script, string checkpoint)
		{
			StopPython();
			string executable = string.IsNullOrWhiteSpace(config.PythonExecutable)
				? FindPythonExecutable() : ResolveExecutable(config.PythonExecutable);
			var start = new ProcessStartInfo {
				FileName = executable,
				WorkingDirectory = Path.GetDirectoryName(script),
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				StandardInputEncoding = new UTF8Encoding(false),
			};
			// tModLoader is an Intel app, so on Apple Silicon it runs under Rosetta and anything it starts runs as
			// Intel too. PyTorch installed on that Mac is usually arm64-only, so start Python through `arch`, which
			// tries arm64 first and falls back to x86_64 for a Python that is Intel-only.
			if (OperatingSystem.IsMacOS() && IsAppleSilicon()) {
				start.FileName = "/usr/bin/arch";
				start.ArgumentList.Add("-arm64");
				start.ArgumentList.Add("-x86_64");
				start.ArgumentList.Add(executable);
			}
			start.ArgumentList.Add(script);
			start.ArgumentList.Add("--checkpoint");
			start.ArgumentList.Add(checkpoint);
			start.ArgumentList.Add("--temperature");
			start.ArgumentList.Add(config.Temperature.ToString(System.Globalization.CultureInfo.InvariantCulture));
			var process = new Process { StartInfo = start, EnableRaisingEvents = true };
			process.OutputDataReceived += (_, args) => OnReply(process, args.Data);
			process.ErrorDataReceived += (_, args) => {
				if (!string.IsNullOrWhiteSpace(args.Data))
					ModContent.GetInstance<TerrabotStateTracker>().Logger.Info("AI python: " + args.Data);
			};
			process.Exited += (_, _) => PythonGone(process, () => $"Python exited with code {process.ExitCode}");
			Volatile.Write(ref pythonGone, 0);
			python = process; // before Start, so an exit during startup is still noticed
			if (!process.Start())
				throw new InvalidOperationException("Python process did not start");
			process.StandardInput.AutoFlush = true;
			process.BeginOutputReadLine();
			process.BeginErrorReadLine();
		}

		/// <summary>True on an Apple Silicon Mac, even when this process runs under Rosetta.</summary>
		static bool IsAppleSilicon()
		{
			try {
				using Process sysctl = Process.Start(new ProcessStartInfo("/usr/sbin/sysctl", "-n hw.optional.arm64") {
					UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
				});
				string answer = sysctl.StandardOutput.ReadToEnd();
				sysctl.WaitForExit();
				return answer.Trim() == "1"; // the key doesn't exist on Intel Macs
			}
			catch {
				return false;
			}
		}

		static void StopPython()
		{
			Process process = python;
			python = null;
			if (process == null)
				return;
			try {
				if (!process.HasExited)
					process.Kill(entireProcessTree: true);
			}
			catch { }
			process.Dispose();
		}

		static void Stop()
		{
			Enabled = false;
			AutoCombat.Enabled = previousAutoCombat;
			StopPython();
			Volatile.Write(ref current, Reply.Idle);
			Volatile.Write(ref status, "off");
		}

		static string Sha256Prefix(string path)
		{
			try {
				using FileStream stream = File.OpenRead(path);
				return Convert.ToHexString(SHA256.HashData(stream))[..16].ToLowerInvariant();
			}
			catch (Exception) {
				return "unknown"; // Python already loaded it; a failed hash only loses the fingerprint
			}
		}

		static string FindPythonExecutable()
		{
			string venv = Path.Combine(FindRepositoryRoot(), "model", ".venv");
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

		internal static string FindRepositoryRoot()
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
					if (File.Exists(Path.Combine(directory.FullName, "model", "ai_server.py")))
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
			if (Enabled || python != null)
				Stop();
		}
	}

	public class AiPlaySystem : ModSystem
	{
		public override void PostUpdateEverything()
		{
			if (AiPlay.Enabled && !Main.dedServ)
				AiPlay.Send(Main.LocalPlayer);
		}

		public override void Unload() => AiPlay.Shutdown();
	}
}
