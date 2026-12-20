using System.Collections.Generic;
using Terraria;
using static TerrabotStateTracker.Units;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Player values kept for debugging and later experiments. The model does not get them.
	/// Spec: "Names, order and units" in notes/OBSERVATION_SPACE.md. Entity debug fields are in <see cref="EntityFeatures"/>.
	/// </summary>
	public static class DebugFeatures
	{
		public static Fields Read(Player p) => new() {
			{ "abs_x",          p.Center.X / TileSize },       // tiles from the world's left edge
			{ "abs_y",          p.Center.Y / TileSize },       // tiles from the world's top edge
			{ "knockback",      CombatFeatures.Knockback(p) }, // weapon plus ammo knockback
			{ "raw_buff_ids",   ActiveBuffs(p).ids },          // BuffID of each active buff
			{ "raw_buff_times", ActiveBuffs(p).times },        // ticks left on each, same order
		};

		static (int[] ids, int[] times) ActiveBuffs(Player p)
		{
			var ids = new List<int>();
			var times = new List<int>();
			for (int i = 0; i < p.buffType.Length; i++)
				if (p.buffType[i] > 0 && p.buffTime[i] > 0) {
					ids.Add(p.buffType[i]);
					times.Add(p.buffTime[i]);
				}
			return (ids.ToArray(), times.ToArray());
		}
	}
}
