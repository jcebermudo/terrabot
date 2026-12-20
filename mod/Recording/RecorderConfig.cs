using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.Config;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Recorder settings, edited in Settings > Mod Configuration and saved by tModLoader. Each person sets these on
	/// their own computer.
	/// </summary>
	public class RecorderConfig : ModConfig
	{
		public override ConfigScope Mode => ConfigScope.ClientSide;

		public static RecorderConfig Instance => ModContent.GetInstance<RecorderConfig>();

		/// <summary>Folder that holds one subfolder per boss. Empty means TerrabotRecordings in tModLoader's save folder.</summary>
		[DefaultValue("")]
		public string RecordingPath;

		/// <summary>A short handle used in file names. Not a real name.</summary>
		[DefaultValue("player")]
		public string PlayerId;

		/// <summary>The recording folder, with "~" expanded to the home folder.</summary>
		[JsonIgnore] // worked out from the settings above, not a setting itself
		public string Folder
		{
			get {
				string path = string.IsNullOrWhiteSpace(RecordingPath) ? Path.Combine(Main.SavePath, "TerrabotRecordings") : RecordingPath.Trim();
				if (path.StartsWith("~"))
					path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..];
				return path;
			}
		}

		/// <summary>PlayerId with only lowercase letters, digits and "-", since "_" separates the parts of a file name.</summary>
		[JsonIgnore] // worked out from the settings above, not a setting itself
		public string SafePlayerId
		{
			get {
				string id = string.Concat((PlayerId ?? "").ToLowerInvariant().Where(c => char.IsAsciiLetterOrDigit(c) || c == '-'));
				return id.Length > 0 ? id : "player";
			}
		}

		static string lastFolder; // null until the config first loads, so loading posts no message

		/// <summary>Runs when the config loads and every time it is saved. Says in chat when the path changed.</summary>
		public override void OnChanged()
		{
			string folder = Folder;
			if (lastFolder != null && lastFolder != folder)
				Recorder.OnPathChanged(folder);
			lastFolder = folder;
		}
	}
}
