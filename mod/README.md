# Terrabot State Tracker (mod)

tModLoader mod with a toggleable aimbot.

## Setup

1. Install tModLoader (Steam) and launch it once.
2. Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
3. Link this folder into ModSources. Keep the link name `TerrabotStateTracker`.

   **macOS** (from `mod/`):
   ```sh
   ln -sfn "$(pwd)" ~/Library/Application\ Support/Terraria/tModLoader/ModSources/TerrabotStateTracker
   ```

   **Windows** (cmd, from `mod\`):
   ```bat
   mklink /J "%USERPROFILE%\Documents\My Games\Terraria\tModLoader\ModSources\TerrabotStateTracker" "%cd%"
   ```
   If Documents is redirected (e.g. OneDrive), use that path.

4. In tModLoader: **Workshop → Develop Mods → Build + Reload**.

## Aimbot

Toggle it with the panel at the top-left of the screen (click the header to collapse). Off by default.

While on, steps 1-4 run every 3rd tick (20 Hz; Terraria runs at 60). The last result is re-applied on the ticks in between, because the game resets the mouse every tick.

1. **Candidates:** every active NPC that is a boss part (worm segments, Moon Lord eyes, etc.) or a damaging hostile.
2. **Filter:** drop any candidate that is off screen or has no clear line from the player (blocked by tiles, e.g. a boss underground).
3. **Pick:** the nearest remaining candidate. Moon Lord overrides this: forehead eye if open, then the core if vulnerable, then the nearest hand.
4. **Aim:** move the mouse to the target. For arrow weapons, aim higher to offset arrow drop.
5. **No target:** don't move the mouse and block the held item from firing.

Code is in `Aimbot/`: `AimTargeting.cs` (target choice), `Aimbot.cs` (scheduling, mouse, fire control), `AimbotPanel.cs` (UI).

## Layout

One mod, one folder per feature. The world builder will go in `Build/`.
