using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BepInEx;
using UnityEngine;
using UnityEngine.SceneManagement;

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

            /// <summary>Delta of the total against the PB split of the same floor, when known.</summary>
            internal bool HasDelta;
            internal double DeltaSeconds;

            /// <summary>The floor beat its best segment.</summary>
            internal bool IsGold;

            /// <summary>Split was skipped by hand, the floor time is the moment of the skip.</summary>
            internal bool Skipped;

            /// <summary>Split belongs to a LEGIT: OFF practice session. Never feeds PB or best segments.</summary>
            internal bool Practice;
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
        private static bool _runSeeded;
        private static bool _runLegitOnly;
        private static string _runCategoryKey = "escape";
        private static bool _categoryFinished;
        private static int _runMasterSeed;
        // Session presence, refreshed by Tick at most 4x/second. The game loads
        // sceneMainMenu for the menu and lobby and sceneEscapeGame for Escape,
        // and resetNetStatus shuts the NetworkManager down on quit or disconnect.
        private static bool _sessionPresent;
        private static bool _inEscapeSession;
        private static int _sessionSerial;
        private static int _runSessionSerial = -1;
        private static int _outChecks;
        private static float _nextSessionCheckAt;
        private static bool _lastRunWasNewPb;
        private static double _lastRunPbDeltaSeconds;
        private static bool _lastRunHasPbDelta;

        internal static IReadOnlyList<Split> Splits => SplitsList;

        internal static bool RunActive => _runActive;

        /// <summary>Inside an Escape session right now, not menu or lobby.</summary>
        internal static bool InEscapeSession => _sessionPresent;

        /// <summary>
        /// Overlay and toasts show only for a run started in the current Escape
        /// session. A finished run from a previous session stays frozen for the
        /// summary and Copy Result, but never draws in the menu or a new lobby.
        /// </summary>
        internal static bool OverlayVisible =>
            _runActive && _sessionPresent && _runSessionSerial == _sessionSerial;

        /// <summary>
        /// Session watcher, called every frame from the menu behaviour, checks
        /// at most 4x/second. Leaving the session mid-run (quit to menu,
        /// disconnect) abandons the run through the normal reset path, so menu
        /// time never counts and stats match a manual reset. Two consecutive
        /// out checks are required, so a scene-load flicker cannot kill a run.
        /// </summary>
        internal static void Tick()
        {
            if (Time.unscaledTime < _nextSessionCheckAt)
            {
                return;
            }

            _nextSessionCheckAt = Time.unscaledTime + 0.25f;
            RefreshSession();
        }

        private static void RefreshSession()
        {
            string scene = SceneManager.GetActiveScene().name;
            if (string.IsNullOrEmpty(scene))
            {
                // Mid scene load: keep the last known presence.
                return;
            }

            bool present = ComputeSessionPresent(scene);
            _sessionPresent = present;
            if (present)
            {
                _outChecks = 0;
                if (!_inEscapeSession)
                {
                    _inEscapeSession = true;
                    _sessionSerial++;
                    SpeedrunModPlugin.Log.LogInfo(
                        "Timer: Escape session entered, serial " + _sessionSerial + ".");
                }

                return;
            }

            if (!_inEscapeSession)
            {
                return;
            }

            _outChecks++;
            if (_outChecks < 2)
            {
                return;
            }

            _inEscapeSession = false;
            _outChecks = 0;
            OnSessionEnded();
        }

        private static bool ComputeSessionPresent(string scene)
        {
            if (scene == "sceneMainMenu")
            {
                return false;
            }

            if (!PracticeModule.IsNetworkListening())
            {
                return false;
            }

            if (scene == "sceneEscapeGame")
            {
                return true;
            }

            // Scene renamed in a game update: fall back to the Escape
            // controller state, Match and Regenerating are live floors,
            // PostGame is the game over screen inside the session.
            string state = PracticeModule.EscapeSessionState();
            return state == "Match" || state == "Regenerating" || state == "PostGame";
        }

        private static void OnSessionEnded()
        {
            CategoryModule.ClearToasts();
            if (!_runActive)
            {
                SeedModule.NotifyRunEnded();
                return;
            }

            if (_runFinished)
            {
                // Stats were recorded at game over or the category finish.
                // Keep the frozen result for the summary, hide the overlay.
                SeedModule.NotifyRunEnded();
                SpeedrunModPlugin.Log.LogInfo(
                    "Timer: session ended after finish, final total " +
                    Format(_finalTotalSeconds) + " kept, overlay hidden.");
                return;
            }

            SpeedrunModPlugin.Log.LogInfo(
                "Timer: session ended mid-run at floor " + _currentFloor +
                ", total " + Format(TotalSeconds) + ", run abandoned as reset.");
            Reset();
        }

        internal static bool RunFinished => _runFinished;

        internal static bool FloorActive => _floorActive;

        /// <summary>Seeded mode snapshot of the current or last run.</summary>
        internal static bool RunSeeded => _runSeeded;

        internal static int RunMasterSeed => _runMasterSeed;

        /// <summary>Legit Only snapshot of the current or last run.</summary>
        internal static bool RunLegitOnly => _runLegitOnly;

        /// <summary>Category snapshot of the current or last run.</summary>
        internal static string RunCategoryKey => _runCategoryKey;

        internal static bool CategoryFinished => _categoryFinished;

        /// <summary>Legit Only switched on during a run: the run counts as locked.</summary>
        internal static void MarkLegitOnlyRun()
        {
            if (_runActive && !_runFinished)
            {
                _runLegitOnly = true;
            }
        }

        internal static int CurrentFloor => _currentFloor;

        internal static double TotalSeconds =>
            _runFinished ? _finalTotalSeconds
            : _runActive ? Time.realtimeSinceStartupAsDouble - _runStartTime
            : 0d;

        internal static double FloorSeconds =>
            _floorActive ? Time.realtimeSinceStartupAsDouble - _floorStartTime
            : _lastFloorSeconds;

        /// <summary>The last finished run became the new PB.</summary>
        internal static bool LastRunWasNewPb => _lastRunWasNewPb;

        internal static bool LastRunHasPbDelta => _lastRunHasPbDelta;

        /// <summary>Final total minus the PB total from before the run, negative means faster.</summary>
        internal static double LastRunPbDeltaSeconds => _lastRunPbDeltaSeconds;

        /// <summary>Elevator doors start opening on a generated floor: the floor timer starts.</summary>
        internal static void OnFloorStarted(int floor)
        {
            RefreshSession();
            PracticeModule.NotifyFloorStarted();
            double now = Time.realtimeSinceStartupAsDouble;

            // A fresh run always begins at floor 1. Also treat doors opening with no active run
            // (mod loaded mid-run, or after game over) as a new run so the total never goes stale.
            bool startsNewRun = floor <= 1 || !_runActive || _runFinished;
            if (startsNewRun)
            {
                _runSeeded = SeedModule.Active;
                _runMasterSeed = SeedModule.MasterSeed;
                _runLegitOnly = PracticeModule.LegitOnly;
                _runCategoryKey = CategoryModule.Selected.Key;
                _categoryFinished = false;
                CategoryModule.OnRunStarted();
                if ((!_runActive || _runFinished) && !PracticeModule.LegitOff)
                {
                    if (_runCategoryKey == "escape")
                    {
                        RunStats.OnRunStarted(_runSeeded);
                    }
                    else
                    {
                        RunStats.OnCategoryRunStarted(_runCategoryKey, _runSeeded);
                    }
                }

                _lastRunWasNewPb = false;
                _lastRunHasPbDelta = false;
                SplitsList.Clear();
                _runSessionSerial = _sessionSerial;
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
                Practice = PracticeModule.LegitOff,
            };
            if (!split.Practice && _runCategoryKey == "escape")
            {
                RunStats.RegisterSplit(split, _runSeeded);
            }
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
            SeedModule.NotifyRunEnded();
            if (PracticeModule.LegitOff)
            {
                // Practice sessions never touch PB, best segments, counters or history.
                _lastRunWasNewPb = false;
                _lastRunHasPbDelta = false;
                SpeedrunModPlugin.Log.LogInfo(
                    "Timer: practice game over on floor " + _currentFloor +
                    ", final total " + Format(_finalTotalSeconds) + ", stats untouched.");
                return;
            }

            if (_runCategoryKey != "escape")
            {
                // Game over without the category event: history only, no PB.
                _lastRunWasNewPb = false;
                _lastRunHasPbDelta = false;
                RunStats.OnCategoryRunEnded(
                    SplitsList, _finalTotalSeconds, _currentFloor, _runCategoryKey,
                    _runSeeded, _runMasterSeed, _runLegitOnly, false);
                SpeedrunModPlugin.Log.LogInfo(
                    "Timer: category " + _runCategoryKey + " game over without finish, total " +
                    Format(_finalTotalSeconds) + ".");
                return;
            }

            bool hadPb = RunStats.HasPb(_runSeeded)
                && RunStats.PbFloorCount(_runSeeded) == SplitsList.Count;
            double previousPbTotal = RunStats.PbTotalSeconds(_runSeeded);
            _lastRunWasNewPb = RunStats.OnRunFinished(
                SplitsList, _finalTotalSeconds, _currentFloor, _runSeeded, _runMasterSeed);
            _lastRunHasPbDelta = hadPb;
            _lastRunPbDeltaSeconds = hadPb ? _finalTotalSeconds - previousPbTotal : 0d;
            SpeedrunModPlugin.Log.LogInfo(
                "Timer: game over on floor " + _currentFloor +
                ", final total " + Format(_finalTotalSeconds) + ".");
        }

        /// <summary>Manual reset from the menu or the quick reset hotkey. Clears run and splits.</summary>
        internal static void Reset()
        {
            if (!PracticeModule.LegitOff && _runActive && !_runFinished && (SplitsList.Count > 0 || TotalSeconds > 5d))
            {
                if (_runCategoryKey == "escape")
                {
                    RunStats.OnRunReset(
                        SplitsList, TotalSeconds, _currentFloor, _runSeeded, _runMasterSeed);
                }
                else
                {
                    RunStats.OnCategoryRunEnded(
                        SplitsList, TotalSeconds, _currentFloor, _runCategoryKey,
                        _runSeeded, _runMasterSeed, _runLegitOnly, false, reset: true);
                }
            }

            SeedModule.NotifyRunEnded();
            CategoryModule.ClearToasts();

            _runActive = false;
            _runFinished = false;
            _categoryFinished = false;
            _floorActive = false;
            _currentFloor = 0;
            _finalTotalSeconds = 0d;
            _lastFloorSeconds = 0d;
            SplitsList.Clear();
            SpeedrunModPlugin.Log.LogInfo("Timer: reset by hand.");
        }

        /// <summary>
        /// Category event fired (target enemy died, or any player died in Death):
        /// total and floor timers freeze at the event, summary and PB follow.
        /// </summary>
        internal static void FinishCategoryEvent(string reason)
        {
            if (!_runActive || _runFinished || _runCategoryKey == "escape")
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
            _categoryFinished = true;
            _finalTotalSeconds = now - _runStartTime;
            SeedModule.NotifyRunEnded();
            CategoryModule.Category category = CategoryModule.ByKey(_runCategoryKey);
            PracticeModule.ShowMessage(
                "FINISHED " + category.Name + " " + Format(_finalTotalSeconds) + ".");
            if (PracticeModule.LegitOff)
            {
                _lastRunWasNewPb = false;
                _lastRunHasPbDelta = false;
                SpeedrunModPlugin.Log.LogInfo(
                    "Timer: category " + category.Name + " finished in practice (" + reason +
                    "), final " + Format(_finalTotalSeconds) + ", stats untouched.");
                return;
            }

            double previousPb = RunStats.CategoryPbSeconds(_runCategoryKey, _runSeeded);
            _lastRunWasNewPb = RunStats.OnCategoryRunEnded(
                SplitsList, _finalTotalSeconds, _currentFloor, _runCategoryKey,
                _runSeeded, _runMasterSeed, _runLegitOnly, true);
            _lastRunHasPbDelta = previousPb > 0d;
            _lastRunPbDeltaSeconds = previousPb > 0d ? _finalTotalSeconds - previousPb : 0d;
            SpeedrunModPlugin.Log.LogInfo(
                "Timer: category " + category.Name + " finished (" + reason +
                "), final " + Format(_finalTotalSeconds) + ".");
        }

        /// <summary>
        /// Manual split hotkey: finishes the current floor split right now. The later automatic
        /// FLOOR CLEARED signal then finds no active floor and cannot double-save the split.
        /// </summary>
        internal static void ManualSplit()
        {
            if (!_floorActive)
            {
                return;
            }

            SpeedrunModPlugin.Log.LogInfo("Timer: manual split on floor " + _currentFloor + ".");
            OnFloorCleared();
        }

        /// <summary>
        /// Skip hotkey: records the current floor as skipped at this moment, so the split list stays
        /// in floor order without pretending the floor was cleared.
        /// </summary>
        internal static void SkipSplit()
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
                Skipped = true,
            };
            SplitsList.Add(split);
            SpeedrunModPlugin.Log.LogInfo("Timer: floor " + split.Floor + " split skipped by hand.");
        }

        /// <summary>
        /// Practice floor skip: the current floor split is recorded as skipped and practice, with
        /// no delta, no gold and no stats. The total timer keeps running for pacing, the next
        /// floor timer starts when its doors open as usual.
        /// </summary>
        internal static void OnPracticeSkip()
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
                TotalSeconds = _runActive ? now - _runStartTime : 0d,
                Skipped = true,
                Practice = true,
            };
            SplitsList.Add(split);
            SpeedrunModPlugin.Log.LogInfo("Timer: floor " + split.Floor + " skipped in practice.");
        }

        /// <summary>
        /// Undo hotkey: removes the last split. When that split was the current floor and the next
        /// floor has not started yet, the floor timer resumes from the split time, so an accidental
        /// manual split costs nothing. Best segments and history are not rolled back.
        /// </summary>
        internal static void UndoSplit()
        {
            if (SplitsList.Count == 0)
            {
                return;
            }

            Split removed = SplitsList[SplitsList.Count - 1];
            SplitsList.RemoveAt(SplitsList.Count - 1);
            if (!_floorActive && !_runFinished && removed.Floor == _currentFloor)
            {
                _floorActive = true;
                _floorStartTime = Time.realtimeSinceStartupAsDouble - removed.FloorSeconds;
                _lastFloorSeconds = 0d;
            }

            SpeedrunModPlugin.Log.LogInfo("Timer: split for floor " + removed.Floor + " undone.");
        }

        /// <summary>Best floor time of the current run, 0 when no floor is finished.</summary>
        internal static double BestFloorSeconds
        {
            get
            {
                double best = 0d;
                foreach (Split split in SplitsList)
                {
                    if (!split.Skipped && (best <= 0d || split.FloorSeconds < best))
                    {
                        best = split.FloorSeconds;
                    }
                }

                return best;
            }
        }

        internal static double WorstFloorSeconds
        {
            get
            {
                double worst = 0d;
                foreach (Split split in SplitsList)
                {
                    if (!split.Skipped && split.FloorSeconds > worst)
                    {
                        worst = split.FloorSeconds;
                    }
                }

                return worst;
            }
        }

        internal static double AverageFloorSeconds
        {
            get
            {
                double sum = 0d;
                int count = 0;
                foreach (Split split in SplitsList)
                {
                    if (!split.Skipped)
                    {
                        sum += split.FloorSeconds;
                        count++;
                    }
                }

                return count > 0 ? sum / count : 0d;
            }
        }

        /// <summary>Plain text result for a speedrun.com submission comment.</summary>
        internal static string BuildResultText()
        {
            System.Text.StringBuilder text = new System.Text.StringBuilder();
            string categoryKey = _runActive || _runFinished
                ? _runCategoryKey
                : CategoryModule.Selected.Key;
            text.AppendLine(
                "The Bonerooms " + CategoryModule.ByKey(categoryKey).Name +
                " - " + Format(TotalSeconds));
            text.AppendLine("Floors cleared: " + SplitsList.Count);
            foreach (Split split in SplitsList)
            {
                text.AppendLine(
                    "Floor " + split.Floor + ": " + Format(split.FloorSeconds) +
                    " (total " + Format(split.TotalSeconds) + ")" +
                    (split.Skipped ? " skipped" : string.Empty) +
                    (split.Practice ? " practice" : string.Empty) +
                    (split.IsGold ? " gold" : string.Empty));
            }

            if (_runFinished && _lastRunWasNewPb)
            {
                text.AppendLine("New PB.");
            }

            // Seed is always reported, random included. Before a run starts the
            // live seed state is reported instead of the last run snapshot.
            bool seeded = _runActive || _runFinished ? _runSeeded : SeedModule.Active;
            int masterSeed = _runActive || _runFinished ? _runMasterSeed : SeedModule.MasterSeed;
            text.AppendLine(seeded
                ? "Seed: " + masterSeed + " (seeded run)."
                : "Seed: random.");
            if (_runLegitOnly || PracticeModule.LegitOnly)
            {
                text.AppendLine("Legit Only: practice locked, seeds allowed.");
            }

            text.Append(
                "Timed with Bonerooms Speedrun Mod v" + PluginInfo.Version +
                (PracticeModule.LegitOff ? ", LEGIT: OFF (practice)." : ", LEGIT: ON."));
            return text.ToString();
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

        /// <summary>Signed delta: -12.345, +1:02.345. Negative means ahead of PB.</summary>
        internal static string FormatDelta(double seconds)
        {
            string sign = seconds < 0d ? "-" : "+";
            double abs = Math.Abs(seconds);
            if (abs < 60d)
            {
                return sign + abs.ToString("0.000", CultureInfo.InvariantCulture);
            }

            return sign + Format(abs);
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
