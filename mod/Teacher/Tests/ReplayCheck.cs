using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using static TerrabotStateTracker.HeadlessJobs;

namespace TerrabotStateTracker
{
	/// <summary>Is a saved fight what really happened? generate.py runs this at the end, for the last fight of each batch.</summary>
	static class ReplayCheck
	{
		/// <summary>Plays a saved fight again with the same moves and dice, but without the teacher or a student. Every saved number
		/// must be what the game has at that moment, or the teacher's thinking has changed the fight or what is saved of it.</summary>
		internal static void Replay(BossLoadouts.Preset preset, int seed, string path)
		{
			using var file = new StreamReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
			uint start = StartFight(preset, new Random(seed));
			int moments = 0, hits = 0, damage = 0;
			string outcome = null, name = Path.GetFileName(path);
			while (file.ReadLine() is { } line) {
				JsonElement saved = JsonDocument.Parse(line).RootElement;
				if (saved.TryGetProperty("observation", out JsonElement observation)) {
					string now = JsonSerializer.Serialize(Observation.Read(player), EpisodeFile.Json);
					if (now != observation.GetRawText())
						throw new Exception($"{name}, moment {moments}: {Difference("", observation, JsonDocument.Parse(now).RootElement)}");
					moments++;
					foreach (JsonElement move in saved.GetProperty("moves").EnumerateArray())
						outcome = Play(move.GetInt32(), start, Recorder.BossId(preset), ref hits, ref damage);
				}
				else if (saved.TryGetProperty("outcome", out JsonElement end) && (end.GetString() != (outcome ?? "timeout") || saved.GetProperty("hits").GetInt32() != hits))
					throw new Exception($"{name} ended with {end.GetString()} and {saved.GetProperty("hits")} hits, but now with {outcome ?? "timeout"} and {hits}");
			}
			Say($"replay: {name}, all {moments} moments are the same, {outcome ?? "timeout"}");
		}

		/// <summary>The first value that isn't the same.</summary>
		static string Difference(string path, JsonElement saved, JsonElement now)
		{
			if (saved.ValueKind == JsonValueKind.Object && now.ValueKind == JsonValueKind.Object)
				return saved.EnumerateObject().Zip(now.EnumerateObject()).Where(p => p.First.Value.GetRawText() != p.Second.Value.GetRawText())
					.Select(p => Difference($"{path}.{p.First.Name}", p.First.Value, p.Second.Value)).FirstOrDefault() ?? path;
			if (saved.ValueKind == JsonValueKind.Array && now.ValueKind == JsonValueKind.Array && saved.GetArrayLength() == now.GetArrayLength())
				return Enumerable.Range(0, saved.GetArrayLength()).Where(i => saved[i].GetRawText() != now[i].GetRawText())
					.Select(i => Difference($"{path}[{i}]", saved[i], now[i])).FirstOrDefault() ?? path;
			return $"{path[1..]} is saved as {saved.GetRawText()}, but in the game it is {now.GetRawText()}";
		}
	}
}
