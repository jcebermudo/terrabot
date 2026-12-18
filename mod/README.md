# Terrabot State Tracker (mod)

tModLoader mod. Dev setup:

1. Install tModLoader from Steam and launch it once (this creates `ModSources/tModLoader.targets`).
2. Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
3. Link this folder into ModSources. The link name must stay `TerrabotStateTracker`.

   **macOS** (run from `mod/`):
   ```sh
   ln -sfn "$(pwd)" ~/Library/Application\ Support/Terraria/tModLoader/ModSources/TerrabotStateTracker
   ```

   **Windows** (cmd, run from `mod\`; a junction needs no admin rights):
   ```bat
   mklink /J "%USERPROFILE%\Documents\My Games\Terraria\tModLoader\ModSources\TerrabotStateTracker" "%cd%"
   ```
   If your Documents folder is redirected (e.g. OneDrive), use that path instead.

4. In tModLoader: **Workshop → Develop Mods → Build + Reload** next to *Terrabot State Tracker*.
5. Edit the `.cs` files here, then repeat step 4 to test.
