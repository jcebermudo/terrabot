namespace TerrabotStateTracker
{
	/// <summary>
	/// The 9 movement actions from the table in notes/ACTION_SPACE.md, in both directions: keys to action
	/// (<see cref="FromKeys"/>) and action to keys (<see cref="HasLeft"/> and the others).
	/// </summary>
	public static class MoveActions
	{
		/// <summary>Each action is held for 3 game ticks, so there are 20 decisions per second.</summary>
		public const int DecisionTicks = 3;

		public static readonly string[] Labels = {
			"Idle", "Left", "Right", "Jump", "Left + Jump", "Right + Jump", "Drop", "Left + Drop", "Right + Drop",
		};

		/// <summary>The snapping rules in notes/DATA_PIPELINE.md: Left and Right together cancel, Jump beats Drop.</summary>
		public static int FromKeys(bool left, bool right, bool jump, bool down)
		{
			int side = left == right ? 0 : left ? 1 : 2; // 0 none (or both), 1 left, 2 right
			int row = jump ? 3 : down ? 6 : 0;           // 0 idle and walk, 3 jump, 6 drop
			return row + side;
		}

		public static bool HasLeft(int action) => action is 1 or 4 or 7;
		public static bool HasRight(int action) => action is 2 or 5 or 8;
		public static bool HasJump(int action) => action is 3 or 4 or 5;
		public static bool HasDown(int action) => action is 6 or 7 or 8;
	}
}
