using System.Collections;
using BepInEx;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BoneroomsSpeedrunMod
{
    /// <summary>Single source of truth for the plugin identity.</summary>
    internal static class PluginInfo
    {
        internal const string Guid = "com.nevzery.bonerooms.speedrunmod";
        internal const string Name = "Bonerooms Speedrun Mod";
        internal const string Version = "0.7.0";
    }

    /// <summary>BepInEx entry point. Wiring only: behaviour lives in the modules.</summary>
    [BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
    public sealed class SpeedrunModPlugin : BaseUnityPlugin
    {
        internal static SpeedrunModPlugin Instance { get; private set; }
        internal static ManualLogSource Log { get; private set; }

        private Coroutine _diagnosticsCoroutine;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            ModConfig.Initialize(Config);
            RunStats.Initialize();

            // IMGUI window and Insert hotkey. The component lives on the persistent BepInEx manager object.
            gameObject.AddComponent<ModMenuBehaviour>();

            // The pre-render hook keeps Fullbright steady against the game's per-frame ambient light lerp.
            GraphicsModule.Initialize();

            // Graphics re-apply hook: the game reloads scenes for floors and the settings must survive that.
            SceneManager.sceneLoaded += OnSceneLoaded;

            StartCoroutine(ShadowEnforcementLoop());

            if (Patches.Apply())
            {
                Log.LogInfo("Patched applyPrefsToGame, openDoors, startEscapeResults, showEscapeGameover, scrPlayer.FixedUpdate (postfixes), KillPlayerClientRpc (prefix).");
            }
            else
            {
                Log.LogError("Harmony patch failed: " + Patches.FailureReason);
            }

            Log.LogInfo(PluginInfo.Name + " v" + PluginInfo.Version + " loaded. GUID: " + PluginInfo.Guid + ". Press Insert to open the menu.");
        }

        private void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            GraphicsModule.Shutdown();
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            // Apply after the scene exists so newly spawned lights and cameras are covered.
            GraphicsModule.Apply();

            if (Instance != null)
            {
                Instance.StartCoroutine(ReapplyNextFrame());
                Instance.RestartFloorDiagnostics();
            }
        }

        private static IEnumerator ReapplyNextFrame()
        {
            // The scene camera is created during Start, so one frame later is the first safe moment.
            yield return null;
            GraphicsModule.Apply();
        }

        /// <summary>
        /// DunGen finishes the floor after the scene event, so the shadow facts are logged later, not on load.
        /// </summary>
        private IEnumerator FloorDiagnostics()
        {
            yield return new WaitForSecondsRealtime(5f);
            GraphicsModule.LogFloorDiagnostics("floor +5s scene=" + SceneManager.GetActiveScene().name);

            yield return new WaitForSecondsRealtime(10f);
            GraphicsModule.LogFloorDiagnostics("floor +15s scene=" + SceneManager.GetActiveScene().name);

            _diagnosticsCoroutine = null;
        }

        private void RestartFloorDiagnostics()
        {
            if (_diagnosticsCoroutine != null)
            {
                StopCoroutine(_diagnosticsCoroutine);
            }

            _diagnosticsCoroutine = StartCoroutine(FloorDiagnostics());
        }

        /// <summary>
        /// One scan per second, never per frame. Cheap when nothing new spawned because no light changes.
        /// </summary>
        private IEnumerator ShadowEnforcementLoop()
        {
            WaitForSecondsRealtime wait = new WaitForSecondsRealtime(1f);

            while (true)
            {
                yield return wait;
                GraphicsModule.EnforceShadows();
            }
        }
    }
}
