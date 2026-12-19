using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	/// <summary>Chat command: /arena save|remove|list. Saved arenas appear as teleport buttons in the panel.</summary>
	public class ArenaCommand : ModCommand
	{
		public override CommandType Type => CommandType.Chat;
		public override string Command => "arena";
		public override string Usage => "/arena save <name> | remove <name> | list";
		public override string Description => "Manage saved arena spawn points.";

		public override void Action(CommandCaller caller, string input, string[] args)
		{
			string action = args.Length > 0 ? args[0].ToLowerInvariant() : "";
			string name = args.Length > 1 ? args[1] : null;

			switch (action) {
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
	}
}
