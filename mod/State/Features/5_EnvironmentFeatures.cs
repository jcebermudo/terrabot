using System.Collections.Generic;
using Terraria;
using static TerrabotStateTracker.Units;

namespace TerrabotStateTracker
{
	/// <summary>Environment context. Spec: "Environment context" in notes/OBSERVATION_SPACE.md.</summary>
	public static class EnvironmentFeatures
	{
		public static Fields Read(Player p) => new() {
			{ "active_biome_flags",           ActiveBiomes(p) },       // the Zone* flags that are on, in the spec's order
			{ "world_depth_layer",            DepthLayer(p) },         // space, surface, underground, cavern or underworld
			{ "is_daytime",                   Main.dayTime },
			{ "time_to_day_night_transition", SecondsToTransition() }, // seconds until sunrise or sunset
		};

		// ---- Helpers ----------------------------------------------------------------------------------------------

		static string[] ActiveBiomes(Player p)
		{
			var biomes = new List<string>();
			if (p.ZoneCorrupt) biomes.Add("ZoneCorrupt");
			if (p.ZoneJungle) biomes.Add("ZoneJungle");
			if (p.ZoneLihzhardTemple) biomes.Add("ZoneLihzhardTemple");
			if (p.ZoneUnderworldHeight) biomes.Add("ZoneUnderworldHeight");
			if (p.ZoneOverworldHeight) biomes.Add("ZoneOverworldHeight");
			return biomes.ToArray();
		}

		static string DepthLayer(Player p) =>
			p.ZoneSkyHeight ? "space"
			: p.ZoneOverworldHeight ? "surface"
			: p.ZoneDirtLayerHeight ? "underground"
			: p.ZoneRockLayerHeight ? "cavern"
			: "underworld";

		/// <summary>Day is 54,000 ticks and night 32,400. Main.time counts up from 0 in each.</summary>
		static float SecondsToTransition() =>
			(float)(((Main.dayTime ? Main.dayLength : Main.nightLength) - Main.time) / Tps);
	}
}
