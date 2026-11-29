# Bonerooms Speedrun Mod

A speedrun-legal graphics / Potato Mode mod for **The Bonerooms** (Unity 6.2, Mono, URP).
It lowers the rendering cost of the game without touching gameplay, movement, physics,
RNG, level generation or the timer.

## Features

- **Potato Mode presets** - one master switch plus per-feature toggles, with exact restore on Vanilla.
- **Shadows off through the URP pipeline** - the mod edits the active URP asset (shadow distance, shadow map resolution) and per-light shadow settings, and re-checks once per second so lights spawned by a new floor stay shadow-free.
- **Crushed textures** - low mipmap limit and no anisotropic filtering.
- **Render scale** - lower internal resolution while keeping the UI sharp.
- **Post-processing off** - no bloom, AO, vignette or other camera post effects.
- **FPS cap and unlock** - cap the frame rate or remove the cap entirely.
- **FPS overlay** - frame time and FPS counter, with a static `LEGIT: ON` indicator.
- **Fullbright** (flat ambient light) - the game's moderators confirmed it is legit for runs. It is a separate toggle, off by default, and restores the exact ambient values when switched off.

## Requirements

- Windows 10 or 11.
- The Bonerooms installed through Steam.
- BepInEx 5.4.23.6 x64 - bundled with the release installer, no separate download needed.
- Building from source only: .NET SDK 8.0 or newer and the game's managed assemblies.

## Install (installer, recommended)

1. Download `BoneroomsSpeedrunMod-v0.1.0.zip` from the [Releases](../../releases) page.
2. Extract it anywhere (for example your Desktop).
3. Run `install.ps1`. If Windows blocks the script, open PowerShell in that folder and run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1
   ```

   The installer finds the game in the default Steam location or in the other Steam libraries,
   installs BepInEx only if it is missing, and copies the mod DLL. Pass `-GamePath` if the game
   lives somewhere else:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1 -GamePath "D:\SteamLibrary\steamapps\common\The Bonerooms"
   ```

4. Launch the game.

The installer never downloads, copies or changes game files, and it does not need administrator
rights unless the game folder itself is read-only for your user (for example a locked-down
`Program Files` install).

## Install (manual)

1. Install [BepInEx 5.4.23.6 x64](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.6) into the game folder
   (`Steam\steamapps\common\The Bonerooms`).
2. Copy `BoneroomsSpeedrunMod.dll` into `BepInEx\plugins`.
3. Launch the game.

## Controls

Press **Insert** in game to open or close the mod menu.

## Configuration

Settings are stored in `BepInEx\config\com.nevzery.bonerooms.speedrunmod.cfg` and a fresh config
with defaults is created on first launch. Potato Mode and Fullbright are off by default.

## Uninstall

Delete `BepInEx\plugins\BoneroomsSpeedrunMod.dll`.
For a full removal also delete the `BepInEx` folder, `winhttp.dll` and `doorstop_config.ini` from the game root.

## Build from source

```powershell
dotnet build -c Release -p:GameDir="C:\Program Files (x86)\Steam\steamapps\common\The Bonerooms"
```

The project references the game and BepInEx assemblies with `Private=false`, so none of them are
copied into the build output. Only `BoneroomsSpeedrunMod.dll` is produced and deployed.

## License

MIT - see [LICENSE](LICENSE).
