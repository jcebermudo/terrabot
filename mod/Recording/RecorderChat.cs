using Microsoft.Xna.Framework;
using Terraria;

namespace TerrabotStateTracker
{
	/// <summary>The recorder's chat messages: green when something worked, orange for a warning, red when it refused or failed.</summary>
	public static class RecorderChat
	{
		public static void Ok(string text) => Main.NewText(text, Color.LightGreen);
		public static void Warn(string text) => Main.NewText(text, Color.Orange);
		public static void Error(string text) => Main.NewText(text, new Color(255, 90, 90));
	}
}
