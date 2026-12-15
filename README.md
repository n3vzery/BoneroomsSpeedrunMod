# Bonerooms Speedrun Mod

[![License](https://img.shields.io/github/license/n3vzery/BoneroomsSpeedrunMod?style=flat)](LICENSE)
![Unity 6.2](https://img.shields.io/badge/Unity-6.2-black?style=flat)

A speedrun-legal mod for The Bonerooms (Unity 6.2, Mono, URP), currently at version 0.7.4: Potato Mode graphics options, a double speedrun timer with floor splits, personal best deltas and run history, seeded runs where one master seed gives everyone the same floors, plus a Practice mode with floor skip, give fuses, god mode, infinite sprint, fly, noclip, no monsters, restart floor with the same seed, teleport to fuse box and kill all monsters. Graphics and timer never touch gameplay; Practice is the one exception and it latches LEGIT: OFF, see below. Menu help is one short line per function since 0.6.2.

## Install

Requires Windows 10 or 11 and The Bonerooms installed through Steam. BepInEx 5.4.23.6 x64 is installed automatically by the one-liner, or comes bundled in the release zip.

Run this in PowerShell:

```powershell
irm https://raw.githubusercontent.com/n3vzery/BoneroomsSpeedrunMod/main/install.ps1 | iex
```

The installer finds the game, installs BepInEx only if it is missing, copies the mod, and verifies the installed DLL by SHA-256. The only thing it downloads is the release package, and it never touches game files. Neither form needs administrator rights unless the game folder itself is read-only for your user, for example a locked-down `Program Files` install.

If the game is not in a default Steam location, pass the path to the game folder:

```powershell
& ([scriptblock]::Create((irm "https://raw.githubusercontent.com/n3vzery/BoneroomsSpeedrunMod/main/install.ps1"))) -GamePath "D:\SteamLibrary\steamapps\common\The Bonerooms"
```

Launch the game and press Insert. The mod menu opens with the FPS counter and a `LEGIT: ON` indicator in its header. Potato Mode and Fullbright are off until you switch them on.

### Release zip (offline)

1. Download `BoneroomsSpeedrunMod-v0.7.4.zip` from the [Releases](https://github.com/n3vzery/BoneroomsSpeedrunMod/releases) page.
2. Extract it anywhere, for example your Desktop. It contains the mod DLL and BepInEx 5.4.23.6, so no download is needed during install.
3. Run `install.ps1`. If Windows blocks the script, open PowerShell in that folder and run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1
   ```

   Pass `-GamePath` if the game lives somewhere else:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1 -GamePath "D:\SteamLibrary\steamapps\common\The Bonerooms"
   ```

4. Launch the game.

### Manual

1. Install [BepInEx 5.4.23.6 x64](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.6) into the game folder (`Steam\steamapps\common\The Bonerooms`).
2. Copy `BoneroomsSpeedrunMod.dll` into `BepInEx\plugins`.
3. Launch the game.

## Features

- Potato Mode master switch with per-feature toggles. Turning it off, or picking the Vanilla preset, restores the cached original values exactly.
- Shadows off through the URP pipeline: the mod edits the active URP asset (shadow distance and shadow map resolution) and per-light shadow settings, then re-checks once per second so lights spawned by a new floor stay shadow-free.
- Crushed textures from a low mipmap limit, with anisotropic filtering switched off.
- Render scale from 0.50 to 1.00 on the active URP asset, so the 3D view renders below native resolution while the UI stays sharp. The default is 0.70.
- Post-processing and antialiasing off on the main camera, so no bloom, AO or vignette.
- Frame rate control: vSync off, with an FPS cap of Unlimited, 60, 120, 144 or 240.
- Extra quality reductions: antialiasing and pixel lights off, a lower LOD bias, and soft particles off.
- FPS overlay in the top-left corner showing FPS and frame time, updated four times per second, also while the menu is closed.
- Fullbright as flat ambient light at 0.9 brightness. The game's moderators confirmed it is legit for runs. It is a separate toggle outside the master switch and the presets, off by default, and it restores the exact ambient mode and colour when switched off.
- Double speedrun timer overlay (Speedrun tab in the menu, corner selectable): total run time on top, current floor time below it, finished floor splits listed under that. The floor timer starts when the elevator doors open on a generated floor and stops the moment FLOOR CLEARED appears; the split is saved and stays visible while the next floor timer runs from zero. The total timer includes results and generation time between floors and stops at GAME OVER. Splits are also appended to `bonerooms-splits.txt` in the BepInEx config folder. A "Show last floors" slider (default 5, up to 24) controls how many recent splits the overlay lists, so long runs do not fill the screen; the menu always shows the full list. Display only, no gameplay changes. The overlay and kill toasts show only inside an Escape session: quitting to the main menu or disconnecting mid-run abandons the run as a reset, menu time never counts, and a finished result stays frozen for the summary without drawing in the menu.
- Personal best tracking: PB splits and best floor segments persist between launches in `bonerooms-runstats.json` in the BepInEx config folder. Overlay splits show the delta against PB (green ahead, red behind) and a GOLD marker when a floor beats its best segment. The Speedrun tab shows PB, sum of best, attempts, resets and finished runs, plus a run summary with best, worst and average floor after GAME OVER. A run that clears more floors always becomes the PB, a short early game over never overwrites a longer PB. History keeps the last 200 runs.
- Manual timer hotkeys, configurable in the BepInEx config: F8 split, F7 undo split, F10 skip split, F6 quick reset. Insert still opens the menu. Undo after an accidental manual split resumes the floor timer from the split time.
- Verification stamp in the timer overlay: mod version, graphics preset and LEGIT: ON, so a run video proves which mod version timed it. Overlay corner, scale, panel opacity and FPS in the stamp are configurable in the Speedrun tab. Milliseconds are always shown in the timer and cannot be turned off. The overlay panel sizes itself from the measured text, so a long practice stamp with every flag active stays inside the panel at any scale and corner. The overlay corner buttons match the screen sides: Top-Left and Bottom-Left on the left, Top-Right and Bottom-Right on the right.
- Copy Result button puts a plain text run summary on the clipboard for a speedrun.com submission comment. Export LiveSplit writes `bonerooms-livesplit.lss` with PB splits and best segments into the BepInEx config folder.
- Practice tab with floor skip and jump to floor 1-24, host only. F9 skips a floor while the menu is closed, configurable in the BepInEx config Practice section. You are teleported into the elevator first, then the game generates the next floor. A client gets a host only message and nothing happens.
- Practice Give Fuses button, host only: sets the fuse count to 999, enough for the whole game. The Practice tab shows the current count. A client gets a host only message and nothing happens.
- Practice God Mode toggle: blocks your death at the game kill funnel, so entities, hazards and the elevator cannot kill you. Full effect as host or solo. As a client it only stops your local death while the host still registers it, so do not rely on it in someone else lobby. Fall damage in this game is a status effect, not death, and is not blocked.
- Practice Infinite Sprint toggle: pins your stamina to full, the same thing the game host infinite stamina option does. Local player only, works as host or client. God Mode and Infinite Sprint start off every launch, are never saved on, and turning them off does not restore LEGIT.
- Practice Restart Floor button, host only: regenerates the current floor with the same seed and dungeon type, so the layout is identical for route practice. You are teleported into the elevator first, like a skip.
- Practice Teleport to Fuse Box button: moves you in front of the current floor fuse box. Local player only; as a client, network sync may rubber-band you back, so it is reliable as host or solo.
- Practice Kill All Monsters button, host only: one-time removal of every monster and the ghost, spawns then continue on their normal timer.
- Practice No Monsters toggle, host only: enemy spawn is turned off, existing monsters and the ghost are removed, and nothing respawns while it stays on. A client gets a host only message and nothing happens. Turning it off resumes normal spawns. Starts off every launch and is never saved on.
- Practice Fly toggle (F11) and Noclip toggle (F12), configurable in the BepInEx config Practice section, hotkeys work while the menu is closed. WASD moves along your look direction including pitch, Space goes up, Ctrl or C goes down, Shift boosts speed x2.5. Fly Speed slider in the Practice tab, 2 to 30 m/s, default 8. Noclip implies fly movement and passes through walls and floors; turning fly off while noclip is on keeps noclip flight. Fly out of geometry before turning noclip off: restoring the collider inside a wall can leave you stuck, floor skip recovers you. Turning both off mid-air restores gravity and collider exactly and you fall normally. Local player only; as a client, network sync may rubber-band you back, so fly and noclip are reliable as host or solo. Both toggles start off every launch and are never saved on.

## Seeded runs

The Speedrun tab SEED section takes a master seed, any whole number. Same seed, same floors: floor layout, dungeon type, fuse and loot placement are derived from the master seed and the floor number, so everyone who enters the same seed plays the same run, floor after floor. Only the host needs the mod; vanilla clients receive the seeded floors from the host as usual. A client applying a seed gets a host only message and nothing activates.

Seeded mode is not practice: LEGIT stays ON and the timer stamp shows the seed, for example `SEED 12345`. PB, best segments, counters and history are tracked separately for seeded runs, so a seeded run never overwrites the random PB, and Copy Result includes the seed. Treat seeded as its own category: seeds can be hunted, so seeded times do not belong next to random times.

The menu header always shows the seed state on every tab, including the live floor seed in random mode, so any layout can be identified and reproduced later. The timer stamp and Copy Result always show the seed too, `SEED random` included. Apply or clear the seed before the run starts: changing or clearing it mid-run latches LEGIT: OFF. Enemy spawn timing and types during a floor are not fully fixed by the seed, they also depend on elapsed time and player actions.

## Categories

The Speedrun tab CATEGORY selector cycles with arrow buttons and picks what stops the timer. Escape is the classic floor run. Kill categories stop the timer when the named enemy dies: Skeleton, Skelequin, Skelephobia Ghost, Boomba, Decoy, Jason, Listener. Death stops it when any player dies from anything. The timer starts at the floor 1 doors as usual, the overlay shows FINISHED with the final time, and the stamp names the category. Each category has its own PB and counters, split by seeded and random, and seeds are allowed in every category. Category change mid-run is blocked. Practice despawn never counts as a kill. Every enemy death and player death also shows a short toast under the timer overlay, for example `Killed Boomba 1:48.123` or `Died 1:48.123`, gone after 5 seconds, at most 3 stacked. The Kill Toast toggle in the Speedrun tab turns it off.

## Legit Only lock

The Legit Only checkbox at the top of the menu locks practice for a legit run. While it is on, every practice tool is blocked, buttons and hotkeys alike, and a blocked attempt does not latch LEGIT: OFF. Seeds are allowed: apply a custom seed before the run and the stamp reads LEGIT: ON, LEGIT ONLY and the seed. Changing the seed mid-run is blocked while the lock is on. The lock starts off every launch, can only be switched on while LEGIT is still ON, and cannot be switched off until the run ends. Graphics and timer settings stay available, they are legit already.

## Practice mode and LEGIT: OFF

Skip Floor, Jump to Floor, Restart Floor, Give Fuses, Kill All Monsters and No Monsters live in the Practice tab and work only for the host, because the game floor transition, the fuse count and enemy spawning are server only. God Mode, Infinite Sprint, Fly, Noclip and Teleport to Fuse Box act on the local player. Using any practice tool latches LEGIT: OFF in the menu header and the timer stamp, in red, until the game restarts. Reset Timer does not clear it, and a new session in the same game process stays LEGIT: OFF.

A practice session never updates the PB, best segments, counters or history. The skipped floor split is marked skipped and practice with no delta and no gold, the total timer keeps running for pacing, and the next floor timer starts when its doors open. Copy Result says LEGIT: OFF (practice) for such a session.

## Presets

The menu has four preset buttons. Every preset except Vanilla turns the master switch on.

| Preset | Shadows | Textures | Render scale | Post-processing | Frame rate | Extras |
| --- | --- | --- | --- | --- | --- | --- |
| Vanilla | restored | restored | restored | restored | restored | restored |
| Balanced | off | restored | restored | off | controlled | restored |
| Potato | off | crushed | 0.70 | off | controlled | on |
| Ultra Potato | off | crushed | 0.50 | off | controlled | on |

Fullbright and the FPS overlay are not part of any preset. Each feature can still be toggled by hand after picking a preset, and changes apply immediately.

## Controls and configuration

Press Insert in game to open or close the mod menu. The window is draggable by its title bar.

Settings are stored in `BepInEx\config\com.nevzery.bonerooms.speedrunmod.cfg`. A fresh config with defaults is created on first launch, and menu changes are saved to it. Potato Mode, the FPS overlay and Fullbright are off by default; the per-feature toggles default to on, so switching Potato Mode on applies the full set at a render scale of 0.70. The timer overlay, floor splits, PB delta and verification stamp are on by default and live in the Speedrun tab, together with the manual timer reset, result copy and LiveSplit export. PB, best segments, counters and history are stored in `BepInEx\config\bonerooms-runstats.json`; deleting that file or pressing Clear PB and History starts the stats from zero.

## Uninstall

Delete `BepInEx\plugins\BoneroomsSpeedrunMod.dll`. For a full removal, also delete the `BepInEx` folder, `winhttp.dll` and `doorstop_config.ini` from the game root.

## Build from source

Building needs the .NET SDK 8.0 or newer and the game's managed assemblies, with BepInEx already installed in the game folder:

```powershell
dotnet build -c Release -p:GameDir="C:\Program Files (x86)\Steam\steamapps\common\The Bonerooms"
```

The project targets `netstandard2.1` and references the game and BepInEx assemblies with `Private=false`, so none of them are copied into the build output. Only `BoneroomsSpeedrunMod.dll` is produced. If `BepInEx\plugins` exists in the game folder, the build also deploys the DLL there; pass `-p:DeployToGame=false` to skip that.

## Donations

If you find this project useful, you can support its development:

- Solana: `E61oCnHN6LX6C8sperR9qwTnfV4LNVAikeUDgduo5fTz`
- Ethereum: `0xE842619E0AfF13F6440d6a2813a36273265fd7C8`
- Bitcoin: `bc1qajqs67eut9zjm2s07rpxkp0xqynchmhuu4vprs`
- TON (GRAM): `UQBj3WVzC-SpWNS1vVeEk8HTo9m_ZpgQ0aVdHB5CQLRtjYLr`
- USDT (TRC20): `TBDtLigEyPxVyRsbPvbS3Wpq33ZQ3ErrcQ`

## License

MIT. See [LICENSE](LICENSE).
