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
		public override string Usage => "/arena build <id> | save <name> | remove <name> | list";
		public override string Description => "Manage saved arena spawn points.";

		public override void Action(CommandCaller caller, string input, string[] args)
		{
			string action = args.Length > 0 ? args[0].ToLowerInvariant() : "";
			string name = args.Length > 1 ? args[1] : null;

			switch (action) {
				case "build" when name != null: Build(caller, name); break;
				case "save" when name != null: Save(caller, name); break;
				case "remove" when name != null: Remove(caller, name); break;
				case "list": List(caller); break;
				default: throw new UsageException("Usage: " + Usage);
			}
		}

		static void Build(CommandCaller caller, string id)
		{
			if (!ArenaBuilder.Exists(id))
				throw new UsageException($"No arena \"{id}\" yet. Available: {string.Join(", ", ArenaBuilder.Ids)}");
			if (Main.netMode != NetmodeID.SinglePlayer)
				throw new UsageException("/arena build only works in singleplayer.");

			ArenaBuilder.Build(caller.Player, id);
			caller.Reply($"Built arena {ArenaBuilder.Canonical(id)} around you and saved its spawn.", Color.LightGreen);
		}

		static void Save(CommandCaller caller, string name)
		{
			ArenaSystem.Save(caller.Player, name);
			caller.Reply($"Saved arena {name} at your feet.", Color.LightGreen);
		}

		static void Remove(CommandCaller caller, string name) =>
			caller.Reply(ArenaSystem.Remove(name) ? $"Removed arena {name}." : $"No arena named {name}.", Color.Yellow);

		static void List(CommandCaller caller) =>
			caller.Reply(ArenaSystem.Arenas.Count == 0
				? "No arenas saved."
				: string.Join(", ", ArenaSystem.Arenas.Select(a => a.Name)), Color.White);
	}
}
