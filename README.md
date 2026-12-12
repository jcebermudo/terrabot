# terrabot

Monorepo for the Terrabot project.

| Folder | What |
|---|---|
| `mod/TerrabotStateTracker/` | tModLoader mod (C#, .NET 8). Reads live game state and draws a debug HUD. |

## Mod setup (macOS)

tModLoader only builds mods found in its `ModSources` folder, so link the mod there:

```sh
ln -sfn "$PWD/mod/TerrabotStateTracker" \
  "$HOME/Library/Application Support/Terraria/tModLoader/ModSources/TerrabotStateTracker"
```

Then in tModLoader: Workshop → Develop Mods → Build + Reload.
Command-line build needs the .NET 8 SDK: `dotnet build mod/TerrabotStateTracker/TerrabotStateTracker.csproj` (close tModLoader first).
