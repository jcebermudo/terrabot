using Terraria;
using Terraria.ModLoader;
using static TerrabotStateTracker.Units;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Finds the movement action (0 to 8, notes/ACTION_SPACE.md) the player takes at each decision tick, and the
	/// boss attack it was taken in: the pair (s_t, a_t) from notes/DATA_PIPELINE.md. Only reads the keys. It does
	/// not press anything, so it is a label for demos and for checking the panel, not a controller.
	/// </summary>
	public class ActionTracker : ModPlayer
	{
		const int DecisionTicks = 3; // 20 Hz

		public static readonly string[] Labels = {
			"Idle", "Left", "Right", "Jump", "Left + Jump", "Right + Jump", "Drop", "Left + Drop", "Right + Drop",
		};

		/// <summary>The last decision: the action and the boss attack that was running when it was taken.</summary>
		public record Decision(int Action, string Attack, float AttackTimer);

		static Decision last;

		// Keys seen since the last decision. A tap shorter than 3 ticks still counts.
		bool left, right, jump, down;

		public override void SetControls()
		{
			left |= Player.controlLeft;
			right |= Player.controlRight;
			jump |= Player.controlJump;
			down |= Player.controlDown;

			if (Main.GameUpdateCount % DecisionTicks != 0)
				return;

			// BossStateTracker last ran at the end of the previous tick, which is the state s_t is captured from.
			NPC target = CombatFeatures.SelectedTarget(Player);
			var boss = target == null ? null : BossStateTracker.Get(target);
			last = new Decision(Snap(left, right, jump, down), boss?.Attack ?? "none", boss?.Timer ?? 0f);
			left = right = jump = down = false;
		}

		/// <summary>The snapping rules in notes/DATA_PIPELINE.md: Left and Right cancel, Jump beats Drop.</summary>
		static int Snap(bool left, bool right, bool jump, bool down)
		{
			int side = left == right ? 0 : left ? 1 : 2; // 0 none (or both), 1 left, 2 right
			int row = jump ? 3 : down ? 6 : 0;           // 0 idle and walk, 3 jump, 6 drop
			return row + side;
		}

		/// <summary>The last decision for the state panel. Not a model input, it is the label that goes with the state.</summary>
		public static Fields Read() => new() {
			{ "action_executed",      last == null ? "n/a" : last.Action + " " + Labels[last.Action] },
			{ "action_source",        "human" },
			{ "attack_during_action", last?.Attack ?? "n/a" },
			{ "attack_timer_then",    last?.AttackTimer ?? 0f }, // seconds since that attack began
		};
	}
}
