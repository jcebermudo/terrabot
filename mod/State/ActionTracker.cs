using Terraria;
using Terraria.ModLoader;
using static TerrabotStateTracker.Units;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Finds the movement action (0 to 8, notes/ACTION_SPACE.md) the player takes at each decision tick, and the
	/// boss attack it was taken in: the pair (s_t, a_t) from notes/DATA_PIPELINE.md.
	///
	/// While a fight is being recorded, it also presses that action for the 3 ticks it covers, in place of the raw
	/// keys, as the snapping rules in notes/DATA_PIPELINE.md require. Otherwise raw key presses from before s_t was
	/// captured would already show in s_t, and the recorded action would not be what the game did. The cost is up to
	/// 2 ticks of input delay while recording. When not recording, it only reads the keys.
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

		readonly Key left = new(), right = new(), jump = new(), down = new();

		// A Jump press that was moved to the next decision, so the game first sees Jump released (see Decide).
		bool jumpQueued;

		public override void SetControls()
		{
			// The raw keys, read before anything below overwrites them.
			left.Read(Player.controlLeft);
			right.Read(Player.controlRight);
			jump.Read(Player.controlJump);
			down.Read(Player.controlDown);

			if (Main.GameUpdateCount % DecisionTicks == 0)
				Decide();

			// Ticks N, N+1 and N+2 all execute the action decided at N, so it is exactly what the step records.
			if (Recorder.Recording && last != null)
				Press(last.Action);
		}

		void Decide()
		{
			// BossStateTracker last ran at the end of the previous update, which is when s_t was captured.
			NPC target = CombatFeatures.SelectedTarget(Player);
			var boss = target == null ? null : BossStateTracker.Get(target);
			(bool jumpCounts, bool jumpPressed) = jump.Take();
			bool wantJump = jumpCounts || jumpQueued;
			jumpQueued = false;

			// Jump pressed again while the last action still holds it: the game fires a double jump only after it
			// sees Jump released, so release now and press on the next decision. Costs 3 ticks on the second jump.
			bool lastHeldJump = last != null && last.Action is 3 or 4 or 5;
			if (jumpPressed && lastHeldJump) {
				wantJump = false;
				jumpQueued = true;
			}

			int action = Snap(left.Take().Counts, right.Take().Counts, wantJump, down.Take().Counts);
			last = new Decision(action, boss?.Attack ?? "none", boss?.Timer ?? 0f);
			Recorder.OnDecision(action); // writes the step (s_t, a_t) when a fight is being recorded
		}

		/// <summary>
		/// One key between decisions. It counts for a decision if it is held on the decision tick, or was newly pressed
		/// since the last one (notes/DATA_PIPELINE.md), so a tap shorter than 3 ticks is not lost.
		/// </summary>
		sealed class Key
		{
			bool isDown, pressed;

			public void Read(bool down)
			{
				if (down && !isDown)
					pressed = true;
				isDown = down;
			}

			/// <summary>Whether the key counts for this decision, and whether it was newly pressed. Starts a new window.</summary>
			public (bool Counts, bool Pressed) Take()
			{
				var result = (isDown || pressed, pressed);
				pressed = false;
				return result;
			}
		}

		/// <summary>Sets the four movement controls to one action from the table in notes/ACTION_SPACE.md.</summary>
		void Press(int action)
		{
			Player.controlLeft = action is 1 or 4 or 7;
			Player.controlRight = action is 2 or 5 or 8;
			Player.controlJump = action is 3 or 4 or 5;
			Player.controlDown = action is 6 or 7 or 8;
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
