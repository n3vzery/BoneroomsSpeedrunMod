using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace BoneroomsSpeedrunMod
{
    /// <summary>Harmony patches. The only target is scrGameControl.applyPrefsToGame (postfix, logging only).</summary>
    internal static class Patches
    {
        private const string TargetTypeName = "scrGameControl";
        private const string TargetMethodName = "applyPrefsToGame";

        private static Harmony _harmony;

        /// <summary>Exact reason the patch could not be applied, or null when it succeeded.</summary>
        internal static string FailureReason { get; private set; }

        internal static bool Apply()
        {
            FailureReason = null;

            try
            {
                Type targetType = AccessTools.TypeByName(TargetTypeName);
                if (targetType == null)
                {
                    FailureReason = "Type '" + TargetTypeName + "' was not found in the loaded assemblies.";
                    return false;
                }

                MethodInfo target = AccessTools.Method(targetType, TargetMethodName, Type.EmptyTypes);
                if (target == null)
                {
                    FailureReason = "Method '" + TargetTypeName + "." + TargetMethodName + "()' was not found.";
                    return false;
                }

                MethodInfo postfix = AccessTools.Method(typeof(Patches), nameof(ApplyPrefsToGamePostfix));
                if (postfix == null)
                {
                    FailureReason = "Postfix method ApplyPrefsToGamePostfix could not be resolved.";
                    return false;
                }

                _harmony = new Harmony(PluginInfo.Guid);
                _harmony.Patch(target, postfix: new HarmonyMethod(postfix));

                // Verify the patch actually attached instead of trusting a silent no-op.
                HarmonyLib.Patches info = Harmony.GetPatchInfo(target);
                if (info == null || !OwnsPatch(info.Postfixes))
                {
                    FailureReason = "Harmony reported no error, but no postfix owned by '" + PluginInfo.Guid +
                                     "' is attached to '" + targetType.FullName + "." + TargetMethodName + "'.";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                FailureReason = ex.ToString();
                return false;
            }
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
    }
}
