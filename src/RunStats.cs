using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;

namespace BoneroomsSpeedrunMod
{
    /// <summary>
    /// Persistent speedrun statistics: personal best splits, best floor segments, attempt counters
    /// and run history. Stored as JSON in the BepInEx config folder. Display and bookkeeping only,
    /// nothing here touches gameplay. A missing or corrupt file never breaks the timer: the bad
    /// file is moved aside and fresh stats start from zero.
    /// </summary>
    internal static class RunStats
    {
        internal sealed class HistoryRecord
        {
            internal string Date;
            internal double TotalSeconds;
            internal bool Finished;
            internal int LastFloor;
            internal readonly List<TimerModule.Split> Splits = new List<TimerModule.Split>();
        }

        private const string StatsFileName = "bonerooms-runstats.json";
        private const int MaxHistoryRecords = 200;

        private static bool _loaded;
        private static readonly Dictionary<int, double> PbSplitTotals = new Dictionary<int, double>();
        private static readonly Dictionary<int, double> BestSegments = new Dictionary<int, double>();
        private static readonly List<HistoryRecord> HistoryList = new List<HistoryRecord>();

        internal static int Attempts { get; private set; }

        internal static int Resets { get; private set; }

        internal static int FinishedRuns { get; private set; }

        /// <summary>Best total time. Only compared between runs that reached the same floor count.</summary>
        internal static double PbTotalSeconds { get; private set; }

        /// <summary>How many floors the PB run cleared. A run that clears more floors always wins.</summary>
        internal static int PbFloorCount { get; private set; }

        internal static IReadOnlyList<HistoryRecord> History => HistoryList;

        internal static bool HasPb => PbFloorCount > 0 && PbTotalSeconds > 0d;

        /// <summary>Sum of the best segment of every floor seen so far, 0 when nothing is recorded.</summary>
        internal static double SumOfBestSeconds
        {
            get
            {
                double sum = 0d;
                foreach (KeyValuePair<int, double> pair in BestSegments)
                {
                    sum += pair.Value;
                }

                return sum;
            }
        }

        internal static int BestSegmentCount => BestSegments.Count;

        internal static void Initialize()
        {
            if (_loaded)
            {
                return;
            }

            _loaded = true;
            Load();
        }

        internal static void OnRunStarted()
        {
            Initialize();
            Attempts++;
            Save();
        }

        /// <summary>
        /// Registers a finished floor split. Fills the delta against the PB split of the same floor
        /// and the gold flag when the floor beats its best segment. The first ever time on a floor
        /// sets the best segment but is not gold, there was nothing to beat.
        /// </summary>
        internal static void RegisterSplit(TimerModule.Split split)
        {
            Initialize();

            if (PbSplitTotals.TryGetValue(split.Floor, out double pbTotal))
            {
                split.HasDelta = true;
                split.DeltaSeconds = split.TotalSeconds - pbTotal;
            }

            if (BestSegments.TryGetValue(split.Floor, out double best))
            {
                if (split.FloorSeconds < best)
                {
                    split.IsGold = true;
                    BestSegments[split.Floor] = split.FloorSeconds;
                }
            }
            else
            {
                BestSegments[split.Floor] = split.FloorSeconds;
            }

            Save();
        }

        /// <summary>Delta of the current total against the PB total at the same floor, if known.</summary>
        internal static bool TryGetPaceDelta(int floor, double totalSeconds, out double deltaSeconds)
        {
            Initialize();
            if (PbSplitTotals.TryGetValue(floor, out double pbTotal))
            {
                deltaSeconds = totalSeconds - pbTotal;
                return true;
            }

            deltaSeconds = 0d;
            return false;
        }

        /// <summary>
        /// Records a run that ended at GAME OVER. Returns true when it became the new PB: more floors
        /// cleared than the PB run, or the same floor count in less time. A short early game over can
        /// never overwrite a longer PB.
        /// </summary>
        internal static bool OnRunFinished(
            IReadOnlyList<TimerModule.Split> splits, double totalSeconds, int lastFloor)
        {
            Initialize();
            FinishedRuns++;
            AddHistory(splits, totalSeconds, true, lastFloor);

            bool isNewPb = splits.Count > 0
                && (splits.Count > PbFloorCount
                    || (splits.Count == PbFloorCount && totalSeconds < PbTotalSeconds));
            if (isNewPb)
            {
                PbTotalSeconds = totalSeconds;
                PbFloorCount = splits.Count;
                PbSplitTotals.Clear();
                foreach (TimerModule.Split split in splits)
                {
                    PbSplitTotals[split.Floor] = split.TotalSeconds;
                }
            }

            Save();
            return isNewPb;
        }

        /// <summary>Records a manually reset run. The PB and best segments are left untouched.</summary>
        internal static void OnRunReset(
            IReadOnlyList<TimerModule.Split> splits, double totalSeconds, int lastFloor)
        {
            Initialize();
            Resets++;
            AddHistory(splits, totalSeconds, false, lastFloor);
            Save();
        }

        /// <summary>Clears PB, best segments, counters and history. Used from the Speedrun tab.</summary>
        internal static void ClearAll()
        {
            Initialize();
            Attempts = 0;
            Resets = 0;
            FinishedRuns = 0;
            PbTotalSeconds = 0d;
            PbFloorCount = 0;
            PbSplitTotals.Clear();
            BestSegments.Clear();
            HistoryList.Clear();
            Save();
            SpeedrunModPlugin.Log.LogInfo("Stats: PB, best segments, counters and history cleared.");
        }

        /// <summary>
        /// Writes a LiveSplit .lss file with one segment per floor, PB split times and best segment
        /// times, into the BepInEx config folder. Returns the file path.
        /// </summary>
        internal static string ExportLiveSplit()
        {
            Initialize();
            int floors = Math.Max(PbFloorCount, BestSegmentCount);
            foreach (int floor in BestSegments.Keys)
            {
                floors = Math.Max(floors, floor);
            }

            if (floors <= 0)
            {
                floors = 24;
            }

            StringBuilder xml = new StringBuilder();
            xml.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            xml.AppendLine("<Run version=\"1.7.0\">");
            xml.AppendLine("  <GameIcon />");
            xml.AppendLine("  <GameName>The Bonerooms</GameName>");
            xml.AppendLine("  <CategoryName>Any%</CategoryName>");
            xml.AppendLine("  <Metadata>");
            xml.AppendLine("    <Run id=\"\" />");
            xml.AppendLine("    <Platform usesEmulator=\"False\"></Platform>");
            xml.AppendLine("    <Region></Region>");
            xml.AppendLine("    <Variables />");
            xml.AppendLine("  </Metadata>");
            xml.AppendLine("  <Offset>00:00:00.0000000</Offset>");
            xml.AppendLine("  <AttemptCount>" + Attempts.ToString(CultureInfo.InvariantCulture) + "</AttemptCount>");
            xml.AppendLine("  <AttemptHistory />");
            xml.AppendLine("  <Segments>");
            for (int floor = 1; floor <= floors; floor++)
            {
                xml.AppendLine("    <Segment>");
                xml.AppendLine("      <Name>Floor " + floor.ToString(CultureInfo.InvariantCulture) + "</Name>");
                xml.AppendLine("      <Icon />");
                if (BestSegments.TryGetValue(floor, out double best))
                {
                    xml.AppendLine("      <BestSegmentTime>");
                    xml.AppendLine("        <RealTime>" + FormatLiveSplitTime(best) + "</RealTime>");
                    xml.AppendLine("      </BestSegmentTime>");
                }
                else
                {
                    xml.AppendLine("      <BestSegmentTime />");
                }

                xml.AppendLine("      <SegmentHistory />");
                if (PbSplitTotals.TryGetValue(floor, out double pbTotal))
                {
                    xml.AppendLine("      <SplitTimes>");
                    xml.AppendLine("        <SplitTime name=\"Personal Best\">");
                    xml.AppendLine("          <RealTime>" + FormatLiveSplitTime(pbTotal) + "</RealTime>");
                    xml.AppendLine("        </SplitTime>");
                    xml.AppendLine("      </SplitTimes>");
                }
                else
                {
                    xml.AppendLine("      <SplitTimes />");
                }

                xml.AppendLine("    </Segment>");
            }

            xml.AppendLine("  </Segments>");
            xml.AppendLine("  <AutoSplitterSettings />");
            xml.AppendLine("</Run>");

            string path = Path.Combine(Paths.ConfigPath, "bonerooms-livesplit.lss");
            File.WriteAllText(path, xml.ToString(), Encoding.UTF8);
            SpeedrunModPlugin.Log.LogInfo("Stats: LiveSplit file written to " + path + ".");
            return path;
        }

        private static string FormatLiveSplitTime(double seconds)
        {
            TimeSpan span = TimeSpan.FromSeconds(Math.Max(0d, seconds));
            return ((int)span.TotalHours).ToString("00", CultureInfo.InvariantCulture) + ":" +
                   span.Minutes.ToString("00", CultureInfo.InvariantCulture) + ":" +
                   span.Seconds.ToString("00", CultureInfo.InvariantCulture) + "." +
                   (span.Ticks % TimeSpan.TicksPerSecond).ToString("0000000", CultureInfo.InvariantCulture);
        }

        private static void AddHistory(
            IReadOnlyList<TimerModule.Split> splits, double totalSeconds, bool finished, int lastFloor)
        {
            HistoryRecord record = new HistoryRecord
            {
                Date = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                TotalSeconds = totalSeconds,
                Finished = finished,
                LastFloor = lastFloor,
            };
            foreach (TimerModule.Split split in splits)
            {
                record.Splits.Add(new TimerModule.Split
                {
                    Floor = split.Floor,
                    FloorSeconds = split.FloorSeconds,
                    TotalSeconds = split.TotalSeconds,
                    Skipped = split.Skipped,
                });
            }

            HistoryList.Add(record);
            while (HistoryList.Count > MaxHistoryRecords)
            {
                HistoryList.RemoveAt(0);
            }
        }

        private static string StatsPath => Path.Combine(Paths.ConfigPath, StatsFileName);

        private static void Save()
        {
            try
            {
                StringBuilder json = new StringBuilder();
                json.Append("{\n");
                json.Append("  \"attempts\": ").Append(Attempts).Append(",\n");
                json.Append("  \"resets\": ").Append(Resets).Append(",\n");
                json.Append("  \"finished\": ").Append(FinishedRuns).Append(",\n");
                json.Append("  \"pbTotal\": ").Append(Num(PbTotalSeconds)).Append(",\n");
                json.Append("  \"pbFloors\": ").Append(PbFloorCount).Append(",\n");
                AppendMap(json, "pbSplits", PbSplitTotals);
                json.Append(",\n");
                AppendMap(json, "bestSegments", BestSegments);
                json.Append(",\n  \"history\": [");
                for (int i = 0; i < HistoryList.Count; i++)
                {
                    HistoryRecord record = HistoryList[i];
                    if (i > 0)
                    {
                        json.Append(",");
                    }

                    json.Append("\n    {\"date\": \"").Append(record.Date)
                        .Append("\", \"total\": ").Append(Num(record.TotalSeconds))
                        .Append(", \"finished\": ").Append(record.Finished ? "true" : "false")
                        .Append(", \"lastFloor\": ").Append(record.LastFloor)
                        .Append(", \"splits\": [");
                    for (int j = 0; j < record.Splits.Count; j++)
                    {
                        TimerModule.Split split = record.Splits[j];
                        if (j > 0)
                        {
                            json.Append(", ");
                        }

                        json.Append("[").Append(split.Floor).Append(", ")
                            .Append(Num(split.FloorSeconds)).Append(", ")
                            .Append(Num(split.TotalSeconds)).Append("]");
                    }

                    json.Append("]}");
                }

                json.Append(HistoryList.Count > 0 ? "\n  ]\n}\n" : "]\n}\n");
                File.WriteAllText(StatsPath, json.ToString(), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                SpeedrunModPlugin.Log.LogWarning("Stats: could not save run stats: " + ex.Message);
            }
        }

        private static void AppendMap(StringBuilder json, string name, Dictionary<int, double> map)
        {
            json.Append("  \"").Append(name).Append("\": {");
            List<int> floors = new List<int>(map.Keys);
            floors.Sort();
            for (int i = 0; i < floors.Count; i++)
            {
                if (i > 0)
                {
                    json.Append(", ");
                }

                json.Append("\"").Append(floors[i]).Append("\": ").Append(Num(map[floors[i]]));
            }

            json.Append("}");
        }

        private static string Num(double value)
        {
            return value.ToString("0.000", CultureInfo.InvariantCulture);
        }

        private static void Load()
        {
            try
            {
                if (!File.Exists(StatsPath))
                {
                    return;
                }

                string json = File.ReadAllText(StatsPath, Encoding.UTF8);
                if (!json.TrimStart().StartsWith("{", StringComparison.Ordinal)
                    || !json.Contains("\"attempts\""))
                {
                    throw new InvalidDataException("stats file does not look like run stats JSON");
                }
                Attempts = ReadInt(json, "attempts");
                Resets = ReadInt(json, "resets");
                FinishedRuns = ReadInt(json, "finished");
                PbTotalSeconds = ReadDouble(json, "pbTotal");
                PbFloorCount = ReadInt(json, "pbFloors");
                ReadMap(json, "pbSplits", PbSplitTotals);
                ReadMap(json, "bestSegments", BestSegments);
                ReadHistory(json);
                SpeedrunModPlugin.Log.LogInfo(
                    "Stats: loaded attempts " + Attempts + ", finished " + FinishedRuns +
                    ", PB " + (HasPb ? TimerModule.Format(PbTotalSeconds) : "none") + ".");
            }
            catch (Exception ex)
            {
                SpeedrunModPlugin.Log.LogWarning(
                    "Stats: run stats file is unreadable, starting fresh: " + ex.Message);
                try
                {
                    string backup = StatsPath + ".corrupt-" +
                        DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                    File.Move(StatsPath, backup);
                }
                catch (Exception moveEx)
                {
                    SpeedrunModPlugin.Log.LogWarning(
                        "Stats: could not move the corrupt stats file aside: " + moveEx.Message);
                }

                Attempts = 0;
                Resets = 0;
                FinishedRuns = 0;
                PbTotalSeconds = 0d;
                PbFloorCount = 0;
                PbSplitTotals.Clear();
                BestSegments.Clear();
                HistoryList.Clear();
            }
        }

        private static int ReadInt(string json, string name)
        {
            Match match = Regex.Match(json, "\"" + name + "\"\\s*:\\s*(-?\\d+)");
            return match.Success
                ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)
                : 0;
        }

        private static double ReadDouble(string json, string name)
        {
            Match match = Regex.Match(json, "\"" + name + "\"\\s*:\\s*(-?[\\d.]+)");
            return match.Success
                ? double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)
                : 0d;
        }

        private static void ReadMap(string json, string name, Dictionary<int, double> map)
        {
            Match block = Regex.Match(json, "\"" + name + "\"\\s*:\\s*\\{([^}]*)\\}");
            if (!block.Success)
            {
                return;
            }

            foreach (Match pair in Regex.Matches(block.Groups[1].Value, "\"(\\d+)\"\\s*:\\s*([\\d.]+)"))
            {
                int floor = int.Parse(pair.Groups[1].Value, CultureInfo.InvariantCulture);
                double seconds = double.Parse(pair.Groups[2].Value, CultureInfo.InvariantCulture);
                if (floor > 0 && seconds > 0d)
                {
                    map[floor] = seconds;
                }
            }
        }

        private static void ReadHistory(string json)
        {
            Match block = Regex.Match(json, "\"history\"\\s*:\\s*\\[(.*)\\]\\s*\\}\\s*$", RegexOptions.Singleline);
            if (!block.Success)
            {
                return;
            }

            string body = block.Groups[1].Value;
            foreach (Match item in Regex.Matches(
                body,
                "\\{\"date\":\\s*\"([^\"]*)\",\\s*\"total\":\\s*([\\d.]+),\\s*\"finished\":\\s*(true|false),\\s*\"lastFloor\":\\s*(\\d+),\\s*\"splits\":\\s*\\[(.*?)\\]\\}"))
            {
                HistoryRecord record = new HistoryRecord
                {
                    Date = item.Groups[1].Value,
                    TotalSeconds = double.Parse(item.Groups[2].Value, CultureInfo.InvariantCulture),
                    Finished = item.Groups[3].Value == "true",
                    LastFloor = int.Parse(item.Groups[4].Value, CultureInfo.InvariantCulture),
                };
                foreach (Match split in Regex.Matches(
                    item.Groups[5].Value, "\\[(\\d+),\\s*([\\d.]+),\\s*([\\d.]+)\\]"))
                {
                    record.Splits.Add(new TimerModule.Split
                    {
                        Floor = int.Parse(split.Groups[1].Value, CultureInfo.InvariantCulture),
                        FloorSeconds = double.Parse(split.Groups[2].Value, CultureInfo.InvariantCulture),
                        TotalSeconds = double.Parse(split.Groups[3].Value, CultureInfo.InvariantCulture),
                    });
                }

                HistoryList.Add(record);
            }

            while (HistoryList.Count > MaxHistoryRecords)
            {
                HistoryList.RemoveAt(0);
            }
        }
    }
}
