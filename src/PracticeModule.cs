using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BoneroomsSpeedrunMod
{
    /// <summary>
    /// Practice tools: floor skip and jump (host only), give fuses (host only), god mode,
    /// infinite sprint, fly, noclip and no monsters. Uses the game's own floor transition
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
        private static bool _legitOnly;
        private static bool _busy;
        private static float _busySince;
        private static bool _pending;
        private static float _pendingAt;
        private static int _pendingTargetFloor;
        // Restart Floor same seed: captured at request time, consumed by the
        // GenerateDungeonClientRpc prefix, which replaces the rolled seed and
        // dungeon type arguments before the RPC is serialized to clients.
        private static bool _pendingSameSeed;
        private static int _pendingSeed;
        private static int _pendingDungeonType;
        private static string _message;
        private static float _messageUntil;
        private static bool _godMode;
        private static bool _infiniteSprint;
        private static bool _fly;
        private static bool _noclip;
        private static bool _noMonsters;
        private static float _nextMonsterSweepAt;
        private static int? _cachedFuses;
        private static float _fusesCacheAt = -10f;
        private static bool _flightDiagLogged;
        // Reflection caches. AccessTools.TypeByName scans every loaded assembly, so
        // calling it from OnGUI (several events per frame) or from Tick/FixedUpdate
        // tanked FPS in the Practice tab. Every lookup below resolves once and is
        // then a dictionary hit.
        private static readonly Dictionary<string, Type> TypeCache =
            new Dictionary<string, Type>();
        private static readonly Dictionary<string, FieldInfo> FieldCache =
            new Dictionary<string, FieldInfo>();
        private static readonly Dictionary<string, PropertyInfo> PropertyCache =
            new Dictionary<string, PropertyInfo>();
        private static readonly Dictionary<string, MethodInfo> MethodCache =
            new Dictionary<string, MethodInfo>();
        private static readonly Dictionary<string, float> WarnAt =
            new Dictionary<string, float>();
        private static object _localPlayer;
        private static FieldInfo _staminaField;
        private static FieldInfo _maxStaminaField;
        // Flight state saved from the exact player instance it was applied to, so toggle
        // off restores that instance and a respawned player gets its own originals saved.
        private static object _flightAppliedTo;
        private static bool _savedColliderTrigger;
        private static float _savedGravityModifier;
        private static bool _savedUseGravity;

        /// <summary>
        /// Latched by any practice skip or jump. Never cleared in this process: a skipped session
        /// can never become a legit run again. Restarting the game is the only way back to ON,
        /// so Reset Timer and a new session in the same process stay LEGIT: OFF.
        /// </summary>
        internal static bool LegitOff => _legitOff;

        /// <summary>
        /// Legit Only lock. Default off every launch, never persisted. While on, every
        /// practice action is blocked at the action level and seeds stay legit. It can
        /// only be switched on while LEGIT is still ON, and switched off only between
        /// runs, so a locked run cannot unlock practice halfway through.
        /// </summary>
        internal static bool LegitOnly => _legitOnly;

        internal static void SetLegitOnly(bool on)
        {
            if (on == _legitOnly) return;
            if (on)
            {
                if (_legitOff)
                {
                    SetMessage("Legit Only: restart the game first.");
                    SpeedrunModPlugin.Log.LogInfo(
                        "Legit Only: enable refused, LEGIT already latched OFF.");
                    return;
                }

                // Defensive: active practice toggles imply the latch above, so this is
                // unreachable in normal flow. Force them off with restore anyway, so the
                // lock never coexists with a live practice effect.
                _godMode = false;
                _infiniteSprint = false;
                _fly = false;
                _noclip = false;
                if (_noMonsters)
                {
                    _noMonsters = false;
                    try
                    {
                        object escape = GetEscapeScript();
                        if (escape != null)
                        {
                            CachedField(escape.GetType(), "enemySpawnTime")
                                ?.SetValue(escape, 1800f);
                        }
                    }
                    catch (Exception ex)
                    {
                        Warn("legitonly-nomob", "Legit Only: spawn timer restore failed: " + ex.Message);
                    }
                }

                ApplyFlightState();
                _legitOnly = true;
                TimerModule.MarkLegitOnlyRun();
                SetMessage("Legit Only on. Practice locked, seeds allowed.");
                SpeedrunModPlugin.Log.LogInfo("Legit Only: on, practice locked, seeds allowed.");
            }
            else
            {
                if (SeedModule.MidRun)
                {
                    SetMessage("Legit Only: locked until run ends.");
                    SpeedrunModPlugin.Log.LogInfo(
                        "Legit Only: disable refused mid-run.");
                    return;
                }

                _legitOnly = false;
                SetMessage("Legit Only off. Practice unlocked.");
                SpeedrunModPlugin.Log.LogInfo("Legit Only: off between runs.");
            }
        }

        /// <summary>
        /// Action-level practice guard for the Legit Only lock. A blocked attempt
        /// changes nothing and does not latch LEGIT: OFF.
        /// </summary>
        private static bool BlockedByLegitOnly()
        {
            if (!_legitOnly) return false;
            SetMessage("Legit Only: practice locked.");
            SpeedrunModPlugin.Log.LogInfo("Legit Only: practice action blocked.");
            return true;
        }

        internal static bool Busy => _busy || _pending;

        /// <summary>Practice god mode. Default off every launch, never persisted on.</summary>
        internal static bool GodMode => _godMode;

        /// <summary>Practice infinite sprint. Default off every launch, never persisted on.</summary>
        internal static bool InfiniteSprint => _infiniteSprint;

        /// <summary>Practice fly. Default off every launch, never persisted on.</summary>
        internal static bool Fly => _fly;

        /// <summary>Practice noclip, implies fly movement. Default off, never persisted on.</summary>
        internal static bool Noclip => _noclip;

        /// <summary>Practice no monsters, host only. Default off, never persisted on.</summary>
        internal static bool NoMonsters => _noMonsters;

        /// <summary>Compact active practice flags for the overlay stamp, empty when none.</summary>
        internal static string ActiveFlags
        {
            get
            {
                string flags = string.Empty;
                if (_godMode) flags += " | GOD";
                if (_infiniteSprint) flags += " | INF SPRINT";
                if (_fly) flags += " | FLY";
                if (_noclip) flags += " | NOCLIP";
                if (_noMonsters) flags += " | NOMOB";
                return flags;
            }
        }

        internal static void SetGodMode(bool on)
        {
            if (on == _godMode) return;
            if (on && BlockedByLegitOnly()) return;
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
            if (on && BlockedByLegitOnly()) return;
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

        internal static void ToggleFly() => SetFly(!_fly);

        internal static void ToggleNoclip() => SetNoclip(!_noclip);

        /// <summary>
        /// Practice fly. Movement is applied in a scrPlayer.FixedUpdate postfix, because
        /// the game FixedUpdate writes rigidBody.linearVelocity from adjustedMoveSpeed and
        /// fallSpeed every physics step. Gravity in this game is only the fallSpeed
        /// integration (fallSpeed += gravity * gravityModifier), so pinning fallSpeed to 0
        /// and gravityModifier to 0 plus a direct velocity override is full flight.
        /// Turning fly off while noclip is on keeps noclip flight, the toggles are
        /// independent and noclip implies fly movement.
        /// </summary>
        internal static void SetFly(bool on)
        {
            if (on == _fly) return;
            if (on && BlockedByLegitOnly()) return;
            if (on && EnsureLocalPlayer() == null)
            {
                // Nothing to fly with, so nothing happened and LEGIT stays as it was.
                SetMessage("Practice fly: no active session.");
                return;
            }
            _fly = on;
            if (on)
            {
                _legitOff = true;
                _flightDiagLogged = false;
                ApplyFlightState();
                LogFlightDiagnostics("fly");
                SetMessage("Practice fly ON. WASD look direction, Space up, Ctrl down, Shift boost. LEGIT: OFF.");
                SpeedrunModPlugin.Log.LogInfo("Practice: fly on, LEGIT latched OFF.");
            }
            else
            {
                ApplyFlightState();
                SetMessage(_noclip
                    ? "Practice fly OFF, noclip flight stays on. LEGIT stays OFF."
                    : "Practice fly OFF. LEGIT stays OFF until the game restarts.");
            }
        }

        /// <summary>
        /// Practice noclip: fly movement plus collider pass-through. The game movement
        /// sphere casts only read the ground for grounding and step-up, they do not block
        /// horizontal motion, so myCollider.isTrigger = true is enough to pass walls and
        /// floors while the FixedUpdate postfix owns the velocity. The game itself sets
        /// isTrigger true in a death path, so the collider tolerates it. Turning noclip
        /// off inside a wall restores the collider there: physics may push the player out
        /// or leave them stuck, fly out first or use floor skip to recover.
        /// </summary>
        internal static void SetNoclip(bool on)
        {
            if (on == _noclip) return;
            if (on && BlockedByLegitOnly()) return;
            if (on && EnsureLocalPlayer() == null)
            {
                SetMessage("Practice noclip: no active session.");
                return;
            }
            _noclip = on;
            if (on)
            {
                _legitOff = true;
                _flightDiagLogged = false;
                ApplyFlightState();
                LogFlightDiagnostics("noclip");
                SetMessage("Practice noclip ON. WASD look direction, Space up, Ctrl down, Shift boost. LEGIT: OFF.");
                SpeedrunModPlugin.Log.LogInfo("Practice: noclip on, LEGIT latched OFF.");
            }
            else
            {
                ApplyFlightState();
                SetMessage(_fly
                    ? "Practice noclip OFF, fly stays on. LEGIT stays OFF."
                    : "Practice noclip OFF. LEGIT stays OFF until the game restarts.");
            }
        }


        private static Type CachedType(string name)
        {
            if (!TypeCache.TryGetValue(name, out Type type))
            {
                type = AccessTools.TypeByName(name);
                TypeCache[name] = type;
            }
            return type;
        }

        private static FieldInfo CachedField(Type type, string name)
        {
            if (type == null) return null;
            string key = type.FullName + ":" + name;
            if (!FieldCache.TryGetValue(key, out FieldInfo field))
            {
                field = AccessTools.Field(type, name);
                FieldCache[key] = field;
            }
            return field;
        }

        private static PropertyInfo CachedProperty(Type type, string name)
        {
            if (type == null) return null;
            string key = type.FullName + ":" + name;
            if (!PropertyCache.TryGetValue(key, out PropertyInfo property))
            {
                property = AccessTools.Property(type, name);
                PropertyCache[key] = property;
            }
            return property;
        }

        private static MethodInfo CachedMethod(Type type, string name)
        {
            if (type == null) return null;
            string key = type.FullName + ":" + name;
            if (!MethodCache.TryGetValue(key, out MethodInfo method))
            {
                method = AccessTools.Method(type, name);
                MethodCache[key] = method;
            }
            return method;
        }

        /// <summary>Same warning at most once per 5 seconds, never per frame spam.</summary>
        private static void Warn(string key, string message)
        {
            float now = Time.unscaledTime;
            if (WarnAt.TryGetValue(key, out float last) && now - last < 5f) return;
            WarnAt[key] = now;
            SpeedrunModPlugin.Log.LogWarning(message);
        }


        /// <summary>
        /// One log line per fly/noclip activation proving what the movement postfix
        /// will see: local player instance, rigidbody, collider and camera resolved
        /// or null. Next BepInEx log shows exactly which link is missing if flight
        /// does not move.
        /// </summary>
        private static void LogFlightDiagnostics(string tool)
        {
            try
            {
                object player = EnsureLocalPlayer();
                if (player == null)
                {
                    SpeedrunModPlugin.Log.LogWarning(
                        "Practice: " + tool + " on but local player is null.");
                    return;
                }
                Type type = player.GetType();
                object body = CachedField(type, "rigidBody")?.GetValue(player);
                object collider = CachedField(type, "myCollider")?.GetValue(player);
                object camera = CachedField(type, "playerCamera")?.GetValue(player);
                SpeedrunModPlugin.Log.LogInfo(
                    "Practice: " + tool + " on, player=" + type.Name +
                    " rigidBody=" + (body != null) +
                    " collider=" + (collider != null) +
                    " camera=" + (camera != null) +
                    " speed=" + ModConfig.PracticeFlySpeed.Value.ToString("0.0") + ".");
            }
            catch (Exception ex)
            {
                Warn("flight-diag", "Practice: flight diagnostics failed: " + ex.Message);
            }
        }

        private static object EnsureLocalPlayer()
        {
            if (_localPlayer == null
                || (_localPlayer is UnityEngine.Object unityObject && unityObject == null))
            {
                _localPlayer = FindLocalPlayer();
                _staminaField = null;
                _maxStaminaField = null;
            }
            return _localPlayer;
        }

        /// <summary>
        /// Apply or restore flight physics state on the current local player. Originals
        /// are saved per player instance the first time flight touches it, so a respawn
        /// mid-flight saves the new instance originals instead of restoring stale values
        /// onto it. Safe to call every frame: it also re-asserts the trigger state if
        /// game code flips the collider.
        /// </summary>
        private static void ApplyFlightState()
        {
            try
            {
                object player = EnsureLocalPlayer();
                if (player == null) return;
                Type type = player.GetType();
                // Rigidbody and CapsuleCollider live in UnityEngine.PhysicsModule, which
                // the mod does not reference, so both are handled by reflection like the
                // network types.
                object body = CachedField(type, "rigidBody")?.GetValue(player);
                object collider = CachedField(type, "myCollider")?.GetValue(player);
                FieldInfo gravityField = CachedField(type, "gravityModifier");
                FieldInfo fallField = CachedField(type, "fallSpeed");

                if (_fly || _noclip)
                {
                    if (!ReferenceEquals(_flightAppliedTo, player))
                    {
                        _flightAppliedTo = player;
                        _savedColliderTrigger = collider != null
                            && CachedProperty(collider.GetType(), "isTrigger")
                                ?.GetValue(collider) is bool trigger && trigger;
                        _savedGravityModifier =
                            gravityField?.GetValue(player) is float gravity ? gravity : 1f;
                        _savedUseGravity = body == null
                            || !(CachedProperty(body.GetType(), "useGravity")
                                ?.GetValue(body) is bool useGravity) || useGravity;
                    }
                    gravityField?.SetValue(player, 0f);
                    fallField?.SetValue(player, 0f);
                    if (body != null)
                    {
                        CachedProperty(body.GetType(), "useGravity")?.SetValue(body, false);
                    }
                    if (collider != null)
                    {
                        CachedProperty(collider.GetType(), "isTrigger")
                            ?.SetValue(collider, _noclip || _savedColliderTrigger);
                    }
                }
                else if (ReferenceEquals(_flightAppliedTo, player))
                {
                    gravityField?.SetValue(player, _savedGravityModifier);
                    // Start the fall from zero so toggling off mid-air falls normally
                    // instead of slamming down with a stale accumulated fallSpeed.
                    fallField?.SetValue(player, 0f);
                    if (body != null)
                    {
                        CachedProperty(body.GetType(), "useGravity")
                            ?.SetValue(body, _savedUseGravity);
                    }
                    if (collider != null)
                    {
                        CachedProperty(collider.GetType(), "isTrigger")
                            ?.SetValue(collider, _savedColliderTrigger);
                    }
                    _flightAppliedTo = null;
                }
            }
            catch (Exception ex)
            {
                Warn("Practice: flight state failed: ", "Practice: flight state failed: " + ex.Message);
            }
        }

        /// <summary>
        /// scrPlayer.FixedUpdate postfix. The game has just written linearVelocity from
        /// adjustedMoveSpeed (camera yaw only) and fallSpeed, so flight overwrites the
        /// whole velocity with camera look direction including pitch. Only the local
        /// player instance is touched. As a client the local rigidbody still moves, but
        /// network transform sync may rubber-band it back, that is a documented limit.
        /// </summary>
        internal static void OnPlayerFixedUpdate(object player)
        {
            if (!_fly && !_noclip) return;
            try
            {
                object local = EnsureLocalPlayer();
                if (local == null || !ReferenceEquals(local, player)) return;
                Type type = player.GetType();
                object body = CachedField(type, "rigidBody")?.GetValue(player);
                if (body == null) return;

                Camera camera = CachedField(type, "playerCamera")?.GetValue(player) as Camera;
                Transform view = camera != null ? camera.transform : ((Component)player).transform;

                Vector2 move = Vector2.zero;
                object gameControl = GetGameControl();
                object moveInput = gameControl == null ? null
                    : CachedField(gameControl.GetType(), "moveInput")?.GetValue(gameControl);
                if (moveInput is Vector2 input) move = input;

                Vector3 wish = view.forward * move.y + view.right * move.x;
                Keyboard keyboard = Keyboard.current;
                if (keyboard != null)
                {
                    if (keyboard.spaceKey.isPressed) wish += Vector3.up;
                    if (keyboard.leftCtrlKey.isPressed || keyboard.cKey.isPressed) wish += Vector3.down;
                }
                if (wish.sqrMagnitude > 1f) wish.Normalize();

                float speed = Mathf.Clamp(ModConfig.PracticeFlySpeed.Value, 2f, 30f);
                if (keyboard != null && keyboard.leftShiftKey.isPressed) speed *= 2.5f;

                Vector3 velocity = wish * speed;
                if (!_flightDiagLogged)
                {
                    _flightDiagLogged = true;
                    SpeedrunModPlugin.Log.LogInfo(
                        "Practice: flight postfix running, moveInput=" + move +
                        " wish=" + wish + " velocity=" + velocity + ".");
                }
                CachedProperty(body.GetType(), "linearVelocity")?.SetValue(body, velocity);
                CachedField(type, "fallSpeed")?.SetValue(player, 0f);
                CachedField(type, "adjustedMoveSpeed")?.SetValue(player, velocity);
                CachedField(type, "isGrounded")?.SetValue(player, false);
                // Fall status in this game triggers on landing with fallSpeed below -24
                // in FixedUpdate. fallSpeed stays pinned at 0 while flying, so no fall
                // status accumulates in flight. Toggling off high up falls normally.
            }
            catch (Exception ex)
            {
                Warn("Practice: flight movement failed: ", "Practice: flight movement failed: " + ex.Message);
            }
        }


        internal static void ToggleNoMonsters() => SetNoMonsters(!_noMonsters);

        /// <summary>
        /// Practice no monsters, host only. Regular enemies spawn only from the
        /// server Update timer in scrGameControllerEscape (enemySpawnTime countdown,
        /// then instantiate into enemyList), dead enemies respawn by teleport/reset
        /// from that same list, and the ghost entity spawns in DoSpawning at floor
        /// generation. So while this is on the mod pins enemySpawnTime far out and
        /// sweeps twice a second: every enemyList entry and the ghost entity get
        /// their NetworkObject despawned and the list is cleared. The sweep covers
        /// floor transitions, where DoSpawning would otherwise bring the ghost back.
        /// Turning it off restores a normal spawn interval, no instant spawn.
        /// </summary>
        internal static void SetNoMonsters(bool on)
        {
            if (on == _noMonsters) return;
            if (on && BlockedByLegitOnly()) return;
            if (on)
            {
                object escape = GetEscapeScript();
                if (escape == null)
                {
                    SetMessage("Practice no monsters: no active session.");
                    return;
                }
                if (!IsServer())
                {
                    SetMessage("Practice no monsters: host only.");
                    SpeedrunModPlugin.Log.LogInfo("Practice: no monsters refused, not the host.");
                    return;
                }
                _noMonsters = true;
                _legitOff = true;
                _nextMonsterSweepAt = 0f;
                SweepMonsters();
                SetMessage("Practice no monsters ON. Spawn off, existing monsters removed. LEGIT: OFF.");
                SpeedrunModPlugin.Log.LogInfo("Practice: no monsters on, LEGIT latched OFF.");
            }
            else
            {
                _noMonsters = false;
                try
                {
                    object escape = GetEscapeScript();
                    // 1800 is the game minimum spawn interval in its frame units,
                    // so spawns resume on the normal cadence, not instantly.
                    if (escape != null)
                    {
                        CachedField(escape.GetType(), "enemySpawnTime")?.SetValue(escape, 1800f);
                    }
                }
                catch (Exception ex)
                {
                    Warn("nomob-off", "Practice: no monsters off failed: " + ex.Message);
                }
                SetMessage("Practice no monsters OFF. Spawns resume. LEGIT stays OFF.");
                SpeedrunModPlugin.Log.LogInfo("Practice: no monsters off, spawns resume.");
            }
        }

        /// <summary>
        /// One-time Kill All Monsters, host only. Despawns every enemyList entry and
        /// the ghost exactly like the No Monsters sweep, but leaves enemySpawnTime
        /// alone, so normal spawns resume on their own timer. A client attempt
        /// changes nothing and leaves LEGIT as it was.
        /// </summary>
        internal static void KillAllMonsters()
        {
            if (BlockedByLegitOnly()) return;
            object escape = GetEscapeScript();
            if (escape == null)
            {
                SetMessage("Practice kill monsters: no active session.");
                return;
            }
            if (!IsServer())
            {
                SetMessage("Practice kill monsters: host only.");
                SpeedrunModPlugin.Log.LogInfo("Practice: kill monsters refused, not the host.");
                return;
            }
            int removed = SweepMonsters(pinSpawnTimer: false);
            _legitOff = true;
            SetMessage("Practice: killed " + removed + " monster(s). Spawns continue. LEGIT: OFF.");
            SpeedrunModPlugin.Log.LogInfo(
                "Practice: kill all monsters removed " + removed + ", LEGIT latched OFF.");
        }

        private static int SweepMonsters(bool pinSpawnTimer = true)
        {
            try
            {
                object escape = GetEscapeScript();
                if (escape == null || !IsServer()) return 0;
                Type type = escape.GetType();
                if (pinSpawnTimer)
                {
                    CachedField(type, "enemySpawnTime")?.SetValue(escape, 360000f);
                }

                int removed = 0;
                if (CachedField(type, "enemyList")?.GetValue(escape) is IList enemies)
                {
                    // Copy first: despawning can mutate the list under us.
                    var copy = new List<object>();
                    foreach (object enemy in enemies) copy.Add(enemy);
                    foreach (object enemy in copy)
                    {
                        if (DespawnNetworkObject(enemy)) removed++;
                    }
                    enemies.Clear();
                }

                object entity = CachedField(type, "entity")?.GetValue(escape);
                if (entity != null && !(entity is UnityEngine.Object uo && uo == null))
                {
                    if (DespawnNetworkObject(entity)) removed++;
                    CachedField(type, "entity")?.SetValue(escape, null);
                }

                if (removed > 0 && pinSpawnTimer)
                {
                    SpeedrunModPlugin.Log.LogInfo(
                        "Practice: no monsters removed " + removed + " monster(s).");
                }
                return removed;
            }
            catch (Exception ex)
            {
                Warn("nomob-sweep", "Practice: monster sweep failed: " + ex.Message);
                return 0;
            }
        }

        private static bool DespawnNetworkObject(object component)
        {
            if (component == null) return false;
            if (component is UnityEngine.Object unityObject && unityObject == null) return false;
            GameObject go = (component as Component)?.gameObject;
            if (go == null) return false;
            Type networkObjectType = CachedType("Unity.Netcode.NetworkObject");
            if (networkObjectType == null) return false;
            object networkObject = go.GetComponent(networkObjectType);
            if (networkObject == null) return false;
            MethodInfo despawn = CachedMethod(networkObjectType, "Despawn");
            if (despawn == null) return false;
            // Despawn(bool destroy = true) in Netcode; pass true explicitly.
            despawn.Invoke(networkObject, new object[] { true });
            return true;
        }

        /// <summary>
        /// Teleport the local player to the current floor fuse box. The game has its
        /// own teleportToFuseBox() (fuseBoxScript.transform.position + forward, sent
        /// as a ClientRpc to the local client), but a ClientRpc can only be invoked
        /// by the server, so the mod moves the local player directly to the same
        /// spot and faces the box. That works as host or client; as a client,
        /// network sync may rubber-band the player back, same limit as fly. No fuse
        /// box or no player means nothing happened and LEGIT stays as it was.
        /// </summary>
        internal static void TeleportToFuseBox()
        {
            if (BlockedByLegitOnly()) return;
            try
            {
                object escape = GetEscapeScript();
                object fuseBox = escape == null ? null
                    : CachedField(escape.GetType(), "fuseBoxScript")?.GetValue(escape);
                object player = EnsureLocalPlayer();
                if (fuseBox == null || (fuseBox is UnityEngine.Object uo && uo == null)
                    || !(fuseBox is Component fuseComponent) || player == null
                    || !(player is Component playerComponent))
                {
                    SetMessage("Practice teleport: no fuse box on this floor.");
                    return;
                }

                Transform fuseTransform = fuseComponent.transform;
                Vector3 target = fuseTransform.position + fuseTransform.forward * 1.2f;
                playerComponent.transform.position = target;

                Type playerType = player.GetType();
                object body = CachedField(playerType, "rigidBody")?.GetValue(player);
                if (body != null)
                {
                    CachedProperty(body.GetType(), "position")?.SetValue(body, target);
                    CachedProperty(body.GetType(), "linearVelocity")
                        ?.SetValue(body, Vector3.zero);
                }
                CachedField(playerType, "fallSpeed")?.SetValue(player, 0f);

                Vector3 toFuse = fuseTransform.position - target;
                toFuse.y = 0f;
                if (toFuse.sqrMagnitude > 0.001f)
                {
                    playerComponent.transform.rotation =
                        Quaternion.LookRotation(toFuse.normalized);
                }

                _legitOff = true;
                SetMessage("Practice: teleported to the fuse box. LEGIT: OFF.");
                SpeedrunModPlugin.Log.LogInfo(
                    "Practice: teleported to fuse box, LEGIT latched OFF.");
            }
            catch (Exception ex)
            {
                SetMessage("Practice teleport failed, see the BepInEx log.");
                SpeedrunModPlugin.Log.LogError("Practice: teleport to fuse box failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Restart the current floor with the same seed and dungeon type, host only.
        /// CleanupFloor rolls a fresh gC.gameSeed and a weighted random dungeonType,
        /// then calls GenerateDungeonClientRpc(seed, currentFloor, dungeonType).
        /// The mod captures the live seed and type here and a Harmony prefix on that
        /// RPC swaps the arguments back before they are serialized, so every client
        /// regenerates the identical floor. Floor number goes through the jump path
        /// (currentFloor set to N - 1, CleanupFloor increments to N).
        /// </summary>
        internal static void RestartFloor()
        {
            if (BlockedByLegitOnly()) return;
            object escape = GetEscapeScript();
            if (escape == null)
            {
                SetMessage("Practice restart: no active session.");
                return;
            }
            object floor = CachedField(escape.GetType(), "currentFloor")?.GetValue(escape);
            if (!(floor is int currentFloor) || currentFloor < 1)
            {
                SetMessage("Practice restart: no floor generated yet.");
                return;
            }
            RequestSkip(currentFloor, sameSeed: true);
        }

        /// <summary>
        /// GenerateDungeonClientRpc prefix. Only fires its swap for a pending
        /// Restart Floor on the host; the first call is the server send, so replaced
        /// arguments are what clients receive and what the host loopback executes.
        /// </summary>
        internal static void OnGenerateDungeon(
            object escape, ref int seed, int floor, ref int dungeonType)
        {
            if (_pendingSameSeed)
            {
                // Restart wins over seeded derivation. In seeded mode both agree:
                // the captured seed is the derived seed of the same floor.
                _pendingSameSeed = false;
                SeedModule.NotifyGenerated(floor);
                SpeedrunModPlugin.Log.LogInfo(
                    "Practice: restart floor forcing seed " + _pendingSeed +
                    " and dungeon type " + _pendingDungeonType +
                    " (rolled seed " + seed + ", type " + dungeonType + ").");
                seed = _pendingSeed;
                dungeonType = _pendingDungeonType;
                return;
            }

            SeedModule.OnGenerateDungeon(escape, ref seed, floor, ref dungeonType);
        }

        /// <summary>Host check for SeedModule, same reflection path as practice.</summary>
        internal static bool IsServerHost()
        {
            return IsServer();
        }

        /// <summary>Connected to a session as a client, not the host.</summary>
        internal static bool IsConnectedClient()
        {
            return IsNetworkListening() && !IsServer();
        }

        /// <summary>
        /// NetworkManager is listening: a session exists, host or client. Quitting
        /// to the main menu and disconnects run resetNetStatus in the game, which
        /// shuts the NetworkManager down, so this goes false outside a session.
        /// </summary>
        internal static bool IsNetworkListening()
        {
            try
            {
                Type networkManagerType = CachedType("Unity.Netcode.NetworkManager");
                object singleton = networkManagerType == null
                    ? null
                    : CachedProperty(networkManagerType, "Singleton")?.GetValue(null);
                if (singleton == null)
                {
                    return false;
                }

                object listening = CachedProperty(singleton.GetType(), "IsListening")
                    ?.GetValue(singleton);
                return listening is bool listeningValue && listeningValue;
            }
            catch (Exception ex)
            {
                Warn("Practice: listening check failed: ", "Practice: listening check failed: " + ex.Message);
                return false;
            }
        }

        /// <summary>Escape controller session state name, null outside Escape.</summary>
        internal static string EscapeSessionState()
        {
            object escape = GetEscapeScript();
            return escape == null ? null : GetSessionState(escape);
        }

        /// <summary>Overlay message for SeedModule, same slot as practice messages.</summary>
        internal static void ShowMessage(string message)
        {
            SetMessage(message);
        }

        /// <summary>Latch LEGIT: OFF from outside practice, seed switching mid-run.</summary>
        internal static void LatchLegitOff(string message)
        {
            _legitOff = true;
            SetMessage(message);
        }

        /// <summary>
        /// Give fuses for the whole game. Host only: scrGameControllerEscape.fuses is a
        /// server-write NetworkVariable and scrFuseBox.TryPlaceFuseServerRpc decrements it
        /// on the server. A client attempt changes nothing and leaves LEGIT as it was.
        /// </summary>
        internal static void GiveFuses()
        {
            if (BlockedByLegitOnly()) return;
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
                object fuses = CachedField(escape.GetType(), "fuses")?.GetValue(escape);
                PropertyInfo value = fuses == null ? null : CachedProperty(fuses.GetType(), "Value");
                if (value == null)
                {
                    SetMessage("Practice fuses failed, see the BepInEx log.");
                    return;
                }
                value.SetValue(fuses, 999);
                _cachedFuses = 999;
                _fusesCacheAt = Time.unscaledTime;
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
            // Drawn from OnGUI several times per frame: refresh at most 4x per second.
            if (Time.unscaledTime - _fusesCacheAt < 0.25f)
            {
                return _cachedFuses;
            }
            _fusesCacheAt = Time.unscaledTime;
            try
            {
                object escape = GetEscapeScript();
                object fuses = escape == null ? null
                    : CachedField(escape.GetType(), "fuses")?.GetValue(escape);
                object value = fuses == null ? null
                    : CachedProperty(fuses.GetType(), "Value")?.GetValue(fuses);
                _cachedFuses = value is int count ? count : (int?)null;
                return _cachedFuses;
            }
            catch
            {
                _cachedFuses = null;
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
                Type type = CachedType("Unity.Netcode.NetworkManager");
                object singleton = type == null ? null
                    : CachedProperty(type, "Singleton")?.GetValue(null);
                object id = singleton == null ? null
                    : CachedProperty(singleton.GetType(), "LocalClientId")?.GetValue(singleton);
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
                    _staminaField = CachedField(_localPlayer.GetType(), "stamina");
                    _maxStaminaField = CachedField(_localPlayer.GetType(), "maxStamina");
                }
                if (_staminaField == null) return;
                float max = _maxStaminaField?.GetValue(_localPlayer) is float value ? value : 100f;
                _staminaField.SetValue(_localPlayer, max);
            }
            catch (Exception ex)
            {
                _localPlayer = null;
                Warn("Practice: stamina pin failed: ", "Practice: stamina pin failed: " + ex.Message);
            }
        }

        private static object FindLocalPlayer()
        {
            object gameControl = GetGameControl();
            if (gameControl == null) return null;
            object localId = CachedField(gameControl.GetType(), "localPlayerID")?.GetValue(gameControl);
            object players = CachedField(gameControl.GetType(), "gamePlayers")?.GetValue(gameControl);
            if (!(localId is int index) || !(players is System.Collections.IList list)
                || index < 0 || index >= list.Count)
            {
                return null;
            }
            object player = list[index];
            object playerObject = player == null ? null
                : CachedField(player.GetType(), "playerObject")?.GetValue(player);
            Type playerType = CachedType("scrPlayer");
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

        private static void RequestSkip(int targetFloor, bool sameSeed = false)
        {
            if (BlockedByLegitOnly()) return;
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

            if (sameSeed)
            {
                // Capture before the transition rolls a new seed in CleanupFloor.
                object gameControl = GetGameControl();
                object seed = gameControl == null ? null
                    : CachedField(gameControl.GetType(), "gameSeed")?.GetValue(gameControl);
                object dungeonType =
                    CachedField(escape.GetType(), "currentDungeonType")?.GetValue(escape);
                _pendingSeed = seed is int seedValue ? seedValue : 0;
                _pendingDungeonType = dungeonType is int typeValue ? typeValue : 0;
                _pendingSameSeed = true;
            }

            // Put the local player inside the elevator first, then wait a beat so the teleport
            // and the overlap check settle before CleanupFloor protects elevator contents.
            InvokeNoArgs(escape, "teleportToElevator");
            _pending = true;
            _pendingAt = Time.unscaledTime + TeleportDelaySeconds;
            _pendingTargetFloor = targetFloor;
            SetMessage(sameSeed
                ? "Practice: restarting floor " + targetFloor + " with the same seed..."
                : targetFloor > 0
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

            if (_noMonsters && Time.unscaledTime >= _nextMonsterSweepAt)
            {
                _nextMonsterSweepAt = Time.unscaledTime + 0.5f;
                SweepMonsters();
            }

            if (_fly || _noclip)
            {
                // Re-assert every frame so a respawned player instance gets flight
                // applied with its own saved originals.
                ApplyFlightState();
            }

            if (_busy && Time.unscaledTime - _busySince > BusyTimeoutSeconds)
            {
                _busy = false;
                Warn("skip-busy", "Practice: skip busy flag timed out, cleared.");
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
                object elevator = CachedField(escape.GetType(), "elevatorScript")?.GetValue(escape);
                if (elevator != null)
                {
                    object inside = CachedMethod(elevator.GetType(), "GetPlayersInside")
                        ?.Invoke(elevator, null);
                    if (inside != null)
                    {
                        CachedField(escape.GetType(), "playersInElevator")?.SetValue(escape, inside);
                    }
                }
            }
            catch (Exception ex)
            {
                Warn("Practice: playersInElevator refresh failed: ", "Practice: playersInElevator refresh failed: " + ex.Message);
            }

            if (targetFloor > 0)
            {
                int before = Math.Max(0, targetFloor - 1);
                CachedField(escape.GetType(), "currentFloor")?.SetValue(escape, before);
                SetDebugFloorField(before);
            }

            _legitOff = true;
            _busy = true;
            _busySince = Time.unscaledTime;
            TimerModule.OnPracticeSkip();
            try
            {
                MethodInfo start = CachedMethod(escape.GetType(), "startFloorChange");
                start?.Invoke(escape, new object[] { false });
            }
            catch (Exception ex)
            {
                _busy = false;
                _pendingSameSeed = false;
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
            Type type = CachedType("scrGameControl");
            return type == null ? null : CachedField(type, "Instance")?.GetValue(null);
        }

        private static object GetEscapeScript()
        {
            object gameControl = GetGameControl();
            if (gameControl == null)
            {
                return null;
            }

            return CachedField(gameControl.GetType(), "gameEscapeScript")?.GetValue(gameControl);
        }

        private static bool IsServer()
        {
            try
            {
                Type networkManagerType = CachedType("Unity.Netcode.NetworkManager");
                object singleton = networkManagerType == null
                    ? null
                    : CachedProperty(networkManagerType, "Singleton")?.GetValue(null);
                if (singleton == null)
                {
                    return false;
                }

                object isServer = CachedProperty(singleton.GetType(), "IsServer")?.GetValue(singleton);
                return isServer is bool value && value;
            }
            catch (Exception ex)
            {
                Warn("Practice: host check failed: ", "Practice: host check failed: " + ex.Message);
                return false;
            }
        }

        private static string GetSessionState(object escape)
        {
            try
            {
                object state = CachedField(escape.GetType(), "sessionState")?.GetValue(escape);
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
                CachedMethod(target.GetType(), methodName)?.Invoke(target, null);
            }
            catch (Exception ex)
            {
                Warn("invoke-" + methodName, "Practice: " + methodName + " failed: " + ex.Message);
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
                    : CachedField(gameControl.GetType(), "systemMenu")?.GetValue(gameControl);
                object field = systemMenu == null
                    ? null
                    : CachedField(systemMenu.GetType(), "hostSetFloor")?.GetValue(systemMenu);
                if (field != null)
                {
                    CachedProperty(field.GetType(), "text")
                        ?.SetValue(field, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
            }
            catch (Exception ex)
            {
                Warn("Practice: hostSetFloor write failed: ", "Practice: hostSetFloor write failed: " + ex.Message);
            }
        }
    }
}
