using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Management;
using System.ServiceProcess;

namespace PCCheckup.Core
{
    public sealed class RealSystemProbe : ISystemProbe
    {
        public WatchedService FindStoppedWatchedService(string displayName)
        {
            ServiceController[] all = ServiceController.GetServices();
            try
            {
                foreach (var s in all)
                {
                    if (!string.Equals(s.DisplayName, displayName, StringComparison.OrdinalIgnoreCase)) continue;
                    string friendly;
                    if (!Rules.WatchedServices.TryGetValue(s.ServiceName, out friendly)) return null;
                    if (s.StartType != ServiceStartMode.Automatic) return null;
                    if (s.Status != ServiceControllerStatus.Stopped) return null;
                    return new WatchedService { Name = s.ServiceName, Friendly = friendly };
                }
            }
            finally { foreach (var s in all) s.Dispose(); }
            return null;
        }

        public bool IsDriveLowOnSpace(string driveLetter)
        {
            try
            {
                var d = new DriveInfo(driveLetter);
                return d.IsReady && d.TotalSize > 0 && (double)d.TotalFreeSpace / d.TotalSize < 0.10;
            }
            catch (Exception ex) { Log.Write("Drive check failed: " + ex.GetType().Name); return false; }
        }

        public bool IsRemovableDisk(int diskIndex)
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    "SELECT InterfaceType, MediaType FROM Win32_DiskDrive WHERE Index = " + diskIndex))
                using (var found = searcher.Get())
                {
                    foreach (ManagementBaseObject o in found)
                    {
                        var iface = Convert.ToString(o["InterfaceType"]);
                        var media = Convert.ToString(o["MediaType"]);
                        return string.Equals(iface, "USB", StringComparison.OrdinalIgnoreCase)
                            || media.IndexOf("Removable", StringComparison.OrdinalIgnoreCase) >= 0
                            || media.IndexOf("External", StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                }
            }
            catch (Exception ex) { Log.Write("Disk type check failed: " + ex.GetType().Name); }
            return false; // If unsure, treat it as an internal drive so a real warning isn't lost.
        }
    }

    public static class Scanner
    {
        private const int MaxEventsPerLog = 20000;
        private const int MessagesPerEventType = 5;
        private const int MaxUnmatchedCritical = 20;

        public static ScanResult Run(AppState state, DateTime nowUtc, ISystemProbe probe)
        {
            var result = new ScanResult { TimeUtc = nowUtc };
            var matched = new List<EventSample>();
            var errors = new Dictionary<string, ErrorGroup>();

            // The System log is essential. If it can't be read we must not report "all clear".
            result.Succeeded = ReadLog("System", nowUtc, matched, result.UnmatchedCritical, errors);
            ReadLog("Application", nowUtc, matched, result.UnmatchedCritical, errors);
            ReadLog("Setup", nowUtc, matched, result.UnmatchedCritical, errors);
            // Windows blocks the Security log unless the account has been given read access.
            result.SecurityReadable = ReadLog("Security", nowUtc, matched, result.UnmatchedCritical, errors);
            ReadLog(Rules.DefenderLog, nowUtc, matched, result.UnmatchedCritical, null);

            result.ErrorGroups = errors.Values.ToList();
            if (result.Succeeded)
                result.Issues = RuleEngine.Evaluate(matched, state, nowUtc, probe);
            return result;
        }

        /// <summary>Whether this account can read a log right now.</summary>
        public static bool CanRead(string log)
        {
            try
            {
                using (var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, "*[System[EventID=0]]")))
                using (reader.ReadEvent()) return true;
            }
            catch (Exception) { return false; }
        }

        private static void AddError(Dictionary<string, ErrorGroup> errors, EventSample sample)
        {
            var group = new ErrorGroup { Log = sample.Log, Provider = sample.Provider ?? "Unknown", Id = sample.Id, Subject = ErrorExplainer.SubjectFor(sample) };
            ErrorGroup existing;
            if (errors.TryGetValue(group.Key, out existing)) group = existing;
            else errors[group.Key] = group;

            group.Count++;
            if (sample.TimeUtc > group.LastUtc)
            {
                group.LastUtc = sample.TimeUtc;
                group.Sample = sample;
            }
        }

        private static bool ReadLog(string log, DateTime nowUtc, List<EventSample> matched, List<EventSample> unmatchedCritical, Dictionary<string, ErrorGroup> errors)
        {
            var ruleKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in Rules.All)
            {
                if (!string.Equals(r.Log, log, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var p in r.Providers) foreach (var id in r.EventIds) ruleKeys.Add(p + "|" + id);
            }

            long windowMs = (long)TimeSpan.FromDays(Rules.LongestWindowDays).TotalMilliseconds;
            var xpath = "*[System[(Level=1 or Level=2 or Level=3) and TimeCreated[timediff(@SystemTime) <= " + windowMs + "]]]";
            var messageBudget = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            try
            {
                var query = new EventLogQuery(log, PathType.LogName, xpath) { ReverseDirection = true };
                using (var reader = new EventLogReader(query))
                {
                    int seen = 0;
                    EventRecord rec;
                    while (seen++ < MaxEventsPerLog && (rec = reader.ReadEvent()) != null)
                    {
                        using (rec)
                        {
                            var key = rec.ProviderName + "|" + rec.Id;
                            bool isRuleEvent = ruleKeys.Contains(key);
                            int level = rec.Level.HasValue ? rec.Level.Value : 0;
                            bool isOtherCritical = !isRuleEvent && level == 1 && unmatchedCritical.Count < MaxUnmatchedCritical;
                            bool isError = errors != null && (level == 1 || level == 2);
                            if (!isRuleEvent && !isOtherCritical && !isError) continue;

                            var sample = new EventSample
                            {
                                Log = log,
                                Provider = rec.ProviderName,
                                Id = rec.Id,
                                Level = level,
                                TimeUtc = rec.TimeCreated.HasValue ? rec.TimeCreated.Value.ToUniversalTime() : nowUtc,
                                Properties = rec.Properties.Select(p => p.Value is byte[] ? "" : Convert.ToString(p.Value)).ToArray()
                            };

                            // Formatting messages is slow, so only do it for a few of each type.
                            int used;
                            messageBudget.TryGetValue(key, out used);
                            if (used < MessagesPerEventType)
                            {
                                messageBudget[key] = used + 1;
                                try { sample.Message = rec.FormatDescription(); }
                                catch (Exception) { sample.Message = null; }
                            }

                            if (isError) AddError(errors, sample);
                            if (isRuleEvent) matched.Add(sample);
                            else if (isOtherCritical) unmatchedCritical.Add(sample);
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                // Log the type only. Event text can include user names and file paths.
                Log.Write("Could not read log '" + log + "': " + ex.GetType().Name);
                return false;
            }
        }
    }
}
