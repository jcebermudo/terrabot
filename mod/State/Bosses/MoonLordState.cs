using Terraria;
using Terraria.ID;
using static TerrabotStateTracker.BossDecoder;

namespace TerrabotStateTracker
{
	/// <summary>
	/// Moon Lord: the core, two hands, the head and the True Eyes. Rules: "Moon Lord" in notes/BOSS_AI.md.
	/// The phase is the core's state and every part reports it. A part keeps the core's index in ai[3].
	/// A destroyed hand or head refills its life, so check <see cref="IsDestroyed"/> and never its life.
	/// </summary>
	public static class MoonLordState
	{
		public static (string Phase, string Attack) Decode(NPC npc)
		{
			bool isCore = npc.type == NPCID.MoonLordCore;
			NPC core = isCore ? npc : Active(npc.ai[3], NPCID.MoonLordCore);
			string phase = core == null ? Unknown : (int)core.ai[0] switch {
				-1 => "spawn_intro",
				0 => "parts_fight",       // the core is shielded until all three parts are destroyed
				1 => "core_exposed",
				-2 => "catch_up_teleport", // the target got more than 150 tiles away
				2 => "death_animation",
				3 => "despawn",
				_ => Unknown,
			};
			int state = (int)npc.ai[0];
			string attack = npc.type switch {
				NPCID.MoonLordCore => Core(state),
				NPCID.MoonLordHand => Hand(state),
				NPCID.MoonLordHead => Head(state),
				_ => TrueEye(state),
			};
			return (phase, attack);
		}

		/// <summary>
		/// A hand, head or core that has been "destroyed". The game does not kill it. It refills the part's life to full
		/// and sets ai[0] (-2 for hands and head, 2 or more for the core), so life says nothing once this is true.
		/// While the core dies, the head goes from -2 to -3.
		/// </summary>
		public static bool IsDestroyed(NPC npc) => npc.type switch {
			NPCID.MoonLordHand or NPCID.MoonLordHead => npc.ai[0] <= -2f,
			NPCID.MoonLordCore => npc.ai[0] >= 2f,
			_ => false,
		};

		static string Core(int state) => state switch {
			-1 => "spawn_intro",
			0 => "shielded",
			1 => "exposed",
			-2 => "catch_up_teleport",
			2 => "dying",
			3 => "despawn",
			_ => Unknown,
		};

		static string Hand(int state) => state switch {
			0 => "idle",
			1 => "eye_spray",
			2 => "spheres",
			3 => "bolts",
			-2 => "destroyed",
			_ => Unknown,
		};

		static string Head(int state) => state switch {
			0 => "idle",
			1 => "deathray",
			2 => "leech",
			3 => "bolts",
			-2 => "destroyed_tongue", // destroyed, but still sends its tongue on a fixed cycle
			-3 => "core_dying",
			_ => Unknown,
		};

		static string TrueEye(int state) => state switch {
			0 => "hover",
			1 => "bolts",
			2 => "sphere_dash",
			3 => "spin_eyes",
			4 => "deathray",
			_ => Unknown,
		};
	}
}
