using System.Collections.Generic;

namespace TerrabotStateTracker
{
	/// <summary>
	/// One section of features: names and values in a fixed order. Names are the feature names from
	/// notes/OBSERVATION_SPACE.md; values are raw game units, never normalized.
	/// </summary>
	public sealed class Fields : List<(string Key, object Value)>
	{
		public void Add(string key, object value) => Add((key, value));
	}

	/// <summary>Unit conversions used by every feature file.</summary>
	public static class Units
	{
		/// <summary>Pixels per tile. Divide pixels by this to get tiles, and pixels/tick to get tiles/tick.</summary>
		public const float TileSize = 16f;

		/// <summary>Game ticks per second. Divide ticks by this to get seconds.</summary>
		public const float Tps = 60f;
	}
}
