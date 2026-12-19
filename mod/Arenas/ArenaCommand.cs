using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>Chat command: /arena build|save|remove|list. Saved arenas appear as teleport buttons in the panel.</summary>
	public class ArenaCommand : ModCommand
	{
		public override CommandType Type => CommandType.Chat;
		public override string Command => "arena";
		public override string Usage => "/arena build <id> [mirror] [nolanterns] | save <name> | remove <name> | list";
		public override string Description => "Manage saved arena spawn points.";

		public override void Action(CommandCaller caller, string input, string[] args)
		{
			string action = args.Length > 0 ? args[0].ToLowerInvariant() : "";
			string name = args.Length > 1 ? args[1] : null;

			switch (action) {
				case "build" when name != null:
					if (!ArenaBuilder.Exists(name))
						throw new UsageException($"No arena \"{name}\" yet. Available: {string.Join(", ", ArenaBuilder.Ids)}");
					if (Main.netMode != NetmodeID.SinglePlayer)
						throw new UsageException("/arena build only works in singleplayer.");
					ArenaBuilder.Build(caller.Player, name, ParseOptions(args.Skip(2)));
					caller.Reply($"Built arena {name.ToUpperInvariant()} around you and saved its spawn.", Color.LightGreen);
					break;
				case "save" when name != null:
					ArenaSystem.Save(caller.Player, name);
					caller.Reply($"Saved arena {name} at your feet.", Color.LightGreen);
					break;
				case "remove" when name != null:
					caller.Reply(ArenaSystem.Remove(name) ? $"Removed arena {name}." : $"No arena named {name}.", Color.Yellow);
					break;
				case "list":
					caller.Reply(ArenaSystem.Arenas.Count == 0
						? "No arenas saved."
						: string.Join(", ", ArenaSystem.Arenas.Select(a => a.Name)), Color.White);
					break;
				default:
					throw new UsageException("Usage: " + Usage);
			}
		}

		/// <summary>"mirror" flips the build left-to-right; "nolanterns" leaves out heart lanterns.</summary>
		static ArenaBuilder.Options ParseOptions(IEnumerable<string> words)
		{
			bool mirror = false, noLanterns = false;
			foreach (string word in words) {
				switch (word.ToLowerInvariant()) {
					case "mirror": mirror = true; break;
					case "nolanterns": noLanterns = true; break;
					default: throw new UsageException($"Unknown option \"{word}\". Options: mirror, nolanterns.");
				}
			}
			return new ArenaBuilder.Options(mirror, noLanterns);
		}
	}
}
