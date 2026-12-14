// TerrabotStateTracker.cs: the mod's entry point.
//
// tModLoader needs exactly one class that extends Mod. It has nothing to do here:
// the real work is in StateDebugSystem (runs every tick), GameStateSnapshot (reads the game),
// DemoRecorder and RawState (CSV recording), AgentClient (AI play), Loadouts and StateDebugOverlay (HUD).

using Terraria.ModLoader;

namespace TerrabotStateTracker
{
	public class TerrabotStateTracker : Mod
	{
	}
}
