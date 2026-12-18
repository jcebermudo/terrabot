# Terrabot State Tracker (mod)

tModLoader mod. macOS dev setup:

1. Install tModLoader from Steam and launch it once (this creates `ModSources/tModLoader.targets`).
2. Symlink this folder into ModSources. The link name must stay `TerrabotStateTracker`:
   ```sh
   ln -sfn "$(pwd)" ~/Library/Application\ Support/Terraria/tModLoader/ModSources/TerrabotStateTracker
   ```
   Run it from this `mod/` folder.
3. Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
4. In tModLoader: **Workshop → Develop Mods → Build + Reload** next to *Terrabot State Tracker*.
5. Edit the `.cs` files here, then repeat step 4 to test.
