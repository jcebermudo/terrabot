using Terraria;
using Terraria.ModLoader;
using static TerrabotStateTracker.Units;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Decodes every boss NPC each tick and times how long its attack_state has lasted. The timer is counted here
	/// because many attacks end on a position check, so no ai[] slot counts their time, and one slot can mean a timer
	/// in one state and something else in the next (notes/BOSS_AI.md).
	/// </summary>
	public class BossStateTracker : ModSystem
	{
		public readonly record struct State(string Phase, string Attack, float Timer);

		// Indexed by NPC slot. Main.npc has 201 slots.
		static readonly (int Type, string Attack, uint Start)[] seen = new (int, string, uint)[256];
		static readonly State?[] states = new State?[256];

		/// <summary>This NPC's phase, attack and seconds in that attack, or null if it is not a boss or boss part.</summary>
		public static State? Get(NPC npc) => states[npc.whoAmI];

		public override void PostUpdateNPCs()
		{
			for (int i = 0; i < Main.npc.Length; i++) {
				NPC npc = Main.npc[i];
				if (!npc.active || BossDecoder.Decode(npc) is not { } decoded) {
					seen[i] = default;
					states[i] = null;
					continue;
				}
				// A new attack, or a new NPC in this slot, restarts the timer.
				if (seen[i].Type != npc.type || seen[i].Attack != decoded.Attack)
					seen[i] = (npc.type, decoded.Attack, Main.GameUpdateCount);
				states[i] = new State(decoded.Phase, decoded.Attack, (Main.GameUpdateCount - seen[i].Start) / Tps);
			}
		}

		public override void ClearWorld()
		{
			System.Array.Clear(seen);
			System.Array.Clear(states);
		}
	}
}
