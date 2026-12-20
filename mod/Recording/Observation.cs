using System.Collections.Generic;
using System.Linq;
using Terraria;

namespace TerrabotStateTracker
{
	/// <summary>
	/// The observation s_t of one step, grouped like the "step" example in notes/DATA_PIPELINE.md. It calls the same
	/// feature readers as the state panel, so the panel and the recording show the same values. Unlike the panel, it
	/// keeps every entity.
	/// </summary>
	public static class Observation
	{
		public static Dictionary<string, object> Read(Player p)
		{
			NPC target = CombatFeatures.SelectedTarget(p);
			Fields debug = DebugFeatures.Read(p);

			return new() {
				["player"] = Join(MovementFeatures.Read(p), SurvivabilityFeatures.Read(p),
					Only(debug, "abs_x", "abs_y", "raw_buff_ids", "raw_buff_times")),
				["combat"] = Join(CombatFeatures.Read(p, target), Only(debug, "knockback")),
				["encounter"] = Join(EncounterFeatures.Read()),
				["environment"] = Join(EnvironmentFeatures.Read(p)),
				["entities"] = EntityFeatures.Read(p, target).Select(e => Join(e)).ToList(),
				["terrain_33x33"] = string.Concat(TerrainFeatures.Read(p).Select(tile => (char)('0' + tile))), // 1,089 digits, row by row
			};
		}

		/// <summary>One JSON object from one or more sections, keys in order.</summary>
		static Dictionary<string, object> Join(params Fields[] sections)
		{
			var result = new Dictionary<string, object>();
			foreach (Fields section in sections)
				foreach ((string key, object value) in section)
					result[key] = value;
			return result;
		}

		static Fields Only(Fields fields, params string[] keys)
		{
			var picked = new Fields();
			foreach ((string key, object value) in fields)
				if (keys.Contains(key))
					picked.Add(key, value);
			return picked;
		}
	}
}
