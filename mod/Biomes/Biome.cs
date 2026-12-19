using Terraria.ID;

namespace TerrabotStateTracker
{
	/// <summary>Which part of the world a biome can be found in.</summary>
	public enum WorldLayer { Any, Surface, Underworld }

	/// <summary>
	/// A place to teleport to. A spot counts as this biome when the tile you would stand on is one of
	/// <see cref="Floors"/> (any solid floor when empty) and it lies in <see cref="Layer"/>.
	/// </summary>
	public record Biome(string Name, int[] Floors, WorldLayer Layer = WorldLayer.Any)
	{
		public static readonly Biome[] All = {
			new("Forest", new[] { (int)TileID.Grass }, WorldLayer.Surface),
			new("Snow", new[] { (int)TileID.SnowBlock, TileID.IceBlock }),
			new("Desert", new[] { (int)TileID.Sand, TileID.HardenedSand, TileID.Sandstone }),
			new("Jungle", new[] { (int)TileID.JungleGrass }),
			new("Jungle Temple", new[] { (int)TileID.LihzahrdBrick }),
			new("Corruption", new[] { (int)TileID.Ebonstone, TileID.CorruptGrass, TileID.Ebonsand }),
			new("Crimson", new[] { (int)TileID.Crimstone, TileID.CrimsonGrass, TileID.Crimsand }),
			new("Hallow", new[] { (int)TileID.Pearlstone, TileID.HallowedGrass, TileID.Pearlsand }),
			new("Mushroom", new[] { (int)TileID.MushroomGrass }),
			new("Dungeon", new[] { (int)TileID.BlueDungeonBrick, TileID.GreenDungeonBrick, TileID.PinkDungeonBrick }),
			new("Underworld", new int[0], WorldLayer.Underworld),
		};
	}
}
