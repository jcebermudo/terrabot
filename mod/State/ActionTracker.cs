using Terraria;
using Terraria.ModLoader;
using static TerrabotStateTracker.MoveActions;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Picks the movement action a_t (notes/ACTION_SPACE.md) from the player's keys at each decision tick, and notes
	/// the boss attack it was taken in.
	///
	/// While a fight is being recorded, it also presses that action for the 3 ticks it covers, in place of the raw
	/// keys, as the snapping rules in notes/DATA_PIPELINE.md require. Otherwise key presses from before s_t was
	/// captured would already show in s_t, and the recorded action would not be what the game did. The cost is up to
	/// 2 ticks of input delay while recording. When not recording, it only reads the keys.
	///
	/// With AI play on, the trained policy picks the action instead (<see cref="AiPlay"/>). It is locked in on the
	/// decision tick and pressed for the 3 ticks, whether or not a fight is being recorded.
	///
	/// Takeover (Phase 2, notes/TAKEOVER_NOTES.md): with AI play on, a decision where any movement key counts goes to
	/// the human and is recorded as "human", with the policy's move alongside as agent_action. The next decision with
	/// no movement key goes back to the policy. There is no grace period, so every "human" step is a move the human
	/// actually pressed, never a pause while letting go.
	/// </summary>
	public class ActionTracker : ModPlayer
	{
		/// <summary>The last decision: the action, who chose it, and the boss attack that was running when it was taken.</summary>
		public record Decision(int Action, string Source, string Attack, float AttackTimer);

		static Decision last;
		internal static int LastAction => last?.Action ?? 0;

		/// <summary>AI play is on and the human took over the last decision.</summary>
		public static bool HumanInControl => AiPlay.Enabled && last?.Source == "human";

		readonly Key left = new(), right = new(), jump = new(), down = new();

		/// <summary>A Jump press moved to the next decision, so the game sees Jump released first. See JumpCounts.</summary>
		bool jumpQueued;

		public override void SetControls()
		{
			if (Headless.Move >= 0) { // a fight without a window
				Press(Headless.Move);
				return;
			}
			// The raw keys, read before Press below can overwrite them.
			left.Read(Player.controlLeft);
			right.Read(Player.controlRight);
			jump.Read(Player.controlJump);
			down.Read(Player.controlDown);

			if (AiPlay.Enabled) {
				AiPlay.Tick(Player);
				// Like the human path: lock in a move on the decision tick and press it for all three ticks, so the step
				// records exactly what the game ran. A policy reply arriving mid-step waits for the next decision.
				if (Main.GameUpdateCount % DecisionTicks == 0) {
					Evaluation.AwaitMove(); // only does something during an evaluation
					DecideWithPolicy(AiPlay.Current);
				}
				Press(last?.Action ?? 0);
				return;
			}

			if (Main.GameUpdateCount % DecisionTicks == 0)
				Decide();

			// Ticks N, N+1 and N+2 all execute the action decided at N, so it is exactly what the step records.
			if (Recorder.Recording && last != null)
				Press(last.Action);
		}

		void Decide()
		{
			int action = FromKeys(left.Take().Counts, right.Take().Counts, JumpCounts(), down.Take().Counts);
			Record(action, "human");
		}

		/// <summary>
		/// The human's keys if any counts this decision (a takeover), else the policy's move. A Jump held back for a
		/// double jump (jumpQueued) also counts as a key: the human is pressing it.
		/// </summary>
		void DecideWithPolicy(AiPlay.Reply reply)
		{
			bool l = left.Take().Counts, r = right.Take().Counts, d = down.Take().Counts, j = JumpCounts();
			if (l || r || d || j || jumpQueued)
				Record(FromKeys(l, r, j, d), "human", agentAction: reply.FromTick >= 0 ? reply.Action : -1);
			else
				Record(reply.Action, "agent", reply.FromTick);
		}

		/// <summary>Keeps the decision for the panel and writes the step (s_t, a_t) when a fight is being recorded.</summary>
		/// <param name="fromTick">For the agent: the tick of the observation its move answers (usually an earlier
		/// decision than this step's, since the reply arrives after the step starts). -1 when there is none.</param>
		/// <param name="agentAction">For a takeover step: the move the policy wanted. -1 when there is none.</param>
		void Record(int action, string source, long fromTick = -1, int agentAction = -1)
		{
			// BossStateTracker last ran at the end of the previous update, which is when s_t was captured.
			NPC target = CombatFeatures.SelectedTarget(Player);
			var boss = target == null ? null : BossStateTracker.Get(target);
			last = new Decision(action, source, boss?.Attack ?? "none", boss?.Timer ?? 0f);

			Recorder.OnDecision(action, source, fromTick, agentAction);
		}

		/// <summary>
		/// Jump counts like any other key, with one exception. If it is pressed again while the last action still holds
		/// it (a fast double jump), this decision releases Jump and the next one presses it. The game fires a double
		/// jump only after it sees Jump released, so without this the second jump would never happen. It costs 3 ticks.
		/// </summary>
		bool JumpCounts()
		{
			(bool counts, bool newPress) = jump.Take();
			bool queued = jumpQueued;
			jumpQueued = false;

			bool lastHeldJump = last != null && HasJump(last.Action);
			if (newPress && lastHeldJump) {
				jumpQueued = true;
				return false;
			}
			return counts || queued;
		}

		void Press(int action)
		{
			Player.controlLeft = HasLeft(action);
			Player.controlRight = HasRight(action);
			Player.controlJump = HasJump(action);
			Player.controlDown = HasDown(action);
		}

		/// <summary>
		/// One key between two decisions. It counts for a decision if it is held on the decision tick, or was newly
		/// pressed since the last one (notes/DATA_PIPELINE.md), so a tap shorter than 3 ticks is not lost.
		/// </summary>
		sealed class Key
		{
			bool isDown, newPress;

			public void Read(bool down)
			{
				if (down && !isDown)
					newPress = true;
				isDown = down;
			}

			/// <summary>Whether the key counts for this decision, and whether it was newly pressed. Starts the next window.</summary>
			public (bool Counts, bool NewPress) Take()
			{
				var result = (isDown || newPress, newPress);
				newPress = false;
				return result;
			}
		}

		/// <summary>The last decision for the state panel. Not a model input, it is the label that goes with the state.</summary>
		public static Fields Read() => new() {
			{ "action_executed",      last == null ? "n/a" : last.Action + " " + Labels[last.Action] },
			{ "action_source",        last?.Source ?? "n/a" },
			{ "attack_during_action", last?.Attack ?? "n/a" },
			{ "attack_timer_then",    last?.AttackTimer ?? 0f }, // seconds since that attack began
		};
	}
}
