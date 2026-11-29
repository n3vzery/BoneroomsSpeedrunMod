using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace BoneroomsSpeedrunMod
{
    /// <summary>
    /// Applies and restores the speedrun graphics settings. It only changes render and quality state:
    /// gameplay, physics, RNG, timers, Preferences.xml and the CustomGrabPassRendererFeature are never touched.
    /// </summary>
    public static class GraphicsModule
    {
        private const float MinRenderScale = 0.50f;
        private const float MaxRenderScale = 1.00f;
        private const int PotatoTextureMipmapLimit = 3;
        private const float PotatoLodBias = 0.25f;

        // URP's ShadowResolution enum starts at 256, which is the smallest shadow map this build can use.
        private const int MinShadowmapResolution = 256;

        private static readonly Dictionary<Light, LightShadows> LightShadowOriginals = new Dictionary<Light, LightShadows>();
        private static readonly Dictionary<Camera, CameraOriginals> CameraStates = new Dictionary<Camera, CameraOriginals>();
        private static readonly Dictionary<UniversalRenderPipelineAsset, float> RenderScaleOriginals = new Dictionary<UniversalRenderPipelineAsset, float>();
        private static readonly Dictionary<UniversalRenderPipelineAsset, UrpShadowSnapshot> UrpShadowOriginals = new Dictionary<UniversalRenderPipelineAsset, UrpShadowSnapshot>();
        private static readonly Color FullbrightAmbientColor = new Color(0.9f, 0.9f, 0.9f, 1f);

        private static QualitySnapshot _quality;
        private static bool _qualityCaptured;

        private static PropertyInfo _renderScaleProperty;
        private static bool _renderScalePropertyChecked;

        // URP rejects a cascade count below 1, so the rejection is remembered instead of retried every pass.
        private static bool _urpCascadeZeroRejected;
        private static bool _renderHookRegistered;

        private static bool _fullbrightCaptured;
        private static bool _fullbrightActive;
        private static AmbientMode _originalAmbientMode;
        private static Color _originalAmbientLight;

        private struct CameraOriginals
        {
            public bool RenderPostProcessing;
            public AntialiasingMode Antialiasing;
        }

        /// <summary>Every quality value the module can change, captured once before the first apply.</summary>
        private sealed class QualitySnapshot
        {
            public UnityEngine.ShadowQuality Shadows;
            public float ShadowDistance;
            public int TextureMipmapLimit;
            public AnisotropicFiltering AnisotropicFiltering;
            public int AntiAliasing;
            public int PixelLightCount;
            public float LodBias;
            public bool SoftParticles;
            public int VSyncCount;
            public int TargetFrameRate;
        }

        /// <summary>Cached URP asset shadow values, restored exactly when the shadow feature is disabled.</summary>
        private sealed class UrpShadowSnapshot
        {
            public float ShadowDistance;
            public int MainLightShadowmapResolution;
            public int AdditionalLightsShadowmapResolution;
            public int ShadowCascadeCount;
            public bool ShadowCascadeCountReduced;
        }

        /// <summary>Applies the selected settings, after restoring whatever is currently disabled.</summary>
        public static void Apply()
        {
            try
            {
                CaptureOriginals();

                bool master = ModConfig.PotatoMode.Value;

                if (master && ModConfig.ShadowsEnabled.Value) ApplyShadows(); else RestoreShadows();
                if (master && ModConfig.TexturesEnabled.Value) ApplyTextures(); else RestoreTextures();
                if (master && ModConfig.RenderScaleEnabled.Value) ApplyRenderScale(); else RestoreRenderScale();
                if (master && ModConfig.PostProcessingEnabled.Value) ApplyPostProcessing(); else RestorePostProcessing();
                if (master && ModConfig.FrameRateEnabled.Value) ApplyFrameRate(); else RestoreFrameRate();
                if (master && ModConfig.ExtrasEnabled.Value) ApplyExtras(); else RestoreExtras();

                // Fullbright is an independent toggle: not gated by the Potato master switch, and restored as soon
                // as its own switch goes off.
                if (ModConfig.Fullbright.Value) ApplyFullbright(); else RestoreFullbright();
            }
            catch (Exception ex)
            {
                SpeedrunModPlugin.Log.LogError("Graphics: apply failed: " + ex);
            }
        }

        /// <summary>Restores every cached value exactly, returning the game to its own settings.</summary>
        public static void Restore()
        {
            try
            {
                RestoreShadows();
                RestoreTextures();
                RestoreRenderScale();
                RestorePostProcessing();
                RestoreFrameRate();
                RestoreExtras();
            }
            catch (Exception ex)
            {
                SpeedrunModPlugin.Log.LogError("Graphics: restore failed: " + ex);
            }
        }

        private static void CaptureOriginals()
        {
            if (_qualityCaptured)
            {
                return;
            }

            _quality = new QualitySnapshot
            {
                Shadows = QualitySettings.shadows,
                ShadowDistance = QualitySettings.shadowDistance,
                TextureMipmapLimit = QualitySettings.globalTextureMipmapLimit,
                AnisotropicFiltering = QualitySettings.anisotropicFiltering,
                AntiAliasing = QualitySettings.antiAliasing,
                PixelLightCount = QualitySettings.pixelLightCount,
                LodBias = QualitySettings.lodBias,
                SoftParticles = QualitySettings.softParticles,
                VSyncCount = QualitySettings.vSyncCount,
                TargetFrameRate = Application.targetFrameRate,
            };

            _qualityCaptured = true;
        }

        private static void ApplyShadows()
        {
            SetShadows(UnityEngine.ShadowQuality.Disable);
            SetShadowDistance(0f);
            ApplyUrpShadowSettings();
            DisableLightShadows();
        }

        private static void RestoreShadows()
        {
            if (!_qualityCaptured)
            {
                return;
            }

            SetShadows(_quality.Shadows);
            SetShadowDistance(_quality.ShadowDistance);
            RestoreUrpShadowSettings();
            RestoreLightShadows();
        }

        /// <summary>
        /// URP does not read QualitySettings.shadowDistance or QualitySettings.shadows, so the active pipeline asset
        /// is flattened too: zero shadow distance, the smallest shadow maps the build offers, and zero cascades when
        /// the URP build accepts that value.
        /// </summary>
        private static void ApplyUrpShadowSettings()
        {
            UniversalRenderPipelineAsset asset = UniversalRenderPipeline.asset;
            if (asset == null)
            {
                SpeedrunModPlugin.Log.LogWarning("Graphics: no active URP asset, URP shadow settings skipped.");
                return;
            }

            if (!UrpShadowOriginals.TryGetValue(asset, out UrpShadowSnapshot originals))
            {
                originals = new UrpShadowSnapshot
                {
                    ShadowDistance = asset.shadowDistance,
                    MainLightShadowmapResolution = asset.mainLightShadowmapResolution,
                    AdditionalLightsShadowmapResolution = asset.additionalLightsShadowmapResolution,
                    ShadowCascadeCount = asset.shadowCascadeCount,
                };
                UrpShadowOriginals[asset] = originals;
            }

            SetUrpShadowDistance(asset, 0f);
            SetUrpShadowmapResolution(asset, true, MinShadowmapResolution);
            SetUrpShadowmapResolution(asset, false, MinShadowmapResolution);

            if (!originals.ShadowCascadeCountReduced)
            {
                TryReduceUrpShadowCascades(asset, originals);
            }
        }

        private static void RestoreUrpShadowSettings()
        {
            if (UrpShadowOriginals.Count == 0)
            {
                return;
            }

            List<UniversalRenderPipelineAsset> destroyed = null;
            foreach (KeyValuePair<UniversalRenderPipelineAsset, UrpShadowSnapshot> pair in UrpShadowOriginals)
            {
                UniversalRenderPipelineAsset asset = pair.Key;
                if (asset == null)
                {
                    (destroyed ??= new List<UniversalRenderPipelineAsset>()).Add(asset);
                    continue;
                }

                SetUrpShadowDistance(asset, pair.Value.ShadowDistance);
                SetUrpShadowmapResolution(asset, true, pair.Value.MainLightShadowmapResolution);
                SetUrpShadowmapResolution(asset, false, pair.Value.AdditionalLightsShadowmapResolution);

                if (pair.Value.ShadowCascadeCountReduced && asset.shadowCascadeCount != pair.Value.ShadowCascadeCount)
                {
                    try
                    {
                        LogChange("URP.shadowCascadeCount", asset.shadowCascadeCount, pair.Value.ShadowCascadeCount);
                        asset.shadowCascadeCount = pair.Value.ShadowCascadeCount;
                    }
                    catch (Exception ex)
                    {
                        SpeedrunModPlugin.Log.LogWarning("Graphics: URP.shadowCascadeCount restore skipped: " + ex.Message);
                    }
                }
            }

            if (destroyed != null)
            {
                foreach (UniversalRenderPipelineAsset asset in destroyed)
                {
                    UrpShadowOriginals.Remove(asset);
                }
            }
        }

        private static void SetUrpShadowDistance(UniversalRenderPipelineAsset asset, float value)
        {
            float current = asset.shadowDistance;
            if (Mathf.Approximately(current, value))
            {
                return;
            }

            LogChange("URP.shadowDistance", current, value);
            asset.shadowDistance = value;
        }

        private static void SetUrpShadowmapResolution(UniversalRenderPipelineAsset asset, bool mainLight, int value)
        {
            int current = mainLight ? asset.mainLightShadowmapResolution : asset.additionalLightsShadowmapResolution;
            if (current == value)
            {
                return;
            }

            LogChange(mainLight ? "URP.mainLightShadowmapResolution" : "URP.additionalLightsShadowmapResolution",
                current, value);

            if (mainLight)
            {
                asset.mainLightShadowmapResolution = value;
            }
            else
            {
                asset.additionalLightsShadowmapResolution = value;
            }
        }

        private static void TryReduceUrpShadowCascades(UniversalRenderPipelineAsset asset, UrpShadowSnapshot originals)
        {
            if (_urpCascadeZeroRejected)
            {
                return;
            }

            try
            {
                int current = asset.shadowCascadeCount;
                if (current == 0)
                {
                    return;
                }

                asset.shadowCascadeCount = 0;
                originals.ShadowCascadeCountReduced = true;
                LogChange("URP.shadowCascadeCount", current, 0);
            }
            catch (ArgumentException)
            {
                _urpCascadeZeroRejected = true;
                SpeedrunModPlugin.Log.LogWarning("Graphics: URP.shadowCascadeCount rejects 0 (URP only allows 1-4); " +
                                                 "leaving it at " + asset.shadowCascadeCount +
                                                 ". shadowDistance=0 and per-light shadows=None carry the setting.");
            }
            catch (Exception ex)
            {
                _urpCascadeZeroRejected = true;
                SpeedrunModPlugin.Log.LogWarning("Graphics: URP.shadowCascadeCount skipped: " + ex.Message);
            }
        }

        /// <summary>Scans every light once and disables realtime shadows, returning how many lights changed.</summary>
        private static int DisableLightShadows()
        {
            int changed = 0;

            try
            {
                foreach (Light light in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                {
                    if (light == null)
                    {
                        continue;
                    }

                    if (!LightShadowOriginals.ContainsKey(light))
                    {
                        LightShadowOriginals[light] = light.shadows;
                    }

                    if (light.shadows != LightShadows.None)
                    {
                        LogChange("Light \"" + light.name + "\".shadows", light.shadows, LightShadows.None);
                        light.shadows = LightShadows.None;
                        changed++;
                    }
                }
            }
            catch (Exception ex)
            {
                SpeedrunModPlugin.Log.LogWarning("Graphics: light scan failed, shadow component skipped: " + ex.Message);
            }

            PruneDestroyedLights();
            return changed;
        }

        private static void RestoreLightShadows()
        {
            if (LightShadowOriginals.Count == 0)
            {
                return;
            }

            try
            {
                foreach (KeyValuePair<Light, LightShadows> pair in LightShadowOriginals)
                {
                    Light light = pair.Key;
                    if (light == null)
                    {
                        continue;
                    }

                    if (light.shadows != pair.Value)
                    {
                        LogChange("Light \"" + light.name + "\".shadows", light.shadows, pair.Value);
                        light.shadows = pair.Value;
                    }
                }
            }
            catch (Exception ex)
            {
                SpeedrunModPlugin.Log.LogWarning("Graphics: light restore failed: " + ex.Message);
            }

            PruneDestroyedLights();
        }

        private static void PruneDestroyedLights()
        {
            if (LightShadowOriginals.Count == 0)
            {
                return;
            }

            List<Light> destroyed = null;
            foreach (Light light in LightShadowOriginals.Keys)
            {
                if (light == null)
                {
                    (destroyed ??= new List<Light>()).Add(light);
                }
            }

            if (destroyed == null)
            {
                return;
            }

            foreach (Light light in destroyed)
            {
                LightShadowOriginals.Remove(light);
            }
        }

        /// <summary>
        /// One-second enforcement pass. DunGen spawns rooms and their lights after the scene hook ran, and
        /// scrLightListMember.Start/ prefsUpdated re-enable shadows from the game prefs, so shadows are re-disabled
        /// here. Deliberately not a per-frame scan.
        /// </summary>
        public static void EnforceShadows()
        {
            if (!ModConfig.PotatoMode.Value || !ModConfig.ShadowsEnabled.Value)
            {
                return;
            }

            try
            {
                UniversalRenderPipelineAsset asset = UniversalRenderPipeline.asset;
                if (asset != null)
                {
                    if (!UrpShadowOriginals.ContainsKey(asset))
                    {
                        ApplyUrpShadowSettings();
                    }
                    else
                    {
                        // Re-assert the asset values in case anything reset them between passes.
                        SetUrpShadowDistance(asset, 0f);
                        SetUrpShadowmapResolution(asset, true, MinShadowmapResolution);
                        SetUrpShadowmapResolution(asset, false, MinShadowmapResolution);
                    }
                }

                int changed = DisableLightShadows();
                if (changed > 0)
                {
                    SpeedrunModPlugin.Log.LogInfo("Graphics: shadow enforcement: disabled shadows on " + changed +
                                                  " light(s) that appeared or were reset after the last apply.");
                }
            }
            catch (Exception ex)
            {
                SpeedrunModPlugin.Log.LogWarning("Graphics: shadow enforcement failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Logs the facts that tell realtime shadows and baked lighting apart. Called after a floor has generated,
        /// not directly on scene load.
        /// </summary>
        public static void LogFloorDiagnostics(string reason)
        {
            try
            {
                Light[] lights = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None);
                int withShadows = 0;
                int point = 0;
                int spot = 0;
                int directional = 0;

                foreach (Light light in lights)
                {
                    if (light == null)
                    {
                        continue;
                    }

                    if (light.shadows != LightShadows.None)
                    {
                        withShadows++;
                    }

                    switch (light.type)
                    {
                        case LightType.Point:
                            point++;
                            break;
                        case LightType.Spot:
                            spot++;
                            break;
                        case LightType.Directional:
                            directional++;
                            break;
                    }
                }

                UniversalRenderPipelineAsset asset = UniversalRenderPipeline.asset;
                string urp = asset == null
                    ? "urp=none"
                    : "urpShadowDistance=" + Format(asset.shadowDistance) +
                      " urpMainShadowmap=" + asset.mainLightShadowmapResolution +
                      " urpAdditionalShadowmap=" + asset.additionalLightsShadowmapResolution +
                      " urpCascades=" + asset.shadowCascadeCount;

                int lightmapCount = LightmapSettings.lightmaps.Length;
                Renderer[] renderers = UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None);
                int lightmapped = 0;
                foreach (Renderer renderer in renderers)
                {
                    if (renderer != null && renderer.lightmapIndex >= 0 && renderer.lightmapIndex < lightmapCount)
                    {
                        lightmapped++;
                    }
                }

                bool baked = lightmapCount > 0 && lightmapped > 0;

                SpeedrunModPlugin.Log.LogInfo("Graphics: diag [" + reason + "] lights=" + lights.Length +
                                              " lightsWithShadows=" + withShadows +
                                              " (point=" + point + " spot=" + spot + " directional=" + directional + ") " +
                                              urp + " lightmaps=" + lightmapCount + " renderers=" + renderers.Length +
                                              " lightmappedRenderers=" + lightmapped + " bakedLighting=" + baked);
            }
            catch (Exception ex)
            {
                SpeedrunModPlugin.Log.LogWarning("Graphics: floor diagnostics failed: " + ex.Message);
            }
        }

        /// <summary>
        /// The game rewrote its own preferences. With Potato Mode off the cached originals must follow, otherwise a
        /// later restore would put the old values back over the user's choice.
        /// </summary>
        public static void OnGamePrefsApplied()
        {
            if (!ModConfig.PotatoMode.Value)
            {
                RecaptureOriginals();
            }

            Apply();
        }

        private static void RecaptureOriginals()
        {
            LightShadowOriginals.Clear();
            UrpShadowOriginals.Clear();
            RenderScaleOriginals.Clear();
            CameraStates.Clear();
            _qualityCaptured = false;
            CaptureOriginals();
            SpeedrunModPlugin.Log.LogInfo("Graphics: game prefs applied while Potato Mode is off; cached originals refreshed.");
        }

        private static void ApplyFullbright()
        {
            if (!_fullbrightCaptured)
            {
                _originalAmbientMode = RenderSettings.ambientMode;
                _originalAmbientLight = RenderSettings.ambientLight;
                _fullbrightCaptured = true;
            }

            _fullbrightActive = true;
            ForceFullbrightAmbient(true);
        }

        private static void RestoreFullbright()
        {
            if (!_fullbrightCaptured)
            {
                _fullbrightActive = false;
                return;
            }

            _fullbrightActive = false;

            if (RenderSettings.ambientMode != _originalAmbientMode)
            {
                LogChange("RenderSettings.ambientMode", RenderSettings.ambientMode, _originalAmbientMode);
                RenderSettings.ambientMode = _originalAmbientMode;
            }

            if (RenderSettings.ambientLight != _originalAmbientLight)
            {
                LogChange("RenderSettings.ambientLight", RenderSettings.ambientLight, _originalAmbientLight);
                RenderSettings.ambientLight = _originalAmbientLight;
            }

            _fullbrightCaptured = false;
        }

        /// <summary>
        /// The game lerps RenderSettings.ambientLight every frame during a match, so the override is re-asserted
        /// right before rendering. Only transitions are logged; the per-frame call is silent.
        /// </summary>
        private static void ForceFullbrightAmbient(bool logChanges)
        {
            if (RenderSettings.ambientMode != AmbientMode.Flat)
            {
                if (logChanges)
                {
                    LogChange("RenderSettings.ambientMode", RenderSettings.ambientMode, AmbientMode.Flat);
                }

                RenderSettings.ambientMode = AmbientMode.Flat;
            }

            if (RenderSettings.ambientLight != FullbrightAmbientColor)
            {
                if (logChanges)
                {
                    LogChange("RenderSettings.ambientLight", RenderSettings.ambientLight, FullbrightAmbientColor);
                }

                RenderSettings.ambientLight = FullbrightAmbientColor;
            }
        }

        /// <summary>Registers the pre-render hook used to keep Fullbright steady. Idempotent.</summary>
        public static void Initialize()
        {
            if (_renderHookRegistered)
            {
                return;
            }

            RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
            _renderHookRegistered = true;
        }

        public static void Shutdown()
        {
            if (!_renderHookRegistered)
            {
                return;
            }

            RenderPipelineManager.beginContextRendering -= OnBeginContextRendering;
            _renderHookRegistered = false;
        }

        private static void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            if (_fullbrightActive)
            {
                ForceFullbrightAmbient(false);
            }
        }

        private static void ApplyTextures()
        {
            SetTextureMipmapLimit(PotatoTextureMipmapLimit);
            SetAnisotropicFiltering(AnisotropicFiltering.Disable);
        }

        private static void RestoreTextures()
        {
            if (!_qualityCaptured)
            {
                return;
            }

            SetTextureMipmapLimit(_quality.TextureMipmapLimit);
            SetAnisotropicFiltering(_quality.AnisotropicFiltering);
        }

        private static void ApplyRenderScale()
        {
            UniversalRenderPipelineAsset asset = UniversalRenderPipeline.asset;
            if (asset == null)
            {
                SpeedrunModPlugin.Log.LogWarning("Graphics: no active URP asset, render scale skipped.");
                return;
            }

            PropertyInfo property = GetRenderScaleProperty();
            if (property == null)
            {
                return;
            }

            try
            {
                if (!RenderScaleOriginals.ContainsKey(asset))
                {
                    RenderScaleOriginals[asset] = (float)property.GetValue(asset);
                }

                float target = Mathf.Clamp(ModConfig.RenderScale.Value, MinRenderScale, MaxRenderScale);
                float current = (float)property.GetValue(asset);
                if (!Mathf.Approximately(current, target))
                {
                    LogChange("URP.renderScale", current, target);
                    property.SetValue(asset, target);
                }
            }
            catch (Exception ex)
            {
                SpeedrunModPlugin.Log.LogWarning("Graphics: render scale skipped: " + ex.Message);
            }
        }

        private static void RestoreRenderScale()
        {
            PropertyInfo property = GetRenderScaleProperty();
            if (property == null)
            {
                return;
            }

            try
            {
                List<UniversalRenderPipelineAsset> destroyed = null;
                foreach (KeyValuePair<UniversalRenderPipelineAsset, float> pair in RenderScaleOriginals)
                {
                    UniversalRenderPipelineAsset asset = pair.Key;
                    if (asset == null)
                    {
                        (destroyed ??= new List<UniversalRenderPipelineAsset>()).Add(asset);
                        continue;
                    }

                    float current = (float)property.GetValue(asset);
                    if (!Mathf.Approximately(current, pair.Value))
                    {
                        LogChange("URP.renderScale", current, pair.Value);
                        property.SetValue(asset, pair.Value);
                    }
                }

                if (destroyed != null)
                {
                    foreach (UniversalRenderPipelineAsset asset in destroyed)
                    {
                        RenderScaleOriginals.Remove(asset);
                    }
                }
            }
            catch (Exception ex)
            {
                SpeedrunModPlugin.Log.LogWarning("Graphics: render scale restore failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Resolves UniversalRenderPipelineAsset.renderScale once. When the property is missing the feature is
        /// skipped with a warning instead of throwing on every menu change.
        /// </summary>
        private static PropertyInfo GetRenderScaleProperty()
        {
            if (_renderScalePropertyChecked)
            {
                return _renderScaleProperty;
            }

            _renderScalePropertyChecked = true;
            _renderScaleProperty = typeof(UniversalRenderPipelineAsset).GetProperty(
                "renderScale",
                BindingFlags.Public | BindingFlags.Instance);

            if (_renderScaleProperty == null || !_renderScaleProperty.CanRead || !_renderScaleProperty.CanWrite)
            {
                _renderScaleProperty = null;
                SpeedrunModPlugin.Log.LogWarning(
                    "Graphics: UniversalRenderPipelineAsset.renderScale is not available in this URP build; render scale is skipped.");
            }

            return _renderScaleProperty;
        }

        private static void ApplyPostProcessing()
        {
            Camera main = Camera.main;
            if (main == null)
            {
                // Normal during a scene load: the new camera is created a frame later and the scene hook retries.
                SpeedrunModPlugin.Log.LogInfo("Graphics: main camera not ready, post-processing deferred.");
                return;
            }

            try
            {
                if (!main.TryGetComponent(out UniversalAdditionalCameraData data))
                {
                    SpeedrunModPlugin.Log.LogWarning("Graphics: main camera has no UniversalAdditionalCameraData, post-processing skipped.");
                    return;
                }

                if (!CameraStates.ContainsKey(main))
                {
                    CameraStates[main] = new CameraOriginals
                    {
                        RenderPostProcessing = data.renderPostProcessing,
                        Antialiasing = data.antialiasing,
                    };
                }

                if (data.renderPostProcessing)
                {
                    LogChange("MainCamera.renderPostProcessing", true, false);
                    data.renderPostProcessing = false;
                }

                if (data.antialiasing != AntialiasingMode.None)
                {
                    LogChange("MainCamera.antialiasing", data.antialiasing, AntialiasingMode.None);
                    data.antialiasing = AntialiasingMode.None;
                }
            }
            catch (Exception ex)
            {
                SpeedrunModPlugin.Log.LogWarning("Graphics: post-processing skipped: " + ex.Message);
            }
        }

        private static void RestorePostProcessing()
        {
            List<Camera> destroyed = null;
            foreach (KeyValuePair<Camera, CameraOriginals> pair in CameraStates)
            {
                Camera camera = pair.Key;
                if (camera == null)
                {
                    (destroyed ??= new List<Camera>()).Add(camera);
                    continue;
                }

                try
                {
                    if (!camera.TryGetComponent(out UniversalAdditionalCameraData data))
                    {
                        continue;
                    }

                    if (data.renderPostProcessing != pair.Value.RenderPostProcessing)
                    {
                        LogChange("MainCamera.renderPostProcessing", data.renderPostProcessing, pair.Value.RenderPostProcessing);
                        data.renderPostProcessing = pair.Value.RenderPostProcessing;
                    }

                    if (data.antialiasing != pair.Value.Antialiasing)
                    {
                        LogChange("MainCamera.antialiasing", data.antialiasing, pair.Value.Antialiasing);
                        data.antialiasing = pair.Value.Antialiasing;
                    }
                }
                catch (Exception ex)
                {
                    SpeedrunModPlugin.Log.LogWarning("Graphics: post-processing restore failed: " + ex.Message);
                }
            }

            if (destroyed != null)
            {
                foreach (Camera camera in destroyed)
                {
                    CameraStates.Remove(camera);
                }
            }
        }

        private static void ApplyFrameRate()
        {
            SetVSyncCount(0);
            SetTargetFrameRate(ModConfig.FpsCap.Value);
        }

        private static void RestoreFrameRate()
        {
            if (!_qualityCaptured)
            {
                return;
            }

            SetVSyncCount(_quality.VSyncCount);
            SetTargetFrameRate(_quality.TargetFrameRate);
        }

        private static void ApplyExtras()
        {
            SetAntiAliasing(0);
            SetPixelLightCount(0);
            SetLodBias(PotatoLodBias);
            SetSoftParticles(false);
        }

        private static void RestoreExtras()
        {
            if (!_qualityCaptured)
            {
                return;
            }

            SetAntiAliasing(_quality.AntiAliasing);
            SetPixelLightCount(_quality.PixelLightCount);
            SetLodBias(_quality.LodBias);
            SetSoftParticles(_quality.SoftParticles);
        }

        private static void SetShadows(UnityEngine.ShadowQuality value)
        {
            if (QualitySettings.shadows == value)
            {
                return;
            }

            LogChange("QualitySettings.shadows", QualitySettings.shadows, value);
            QualitySettings.shadows = value;
        }

        private static void SetShadowDistance(float value)
        {
            if (Mathf.Approximately(QualitySettings.shadowDistance, value))
            {
                return;
            }

            LogChange("QualitySettings.shadowDistance", QualitySettings.shadowDistance, value);
            QualitySettings.shadowDistance = value;
        }

        private static void SetTextureMipmapLimit(int value)
        {
            if (QualitySettings.globalTextureMipmapLimit == value)
            {
                return;
            }

            LogChange("QualitySettings.globalTextureMipmapLimit", QualitySettings.globalTextureMipmapLimit, value);
            QualitySettings.globalTextureMipmapLimit = value;
        }

        private static void SetAnisotropicFiltering(AnisotropicFiltering value)
        {
            if (QualitySettings.anisotropicFiltering == value)
            {
                return;
            }

            LogChange("QualitySettings.anisotropicFiltering", QualitySettings.anisotropicFiltering, value);
            QualitySettings.anisotropicFiltering = value;
        }

        private static void SetAntiAliasing(int value)
        {
            if (QualitySettings.antiAliasing == value)
            {
                return;
            }

            LogChange("QualitySettings.antiAliasing", QualitySettings.antiAliasing, value);
            QualitySettings.antiAliasing = value;
        }

        private static void SetPixelLightCount(int value)
        {
            if (QualitySettings.pixelLightCount == value)
            {
                return;
            }

            LogChange("QualitySettings.pixelLightCount", QualitySettings.pixelLightCount, value);
            QualitySettings.pixelLightCount = value;
        }

        private static void SetLodBias(float value)
        {
            if (Mathf.Approximately(QualitySettings.lodBias, value))
            {
                return;
            }

            LogChange("QualitySettings.lodBias", QualitySettings.lodBias, value);
            QualitySettings.lodBias = value;
        }

        private static void SetSoftParticles(bool value)
        {
            if (QualitySettings.softParticles == value)
            {
                return;
            }

            LogChange("QualitySettings.softParticles", QualitySettings.softParticles, value);
            QualitySettings.softParticles = value;
        }

        private static void SetVSyncCount(int value)
        {
            if (QualitySettings.vSyncCount == value)
            {
                return;
            }

            LogChange("QualitySettings.vSyncCount", QualitySettings.vSyncCount, value);
            QualitySettings.vSyncCount = value;
        }

        private static void SetTargetFrameRate(int value)
        {
            if (Application.targetFrameRate == value)
            {
                return;
            }

            LogChange("Application.targetFrameRate", Application.targetFrameRate, value);
            Application.targetFrameRate = value;
        }

        private static void LogChange(string subject, object before, object after)
        {
            SpeedrunModPlugin.Log.LogInfo("Graphics: " + subject + ": " + Format(before) + " -> " + Format(after));
        }

        private static string Format(object value)
        {
            if (value is float single)
            {
                return single.ToString("0.###", CultureInfo.InvariantCulture);
            }

            if (value is IFormattable formattable)
            {
                return formattable.ToString(null, CultureInfo.InvariantCulture);
            }

            return value == null ? "null" : value.ToString();
        }
    }
}
