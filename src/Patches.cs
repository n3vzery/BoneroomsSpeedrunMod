using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace BoneroomsSpeedrunMod
{
    /// <summary>
    /// Harmony patches. Postfixes are observation only, plus Practice patches:
    /// - scrGameControl.KillPlayerClientRpc: god mode death block for the local player
    ///   only, active only while the Practice toggle is on (latches LEGIT: OFF).
    /// - scrPlayer.FixedUpdate: fly and noclip velocity override for the local player
    ///   only, active only while a Practice flight toggle is on (latches LEGIT: OFF).
    /// - scrGameControl.applyPrefsToGame: re-apply graphics settings after the game overwrites them.
    /// - scrElevator.openDoors: a generated floor starts, the floor timer starts.
    /// - scrPlayerHUD.startEscapeResults: "- FLOOR CLEARED -" appears, the floor split is saved.
    /// - scrPlayerHUD.showEscapeGameover: "- GAME OVER -" appears, the run timer stops.
    /// </summary>
    internal static class Patches
    {
        private static Harmony _harmony;

        /// <summary>Exact reasons patches could not be applied, empty when all succeeded.</summary>
        internal static string FailureReason { get; private set; }

        internal static bool Apply()
        {
            FailureReason = null;
            _harmony = new Harmony(PluginInfo.Guid);
            List<string> failures = new List<string>();

            PatchPostfix(failures, "scrGameControl", "applyPrefsToGame",
                nameof(ApplyPrefsToGamePostfix));
            PatchPostfix(failures, "scrElevator", "openDoors",
                nameof(OpenDoorsPostfix));
            PatchPostfix(failures, "scrPlayerHUD", "startEscapeResults",
                nameof(StartEscapeResultsPostfix));
            PatchPostfix(failures, "scrPlayerHUD", "showEscapeGameover",
                nameof(ShowEscapeGameoverPostfix));
            PatchPrefix(failures, "scrGameControl", "KillPlayerClientRpc",
                nameof(KillPlayerClientRpcPrefix));
            PatchPostfix(failures, "scrPlayer", "FixedUpdate",
                nameof(PlayerFixedUpdatePostfix));
            PatchPrefix(failures, "scrGameControllerEscape", "GenerateDungeonClientRpc",
                nameof(GenerateDungeonClientRpcPrefix));
            PatchPrefix(failures, "scrGameControllerEscape", "DoSpawning",
                nameof(DoSpawningPrefix));

            if (failures.Count > 0)
            {
                FailureReason = string.Join(" ", failures);
                return false;
            }

            return true;
        }

        private static void PatchPostfix(
            List<string> failures, string typeName, string methodName, string postfixName)
        {
            try
            {
                Type targetType = AccessTools.TypeByName(typeName);
                if (targetType == null)
                {
                    failures.Add("Type '" + typeName + "' was not found in the loaded assemblies.");
                    return;
                }

                MethodInfo target = AccessTools.Method(targetType, methodName);
                if (target == null)
                {
                    failures.Add("Method '" + typeName + "." + methodName + "' was not found.");
                    return;
                }

                MethodInfo postfix = AccessTools.Method(typeof(Patches), postfixName);
                if (postfix == null)
                {
                    failures.Add("Postfix method " + postfixName + " could not be resolved.");
                    return;
                }

                _harmony.Patch(target, postfix: new HarmonyMethod(postfix));

                // Verify the patch actually attached instead of trusting a silent no-op.
                HarmonyLib.Patches info = Harmony.GetPatchInfo(target);
                if (info == null || !OwnsPatch(info.Postfixes))
                {
                    failures.Add("Harmony reported no error, but no postfix owned by '" + PluginInfo.Guid +
                                 "' is attached to '" + targetType.FullName + "." + methodName + "'.");
                }
            }
            catch (Exception ex)
            {
                failures.Add(typeName + "." + methodName + ": " + ex.Message);
            }
        }

        private static void PatchPrefix(
            List<string> failures, string typeName, string methodName, string prefixName)
        {
            try
            {
                Type targetType = AccessTools.TypeByName(typeName);
                if (targetType == null)
                {
                    failures.Add("Type '" + typeName + "' was not found in the loaded assemblies.");
                    return;
                }

                MethodInfo target = AccessTools.Method(targetType, methodName);
                if (target == null)
                {
                    failures.Add("Method '" + typeName + "." + methodName + "' was not found.");
                    return;
                }

                MethodInfo prefix = AccessTools.Method(typeof(Patches), prefixName);
                if (prefix == null)
                {
                    failures.Add("Prefix method " + prefixName + " could not be resolved.");
                    return;
                }

                _harmony.Patch(target, prefix: new HarmonyMethod(prefix));

                HarmonyLib.Patches info = Harmony.GetPatchInfo(target);
                if (info == null || !OwnsPatch(info.Prefixes))
                {
                    failures.Add("Harmony reported no error, but no prefix owned by '" + PluginInfo.Guid +
                                 "' is attached to '" + targetType.FullName + "." + methodName + "'.");
                }
            }
            catch (Exception ex)
            {
                failures.Add(typeName + "." + methodName + ": " + ex.Message);
            }
        }

        /// <summary>
        /// Practice god mode. Returning false skips the whole death: playerIsDead is
        /// never set and scrPlayer.playerDeath never runs. Other players are untouched.
        /// </summary>
        internal static bool KillPlayerClientRpcPrefix(ulong playerId)
        {
            if (PracticeModule.ShouldBlockDeath(playerId))
            {
                return false;
            }

            // Death category: any player, any cause, first death finishes.
            CategoryModule.OnPlayerDeath(playerId);
            return true;
        }

        /// <summary>
        /// Practice fly and noclip. Runs after the game movement step and overwrites
        /// the local player velocity. No-op while both toggles are off.
        /// </summary>
        internal static void PlayerFixedUpdatePostfix(object __instance)
        {
            PracticeModule.OnPlayerFixedUpdate(__instance);
        }

        /// <summary>
        /// Floor generation on the host: Practice Restart Floor swaps the rolled
        /// seed and dungeon type back to the captured ones, seeded runs replace
        /// them with master-seed derivations. Both before RPC serialization.
        /// </summary>
        internal static void GenerateDungeonClientRpcPrefix(
            object __instance, ref int seed, int floor, ref int dungeonType)
        {
            PracticeModule.OnGenerateDungeon(__instance, ref seed, floor, ref dungeonType);
        }

        /// <summary>
        /// Seeded runs: reseed UnityEngine.Random before fuse and loot placement.
        /// DoSpawning is an iterator, the prefix runs at the StartCoroutine call
        /// and the body starts in the same call. No-op outside seeded host runs.
        /// </summary>
        internal static void DoSpawningPrefix(object __instance)
        {
            SeedModule.OnDoSpawning(__instance);
        }

        private static bool OwnsPatch(IReadOnlyCollection<Patch> patches)
        {
            if (patches == null)
            {
                return false;
            }

            foreach (Patch patch in patches)
            {
                if (patch.owner == PluginInfo.Guid)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Logs every time the game applies its own preferences.</summary>
        internal static void ApplyPrefsToGamePostfix(scrGameControl __instance)
        {
            SpeedrunModPlugin.Log.LogInfo("Game prefs applied");

            // The game has just overwritten its own graphics settings, so the mod re-applies on top. When Potato
            // Mode is off, the cached originals are refreshed first so the game's new prefs win.
            GraphicsModule.OnGamePrefsApplied();
        }

        /// <summary>Elevator doors opening on a generated floor starts the floor timer.</summary>
        internal static void OpenDoorsPostfix()
        {
            // Reflection on purpose: scrGameControl derives from NetworkBehaviour, and touching it
            // typed would pull a compile-time reference to Unity.Netcode.Runtime into the mod
            // for one integer.
            Type gameControlType = AccessTools.TypeByName("scrGameControl");
            object gameControl = gameControlType == null
                ? null
                : AccessTools.Field(gameControlType, "Instance")?.GetValue(null);
            if (gameControl == null)
            {
                return;
            }

            object escapeScript = AccessTools.Field(gameControlType, "gameEscapeScript")
                ?.GetValue(gameControl);
            if (escapeScript == null)
            {
                return;
            }

            object floor = AccessTools.Field(escapeScript.GetType(), "currentFloor")
                ?.GetValue(escapeScript);
            if (floor is int currentFloor)
            {
                TimerModule.OnFloorStarted(currentFloor);
            }
        }

        /// <summary>The FLOOR CLEARED results screen stops the floor timer and saves the split.</summary>
        internal static void StartEscapeResultsPostfix()
        {
            TimerModule.OnFloorCleared();
        }

        /// <summary>The GAME OVER screen stops the run timer.</summary>
        internal static void ShowEscapeGameoverPostfix()
        {
            TimerModule.OnGameOver();
        }
    }
}
