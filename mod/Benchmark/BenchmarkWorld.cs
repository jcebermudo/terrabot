using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using Terraria.WorldBuilding;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Builds the five benchmark arenas when a new world is generated, checks them, and saves the layout with the world.
	///
	/// This only runs when the environment variable TERRABOT_OUT_DIR is set (scripts/generate_benchmark_world.py
	/// sets it). Normal worlds you create with the mod enabled are left alone.
	/// </summary>
	public class BenchmarkWorld : ModSystem
	{
		const int SchemaVersion = 1;
		const string OutDirVariable = "TERRABOT_OUT_DIR";

		/// <summary>The arenas of the current world. Filled by world generation or loaded from the .twld.</summary>
		public static readonly List<ArenaRecord> Arenas = new();

		static string OutDir => Environment.GetEnvironmentVariable(OutDirVariable);
		static bool Active => !string.IsNullOrEmpty(OutDir);

		/// <summary>Set by the runner on the reload boot: re-check the saved world once the first tick has run.</summary>
		static bool reverifyPending;

		static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

		public override void ClearWorld() => Arenas.Clear();

		/// <summary>Corruption only: 0 = Corruption, 1 = Crimson, -1 = random.</summary>
		public override void PreWorldGen()
		{
			if (Active)
				WorldGen.WorldGenParam_Evil = 0;
		}

		public override void PostWorldGen()
		{
			if (!Active)
				return;

			Directory.CreateDirectory(OutDir);
			try {
				Arenas.Clear();
				Arenas.AddRange(BenchmarkArenas.BuildAll());

				// Add them to the panel's teleport list too (Arena.Y is the floor row, one below the feet).
				foreach (ArenaRecord r in Arenas)
					ArenaSystem.Add(r.Label, r.Spawn.X, r.Spawn.Y + 1);

				ArenaRecord a = Arenas.First(r => r.Id == "A");
				Main.spawnTileX = a.Spawn.X;
				Main.spawnTileY = a.Spawn.Y + 1; // the spawn tile is the floor you stand on

				var verifier = new BenchmarkVerifier(Arenas);
				verifier.Run();
				WriteOutputs(verifier);
				Log(verifier.Passed ? "VERIFY PASSED" : "VERIFY FAILED: " + string.Join("; ", verifier.Checks.Where(c => !c.Passed).Select(c => $"{c.Arena}: {c.Name} ({c.Detail})")));
			}
			catch (Exception e) {
				File.WriteAllText(Path.Combine(OutDir, "world_verify.json"), JsonSerializer.Serialize(new { passed = false, error = e.ToString() }, Pretty));
				Log("BUILD FAILED: " + e);
			}
		}

		// ---- Reload check -------------------------------------------------------------------

		public override void OnWorldLoad() =>
			reverifyPending = Active && Environment.GetEnvironmentVariable("TERRABOT_REVERIFY") == "1";

		/// <summary>
		/// On the reload boot, runs the same audit on the world as loaded from disk. It runs when the world is saved
		/// on exit: a server with nobody connected never ticks, and by then loading (including liquid settling) is done.
		/// </summary>
		static void ReverifyLoadedWorld()
		{
			reverifyPending = false;
			Directory.CreateDirectory(OutDir);
			if (Arenas.Count != 5) {
				File.WriteAllText(Path.Combine(OutDir, "world_verify.json"), JsonSerializer.Serialize(new { passed = false, error = $"{Arenas.Count} arenas in the loaded world, expected 5" }, Pretty));
				Log("RELOAD VERIFY FAILED: arena data missing from the .twld");
				return;
			}
			var verifier = new BenchmarkVerifier(Arenas);
			verifier.Run();
			WriteOutputs(verifier);
			Log(verifier.Passed ? "RELOAD VERIFY PASSED" : "RELOAD VERIFY FAILED: " + string.Join("; ", verifier.Checks.Where(c => !c.Passed).Select(c => $"{c.Arena}: {c.Name} ({c.Detail})")));
		}

		// ---- Output files -------------------------------------------------------------------

		static void WriteOutputs(BenchmarkVerifier verifier)
		{
			File.WriteAllText(Path.Combine(OutDir, "arenas_manifest.json"), JsonSerializer.Serialize(new {
				schema_version = SchemaVersion,
				world_seed = Main.ActiveWorldFileData.SeedText,
				world_width = Main.maxTilesX,
				world_height = Main.maxTilesY,
				arenas = Arenas.Select(r => r.ToManifest()).ToList(),
			}, Pretty));

			File.WriteAllText(Path.Combine(OutDir, "world_verify.json"), JsonSerializer.Serialize(new {
				passed = verifier.Passed,
				schema_version = SchemaVersion,
				checks_total = verifier.Checks.Count,
				checks_failed = verifier.Checks.Count(c => !c.Passed),
				notes = BenchmarkArenas.Notes,
				metrics = verifier.Metrics,
				checks = verifier.Checks.Select(c => new { arena = c.Arena, name = c.Name, passed = c.Passed, detail = c.Detail }),
			}, Pretty));

			string artifacts = Path.Combine(OutDir, "artifacts");
			Directory.CreateDirectory(artifacts);
			foreach (ArenaRecord r in Arenas)
				ArenaAscii.Write(Path.Combine(artifacts, $"arena_{r.Id}.txt"), r);
		}

		static void Log(string message) => Console.WriteLine("[Terrabot] " + message);

		// ---- Saved with the world ----------------------------------------------------------

		public override void SaveWorldData(TagCompound tag)
		{
			if (reverifyPending)
				ReverifyLoadedWorld();
			tag["schema_version"] = SchemaVersion;
			tag["world_seed"] = Main.ActiveWorldFileData?.SeedText ?? "";
			tag["world_width"] = Main.maxTilesX;
			tag["world_height"] = Main.maxTilesY;
			tag["arenas"] = Arenas.Select(r => r.ToTag()).ToList();
		}

		public override void LoadWorldData(TagCompound tag)
		{
			foreach (TagCompound t in tag.GetList<TagCompound>("arenas"))
				Arenas.Add(ArenaRecord.FromTag(t));
		}
	}
}
