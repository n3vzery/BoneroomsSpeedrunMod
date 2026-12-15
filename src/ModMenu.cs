using System;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BoneroomsSpeedrunMod
{
    /// <summary>
    /// Draggable IMGUI window and the FPS overlay. UI state only: every graphics change is delegated to
    /// <see cref="GraphicsModule"/>, and nothing here touches gameplay.
    /// </summary>
    internal sealed class ModMenuBehaviour : MonoBehaviour
    {
        private const int WindowId = 0x4B5A;
        private const float ToggleDebounceSeconds = 0.25f;
        private const float FpsSampleSeconds = 0.25f;

        private static readonly string[] TabNames = { "Graphics", "Speedrun", "Practice" };
        private static readonly string[] FpsCapLabels = { "Unlimited", "60", "120", "144", "240" };
        // Button grid order matches the screen: left column is left, right column is right.
        // Values map back to the stored config corner so existing configs keep their corner:
        // 0 top-right, 1 top-left, 2 bottom-right, 3 bottom-left.
        private static readonly string[] CornerLabels = { "Top-Left", "Top-Right", "Bottom-Left", "Bottom-Right" };
        private static readonly int[] CornerValues = { 1, 0, 3, 2 };
        private static readonly string WindowTitle = "BONEROOMS SPEEDRUN MOD v" + PluginInfo.Version;

        private static readonly Color PanelColor = new Color32(0x14, 0x14, 0x17, 0xFF);
        private static readonly Color ButtonColor = new Color32(0x22, 0x22, 0x27, 0xFF);
        private static readonly Color ButtonHoverColor = new Color32(0x2E, 0x2E, 0x35, 0xFF);
        private static readonly Color AccentColor = new Color32(0xF9, 0x4E, 0x3D, 0xFF);
        private static readonly Color TextColor = new Color32(0xE8, 0xE8, 0xEC, 0xFF);
        private static readonly Color MutedColor = new Color32(0x93, 0x93, 0x9C, 0xFF);
        private static readonly Color LegitColor = new Color32(0x4C, 0xD0, 0x7D, 0xFF);

        private static ModMenuBehaviour _instance;

        private Rect _windowRect = new Rect(120f, 80f, 470f, 512f);
        private bool _isOpen;
        private int _activeTab;
        private float _lastToggleTime = float.NegativeInfinity;

        // Config writes are debounced so dragging the render scale slider does not hit the disk every event.
        private bool _configDirty;
        private float _lastConfigSaveTime;

        // Cursor state captured when the window opens, restored when it closes.
        private CursorLockMode _previousLockState;
        private bool _previousCursorVisible;
        private bool _cursorCaptured;

        // FPS sampling, refreshed at most four times per second.
        private int _framesSinceSample;
        private float _fpsSampleTime;
        private float _fps;
        private string _fpsText = "0";
        private string _frameTimeText = "0.0";

        private Texture2D _panelTexture;
        private Texture2D _buttonTexture;
        private Texture2D _buttonHoverTexture;
        private Texture2D _accentTexture;
        private Texture2D _overlayTexture;

        private GUIStyle _windowStyle;
        private GUIStyle _titleStyle;
        private GUIStyle _infoStyle;
        private GUIStyle _legitStyle;
        private GUIStyle _legitOffStyle;
        private int _practiceTargetFloor = 10;
        private Vector2 _practiceScroll;
        private GUIStyle _sectionStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _valueStyle;
        private GUIStyle _toggleStyle;
        private GUIStyle _masterToggleStyle;
        private GUIStyle _buttonStyle;
        private GUIStyle _overlayStyle;
        private GUIStyle _timerTotalStyle;
        private GUIStyle _timerFloorStyle;
        private GUIStyle _timerSplitStyle;
        private GUIStyle _timerSplitAheadStyle;
        private GUIStyle _timerSplitBehindStyle;
        private GUIStyle _timerSplitGoldStyle;
        private GUIStyle _timerStampStyle;
        private GUIStyle _timerStampOffStyle;
        private readonly GUIContent _measureContent = new GUIContent();
        private GUIStyle _splitAheadStyle;
        private GUIStyle _splitBehindStyle;
        private GUIStyle _splitGoldStyle;
        private Vector2 _speedrunScroll;
        private string _seedInput = string.Empty;
        private GUIStyle _textFieldStyle;

        private enum Preset
        {
            Vanilla,
            Balanced,
            Potato,
            UltraPotato,
        }

        private void Awake()
        {
            // Hard guard: a second menu behaviour would fight over the window and the cursor.
            if (_instance != null && _instance != this)
            {
                SpeedrunModPlugin.Log.LogError("Duplicate ModMenuBehaviour created; destroying the extra instance.");
                Destroy(this);
                return;
            }

            _instance = this;

            _panelTexture = CreateColorTexture(PanelColor);
            _buttonTexture = CreateColorTexture(ButtonColor);
            _buttonHoverTexture = CreateColorTexture(ButtonHoverColor);
            _accentTexture = CreateColorTexture(AccentColor);
            _overlayTexture = CreateColorTexture(new Color(0f, 0f, 0f, 0.65f));
        }

        private void Update()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null
                && keyboard.insertKey.wasPressedThisFrame
                && Time.unscaledTime - _lastToggleTime >= ToggleDebounceSeconds)
            {
                _lastToggleTime = Time.unscaledTime;
                SetOpen(!_isOpen);
            }

            if (_isOpen)
            {
                // The game re-locks the cursor on its own, so keep it usable while the window is up.
                ReleaseCursor();
            }
            else if (keyboard != null)
            {
                // Manual timer hotkeys only while the menu is closed, so they never fight the UI.
                if (WasPressed(keyboard, ModConfig.SplitKey.Value))
                {
                    TimerModule.ManualSplit();
                }
                else if (WasPressed(keyboard, ModConfig.UndoSplitKey.Value))
                {
                    TimerModule.UndoSplit();
                }
                else if (WasPressed(keyboard, ModConfig.SkipSplitKey.Value))
                {
                    TimerModule.SkipSplit();
                }
                else if (WasPressed(keyboard, ModConfig.QuickResetKey.Value))
                {
                    TimerModule.Reset();
                }
                else if (WasPressed(keyboard, ModConfig.PracticeSkipKey.Value))
                {
                    PracticeModule.SkipFloor();
                }
                else if (WasPressed(keyboard, ModConfig.PracticeFlyKey.Value))
                {
                    PracticeModule.ToggleFly();
                }
                else if (WasPressed(keyboard, ModConfig.PracticeNoclipKey.Value))
                {
                    PracticeModule.ToggleNoclip();
                }
            }

            TimerModule.Tick();
            PracticeModule.Tick();
            CategoryModule.Tick();
            UpdateFpsSample();
            FlushConfigIfDue();
        }

        private void OnGUI()
        {
            if (Event.current == null)
            {
                return;
            }

            EnsureStyles();
            DrawFpsOverlay();
            DrawTimerOverlay();

            if (!_isOpen)
            {
                return;
            }

            // No built-in title: the only title line is the one in the header row next to FPS and LEGIT.
            _windowRect = GUI.Window(WindowId, _windowRect, DrawWindow, GUIContent.none, _windowStyle);
        }

        /// <summary>Config key name to Input System key. Empty or unknown names disable the hotkey.</summary>
        private static bool WasPressed(Keyboard keyboard, string keyName)
        {
            if (string.IsNullOrWhiteSpace(keyName))
            {
                return false;
            }

            if (!Enum.TryParse(keyName.Trim(), true, out Key key) || key == Key.None || key == Key.Insert)
            {
                return false;
            }

            return keyboard[key].wasPressedThisFrame;
        }

        /// <summary>Graphics preset name for the verification stamp, derived from the live config.</summary>
        private static string PresetName()
        {
            if (!ModConfig.PotatoMode.Value)
            {
                return "Vanilla";
            }

            if (!ModConfig.TexturesEnabled.Value && !ModConfig.RenderScaleEnabled.Value)
            {
                return "Balanced";
            }

            if (ModConfig.RenderScaleEnabled.Value && ModConfig.RenderScale.Value <= 0.55f)
            {
                return "Ultra Potato";
            }

            if (ModConfig.RenderScaleEnabled.Value && Math.Abs(ModConfig.RenderScale.Value - 0.70f) < 0.01f)
            {
                return "Potato";
            }

            return "Custom";
        }

        private void DrawWindow(int id)
        {
            GUILayout.BeginVertical();

            GUILayout.BeginHorizontal();
            GUILayout.Label(WindowTitle, _titleStyle);
            GUILayout.FlexibleSpace();
            GUILayout.Label("FPS " + _fpsText, _infoStyle);
            GUILayout.Space(10f);
            GUILayout.Label(
                PracticeModule.LegitOff ? "LEGIT: OFF" : "LEGIT: ON",
                PracticeModule.LegitOff ? _legitOffStyle : _legitStyle);
            GUILayout.EndHorizontal();

            DrawAccentLine();

            // Mandatory seed display: visible on every tab, live floor seed included.
            GUILayout.Label(SeedModule.DisplayLine, _infoStyle);

            // Legit Only lock at the top, visible on every tab. Seeds stay legit.
            GUILayout.BeginHorizontal();
            bool legitOnly = GUILayout.Toggle(
                PracticeModule.LegitOnly, "  Legit Only", _toggleStyle, GUILayout.Width(110f));
            if (legitOnly != PracticeModule.LegitOnly)
            {
                PracticeModule.SetLegitOnly(legitOnly);
            }

            GUILayout.Label("Practice locked, seeds allowed.", _labelStyle);
            GUILayout.EndHorizontal();

            _activeTab = GUILayout.Toolbar(_activeTab, TabNames, _buttonStyle, GUILayout.Height(24f));
            GUILayout.Space(8f);

            if (_activeTab == 0)
            {
                DrawGraphicsTab();
            }
            else if (_activeTab == 1)
            {
                DrawSpeedrunTab();
            }
            else
            {
                DrawPracticeTab();
            }

            GUILayout.FlexibleSpace();
            GUILayout.Label("Insert: menu. Changes save to BepInEx config.", _sectionStyle);

            GUILayout.EndVertical();

            // Dragging is limited to the title bar so the controls stay clickable.
            GUI.DragWindow(new Rect(0f, 0f, _windowRect.width, 26f));
        }

        private void DrawGraphicsTab()
        {
            bool master = ModConfig.PotatoMode.Value;
            bool newMaster = GUILayout.Toggle(master, "  POTATO MODE", _masterToggleStyle);
            if (newMaster != master)
            {
                if (newMaster)
                {
                    EnablePotatoDefaults();
                }

                ModConfig.PotatoMode.Value = newMaster;
                TouchConfig();
                FlushConfig();
                GraphicsModule.Apply();
            }

            GUILayout.Label("Potato Mode: lower graphics for more FPS.", _labelStyle);
            GUILayout.Space(6f);
            GUILayout.Label("PRESET", _sectionStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Vanilla", _buttonStyle))
            {
                ApplyPreset(Preset.Vanilla);
            }

            if (GUILayout.Button("Balanced", _buttonStyle))
            {
                ApplyPreset(Preset.Balanced);
            }

            if (GUILayout.Button("Potato", _buttonStyle))
            {
                ApplyPreset(Preset.Potato);
            }

            if (GUILayout.Button("Ultra Potato", _buttonStyle))
            {
                ApplyPreset(Preset.UltraPotato);
            }

            GUILayout.EndHorizontal();

            GUILayout.Label("Preset: one-click graphics setup.", _labelStyle);
            GUILayout.Space(8f);
            GUILayout.Label("FEATURES", _sectionStyle);
            GUILayout.Label("Feature on: that effect is reduced or off.", _labelStyle);

            GUILayout.BeginHorizontal();
            DrawFeatureToggle("Shadows", ModConfig.ShadowsEnabled);
            DrawFeatureToggle("Textures", ModConfig.TexturesEnabled);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            DrawFeatureToggle("Post-Processing", ModConfig.PostProcessingEnabled);
            DrawFeatureToggle("Extras", ModConfig.ExtrasEnabled);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            DrawFeatureToggle("Render Scale", ModConfig.RenderScaleEnabled);
            DrawFeatureToggle("Frame Rate", ModConfig.FrameRateEnabled);
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Render Scale", _labelStyle, GUILayout.Width(110f));
            float slider = GUILayout.HorizontalSlider(ModConfig.RenderScale.Value, 0.50f, 1.00f);
            float rounded = Mathf.Round(slider * 100f) / 100f;
            GUILayout.Label(rounded.ToString("0.00"), _valueStyle, GUILayout.Width(44f));
            GUILayout.EndHorizontal();

            if (Mathf.Abs(rounded - ModConfig.RenderScale.Value) > 0.001f)
            {
                ModConfig.RenderScale.Value = rounded;
                TouchConfig();
                GraphicsModule.Apply();
            }

            GUILayout.Space(6f);
            GUILayout.Label("FPS CAP", _sectionStyle);
            int capIndex = Array.IndexOf(ModConfig.FpsCapValues, ModConfig.FpsCap.Value);
            if (capIndex < 0)
            {
                capIndex = 0;
            }

            int newCapIndex = GUILayout.SelectionGrid(capIndex, FpsCapLabels, 5, _buttonStyle, GUILayout.Height(24f));
            if (newCapIndex != capIndex)
            {
                ModConfig.FpsCap.Value = ModConfig.FpsCapValues[newCapIndex];
                TouchConfig();
                FlushConfig();
                GraphicsModule.Apply();
            }

            GUILayout.Space(8f);
            bool overlay = GUILayout.Toggle(ModConfig.FpsOverlay.Value, "  FPS Overlay", _toggleStyle);
            if (overlay != ModConfig.FpsOverlay.Value)
            {
                ModConfig.FpsOverlay.Value = overlay;
                SpeedrunModPlugin.Log.LogInfo("Graphics: FPS overlay: " + (!overlay) + " -> " + overlay);
                TouchConfig();
                FlushConfig();
            }

            // Fullbright is a standalone switch: not part of the master switch or the presets, off by default.
            GUILayout.Space(4f);
            bool fullbright = GUILayout.Toggle(ModConfig.Fullbright.Value, "  Fullbright: flat light, no darkness", _toggleStyle);
            if (fullbright != ModConfig.Fullbright.Value)
            {
                ModConfig.Fullbright.Value = fullbright;
                SpeedrunModPlugin.Log.LogInfo("Graphics: Fullbright: " + (!fullbright) + " -> " + fullbright);
                TouchConfig();
                FlushConfig();
                GraphicsModule.Apply();
            }
        }

        private void DrawFeatureToggle(string label, ConfigEntry<bool> entry)
        {
            bool value = GUILayout.Toggle(entry.Value, "  " + label, _toggleStyle, GUILayout.Width(205f));
            if (value != entry.Value)
            {
                entry.Value = value;
                TouchConfig();
                GraphicsModule.Apply();
            }
        }

        private static void EnablePotatoDefaults()
        {
            if (ModConfig.ShadowsEnabled.Value
                || ModConfig.TexturesEnabled.Value
                || ModConfig.RenderScaleEnabled.Value
                || ModConfig.PostProcessingEnabled.Value
                || ModConfig.FrameRateEnabled.Value
                || ModConfig.ExtrasEnabled.Value)
            {
                return;
            }

            ModConfig.ShadowsEnabled.Value = true;
            ModConfig.TexturesEnabled.Value = true;
            ModConfig.RenderScaleEnabled.Value = true;
            ModConfig.PostProcessingEnabled.Value = true;
            ModConfig.FrameRateEnabled.Value = true;
            ModConfig.ExtrasEnabled.Value = true;
            ModConfig.RenderScale.Value = 0.70f;
        }

        private void ApplyPreset(Preset preset)
        {
            bool custom = preset != Preset.Vanilla;
            bool balanced = preset == Preset.Balanced;

            ModConfig.PotatoMode.Value = custom;
            ModConfig.ShadowsEnabled.Value = custom;
            ModConfig.PostProcessingEnabled.Value = custom;
            ModConfig.FrameRateEnabled.Value = custom;
            ModConfig.TexturesEnabled.Value = custom && !balanced;
            ModConfig.RenderScaleEnabled.Value = custom && !balanced;
            ModConfig.ExtrasEnabled.Value = custom && !balanced;

            if (preset == Preset.Potato)
            {
                ModConfig.RenderScale.Value = 0.70f;
            }
            else if (preset == Preset.UltraPotato)
            {
                ModConfig.RenderScale.Value = 0.50f;
            }

            TouchConfig();
            FlushConfig();
            GraphicsModule.Apply();
        }

        private void DrawFpsOverlay()
        {
            if (!ModConfig.FpsOverlay.Value)
            {
                return;
            }

            Rect rect = new Rect(10f, 10f, 210f, 26f);
            GUI.DrawTexture(rect, _overlayTexture);
            GUI.Label(new Rect(rect.x + 8f, rect.y + 4f, rect.width - 16f, rect.height - 8f),
                "FPS " + _fpsText + "   |   " + _frameTimeText + " ms", _overlayStyle);
        }

        private void DrawSpeedrunTab()
        {
            _speedrunScroll = GUILayout.BeginScrollView(_speedrunScroll);
            GUILayout.Label("CATEGORY", _sectionStyle);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Category", _labelStyle, GUILayout.Width(70f));
            if (GUILayout.Button("<", _buttonStyle, GUILayout.Width(36f), GUILayout.Height(26f)))
            {
                CategoryModule.Cycle(-1);
            }

            GUILayout.Label(CategoryModule.Selected.Name, _valueStyle);
            if (GUILayout.Button(">", _buttonStyle, GUILayout.Width(36f), GUILayout.Height(26f)))
            {
                CategoryModule.Cycle(1);
            }

            GUILayout.EndHorizontal();
            GUILayout.Label("Timer stops on the category event.", _labelStyle);
            GUILayout.Space(8f);

            GUILayout.Label("SEED", _sectionStyle);
            GUILayout.Label("Same seed, same floors. Host only.", _labelStyle);
            GUILayout.Label("Seed: " + SeedModule.StateText, _labelStyle);
            GUILayout.BeginHorizontal();
            _seedInput = GUILayout.TextField(_seedInput, 12, _textFieldStyle, GUILayout.Width(150f));
            if (GUILayout.Button("Apply Seed", _buttonStyle, GUILayout.Height(24f)))
            {
                if (int.TryParse(_seedInput.Trim(), out int masterSeed))
                {
                    SeedModule.Apply(masterSeed);
                }
                else
                {
                    PracticeModule.ShowMessage("Seed: enter a whole number.");
                }
            }

            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Random Seed", _buttonStyle, GUILayout.Height(24f)))
            {
                _seedInput = SeedModule.RandomMasterSeed().ToString();
            }

            if (GUILayout.Button("Clear Seed", _buttonStyle, GUILayout.Height(24f)))
            {
                SeedModule.Clear();
            }

            GUILayout.EndHorizontal();
            GUILayout.Label("Change seed before the run, not mid-run.", _labelStyle);
            GUILayout.Space(8f);

            GUILayout.Label("DOUBLE TIMER", _sectionStyle);
            GUILayout.Label("Floor: doors open to FLOOR CLEARED. Total: to GAME OVER.", _labelStyle);
            GUILayout.Space(4f);

            DrawSpeedrunToggle("  Timer Overlay", ModConfig.TimerOverlay);
            DrawSpeedrunToggle("  Show Floor Splits", ModConfig.TimerSplits);
            DrawSpeedrunToggle("  Show PB Delta", ModConfig.TimerShowDelta);
            DrawSpeedrunToggle("  Verification Stamp", ModConfig.TimerShowStamp);
            DrawSpeedrunToggle("  FPS in Stamp", ModConfig.TimerShowFps);
            DrawSpeedrunToggle("  Kill Toast", ModConfig.TimerKillToast);

            GUILayout.BeginHorizontal();
            GUILayout.Label("Show last floors", _labelStyle, GUILayout.Width(110f));
            float rowsSlider = GUILayout.HorizontalSlider(ModConfig.TimerSplitRows.Value, 1f, 24f);
            int rows = Mathf.RoundToInt(rowsSlider);
            GUILayout.Label(rows.ToString(), _valueStyle, GUILayout.Width(44f));
            GUILayout.EndHorizontal();

            if (rows != ModConfig.TimerSplitRows.Value)
            {
                ModConfig.TimerSplitRows.Value = rows;
                TouchConfig();
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label("Overlay scale", _labelStyle, GUILayout.Width(110f));
            float scaleSlider = GUILayout.HorizontalSlider(ModConfig.TimerScale.Value, 0.70f, 1.50f);
            float scale = Mathf.Round(scaleSlider * 20f) / 20f;
            GUILayout.Label(scale.ToString("0.00"), _valueStyle, GUILayout.Width(44f));
            GUILayout.EndHorizontal();

            if (Mathf.Abs(scale - ModConfig.TimerScale.Value) > 0.001f)
            {
                ModConfig.TimerScale.Value = scale;
                TouchConfig();
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label("Panel opacity", _labelStyle, GUILayout.Width(110f));
            float opacitySlider = GUILayout.HorizontalSlider(ModConfig.TimerOpacity.Value, 0.20f, 1.00f);
            float opacity = Mathf.Round(opacitySlider * 20f) / 20f;
            GUILayout.Label(opacity.ToString("0.00"), _valueStyle, GUILayout.Width(44f));
            GUILayout.EndHorizontal();

            if (Mathf.Abs(opacity - ModConfig.TimerOpacity.Value) > 0.001f)
            {
                ModConfig.TimerOpacity.Value = opacity;
                TouchConfig();
            }

            GUILayout.Space(6f);
            GUILayout.Label("OVERLAY CORNER", _sectionStyle);
            int corner = Mathf.Clamp(ModConfig.TimerCorner.Value, 0, 3);
            int cornerIndex = System.Array.IndexOf(CornerValues, corner);
            int newCornerIndex = GUILayout.SelectionGrid(cornerIndex, CornerLabels, 2, _buttonStyle, GUILayout.Height(44f));
            int newCorner = CornerValues[Mathf.Clamp(newCornerIndex, 0, 3)];
            if (newCorner != corner)
            {
                ModConfig.TimerCorner.Value = newCorner;
                TouchConfig();
                FlushConfig();
            }

            GUILayout.Space(8f);
            GUILayout.Label("TOTAL   " + TimerModule.Format(TimerModule.TotalSeconds), _labelStyle);
            GUILayout.Label(
                "FLOOR " + Math.Max(TimerModule.CurrentFloor, 1) + "   " +
                TimerModule.Format(TimerModule.FloorSeconds), _labelStyle);

            GUILayout.Space(8f);
            bool pbSeeded = SeedModule.Active;
            string menuCategory = CategoryModule.Selected.Key;
            if (menuCategory != "escape")
            {
                GUILayout.Label(
                    "PERSONAL BEST (" + CategoryModule.Selected.Name.ToUpperInvariant() +
                    (pbSeeded ? ", SEEDED)" : ", RANDOM)"), _sectionStyle);
                double categoryPb = RunStats.CategoryPbSeconds(menuCategory, pbSeeded);
                GUILayout.Label(
                    categoryPb > 0d
                        ? "PB   " + TimerModule.Format(categoryPb)
                        : "No PB yet.", _labelStyle);
                GUILayout.Label(
                    "Attempts " + RunStats.CategoryAttempts(menuCategory, pbSeeded) +
                    "   Finished " + RunStats.CategoryFinished(menuCategory, pbSeeded),
                    _labelStyle);
            }

            GUILayout.Label(
                pbSeeded ? "PERSONAL BEST (SEEDED)" : "PERSONAL BEST (RANDOM)", _sectionStyle);
            if (RunStats.HasPb(pbSeeded))
            {
                GUILayout.Label(
                    "PB   " + TimerModule.Format(RunStats.PbTotalSeconds(pbSeeded)) +
                    "   (" + RunStats.PbFloorCount(pbSeeded) + " floors)", _labelStyle);
            }
            else
            {
                GUILayout.Label("No PB yet.", _labelStyle);
            }

            if (RunStats.BestSegmentCount(pbSeeded) > 0)
            {
                GUILayout.Label(
                    "Sum of best   " + TimerModule.Format(RunStats.SumOfBestSeconds(pbSeeded)) +
                    "   (" + RunStats.BestSegmentCount(pbSeeded) + " floors)", _labelStyle);
            }

            GUILayout.Label(
                "Attempts " + RunStats.Attempts(pbSeeded) +
                "   Resets " + RunStats.Resets(pbSeeded) +
                "   Finished " + RunStats.FinishedRuns(pbSeeded), _labelStyle);

            if (TimerModule.RunFinished && (TimerModule.Splits.Count > 0 || TimerModule.CategoryFinished))
            {
                GUILayout.Space(8f);
                GUILayout.Label("RUN SUMMARY", _sectionStyle);
                if (TimerModule.RunCategoryKey != "escape")
                {
                    GUILayout.Label(
                        "Category   " + CategoryModule.ByKey(TimerModule.RunCategoryKey).Name +
                        (TimerModule.CategoryFinished ? "   FINISHED" : "   not finished"),
                        _labelStyle);
                }

                GUILayout.Label("Total   " + TimerModule.Format(TimerModule.TotalSeconds), _labelStyle);
                GUILayout.Label(
                    TimerModule.RunSeeded
                        ? "Seed   " + TimerModule.RunMasterSeed
                        : "Seed   random", _labelStyle);
                if (TimerModule.RunLegitOnly)
                {
                    GUILayout.Label("Legit Only   practice locked", _labelStyle);
                }
                GUILayout.Label(
                    "Best floor   " + TimerModule.Format(TimerModule.BestFloorSeconds) +
                    "   Worst floor   " + TimerModule.Format(TimerModule.WorstFloorSeconds), _labelStyle);
                GUILayout.Label(
                    "Average floor   " + TimerModule.Format(TimerModule.AverageFloorSeconds), _labelStyle);
                if (TimerModule.LastRunWasNewPb)
                {
                    GUILayout.Label("NEW PB", _splitGoldStyle);
                }
                else if (TimerModule.LastRunHasPbDelta)
                {
                    GUILayout.Label(
                        "Delta vs PB   " + TimerModule.FormatDelta(TimerModule.LastRunPbDeltaSeconds),
                        TimerModule.LastRunPbDeltaSeconds < 0d ? _splitAheadStyle : _splitBehindStyle);
                }
            }

            GUILayout.Space(8f);
            GUILayout.Label("SPLITS", _sectionStyle);
            if (TimerModule.Splits.Count == 0)
            {
                GUILayout.Label("No splits yet.", _labelStyle);
            }
            else
            {
                foreach (TimerModule.Split split in TimerModule.Splits)
                {
                    string line =
                        "Floor " + split.Floor + "   " + TimerModule.Format(split.FloorSeconds) +
                        "   (total " + TimerModule.Format(split.TotalSeconds) + ")";
                    if (split.Skipped)
                    {
                        line += "   skipped";
                    }

                    if (split.Practice)
                    {
                        line += "   practice";
                    }
                    else if (split.IsGold)
                    {
                        line += "   GOLD";
                    }

                    if (split.HasDelta && ModConfig.TimerShowDelta.Value)
                    {
                        line += "   " + TimerModule.FormatDelta(split.DeltaSeconds);
                    }

                    GUIStyle style = split.IsGold ? _splitGoldStyle
                        : split.HasDelta && split.DeltaSeconds < 0d ? _splitAheadStyle
                        : split.HasDelta && split.DeltaSeconds > 0d ? _splitBehindStyle
                        : _labelStyle;
                    GUILayout.Label(line, style);
                }
            }

            GUILayout.Space(8f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Reset Timer", _buttonStyle, GUILayout.Height(24f)))
            {
                TimerModule.Reset();
            }

            if (GUILayout.Button("Copy Result", _buttonStyle, GUILayout.Height(24f)))
            {
                GUIUtility.systemCopyBuffer = TimerModule.BuildResultText();
                SpeedrunModPlugin.Log.LogInfo("Timer: result text copied to the clipboard.");
            }

            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Export LiveSplit", _buttonStyle, GUILayout.Height(24f)))
            {
                try
                {
                    RunStats.ExportLiveSplit(SeedModule.Active);
                }
                catch (Exception ex)
                {
                    SpeedrunModPlugin.Log.LogWarning("Stats: LiveSplit export failed: " + ex.Message);
                }
            }

            if (GUILayout.Button("Clear PB and History", _buttonStyle, GUILayout.Height(24f)))
            {
                RunStats.ClearAll();
            }

            GUILayout.EndHorizontal();

            GUILayout.Space(8f);
            GUILayout.Label(
                "Hotkeys: " + ModConfig.SplitKey.Value + " split, " +
                ModConfig.UndoSplitKey.Value + " undo, " +
                ModConfig.SkipSplitKey.Value + " skip, " +
                ModConfig.QuickResetKey.Value + " reset.", _labelStyle);
            GUILayout.Label("Splits and PB save in the BepInEx config folder.", _labelStyle);
            GUILayout.EndScrollView();
        }


        private void DrawPracticeTab()
        {
            _practiceScroll = GUILayout.BeginScrollView(_practiceScroll);
            GUILayout.Label("PRACTICE", _sectionStyle);
            GUILayout.Label(
                PracticeModule.LegitOnly
                    ? "Legit Only: practice locked, seeds allowed."
                    : PracticeModule.LegitOff
                        ? "LEGIT: OFF latched. PB safe. Restart game to clear."
                        : "Any practice tool latches LEGIT: OFF. PB stays safe.",
                PracticeModule.LegitOff ? _legitOffStyle : _labelStyle);
            GUILayout.Space(6f);

            // Greyed out under Legit Only; the action-level guard in
            // PracticeModule is authoritative, hotkeys included.
            GUI.enabled = !PracticeModule.LegitOnly;

            if (GUILayout.Button(
                    "Skip Floor (" + ModConfig.PracticeSkipKey.Value + ")", _buttonStyle, GUILayout.Height(30f)))
            {
                PracticeModule.SkipFloor();
            }
            GUILayout.Label("Next floor via elevator, host only.", _labelStyle);

            GUILayout.Space(6f);
            GUILayout.Label("JUMP TO FLOOR", _sectionStyle);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Floor", _labelStyle, GUILayout.Width(110f));
            float targetSlider = GUILayout.HorizontalSlider(_practiceTargetFloor, 1f, 24f);
            _practiceTargetFloor = Mathf.Clamp(Mathf.RoundToInt(targetSlider), 1, 24);
            GUILayout.Label(_practiceTargetFloor.ToString(), _valueStyle, GUILayout.Width(44f));
            GUILayout.EndHorizontal();

            if (GUILayout.Button("Jump to Floor " + _practiceTargetFloor, _buttonStyle, GUILayout.Height(30f)))
            {
                PracticeModule.JumpToFloor(_practiceTargetFloor);
            }
            GUILayout.Label("Go to the chosen floor, host only.", _labelStyle);

            GUILayout.Space(6f);
            GUILayout.Label("RESTART AND TELEPORT", _sectionStyle);
            if (GUILayout.Button("Restart Floor (same seed)", _buttonStyle, GUILayout.Height(30f)))
            {
                PracticeModule.RestartFloor();
            }
            GUILayout.Label("Same seed and layout, host only.", _labelStyle);
            if (GUILayout.Button("Teleport to Fuse Box", _buttonStyle, GUILayout.Height(30f)))
            {
                PracticeModule.TeleportToFuseBox();
            }
            GUILayout.Label("Stand in front of the fuse box.", _labelStyle);

            GUILayout.Space(6f);
            GUILayout.Label("FUSES", _sectionStyle);
            int? fuses = PracticeModule.CurrentFuses();
            GUILayout.Label(
                "Fuses now: " + (fuses.HasValue ? fuses.Value.ToString() : "no session"), _labelStyle);
            if (GUILayout.Button("Give Fuses (999)", _buttonStyle, GUILayout.Height(30f)))
            {
                PracticeModule.GiveFuses();
            }
            GUILayout.Label("Set fuses to 999, host only.", _labelStyle);

            GUILayout.Space(6f);
            GUILayout.Label("GOD MODE AND SPRINT", _sectionStyle);
            bool god = GUILayout.Toggle(PracticeModule.GodMode, "  God Mode", _toggleStyle);
            if (god != PracticeModule.GodMode)
            {
                PracticeModule.SetGodMode(god);
            }
            GUILayout.Label("Your deaths are blocked. Best as host.", _labelStyle);
            bool sprint = GUILayout.Toggle(
                PracticeModule.InfiniteSprint, "  Infinite Sprint", _toggleStyle);
            if (sprint != PracticeModule.InfiniteSprint)
            {
                PracticeModule.SetInfiniteSprint(sprint);
            }
            GUILayout.Label("Stamina stays full.", _labelStyle);

            GUILayout.Space(6f);
            GUILayout.Label("FLY AND NOCLIP", _sectionStyle);
            bool fly = GUILayout.Toggle(
                PracticeModule.Fly, "  Fly (" + ModConfig.PracticeFlyKey.Value + ")", _toggleStyle);
            if (fly != PracticeModule.Fly)
            {
                PracticeModule.SetFly(fly);
            }
            bool noclip = GUILayout.Toggle(
                PracticeModule.Noclip,
                "  Noclip (" + ModConfig.PracticeNoclipKey.Value + ")", _toggleStyle);
            if (noclip != PracticeModule.Noclip)
            {
                PracticeModule.SetNoclip(noclip);
            }
            GUILayout.BeginHorizontal();
            GUILayout.Label("Fly Speed", _labelStyle, GUILayout.Width(110f));
            float flySpeed = GUILayout.HorizontalSlider(
                Mathf.Clamp(ModConfig.PracticeFlySpeed.Value, 2f, 30f), 2f, 30f);
            if (Mathf.Abs(flySpeed - ModConfig.PracticeFlySpeed.Value) > 0.01f)
            {
                ModConfig.PracticeFlySpeed.Value = flySpeed;
                TouchConfig();
            }
            GUILayout.Label(
                Mathf.Clamp(ModConfig.PracticeFlySpeed.Value, 2f, 30f).ToString("0.0"),
                _valueStyle, GUILayout.Width(44f));
            GUILayout.EndHorizontal();
            GUILayout.Label("Fly: Space up, Ctrl down, Shift boost.", _labelStyle);
            GUILayout.Label("Noclip: through walls. Exit geometry before off.", _labelStyle);

            GUILayout.Space(6f);
            GUILayout.Label("MONSTERS", _sectionStyle);
            if (GUILayout.Button("Kill All Monsters", _buttonStyle, GUILayout.Height(30f)))
            {
                PracticeModule.KillAllMonsters();
            }
            GUILayout.Label("Despawn all now, spawns resume. Host only.", _labelStyle);
            bool noMonsters = GUILayout.Toggle(
                PracticeModule.NoMonsters, "  No Monsters", _toggleStyle);
            if (noMonsters != PracticeModule.NoMonsters)
            {
                PracticeModule.SetNoMonsters(noMonsters);
            }
            GUILayout.Label("No spawns while on, host only.", _labelStyle);

            GUI.enabled = true;

            string message = PracticeModule.Message;
            if (message != null)
            {
                GUILayout.Space(6f);
                GUILayout.Label(message, _valueStyle);
            }

            GUILayout.Space(6f);
            GUILayout.Label("Hotkeys change in the BepInEx config.", _labelStyle);
            GUILayout.EndScrollView();
        }

        private void DrawSpeedrunToggle(string label, ConfigEntry<bool> entry)
        {
            bool value = GUILayout.Toggle(entry.Value, label, _toggleStyle);
            if (value != entry.Value)
            {
                entry.Value = value;
                TouchConfig();
                FlushConfig();
            }
        }

        /// <summary>
        /// Double timer overlay: total run time on top, current floor time below,
        /// finished splits under that. Display only, drawn also while the menu is closed.
        /// </summary>
        private float MeasureLine(string text, GUIStyle style)
        {
            _measureContent.text = text;
            return style.CalcSize(_measureContent).x;
        }

        private void DrawTimerOverlay()
        {
            if (!ModConfig.TimerOverlay.Value || !TimerModule.OverlayVisible)
            {
                return;
            }

            float scale = Mathf.Clamp(ModConfig.TimerScale.Value, 0.70f, 1.50f);

            // Font sizes first: every line below is measured with its real style,
            // so the panel width follows the text instead of a fixed guess.
            _timerTotalStyle.fontSize = Mathf.RoundToInt(22f * scale);
            _timerFloorStyle.fontSize = Mathf.RoundToInt(15f * scale);
            _timerSplitStyle.fontSize = Mathf.RoundToInt(13f * scale);
            _timerSplitAheadStyle.fontSize = Mathf.RoundToInt(13f * scale);
            _timerSplitBehindStyle.fontSize = Mathf.RoundToInt(13f * scale);
            _timerSplitGoldStyle.fontSize = Mathf.RoundToInt(13f * scale);
            _timerStampStyle.fontSize = Mathf.RoundToInt(11f * scale);
            _timerStampOffStyle.fontSize = Mathf.RoundToInt(11f * scale);

            // Overlay shows only the last N splits, the run can reach about 24 floors.
            int splitRows = ModConfig.TimerSplits.Value
                ? Math.Min(TimerModule.Splits.Count, Math.Max(1, ModConfig.TimerSplitRows.Value))
                : 0;
            int firstSplit = TimerModule.Splits.Count - splitRows;

            bool showStamp = ModConfig.TimerShowStamp.Value || PracticeModule.Message != null;
            bool categoryRun = TimerModule.RunCategoryKey != "escape";
            double categoryPbSeconds = categoryRun
                ? RunStats.CategoryPbSeconds(TimerModule.RunCategoryKey, TimerModule.RunSeeded)
                : 0d;
            bool showPace = ModConfig.TimerShowDelta.Value && !PracticeModule.LegitOff
                && (categoryRun ? categoryPbSeconds > 0d : RunStats.HasPb(TimerModule.RunSeeded));

            string totalText = TimerModule.Format(TimerModule.TotalSeconds);
            string floorText = TimerModule.CategoryFinished
                ? "FINISHED " + CategoryModule.ByKey(TimerModule.RunCategoryKey).Name.ToUpperInvariant()
                : "FLOOR " + Math.Max(TimerModule.CurrentFloor, 1) + "   " +
                    TimerModule.Format(TimerModule.FloorSeconds);

            string paceText = null;
            GUIStyle paceStyle = _timerSplitStyle;
            if (showPace)
            {
                paceText = "PB " + TimerModule.Format(
                    categoryRun ? categoryPbSeconds : RunStats.PbTotalSeconds(TimerModule.RunSeeded));
                int paceFloor = TimerModule.Splits.Count > 0
                    ? TimerModule.Splits[TimerModule.Splits.Count - 1].Floor
                    : 0;
                if (!categoryRun && paceFloor > 0
                    && RunStats.TryGetPaceDelta(
                        paceFloor, TimerModule.Splits[TimerModule.Splits.Count - 1].TotalSeconds,
                        TimerModule.RunSeeded, out double paceDelta))
                {
                    paceText += "   pace " + TimerModule.FormatDelta(paceDelta);
                    paceStyle = paceDelta < 0d ? _timerSplitAheadStyle
                        : paceDelta > 0d ? _timerSplitBehindStyle
                        : _timerSplitStyle;
                }
            }

            string[] splitTexts = new string[splitRows];
            GUIStyle[] splitStyles = new GUIStyle[splitRows];
            for (int i = 0; i < splitRows; i++)
            {
                TimerModule.Split split = TimerModule.Splits[firstSplit + i];
                string line = "Floor " + split.Floor + "   " +
                    TimerModule.Format(split.FloorSeconds);
                if (split.Skipped)
                {
                    line += "   skipped";
                }

                if (split.Practice)
                {
                    line += "   practice";
                }
                else if (split.IsGold)
                {
                    line += "   GOLD";
                }

                if (split.HasDelta && ModConfig.TimerShowDelta.Value)
                {
                    line += "   " + TimerModule.FormatDelta(split.DeltaSeconds);
                }

                splitTexts[i] = line;
                splitStyles[i] = split.IsGold ? _timerSplitGoldStyle
                    : split.HasDelta && split.DeltaSeconds < 0d ? _timerSplitAheadStyle
                    : split.HasDelta && split.DeltaSeconds > 0d ? _timerSplitBehindStyle
                    : _timerSplitStyle;
            }

            string stampText = null;
            GUIStyle stampStyle = PracticeModule.LegitOff ? _timerStampOffStyle : _timerStampStyle;
            if (showStamp)
            {
                string stamp = "v" + PluginInfo.Version + " | " + PresetName() +
                    (PracticeModule.LegitOff ? " | LEGIT: OFF" : " | LEGIT: ON") +
                    (TimerModule.RunLegitOnly ? " | LEGIT ONLY" : string.Empty) +
                    (TimerModule.RunSeeded
                        ? " | SEED " + TimerModule.RunMasterSeed
                        : " | SEED random") +
                    (TimerModule.RunCategoryKey != "escape"
                        ? " | " + CategoryModule.ByKey(TimerModule.RunCategoryKey).Name.ToUpperInvariant()
                        : string.Empty) +
                    PracticeModule.ActiveFlags;
                if (ModConfig.TimerShowFps.Value)
                {
                    stamp += " | FPS " + _fpsText;
                }

                stampText = PracticeModule.Message ?? stamp;
            }

            // Panel width from the longest measured line plus side padding,
            // at least the classic base width, capped to the screen.
            float sidePad = 10f * scale;
            float longest = MeasureLine(totalText, _timerTotalStyle);
            longest = Math.Max(longest, MeasureLine(floorText, _timerFloorStyle));
            if (paceText != null)
            {
                longest = Math.Max(longest, MeasureLine(paceText, paceStyle));
            }

            for (int i = 0; i < splitRows; i++)
            {
                longest = Math.Max(longest, MeasureLine(splitTexts[i], splitStyles[i]));
            }

            float stampMeasured = stampText != null ? MeasureLine(stampText, stampStyle) : 0f;
            longest = Math.Max(longest, stampMeasured);

            float maxWidth = Math.Max(120f, Screen.width - 20f);
            float width = Math.Min(maxWidth, Math.Max(260f * scale, longest + sidePad * 2f));
            float innerWidth = width - sidePad * 2f;

            // Only when the screen cap cuts the stamp short does it wrap,
            // and the row grows to the wrapped height.
            float stampRow = 0f;
            if (stampText != null)
            {
                stampStyle.wordWrap = stampMeasured > innerWidth;
                _measureContent.text = stampText;
                stampRow = Math.Max(16f * scale, stampStyle.CalcHeight(_measureContent, innerWidth));
            }

            float topPad = 6f * scale;
            float totalRow = 26f * scale;
            float floorRow = 22f * scale;
            float paceRow = showPace ? 18f * scale : 0f;
            float splitRow = 18f * scale;
            float bottomPad = 8f * scale;
            float height = topPad + totalRow + floorRow + paceRow + splitRows * splitRow + stampRow + bottomPad;

            int corner = Mathf.Clamp(ModConfig.TimerCorner.Value, 0, 3);
            float rectX = corner == 1 || corner == 3 ? 10f : Screen.width - width - 10f;
            float rectY = corner >= 2 ? Screen.height - height - 10f : 10f;
            rectX = Mathf.Clamp(rectX, 10f, Math.Max(10f, Screen.width - width - 10f));
            rectY = Mathf.Clamp(rectY, 10f, Math.Max(10f, Screen.height - height - 10f));
            Rect rect = new Rect(rectX, rectY, width, height);

            Color previousColor = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp(ModConfig.TimerOpacity.Value, 0.20f, 1f) / 0.65f);
            GUI.DrawTexture(rect, _overlayTexture);
            GUI.color = previousColor;

            float x = rect.x + sidePad;
            float y = rect.y + topPad;
            GUI.Label(new Rect(x, y, innerWidth, totalRow), totalText, _timerTotalStyle);
            y += totalRow;
            GUI.Label(new Rect(x, y, innerWidth, floorRow), floorText, _timerFloorStyle);
            y += floorRow;

            if (paceText != null)
            {
                GUI.Label(new Rect(x, y, innerWidth, paceRow), paceText, paceStyle);
                y += paceRow;
            }

            for (int i = 0; i < splitRows; i++)
            {
                GUI.Label(new Rect(x, y, innerWidth, splitRow), splitTexts[i], splitStyles[i]);
                y += splitRow;
            }

            if (stampText != null)
            {
                GUI.Label(new Rect(x, y, innerWidth, stampRow), stampText, stampStyle);
            }

            DrawKillToasts(rect, corner, scale);
        }

        /// <summary>
        /// Kill and death toasts under the timer panel, aligned to its corner.
        /// Each line lives 5 seconds and fades in the last half second.
        /// </summary>
        private void DrawKillToasts(Rect panel, int corner, float scale)
        {
            if (!ModConfig.TimerKillToast.Value)
            {
                return;
            }

            System.Collections.Generic.List<CategoryModule.Toast> toasts =
                CategoryModule.ActiveToasts();
            if (toasts.Count == 0)
            {
                return;
            }

            float sidePad = 10f * scale;
            float rowHeight = 20f * scale;
            float longest = 0f;
            foreach (CategoryModule.Toast toast in toasts)
            {
                longest = Math.Max(longest, MeasureLine(toast.Text, _timerSplitStyle));
            }

            float maxWidth = Math.Max(120f, Screen.width - 20f);
            float width = Math.Min(maxWidth, longest + sidePad * 2f);
            bool leftSide = corner == 1 || corner == 3;
            float toastX = leftSide ? panel.x : panel.x + panel.width - width;
            toastX = Mathf.Clamp(toastX, 10f, Math.Max(10f, Screen.width - width - 10f));
            float gap = 4f * scale;
            float startY = corner >= 2
                ? panel.y - gap - toasts.Count * rowHeight
                : panel.y + panel.height + gap;
            startY = Mathf.Clamp(
                startY, 10f, Math.Max(10f, Screen.height - toasts.Count * rowHeight - 10f));

            float now = Time.unscaledTime;
            for (int i = 0; i < toasts.Count; i++)
            {
                float remaining = toasts[i].ExpiresAt - now;
                float alpha = Mathf.Clamp01(remaining / 0.5f);
                Rect row = new Rect(toastX, startY + i * rowHeight, width, rowHeight);
                Color previous = GUI.color;
                GUI.color = new Color(1f, 1f, 1f,
                    alpha * Mathf.Clamp(ModConfig.TimerOpacity.Value, 0.20f, 1f) / 0.65f);
                GUI.DrawTexture(row, _overlayTexture);
                GUI.color = new Color(1f, 1f, 1f, alpha);
                GUI.Label(
                    new Rect(row.x + sidePad, row.y + 2f * scale,
                        width - sidePad * 2f, rowHeight - 4f * scale),
                    toasts[i].Text, _timerSplitStyle);
                GUI.color = previous;
            }
        }

        private void DrawAccentLine()
        {
            Rect line = GUILayoutUtility.GetRect(1f, 2f, GUILayout.ExpandWidth(true));
            GUI.DrawTexture(line, _accentTexture);
        }

        private void UpdateFpsSample()
        {
            float now = Time.unscaledTime;
            if (_fpsSampleTime <= 0f)
            {
                _fpsSampleTime = now;
                _framesSinceSample = 0;
                return;
            }

            _framesSinceSample++;
            float elapsed = now - _fpsSampleTime;
            if (elapsed < FpsSampleSeconds)
            {
                return;
            }

            _fps = _framesSinceSample / elapsed;
            _framesSinceSample = 0;
            _fpsSampleTime = now;
            _fpsText = Mathf.RoundToInt(_fps).ToString();
            _frameTimeText = (1000f / Mathf.Max(_fps, 0.001f)).ToString("0.0");
        }

        private void TouchConfig()
        {
            _configDirty = true;
        }

        private void FlushConfig()
        {
            if (!_configDirty)
            {
                return;
            }

            ModConfig.Save();
            _configDirty = false;
            _lastConfigSaveTime = Time.unscaledTime;
        }

        private void FlushConfigIfDue()
        {
            if (_configDirty && Time.unscaledTime - _lastConfigSaveTime >= 1f)
            {
                FlushConfig();
            }
        }

        private void SetOpen(bool open)
        {
            if (_isOpen == open)
            {
                return;
            }

            _isOpen = open;

            if (open)
            {
                _previousLockState = Cursor.lockState;
                _previousCursorVisible = Cursor.visible;
                _cursorCaptured = true;
                ReleaseCursor();
                SpeedrunModPlugin.Log.LogInfo("Menu opened (cursor released).");
            }
            else
            {
                RestoreCursor();
                FlushConfig();
                SpeedrunModPlugin.Log.LogInfo("Menu closed (cursor restored).");
            }
        }

        private static void ReleaseCursor()
        {
            if (Cursor.lockState != CursorLockMode.None)
            {
                Cursor.lockState = CursorLockMode.None;
            }

            if (!Cursor.visible)
            {
                Cursor.visible = true;
            }
        }

        private void RestoreCursor()
        {
            if (!_cursorCaptured)
            {
                return;
            }

            Cursor.lockState = _previousLockState;
            Cursor.visible = _previousCursorVisible;
            _cursorCaptured = false;
        }

        private void EnsureStyles()
        {
            if (_windowStyle != null)
            {
                return;
            }

            _windowStyle = new GUIStyle(GUI.skin.window);
            _windowStyle.normal.background = _panelTexture;
            _windowStyle.normal.textColor = AccentColor;
            _windowStyle.onNormal.background = _panelTexture;
            _windowStyle.onNormal.textColor = AccentColor;
            _windowStyle.border = new RectOffset(6, 6, 6, 6);
            _windowStyle.padding = new RectOffset(12, 12, 10, 10);
            _windowStyle.fontStyle = FontStyle.Bold;
            _windowStyle.fontSize = 12;

            _titleStyle = new GUIStyle(GUI.skin.label);
            _titleStyle.fontSize = 13;
            _titleStyle.fontStyle = FontStyle.Bold;
            _titleStyle.normal.textColor = AccentColor;

            _infoStyle = new GUIStyle(GUI.skin.label);
            _infoStyle.fontSize = 12;
            _infoStyle.normal.textColor = TextColor;

            _legitStyle = new GUIStyle(GUI.skin.label);
            _legitStyle.fontSize = 12;
            _legitStyle.fontStyle = FontStyle.Bold;
            _legitStyle.normal.textColor = LegitColor;

            _legitOffStyle = new GUIStyle(_legitStyle);
            _legitOffStyle.normal.textColor = AccentColor;

            _sectionStyle = new GUIStyle(GUI.skin.label);
            _sectionStyle.fontSize = 10;
            _sectionStyle.normal.textColor = MutedColor;

            _labelStyle = new GUIStyle(GUI.skin.label);
            _labelStyle.fontSize = 12;
            _labelStyle.normal.textColor = TextColor;

            _valueStyle = new GUIStyle(GUI.skin.label);
            _valueStyle.fontSize = 12;
            _valueStyle.fontStyle = FontStyle.Bold;
            _valueStyle.normal.textColor = AccentColor;

            _textFieldStyle = new GUIStyle(GUI.skin.textField);
            _textFieldStyle.fontSize = 12;
            _textFieldStyle.normal.textColor = TextColor;
            _textFieldStyle.focused.textColor = TextColor;

            _toggleStyle = new GUIStyle(GUI.skin.toggle);
            _toggleStyle.fontSize = 12;
            _toggleStyle.normal.textColor = TextColor;
            _toggleStyle.onNormal.textColor = TextColor;
            _toggleStyle.hover.textColor = AccentColor;
            _toggleStyle.onHover.textColor = AccentColor;

            _masterToggleStyle = new GUIStyle(_toggleStyle);
            _masterToggleStyle.fontSize = 14;
            _masterToggleStyle.fontStyle = FontStyle.Bold;
            _masterToggleStyle.normal.textColor = AccentColor;
            _masterToggleStyle.onNormal.textColor = AccentColor;

            _buttonStyle = new GUIStyle(GUI.skin.button);
            _buttonStyle.fontSize = 11;
            _buttonStyle.normal.background = _buttonTexture;
            _buttonStyle.normal.textColor = TextColor;
            _buttonStyle.hover.background = _buttonHoverTexture;
            _buttonStyle.hover.textColor = AccentColor;
            _buttonStyle.active.background = _accentTexture;
            _buttonStyle.active.textColor = Color.white;
            _buttonStyle.onNormal.background = _accentTexture;
            _buttonStyle.onNormal.textColor = Color.white;

            _overlayStyle = new GUIStyle(GUI.skin.label);
            _overlayStyle.fontSize = 12;
            _overlayStyle.fontStyle = FontStyle.Bold;
            _overlayStyle.normal.textColor = TextColor;

            _timerTotalStyle = new GUIStyle(GUI.skin.label);
            _timerTotalStyle.fontSize = 22;
            _timerTotalStyle.fontStyle = FontStyle.Bold;
            _timerTotalStyle.normal.textColor = TextColor;

            _timerFloorStyle = new GUIStyle(GUI.skin.label);
            _timerFloorStyle.fontSize = 15;
            _timerFloorStyle.fontStyle = FontStyle.Bold;
            _timerFloorStyle.normal.textColor = AccentColor;

            _timerSplitStyle = new GUIStyle(GUI.skin.label);
            _timerSplitStyle.fontSize = 13;
            _timerSplitStyle.fontStyle = FontStyle.Bold;
            _timerSplitStyle.normal.textColor = new Color(0.85f, 0.88f, 0.92f, 1f);

            _timerSplitAheadStyle = new GUIStyle(_timerSplitStyle);
            _timerSplitAheadStyle.normal.textColor = LegitColor;

            _timerSplitBehindStyle = new GUIStyle(_timerSplitStyle);
            _timerSplitBehindStyle.normal.textColor = AccentColor;

            _timerSplitGoldStyle = new GUIStyle(_timerSplitStyle);
            _timerSplitGoldStyle.normal.textColor = new Color32(0xFF, 0xD7, 0x4D, 0xFF);

            _timerStampStyle = new GUIStyle(GUI.skin.label);
            _timerStampStyle.fontSize = 11;
            _timerStampStyle.fontStyle = FontStyle.Bold;
            _timerStampStyle.normal.textColor = MutedColor;

            // Red stamp keeps the stamp font size. Drawing it with the split style
            // (13 px instead of 11 px) made the LEGIT: OFF stamp wider than the panel.
            _timerStampOffStyle = new GUIStyle(_timerStampStyle);
            _timerStampOffStyle.normal.textColor = AccentColor;

            // Overlay lines never wrap on their own and never clip: the panel is
            // sized from measured text, overflow is only a safety net.
            foreach (GUIStyle style in new[]
            {
                _timerTotalStyle, _timerFloorStyle, _timerSplitStyle,
                _timerSplitAheadStyle, _timerSplitBehindStyle, _timerSplitGoldStyle,
                _timerStampStyle, _timerStampOffStyle,
            })
            {
                style.wordWrap = false;
                style.clipping = TextClipping.Overflow;
            }

            _splitAheadStyle = new GUIStyle(_labelStyle);
            _splitAheadStyle.normal.textColor = LegitColor;

            _splitBehindStyle = new GUIStyle(_labelStyle);
            _splitBehindStyle.normal.textColor = AccentColor;

            _splitGoldStyle = new GUIStyle(_labelStyle);
            _splitGoldStyle.fontStyle = FontStyle.Bold;
            _splitGoldStyle.normal.textColor = new Color32(0xFF, 0xD7, 0x4D, 0xFF);
        }

        private static Texture2D CreateColorTexture(Color color)
        {
            Texture2D texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            texture.SetPixel(0, 0, color);
            texture.Apply();
            texture.hideFlags = HideFlags.HideAndDontSave;
            return texture;
        }

        private void OnDestroy()
        {
            if (_instance == this)
            {
                _instance = null;
            }

            // Never leave the cursor in a menu-specific state if the object goes away.
            RestoreCursor();
            FlushConfig();

            DestroyTexture(ref _panelTexture);
            DestroyTexture(ref _buttonTexture);
            DestroyTexture(ref _buttonHoverTexture);
            DestroyTexture(ref _accentTexture);
            DestroyTexture(ref _overlayTexture);
        }

        private static void DestroyTexture(ref Texture2D texture)
        {
            if (texture != null)
            {
                Destroy(texture);
                texture = null;
            }
        }
    }
}
