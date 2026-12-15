using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace BoneroomsSpeedrunMod
{
    /// <summary>
    /// Seeded runs. The host rolls gC.gameSeed (0 to 9999) and a weighted dungeonType
    /// in CleanupFloor, then GenerateDungeonClientRpc(seed, currentFloor, dungeonType)
    /// builds the floor on every client from DunGen Settings.Seed. A Harmony prefix on
    /// that RPC replaces both arguments with values derived from one master seed, so
    /// everyone who enters the same master seed plays the same floors. Only the host
    /// needs the mod: vanilla clients receive the replaced arguments over the RPC.
    /// Fuse and loot placement in DoSpawning uses UnityEngine.Random with no per-floor
    /// reseed in the game, so a prefix reseeds it from the master seed and floor.
    /// Enemy spawn timing and types during the floor stay partly random: they depend
    /// on elapsed time and player actions, a seed cannot fully fix them.
    /// Seeded mode is not practice: LEGIT stays ON, the stamp shows the seed, and PB
    /// and history are tracked separately from random runs. Changing or clearing the
    /// seed mid-run latches LEGIT: OFF, because seed switching mid-run is cheating.
    /// </summary>
    internal static class SeedModule
    {
        private const ulong FloorSeedSalt = 0xA0761D6478BD642FUL;
        private const ulong DungeonTypeSalt = 0xE7037ED1A0B428DBUL;
        private const ulong SpawnSeedSalt = 0x8EBC6AF09C88C6E3UL;
        private const float DisplayRefreshSeconds = 0.25f;

        private static bool _active;
        private static int _masterSeed;
        private static bool _floorOneGenerated;
        private static string _displayLine = "Seed: random";
        private static float _displayAt = -10f;

        // Reflection caches, same reason as PracticeModule: the menu header reads the
        // live seed on every GUI event, uncached lookups tank FPS.
        private static readonly Dictionary<string, Type> TypeCache =
            new Dictionary<string, Type>();
        private static readonly Dictionary<string, FieldInfo> FieldCache =
            new Dictionary<string, FieldInfo>();

        internal static bool Active => _active;

        internal static int MasterSeed => _masterSeed;

        /// <summary>Short state for UI: the master seed, or random.</summary>
        internal static string StateText => _active
            ? _masterSeed.ToString(CultureInfo.InvariantCulture)
            : "random";

        /// <summary>
        /// Mandatory menu header line, always visible on every tab. Shows the master
        /// seed or random, plus the live floor seed actually rolled or forced, so any
        /// layout can be identified and reproduced later. Refreshed at most 4x/second.
        /// </summary>
        internal static string DisplayLine
        {
            get
            {
                if (Time.unscaledTime - _displayAt >= DisplayRefreshSeconds)
                {
                    _displayAt = Time.unscaledTime;
                    _displayLine = BuildDisplayLine();
                }

                return _displayLine;
            }
        }

        private static string BuildDisplayLine()
        {
            string head = "Seed: " + StateText;
            try
            {
                object gameControl = GetGameControl();
                object escape = gameControl == null
                    ? null
                    : CachedField(gameControl.GetType(), "gameEscapeScript")?.GetValue(gameControl);
                if (gameControl == null || escape == null)
                {
                    return head + " | Floor - seed: -";
                }

                object floor = CachedField(escape.GetType(), "currentFloor")?.GetValue(escape);
                object seed = CachedField(gameControl.GetType(), "gameSeed")?.GetValue(gameControl);
                object type = CachedField(escape.GetType(), "currentDungeonType")?.GetValue(escape);
                if (!(floor is int floorValue) || floorValue < 1 || !(seed is int seedValue))
                {
                    return head + " | Floor - seed: -";
                }

                string line = head + " | Floor " + floorValue + " seed: " + seedValue;
                if (type is int typeValue)
                {
                    line += " | Type " + typeValue;
                }

                return line;
            }
            catch
            {
                return head + " | Floor - seed: -";
            }
        }

        /// <summary>
        /// Apply a master seed. Host only while connected; mid-run latches LEGIT OFF,
        /// unless Legit Only is on: then a mid-run change is blocked, seed unchanged.
        /// </summary>
        internal static bool Apply(int masterSeed)
        {
            if (PracticeModule.LegitOnly && IsMidRun())
            {
                PracticeModule.ShowMessage("Legit Only: seed locked mid-run.");
                SpeedrunModPlugin.Log.LogInfo("Seed: apply blocked by Legit Only mid-run.");
                return false;
            }

            if (PracticeModule.IsConnectedClient())
            {
                _active = false;
                PracticeModule.ShowMessage("Seed: host only.");
                SpeedrunModPlugin.Log.LogInfo("Seed: apply refused, not the host.");
                return false;
            }

            bool midRun = IsMidRun();
            _active = true;
            _masterSeed = masterSeed;
            _displayAt = -10f;
            if (midRun)
            {
                PracticeModule.LatchLegitOff("Seed changed mid-run. LEGIT: OFF.");
                SpeedrunModPlugin.Log.LogInfo(
                    "Seed: master seed " + masterSeed + " applied mid-run, LEGIT latched OFF.");
            }
            else
            {
                PracticeModule.ShowMessage("Seed " + masterSeed + " on. Same floors every run.");
                SpeedrunModPlugin.Log.LogInfo("Seed: master seed " + masterSeed + " applied.");
            }

            return true;
        }

        /// <summary>Back to random runs. Mid-run clear latches LEGIT OFF like a change.</summary>
        internal static void Clear()
        {
            if (!_active)
            {
                PracticeModule.ShowMessage("Seed: already random.");
                return;
            }

            bool midRun = IsMidRun();
            if (midRun && PracticeModule.LegitOnly)
            {
                PracticeModule.ShowMessage("Legit Only: seed locked mid-run.");
                SpeedrunModPlugin.Log.LogInfo("Seed: clear blocked by Legit Only mid-run.");
                return;
            }

            _active = false;
            _displayAt = -10f;
            if (midRun)
            {
                PracticeModule.LatchLegitOff("Seed cleared mid-run. LEGIT: OFF.");
                SpeedrunModPlugin.Log.LogInfo("Seed: cleared mid-run, LEGIT latched OFF.");
            }
            else
            {
                PracticeModule.ShowMessage("Seed cleared. Random floors.");
                SpeedrunModPlugin.Log.LogInfo("Seed: cleared, random runs.");
            }
        }

        /// <summary>A random master seed for the input field, 0 to 999999.</summary>
        internal static int RandomMasterSeed()
        {
            return new System.Random().Next(0, 1000000);
        }

        private static bool IsMidRun()
        {
            return (TimerModule.RunActive && !TimerModule.RunFinished) || _floorOneGenerated;
        }

        /// <summary>Run in progress for the Legit Only lock: timer running or floor 1 generated.</summary>
        internal static bool MidRun => IsMidRun();

        /// <summary>Game over or manual reset: seed changes are free again.</summary>
        internal static void NotifyRunEnded()
        {
            _floorOneGenerated = false;
        }

        /// <summary>Any host floor generation; floor 1 locks seed changes until run end.</summary>
        internal static void NotifyGenerated(int floor)
        {
            if (floor <= 1)
            {
                _floorOneGenerated = true;
            }
        }

        /// <summary>
        /// GenerateDungeonClientRpc prefix on the host. Replaces the rolled seed and
        /// dungeon type with master-seed derivations before the RPC is serialized.
        /// On clients this is a no-op: they receive the host arguments as sent.
        /// </summary>
        internal static void OnGenerateDungeon(
            object escape, ref int seed, int floor, ref int dungeonType)
        {
            if (!PracticeModule.IsServerHost())
            {
                return;
            }

            NotifyGenerated(floor);
            if (!_active)
            {
                return;
            }

            int derivedSeed = FloorSeed(_masterSeed, floor);
            int derivedType = DungeonTypeFor(escape, _masterSeed, floor);
            SpeedrunModPlugin.Log.LogInfo(
                "Seed: master " + _masterSeed + " floor " + floor +
                " seed " + derivedSeed + " type " + derivedType +
                " (rolled seed " + seed + ", type " + dungeonType + ").");
            seed = derivedSeed;
            dungeonType = derivedType;
            _displayAt = -10f;
        }

        /// <summary>
        /// DoSpawning prefix on the host. The method is an iterator: the prefix runs
        /// when CleanupFloor calls DoSpawning() for StartCoroutine, and StartCoroutine
        /// runs the body to its first yield in the same call, so reseeding here lands
        /// right before the totalFuses roll with no other Random consumer in between.
        /// Later fuse and loot iterations yield per frame, so interleaved Random use
        /// elsewhere can still shift later rolls: placement is reproducible in the
        /// normal flow, not guaranteed bit for bit.
        /// </summary>
        internal static void OnDoSpawning(object escape)
        {
            if (!_active || !PracticeModule.IsServerHost())
            {
                return;
            }

            object floor = escape == null
                ? null
                : CachedField(escape.GetType(), "currentFloor")?.GetValue(escape);
            int floorValue = floor is int value ? value : 1;
            int spawnSeed = SpawnSeed(_masterSeed, floorValue);
            UnityEngine.Random.InitState(spawnSeed);
            SpeedrunModPlugin.Log.LogInfo(
                "Seed: spawn reseed master " + _masterSeed + " floor " + floorValue +
                " spawn seed " + spawnSeed + ".");
        }

        /// <summary>Floor seed 0 to 9999, stable across runs and platforms.</summary>
        internal static int FloorSeed(int masterSeed, int floor)
        {
            return (int)(Hash(masterSeed, floor, FloorSeedSalt) % 10000UL);
        }

        /// <summary>Spawn reseed value for UnityEngine.Random.InitState.</summary>
        internal static int SpawnSeed(int masterSeed, int floor)
        {
            return (int)(Hash(masterSeed, floor, SpawnSeedSalt) & 0x7FFFFFFFUL);
        }

        /// <summary>
        /// Weighted dungeon type pick with the game weights, derived from the master
        /// seed and floor. Falls back to type 0 when weights are unreadable.
        /// </summary>
        internal static int DungeonTypeFor(object escape, int masterSeed, int floor)
        {
            float[] weights = ReadDungeonWeights(escape);
            if (weights == null || weights.Length == 0)
            {
                SpeedrunModPlugin.Log.LogWarning(
                    "Seed: dungeon weights unreadable, type 0 for floor " + floor + ".");
                return 0;
            }

            return PickWeighted(weights, Hash(masterSeed, floor, DungeonTypeSalt));
        }

        /// <summary>Weighted pick from a hash, same cumulative walk as the game.</summary>
        internal static int PickWeighted(float[] weights, ulong hash)
        {
            double total = 0d;
            foreach (float weight in weights)
            {
                total += Math.Max(0f, weight);
            }

            if (total <= 0d)
            {
                return 0;
            }

            double roll = (hash >> 11) * (1.0 / 9007199254740992.0) * total;
            double cumulative = 0d;
            for (int i = 0; i < weights.Length; i++)
            {
                cumulative += Math.Max(0f, weights[i]);
                if (roll <= cumulative)
                {
                    return i;
                }
            }

            return weights.Length - 1;
        }

        /// <summary>
        /// Splitmix64-style integer hash of master seed, floor and salt. Own hash on
        /// purpose: string.GetHashCode is not stable across runs or platforms.
        /// </summary>
        internal static ulong Hash(int masterSeed, int floor, ulong salt)
        {
            unchecked
            {
                ulong z = (ulong)(uint)masterSeed
                    + 0x9E3779B97F4A7C15UL * (ulong)(uint)(floor + 1)
                    + salt;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        private static float[] ReadDungeonWeights(object escape)
        {
            try
            {
                object types = escape == null
                    ? null
                    : CachedField(escape.GetType(), "dungeonTypes")?.GetValue(escape);
                if (!(types is IEnumerable list))
                {
                    return null;
                }

                List<float> weights = new List<float>();
                foreach (object entry in list)
                {
                    object weight = entry == null
                        ? null
                        : CachedField(entry.GetType(), "dungeonWeight")?.GetValue(entry);
                    weights.Add(weight is float value ? value : 0f);
                }

                return weights.ToArray();
            }
            catch (Exception ex)
            {
                SpeedrunModPlugin.Log.LogWarning(
                    "Seed: reading dungeon weights failed: " + ex.Message);
                return null;
            }
        }

        private static object GetGameControl()
        {
            Type type = CachedType("scrGameControl");
            return type == null ? null : CachedField(type, "Instance")?.GetValue(null);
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
            string key = type.FullName + "." + name;
            if (!FieldCache.TryGetValue(key, out FieldInfo field))
            {
                field = AccessTools.Field(type, name);
                FieldCache[key] = field;
            }

            return field;
        }
    }
}
