using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TerrabotStateTracker
{
	/// <summary>
	/// One recording on disk: a gzipped file with one JSON object per line (notes/DATA_PIPELINE.md, "Saving each
	/// recording"). It is named .partial until <see cref="Finish"/> renames it, so a leftover .partial file means the
	/// fight did not end cleanly.
	/// </summary>
	public sealed class EpisodeFile : IDisposable
	{
		// NaN and infinity are written as strings instead of crashing the game. The dataset checks catch them later.
		internal static readonly JsonSerializerOptions Json = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

		readonly string finalPath;
		readonly string partialPath;
		StreamWriter writer;

		public string RelativeName { get; }

		public EpisodeFile(string folder, string boss, string episodeId)
		{
			string bossFolder = Path.Combine(folder, boss);
			Directory.CreateDirectory(bossFolder);
			finalPath = Path.Combine(bossFolder, episodeId + ".jsonl.gz");
			partialPath = finalPath + ".partial";
			RelativeName = Path.Combine(boss, episodeId + ".jsonl.gz");
			var gzip = new GZipStream(new FileStream(partialPath, FileMode.CreateNew), CompressionLevel.Fastest);
			writer = new StreamWriter(gzip, new UTF8Encoding(false));
		}

		public void WriteLine(object line) => writer.WriteLine(JsonSerializer.Serialize(line, Json));

		/// <summary>Pushes buffered lines to disk, so a crash loses at most the last few seconds.</summary>
		public void Flush() => writer.Flush();

		/// <summary>Closes the file and gives it its final name.</summary>
		public void Finish()
		{
			// Closed here, not through Dispose, so an error writing the gzip's last block is not hidden: the file then
			// keeps its .partial name.
			StreamWriter closing = writer;
			writer = null;
			closing.Dispose();
			File.Move(partialPath, finalPath);
		}

		/// <summary>Closes and removes the file, for a recording with no steps.</summary>
		public void Delete()
		{
			Dispose();
			File.Delete(partialPath);
		}

		/// <summary>
		/// Closes the file. Never throws: after a failed write, closing flushes the same broken stream and would throw
		/// again inside the error handler. The .partial file stays on disk either way.
		/// </summary>
		public void Dispose()
		{
			StreamWriter closing = writer;
			writer = null;
			try {
				closing?.Dispose(); // also closes the gzip and file streams
			}
			catch {
				// Nothing more can be saved, and the error that caused this was already reported.
			}
		}

		/// <summary>Null if the folder can be created and written to, otherwise the reason it can't.</summary>
		public static string CheckWritable(string folder)
		{
			try {
				Directory.CreateDirectory(folder);
				string probe = Path.Combine(folder, ".write-test");
				File.WriteAllText(probe, "");
				File.Delete(probe);
				return null;
			}
			catch (Exception e) {
				return e.Message;
			}
		}
	}
}
