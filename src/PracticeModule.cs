using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace BoneroomsSpeedrunMod
{
    /// <summary>
    /// Practice tools: floor skip and jump (host only), give fuses (host only), god mode, infinite sprint. Uses the game's own floor transition
    /// (decompiled Assembly-CSharp, verified 2026-12-15):
    /// - scrGameControllerEscape.startFloorChange(bool) is public and server only. It starts the
    ///   CleanupFloor coroutine: unprotected network objects despawn, currentFloor increments,
    ///   a new seed is rolled and GenerateDungeonClientRpc builds the next floor.
    /// - Normal play reaches it from the elevator closing, which first records playersInElevator
    ///   and kills living players outside the elevator. A practice skip must therefore put the
    ///   local player inside the elevator first, using the game's own teleportToElevator(), and
    ///   refresh playersInElevator from scrElevator.GetPlayersInside() before the transition.
    /// - Jump to floor N sets currentFloor to N - 1 right before the transition, because
    ///   CleanupFloor increments it. The debug hostSetFloor field is set to the same value so a
    ///   debug session cannot override the jump.
    /// Everything is reflection: touching the network types typed would pull a compile-time
    /// reference to Unity.Netcode.Runtime into the mod.
    /// </summary>
    internal static class PracticeModule
    {
        private const float TeleportDelaySeconds = 0.6f;
        private const float BusyTimeoutSeconds = 45f;
        private const float MessageSeconds = 6f;

        private static bool _legitOff;
        private static bool _busy;
        private static float _busySince;
        private static bool _pending;
        private static float _pendingAt;
        private static int _pendingTargetFloor;
        private static string _message;
        private static float _messageUntil;
        private static bool _godMode;
        private static bool _infiniteSprint;
        private static object _localPlayer;
        private static FieldInfo _staminaField;
        private static FieldInfo _maxStaminaField;

        /// <summary>
        /// Latched by any practice skip or jump. Never cleared in this process: a skipped session
        /// can never become a legit run again. Restarting the game is the only way back to ON,
        /// so Reset Timer and a new session in the same process stay LEGIT: OFF.
        /// </summary>
        internal static bool LegitOff => _legitOff;

        internal static bool Busy => _busy || _pending;

        /// <summary>Practice god mode. Default off every launch, never persisted on.</summary>
        internal static bool GodMode => _godMode;

        /// <summary>Practice infinite sprint. Default off every launch, never persisted on.</summary>
        internal static bool InfiniteSprint => _infiniteSprint;

        /// <summary>Compact active practice flags for the overlay stamp, empty when none.</summary>
        internal static string ActiveFlags
        {
            get
            {
                string flags = string.Empty;
                if (_godMode) flags += " | GOD";
                if (_infiniteSprint) flags += " | INF SPRINT";
                return flags;
            }
        }

        internal static void SetGodMode(bool on)
        {
            if (on == _godMode) return;
            _godMode = on;
            if (on)
            {
                _legitOff = true;
                SetMessage("Practice god mode ON. LEGIT: OFF until the game restarts.");
                SpeedrunModPlugin.Log.LogInfo("Practice: god mode on, LEGIT latched OFF.");
            }
            else
            {
                SetMessage("Practice god mode OFF. LEGIT stays OFF until the game restarts.");
            }
        }

        internal static void SetInfiniteSprint(bool on)
        {
            if (on == _infiniteSprint) return;
            _infiniteSprint = on;
            if (on)
            {
                _legitOff = true;
                SetMessage("Practice infinite sprint ON. LEGIT: OFF until the game restarts.");
                SpeedrunModPlugin.Log.LogInfo("Practice: infinite sprint on, LEGIT latched OFF.");
            }
            else
            {
                SetMessage("Practice infinite sprint OFF. LEGIT stays OFF until the game restarts.");
            }
        }

        /// <summary>
        /// Give fuses for the whole game. Host only: scrGameControllerEscape.fuses is a
        /// server-write NetworkVariable and scrFuseBox.TryPlaceFuseServerRpc decrements it
        /// on the server. A client attempt changes nothing and leaves LEGIT as it was.
        /// </summary>
        internal static void GiveFuses()
        {
            object escape = GetEscapeScript();
            if (escape == null)
            {
                SetMessage("Practice fuses: no active session.");
                return;
            }
            if (!IsServer())
            {
                SetMessage("Practice fuses: host only.");
                SpeedrunModPlugin.Log.LogInfo("Practice: give fuses refused, not the host.");
                return;
            }
            try
            {
                object fuses = AccessTools.Field(escape.GetType(), "fuses")?.GetValue(escape);
                PropertyInfo value = fuses == null ? null : AccessTools.Property(fuses.GetType(), "Value");
                if (value == null)
                {
                    SetMessage("Practice fuses failed, see the BepInEx log.");
                    return;
                }
                value.SetValue(fuses, 999);
                _legitOff = true;
                SetMessage("Practice: fuses set to 999. LEGIT: OFF until the game restarts.");
                SpeedrunModPlugin.Log.LogInfo("Practice: fuses set to 999, LEGIT latched OFF.");
            }
            catch (Exception ex)
            {
                SetMessage("Practice fuses failed, see the BepInEx log.");
                SpeedrunModPlugin.Log.LogError("Practice: give fuses failed: " + ex.Message);
            }
        }

        /// <summary>Current fuse count for the Practice tab, null outside a session.</summary>
        internal static int? CurrentFuses()
        {
            try
            {
                object escape = GetEscapeScript();
                object fuses = escape == null ? null
                    : AccessTools.Field(escape.GetType(), "fuses")?.GetValue(escape);
                object value = fuses == null ? null
                    : AccessTools.Property(fuses.GetType(), "Value")?.GetValue(fuses);
                return value is int count ? count : (int?)null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// God mode death block, called from the KillPlayerClientRpc prefix. Every death
        /// route in the decompiled game funnels into that one method: entities, the
        /// elevator, hazard zones and kill volumes call it directly on the server, and
        /// self kills go KillPlayerServerRpc then KillPlayerClientRpc. It is the only
        /// caller of scrPlayer.playerDeath and the only place playerIsDead is set true.
        /// Blocking it for the local player on the host stops the death everywhere.
        /// As a client it only stops the local death, the host still registers it.
        /// </summary>
        internal static bool ShouldBlockDeath(ulong playerId)
        {
            if (!_godMode) return false;
            ulong? local = LocalClientId();
            bool block = local.HasValue && playerId == local.Value;
            if (block)
            {
                SpeedrunModPlugin.Log.LogInfo("Practice: god mode blocked a death.");
            }
            return block;
        }

        private static ulong? LocalClientId()
        {
            try
            {
                Type type = AccessTools.TypeByName("Unity.Netcode.NetworkManager");
                object singleton = type == null ? null
                    : AccessTools.Property(type, "Singleton")?.GetValue(null);
                object id = singleton == null ? null
                    : AccessTools.Property(singleton.GetType(), "LocalClientId")?.GetValue(singleton);
                return id is ulong value ? value : (ulong?)null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Pin local stamina to max, the same thing the game hostInfiniteStamina
        /// toggle does in scrPlayer (stamina = 100 while sprinting).
        /// </summary>
        private static void PinStamina()
        {
            try
            {
                if (_localPlayer == null || (_localPlayer is UnityEngine.Object unityObject && unityObject == null))
                {
                    _localPlayer = FindLocalPlayer();
                    _staminaField = null;
                    _maxStaminaField = null;
                }
                if (_localPlayer == null) return;
                if (_staminaField == null)
                {
                    _staminaField = AccessTools.Field(_localPlayer.GetType(), "stamina");
                    _maxStaminaField = AccessTools.Field(_localPlayer.GetType(), "maxStamina");
                }
                if (_staminaField == null) return;
                float max = _maxStaminaField?.GetValue(_localPlayer) is float value ? value : 100f;
                _staminaField.SetValue(_localPlayer, max);
            }
            catch (Exception ex)
            {
                _localPlayer = null;
                SpeedrunModPlugin.Log.LogWarning("Practice: stamina pin failed: " + ex.Message);
            }
        }

        private static object FindLocalPlayer()
        {
            object gameControl = GetGameControl();
            if (gameControl == null) return null;
            object localId = AccessTools.Field(gameControl.GetType(), "localPlayerID")?.GetValue(gameControl);
            object players = AccessTools.Field(gameControl.GetType(), "gamePlayers")?.GetValue(gameControl);
            if (!(localId is int index) || !(players is System.Collections.IList list)
                || index < 0 || index >= list.Count)
            {
                return null;
            }
            object player = list[index];
            object playerObject = player == null ? null
                : AccessTools.Field(player.GetType(), "playerObject")?.GetValue(player);
            Type playerType = AccessTools.TypeByName("scrPlayer");
            if (playerObject is GameObject gameObject && playerType != null)
            {
                return gameObject.GetComponent(playerType);
            }
            return null;
        }

        /// <summary>Last practice status line for the menu and overlay, null when expired.</summary>
        internal static string Message =>
            _message != null && Time.unscaledTime < _messageUntil ? _message : null;

        /// <summary>Skip to the next floor. Host only.</summary>
        internal static void SkipFloor()
        {
            RequestSkip(0);
        }

        /// <summary>Jump straight to floor N, 1 to 24. Host only.</summary>
        internal static void JumpToFloor(int targetFloor)
        {
            RequestSkip(Mathf.Clamp(targetFloor, 1, 24));
        }

        private static void RequestSkip(int targetFloor)
        {
            if (Busy)
            {
                SetMessage("Practice skip: floor is already regenerating.");
                return;
            }

            object escape = GetEscapeScript();
            if (escape == null)
            {
                SetMessage("Practice skip: no active session.");
                return;
            }

            if (!IsServer())
            {
                // A client attempt changes nothing, so LEGIT stays as it was.
                SetMessage("Practice skip: host only.");
                SpeedrunModPlugin.Log.LogInfo("Practice: skip refused, not the host.");
                return;
            }

            string state = GetSessionState(escape);
            if (state == "Regenerating")
            {
                SetMessage("Practice skip: floor is already regenerating.");
                return;
            }

            // Put the local player inside the elevator first, then wait a beat so the teleport
            // and the overlap check settle before CleanupFloor protects elevator contents.
            InvokeNoArgs(escape, "teleportToElevator");
            _pending = true;
            _pendingAt = Time.unscaledTime + TeleportDelaySeconds;
            _pendingTargetFloor = targetFloor;
            SetMessage(targetFloor > 0
                ? "Practice: jumping to floor " + targetFloor + "..."
                : "Practice: skipping floor...");
        }

        /// <summary>Called every frame from the menu behaviour. Executes a due pending skip.</summary>
        internal static void Tick()
        {
            if (_infiniteSprint)
            {
                PinStamina();
            }

            if (_busy && Time.unscaledTime - _busySince > BusyTimeoutSeconds)
            {
                _busy = false;
                SpeedrunModPlugin.Log.LogWarning("Practice: skip busy flag timed out, cleared.");
            }

            if (!_pending || Time.unscaledTime < _pendingAt)
            {
                return;
            }

            _pending = false;
            ExecuteSkip(_pendingTargetFloor);
        }

        private static void ExecuteSkip(int targetFloor)
        {
            object escape = GetEscapeScript();
            if (escape == null || !IsServer())
            {
                SetMessage("Practice skip: host only.");
                return;
            }

            // Refresh who counts as inside the elevator, like the normal doors-closed path does,
            // so the revive and dots logic after generation sees the teleported player inside.
            try
            {
                object elevator = AccessTools.Field(escape.GetType(), "elevatorScript")?.GetValue(escape);
                if (elevator != null)
                {
                    object inside = AccessTools.Method(elevator.GetType(), "GetPlayersInside")
                        ?.Invoke(elevator, null);
                    if (inside != null)
                    {
                        AccessTools.Field(escape.GetType(), "playersInElevator")?.SetValue(escape, inside);
                    }
                }
            }
            catch (Exception ex)
            {
                SpeedrunModPlugin.Log.LogWarning("Practice: playersInElevator refresh failed: " + ex.Message);
            }

            if (targetFloor > 0)
            {
                int before = Math.Max(0, targetFloor - 1);
                AccessTools.Field(escape.GetType(), "currentFloor")?.SetValue(escape, before);
                SetDebugFloorField(before);
            }

            _legitOff = true;
            _busy = true;
            _busySince = Time.unscaledTime;
            TimerModule.OnPracticeSkip();
            try
            {
                MethodInfo start = AccessTools.Method(escape.GetType(), "startFloorChange");
                start?.Invoke(escape, new object[] { false });
            }
            catch (Exception ex)
            {
                _busy = false;
                SetMessage("Practice skip failed, see the BepInEx log.");
                SpeedrunModPlugin.Log.LogError("Practice: startFloorChange failed: " + ex.Message);
                return;
            }

            SetMessage("Practice skip done. LEGIT: OFF until the game restarts.");
            SpeedrunModPlugin.Log.LogInfo(
                "Practice: floor skip executed" +
                (targetFloor > 0 ? " to floor " + targetFloor : string.Empty) +
                ", LEGIT latched OFF.");
        }

        /// <summary>Elevator doors opened on the new floor: regeneration is over.</summary>
        internal static void NotifyFloorStarted()
        {
            _busy = false;
        }

        private static void SetMessage(string message)
        {
            _message = message;
            _messageUntil = Time.unscaledTime + MessageSeconds;
        }

        private static object GetGameControl()
        {
            Type type = AccessTools.TypeByName("scrGameControl");
            return type == null ? null : AccessTools.Field(type, "Instance")?.GetValue(null);
        }

        private static object GetEscapeScript()
        {
            object gameControl = GetGameControl();
            if (gameControl == null)
            {
                return null;
            }

            return AccessTools.Field(gameControl.GetType(), "gameEscapeScript")?.GetValue(gameControl);
        }

        private static bool IsServer()
        {
            try
            {
                Type networkManagerType = AccessTools.TypeByName("Unity.Netcode.NetworkManager");
                object singleton = networkManagerType == null
                    ? null
                    : AccessTools.Property(networkManagerType, "Singleton")?.GetValue(null);
                if (singleton == null)
                {
                    return false;
                }

                object isServer = AccessTools.Property(singleton.GetType(), "IsServer")?.GetValue(singleton);
                return isServer is bool value && value;
            }
            catch (Exception ex)
            {
                SpeedrunModPlugin.Log.LogWarning("Practice: host check failed: " + ex.Message);
                return false;
            }
        }

        private static string GetSessionState(object escape)
        {
            try
            {
                object state = AccessTools.Field(escape.GetType(), "sessionState")?.GetValue(escape);
                return state?.ToString();
            }
            catch
            {
                return null;
            }
        }

        private static void InvokeNoArgs(object target, string methodName)
        {
            try
            {
                AccessTools.Method(target.GetType(), methodName)?.Invoke(target, null);
            }
            catch (Exception ex)
            {
                SpeedrunModPlugin.Log.LogWarning("Practice: " + methodName + " failed: " + ex.Message);
            }
        }

        /// <summary>
        /// CleanupFloor reads the debug hostSetFloor field when debugMode is on and would override
        /// the jump. Writing the same N - 1 value there keeps both paths in agreement.
        /// </summary>
        private static void SetDebugFloorField(int value)
        {
            try
            {
                object gameControl = GetGameControl();
                object systemMenu = gameControl == null
                    ? null
                    : AccessTools.Field(gameControl.GetType(), "systemMenu")?.GetValue(gameControl);
                object field = systemMenu == null
                    ? null
                    : AccessTools.Field(systemMenu.GetType(), "hostSetFloor")?.GetValue(systemMenu);
                if (field != null)
                {
                    AccessTools.Property(field.GetType(), "text")
                        ?.SetValue(field, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
            }
            catch (Exception ex)
            {
                SpeedrunModPlugin.Log.LogWarning("Practice: hostSetFloor write failed: " + ex.Message);
            }
        }
    }
}
