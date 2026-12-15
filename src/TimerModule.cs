using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BepInEx;
using UnityEngine;

namespace BoneroomsSpeedrunMod
{
    /// <summary>
    /// Double speedrun timer, display only. Signals come from the game's own flow (decompiled
    /// Assembly-CSharp, verified 2026-12-15):
    /// - Floor start: scrElevator.openDoors(), called by
    ///   scrGameControllerEscape.OpenElevatorClientRpc() after the floor is generated, all clients
    ///   are ready and the session state switched to Match. currentFloor is already incremented.
    /// - Floor end: scrPlayerHUD.startEscapeResults(), the exact call that shows "- FLOOR CLEARED -".
    ///   The elevator doors have fully closed and the results screen starts.
    /// - Run end (game over): scrPlayerHUD.showEscapeGameover(), shows "- GAME OVER -".
    /// The total timer runs from the floor 1 doors opening until game over, including results and
    /// generation time between floors. The floor timer runs from doors opening to FLOOR CLEARED.
    /// A finished floor split is kept on screen and appended to a splits file; it is never wiped
    /// by the next floor starting.
    /// </summary>
    internal static class TimerModule
    {
        internal sealed class Split
        {
            internal int Floor;
            internal double FloorSeconds;
            internal double TotalSeconds;
        }

        private static readonly List<Split> SplitsList = new List<Split>();

        private static bool _runActive;
        private static bool _runFinished;
        private static bool _floorActive;
        private static int _currentFloor;
        private static double _runStartTime;
        private static double _floorStartTime;
        private static double _finalTotalSeconds;
        private static double _lastFloorSeconds;

        internal static IReadOnlyList<Split> Splits => SplitsList;

        internal static bool RunActive => _runActive;

        internal static bool RunFinished => _runFinished;

        internal static bool FloorActive => _floorActive;

        internal static int CurrentFloor => _currentFloor;

        internal static double TotalSeconds =>
            _runFinished ? _finalTotalSeconds
            : _runActive ? Time.realtimeSinceStartupAsDouble - _runStartTime
            : 0d;

        internal static double FloorSeconds =>
            _floorActive ? Time.realtimeSinceStartupAsDouble - _floorStartTime
            : _lastFloorSeconds;

        /// <summary>Elevator doors start opening on a generated floor: the floor timer starts.</summary>
        internal static void OnFloorStarted(int floor)
        {
            double now = Time.realtimeSinceStartupAsDouble;

            // A fresh run always begins at floor 1. Also treat doors opening with no active run
            // (mod loaded mid-run, or after game over) as a new run so the total never goes stale.
            if (floor <= 1 || !_runActive || _runFinished)
            {
                SplitsList.Clear();
                _runActive = true;
                _runFinished = false;
                _runStartTime = now;
                _finalTotalSeconds = 0d;
                SpeedrunModPlugin.Log.LogInfo("Timer: run started at floor " + floor + ".");
            }

            // openDoors can fire again for the same floor (reconnect, duplicate RPC execution);
            // never restart a floor that is already being timed.
            if (_floorActive && _currentFloor == floor)
            {
                return;
            }

            _currentFloor = floor;
            _floorActive = true;
            _floorStartTime = now;
            _lastFloorSeconds = 0d;
            SpeedrunModPlugin.Log.LogInfo(
                "Timer: floor " + floor + " started, total " + Format(TotalSeconds) + ".");
        }

        /// <summary>"- FLOOR CLEARED -" appeared: stop the floor timer and save the split.</summary>
        internal static void OnFloorCleared()
        {
            if (!_floorActive)
            {
                return;
            }

            double now = Time.realtimeSinceStartupAsDouble;
            _floorActive = false;
            _lastFloorSeconds = now - _floorStartTime;

            Split split = new Split
            {
                Floor = _currentFloor,
                FloorSeconds = _lastFloorSeconds,
                TotalSeconds = now - _runStartTime,
            };
            SplitsList.Add(split);

            SpeedrunModPlugin.Log.LogInfo(
                "Timer: floor " + split.Floor + " cleared in " + Format(split.FloorSeconds) +
                ", total " + Format(split.TotalSeconds) + ".");
            AppendSplitToFile(split);
        }

        /// <summary>"- GAME OVER -" appeared: the run ends, splits stay visible.</summary>
        internal static void OnGameOver()
        {
            if (!_runActive || _runFinished)
            {
                return;
            }

            double now = Time.realtimeSinceStartupAsDouble;
            if (_floorActive)
            {
                _floorActive = false;
                _lastFloorSeconds = now - _floorStartTime;
            }

            _runFinished = true;
            _finalTotalSeconds = now - _runStartTime;
            SpeedrunModPlugin.Log.LogInfo(
                "Timer: game over on floor " + _currentFloor +
                ", final total " + Format(_finalTotalSeconds) + ".");
        }

        /// <summary>Manual reset from the menu. Clears the run and every split.</summary>
        internal static void Reset()
        {
            _runActive = false;
            _runFinished = false;
            _floorActive = false;
            _currentFloor = 0;
            _finalTotalSeconds = 0d;
            _lastFloorSeconds = 0d;
            SplitsList.Clear();
            SpeedrunModPlugin.Log.LogInfo("Timer: reset from the menu.");
        }

        /// <summary>mm:ss.mmm, or h:mm:ss.mmm past one hour.</summary>
        internal static string Format(double seconds)
        {
            if (seconds < 0d)
            {
                seconds = 0d;
            }

            TimeSpan span = TimeSpan.FromSeconds(seconds);
            string millis = span.Milliseconds.ToString("000", CultureInfo.InvariantCulture);
            if (span.TotalHours >= 1d)
            {
                return ((int)span.TotalHours).ToString(CultureInfo.InvariantCulture) + ":" +
                       span.Minutes.ToString("00", CultureInfo.InvariantCulture) + ":" +
                       span.Seconds.ToString("00", CultureInfo.InvariantCulture) + "." + millis;
            }

            return span.Minutes.ToString("00", CultureInfo.InvariantCulture) + ":" +
                   span.Seconds.ToString("00", CultureInfo.InvariantCulture) + "." + millis;
        }

        private static void AppendSplitToFile(Split split)
        {
            try
            {
                string path = Path.Combine(Paths.ConfigPath, "bonerooms-splits.txt");
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) +
                              " floor " + split.Floor +
                              " floor_time " + Format(split.FloorSeconds) +
                              " total_time " + Format(split.TotalSeconds) +
                              Environment.NewLine;
                File.AppendAllText(path, line);
            }
            catch (Exception ex)
            {
                // The on-screen split is the primary record; a failed file write must not break the run.
                SpeedrunModPlugin.Log.LogWarning("Timer: could not append split to file: " + ex.Message);
            }
        }
    }
}
