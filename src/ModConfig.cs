using BepInEx.Configuration;

namespace BoneroomsSpeedrunMod
{
    /// <summary>All BepInEx configuration entries of the mod.</summary>
    internal static class ModConfig
    {
        internal static readonly int[] FpsCapValues = { -1, 60, 120, 144, 240 };

        private static ConfigFile _config;

        /// <summary>Master switch. When off, the graphics module restores every cached value.</summary>
        internal static ConfigEntry<bool> PotatoMode { get; private set; }

        /// <summary>Per-feature switches, only active while the master switch is on.</summary>
        internal static ConfigEntry<bool> ShadowsEnabled { get; private set; }

        internal static ConfigEntry<bool> TexturesEnabled { get; private set; }

        internal static ConfigEntry<bool> RenderScaleEnabled { get; private set; }

        internal static ConfigEntry<float> RenderScale { get; private set; }

        internal static ConfigEntry<bool> PostProcessingEnabled { get; private set; }

        internal static ConfigEntry<bool> FrameRateEnabled { get; private set; }

        internal static ConfigEntry<int> FpsCap { get; private set; }

        internal static ConfigEntry<bool> ExtrasEnabled { get; private set; }

        /// <summary>Draws the FPS and frame time overlay in the top-left corner.</summary>
        internal static ConfigEntry<bool> FpsOverlay { get; private set; }

        /// <summary>
        /// Flat bright ambient lighting. Independent of the master switch, off by default, and not part of any
        /// preset. The exact previous ambient mode and colour are restored when it is switched off.
        /// </summary>
        internal static ConfigEntry<bool> Fullbright { get; private set; }

        /// <summary>Double timer overlay: total run time on top, current floor time below.</summary>
        internal static ConfigEntry<bool> TimerOverlay { get; private set; }

        /// <summary>Finished floor splits listed under the timer overlay.</summary>
        internal static ConfigEntry<bool> TimerSplits { get; private set; }

        /// <summary>How many recent splits the overlay shows. The menu list stays full.</summary>
        internal static ConfigEntry<int> TimerSplitRows { get; private set; }

        /// <summary>Timer overlay corner: 0 top-right, 1 top-left, 2 bottom-right, 3 bottom-left.</summary>
        internal static ConfigEntry<int> TimerCorner { get; private set; }

        internal static ConfigEntry<float> TimerScale { get; private set; }

        internal static ConfigEntry<float> TimerOpacity { get; private set; }

        /// <summary>Kept only so old config files load. Milliseconds are always shown and this value is ignored.</summary>
        internal static ConfigEntry<bool> TimerShowMilliseconds { get; private set; }

        /// <summary>Adds the FPS value to the timer overlay stamp line.</summary>
        internal static ConfigEntry<bool> TimerShowFps { get; private set; }

        /// <summary>Per-floor delta against PB in the overlay, green ahead and red behind.</summary>
        internal static ConfigEntry<bool> TimerShowDelta { get; private set; }

        /// <summary>Verification stamp line: mod version, preset and LEGIT state.</summary>
        internal static ConfigEntry<bool> TimerShowStamp { get; private set; }

        internal static ConfigEntry<bool> TimerKillToast { get; private set; }

        /// <summary>Manual timer hotkeys, Input System key names such as F8. Insert stays the menu.</summary>
        internal static ConfigEntry<string> SplitKey { get; private set; }

        internal static ConfigEntry<string> UndoSplitKey { get; private set; }

        internal static ConfigEntry<string> SkipSplitKey { get; private set; }

        internal static ConfigEntry<string> QuickResetKey { get; private set; }

        /// <summary>Practice floor skip hotkey, host only. Using it latches LEGIT: OFF.</summary>
        internal static ConfigEntry<string> PracticeSkipKey { get; private set; }

        /// <summary>Practice fly toggle hotkey. The toggle itself is never persisted on.</summary>
        internal static ConfigEntry<string> PracticeFlyKey { get; private set; }

        /// <summary>Practice noclip toggle hotkey. The toggle itself is never persisted on.</summary>
        internal static ConfigEntry<string> PracticeNoclipKey { get; private set; }

        /// <summary>Practice fly and noclip speed in metres per second, slider range 2 to 30.</summary>
        internal static ConfigEntry<float> PracticeFlySpeed { get; private set; }

        /// <summary>Extra diagnostics in the BepInEx log.</summary>
        internal static ConfigEntry<bool> VerboseLogging { get; private set; }

        /// <summary>Writes the settings file. Called debounced, so dragging a slider does not hammer the disk.</summary>
        internal static void Save()
        {
            _config?.Save();
        }

        internal static void Initialize(ConfigFile config)
        {
            _config = config;

            // The menu saves explicitly, once per second at most, instead of on every value assignment.
            config.SaveOnConfigSet = false;
            PotatoMode = config.Bind(
                "Graphics",
                "Potato Mode",
                false,
                "Master switch for the low-end graphics settings. Off restores every cached value.");

            ShadowsEnabled = config.Bind(
                "Graphics",
                "Disable Shadows",
                true,
                "Disable realtime shadows and move shadow distance to zero.");

            TexturesEnabled = config.Bind(
                "Graphics",
                "Low Quality Textures",
                true,
                "Force the lowest texture mipmap level and disable anisotropic filtering.");

            RenderScaleEnabled = config.Bind(
                "Graphics",
                "Render Scale Enabled",
                true,
                "Apply the render scale value to the active URP pipeline asset.");

            RenderScale = config.Bind(
                "Graphics",
                "Render Scale",
                0.70f,
                new ConfigDescription(
                    "URP render scale, 0.50 (fastest) to 1.00 (native).",
                    new AcceptableValueRange<float>(0.50f, 1.00f)));

            PostProcessingEnabled = config.Bind(
                "Graphics",
                "Disable Post-Processing",
                true,
                "Turn off post-processing and antialiasing on the main camera only.");

            FrameRateEnabled = config.Bind(
                "Graphics",
                "Frame Rate Control",
                true,
                "Disable vSync and apply the selected frame rate cap.");

            FpsCap = config.Bind(
                "Graphics",
                "FPS Cap",
                -1,
                new ConfigDescription(
                    "Frame rate cap applied when frame rate control is on: -1 unlimited, or 60 / 120 / 144 / 240.",
                    new AcceptableValueList<int>(FpsCapValues)));

            ExtrasEnabled = config.Bind(
                "Graphics",
                "Extra Quality Reductions",
                true,
                "Disable antialiasing and pixel lights, lower LOD bias, disable soft particles.");

            FpsOverlay = config.Bind(
                "Graphics",
                "FPS Overlay",
                false,
                "Show FPS and frame time in the top-left corner, also while the menu is closed.");

            Fullbright = config.Bind(
                "Graphics",
                "Fullbright",
                false,
                "Replace the ambient lighting with a flat bright colour so dark areas become visible. Off by default. " +
                "Restores the exact previous ambient mode and colour when disabled.");

            TimerOverlay = config.Bind(
                "Speedrun",
                "Timer Overlay",
                true,
                "Show the double timer in the top-right corner: total run time on top, current floor " +
                "time below. The floor timer starts when the elevator doors open and stops when " +
                "FLOOR CLEARED appears.");

            TimerSplits = config.Bind(
                "Speedrun",
                "Show Floor Splits",
                true,
                "List finished floor splits under the timer overlay. Splits are also appended to " +
                "bonerooms-splits.txt in the BepInEx config folder.");

            TimerSplitRows = config.Bind(
                "Speedrun",
                "Show Last Floors",
                5,
                new ConfigDescription(
                    "How many recent floor splits the timer overlay shows, 1 to 24. " +
                    "The Speedrun tab always lists every split.",
                    new AcceptableValueRange<int>(1, 24)));

            TimerCorner = config.Bind(
                "Speedrun",
                "Timer Corner",
                0,
                new ConfigDescription(
                    "Timer overlay corner: 0 top-right, 1 top-left, 2 bottom-right, 3 bottom-left.",
                    new AcceptableValueList<int>(0, 1, 2, 3)));

            TimerScale = config.Bind(
                "Speedrun",
                "Timer Scale",
                1.00f,
                new ConfigDescription(
                    "Timer overlay size multiplier, 0.70 to 1.50.",
                    new AcceptableValueRange<float>(0.70f, 1.50f)));

            TimerOpacity = config.Bind(
                "Speedrun",
                "Timer Opacity",
                0.65f,
                new ConfigDescription(
                    "Timer overlay panel opacity, 0.20 to 1.00. Text stays fully readable.",
                    new AcceptableValueRange<float>(0.20f, 1.00f)));

            TimerShowMilliseconds = config.Bind(
                "Speedrun",
                "Timer Milliseconds",
                true,
                "Ignored since v0.3.1. Milliseconds are always shown in the timer.");

            TimerShowFps = config.Bind(
                "Speedrun",
                "Timer FPS",
                false,
                "Add the FPS value to the timer overlay stamp line.");

            TimerShowDelta = config.Bind(
                "Speedrun",
                "Show PB Delta",
                true,
                "Show the per-floor delta against the personal best in the overlay splits, " +
                "green when ahead, red when behind, gold for a best floor segment.");

            TimerShowStamp = config.Bind(
                "Speedrun",
                "Verification Stamp",
                true,
                "Show mod version, graphics preset and LEGIT state in the timer overlay, " +
                "so a run video proves which mod version timed it.");

            TimerKillToast = config.Bind(
                "Speedrun",
                "Kill Toast",
                true,
                "Show a short line under the timer overlay when an enemy or a player dies, " +
                "for example Killed Boomba 1:48.123. Each line disappears after 5 seconds.");

            SplitKey = config.Bind(
                "Speedrun",
                "Split Key",
                "F8",
                "Manual split hotkey, an Input System key name such as F8 or Numpad1. Empty disables it.");

            UndoSplitKey = config.Bind(
                "Speedrun",
                "Undo Split Key",
                "F7",
                "Undo the last split. Empty disables it.");

            SkipSplitKey = config.Bind(
                "Speedrun",
                "Skip Split Key",
                "F10",
                "Skip the current floor split. Empty disables it.");

            QuickResetKey = config.Bind(
                "Speedrun",
                "Quick Reset Key",
                "F6",
                "Reset the timer run at once. Empty disables it.");

            PracticeSkipKey = config.Bind(
                "Practice",
                "Skip Floor Key",
                "F9",
                "Practice floor skip hotkey, host only. Empty disables it. " +
                "Using it latches LEGIT: OFF until the game restarts.");

            PracticeFlyKey = config.Bind(
                "Practice",
                "Fly Key",
                "F11",
                "Practice fly toggle hotkey. Empty disables it. " +
                "Using it latches LEGIT: OFF until the game restarts. The toggle starts off every launch.");

            PracticeNoclipKey = config.Bind(
                "Practice",
                "Noclip Key",
                "F12",
                "Practice noclip toggle hotkey. Empty disables it. " +
                "Using it latches LEGIT: OFF until the game restarts. The toggle starts off every launch.");

            PracticeFlySpeed = config.Bind(
                "Practice",
                "Fly Speed",
                8f,
                "Practice fly and noclip speed in metres per second. Slider range 2 to 30. " +
                "Hold Shift while flying for a 2.5x boost.");

            VerboseLogging = config.Bind(
                "General",
                "Verbose Logging",
                false,
                "Write extra mod diagnostics to the BepInEx log.");

            // Make sure the file exists with defaults even before the first change.
            config.Save();
        }
    }
}
