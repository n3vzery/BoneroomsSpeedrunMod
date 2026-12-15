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

        private static readonly string[] TabNames = { "Graphics", "Speedrun" };
        private static readonly string[] FpsCapLabels = { "Unlimited", "60", "120", "144", "240" };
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

        private void DrawWindow(int id)
        {
            GUILayout.BeginVertical();

            GUILayout.BeginHorizontal();
            GUILayout.Label(WindowTitle, _titleStyle);
            GUILayout.FlexibleSpace();
            GUILayout.Label("FPS " + _fpsText, _infoStyle);
            GUILayout.Space(10f);
            GUILayout.Label("LEGIT: ON", _legitStyle);
            GUILayout.EndHorizontal();

            DrawAccentLine();

            _activeTab = GUILayout.Toolbar(_activeTab, TabNames, _buttonStyle, GUILayout.Height(24f));
            GUILayout.Space(8f);

            if (_activeTab == 0)
            {
                DrawGraphicsTab();
            }
            else
            {
                DrawSpeedrunTab();
            }

            GUILayout.FlexibleSpace();
            GUILayout.Label("Insert toggles this window. Changes apply immediately and are saved to the BepInEx config.", _sectionStyle);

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

            GUILayout.Space(8f);
            GUILayout.Label("FEATURES", _sectionStyle);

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
            bool fullbright = GUILayout.Toggle(ModConfig.Fullbright.Value, "  Fullbright (flat ambient)", _toggleStyle);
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
            GUILayout.Label("DOUBLE TIMER", _sectionStyle);
            GUILayout.Space(4f);

            bool overlay = GUILayout.Toggle(ModConfig.TimerOverlay.Value, "  Timer Overlay", _toggleStyle);
            if (overlay != ModConfig.TimerOverlay.Value)
            {
                ModConfig.TimerOverlay.Value = overlay;
                TouchConfig();
                FlushConfig();
            }

            bool splits = GUILayout.Toggle(ModConfig.TimerSplits.Value, "  Show Floor Splits", _toggleStyle);
            if (splits != ModConfig.TimerSplits.Value)
            {
                ModConfig.TimerSplits.Value = splits;
                TouchConfig();
                FlushConfig();
            }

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

            GUILayout.Space(8f);
            GUILayout.Label("TOTAL   " + TimerModule.Format(TimerModule.TotalSeconds), _labelStyle);
            GUILayout.Label(
                "FLOOR " + Math.Max(TimerModule.CurrentFloor, 1) + "   " +
                TimerModule.Format(TimerModule.FloorSeconds), _labelStyle);

            GUILayout.Space(8f);
            GUILayout.Label("SPLITS", _sectionStyle);
            if (TimerModule.Splits.Count == 0)
            {
                GUILayout.Label("No finished floors yet. A split is saved when FLOOR CLEARED appears.", _labelStyle);
            }
            else
            {
                foreach (TimerModule.Split split in TimerModule.Splits)
                {
                    GUILayout.Label(
                        "Floor " + split.Floor + "   " + TimerModule.Format(split.FloorSeconds) +
                        "   (total " + TimerModule.Format(split.TotalSeconds) + ")", _labelStyle);
                }
            }

            GUILayout.Space(8f);
            if (GUILayout.Button("Reset Timer", _buttonStyle, GUILayout.Height(24f)))
            {
                TimerModule.Reset();
            }

            GUILayout.Space(8f);
            GUILayout.Label(
                "The floor timer starts when the elevator doors open on a generated floor and stops " +
                "when FLOOR CLEARED appears. The total timer includes results and generation time " +
                "between floors and stops at GAME OVER. Splits are appended to bonerooms-splits.txt " +
                "in the BepInEx config folder.", _labelStyle);
        }

        /// <summary>
        /// Double timer in the top-right corner: total run time on top, current floor time below,
        /// finished splits under that. Display only, drawn also while the menu is closed.
        /// </summary>
        private void DrawTimerOverlay()
        {
            if (!ModConfig.TimerOverlay.Value || !TimerModule.RunActive)
            {
                return;
            }

            // Overlay shows only the last N splits, the run can reach about 24 floors.
            int splitRows = ModConfig.TimerSplits.Value
                ? Math.Min(TimerModule.Splits.Count, Math.Max(1, ModConfig.TimerSplitRows.Value))
                : 0;
            int firstSplit = TimerModule.Splits.Count - splitRows;
            float width = 230f;
            // Height from the actual line count with real padding, so the last split row
            // never sits on the panel edge or under the game HUD below it.
            const float topPad = 6f;
            const float totalRow = 26f;
            const float floorRow = 22f;
            const float splitRow = 18f;
            const float bottomPad = 8f;
            float height = topPad + totalRow + floorRow + splitRows * splitRow + bottomPad;
            Rect rect = new Rect(Screen.width - width - 10f, 10f, width, height);
            GUI.DrawTexture(rect, _overlayTexture);

            float x = rect.x + 10f;
            float innerWidth = width - 20f;
            GUI.Label(new Rect(x, rect.y + topPad, innerWidth, totalRow),
                TimerModule.Format(TimerModule.TotalSeconds), _timerTotalStyle);
            GUI.Label(new Rect(x, rect.y + topPad + totalRow, innerWidth, floorRow),
                "FLOOR " + Math.Max(TimerModule.CurrentFloor, 1) + "   " +
                TimerModule.Format(TimerModule.FloorSeconds), _timerFloorStyle);

            float splitY = rect.y + topPad + totalRow + floorRow;
            for (int i = firstSplit; i < TimerModule.Splits.Count; i++)
            {
                TimerModule.Split split = TimerModule.Splits[i];
                GUI.Label(new Rect(x, splitY, innerWidth, splitRow),
                    "Floor " + split.Floor + "   " + TimerModule.Format(split.FloorSeconds),
                    _timerSplitStyle);
                splitY += splitRow;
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
