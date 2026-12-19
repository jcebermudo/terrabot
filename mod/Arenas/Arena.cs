namespace TerrabotStateTracker
{
	/// <summary>A saved arena: a name and the tile you stand on when you spawn there.</summary>
	public class Arena
	{
		public string Name;
		public int X; // tile column
		public int Y; // tile row you stand on (the floor); y grows downward like the game
	}
}
