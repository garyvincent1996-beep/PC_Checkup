using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PCCheckup.Core
{
    public sealed class UsageSnapshot
    {
        /// <summary>Time since the last real restart. Sleep counts, and so does "Shut down" with Fast Startup.</summary>
        public TimeSpan Uptime;
        public bool RestartPending;
        public int MemoryLoadPercent;
        public string BiggestProgram;
        public double SystemDriveFreePercent = 100;
        public bool FastStartupOn;
    }

    public enum UptimeAction { Restart, OpenStorage }

    public sealed class UptimeAdvice
    {
        public string Title;
        public string Body;
        public UptimeAction Action;
    }

    public static class UptimeAdvisor
    {
        public static readonly TimeSpan Threshold = TimeSpan.FromDays(2);
        public static readonly TimeSpan RemindEvery = TimeSpan.FromDays(1);
        public const int HighMemoryPercent = 85;
        public const double LowDiskPercent = 10;

        /// <summary>Used when someone chooses Restart on the notification.</summary>
        public static readonly Rule RestartRule = new Rule
        {
            Id = "restart-offer",
            Providers = new string[0],
            EventIds = new int[0],
            Severity = Severity.Notice,
            Fix = FixKind.RestartPc,
            Title = "A restart would help your computer",
            Meaning = "Your computer has been running for a while. Restarting clears out what has built up in its memory.",
            Recommendation = "Restart when you've saved your work."
        };

        public static bool IsDue(UsageSnapshot usage, AppState state, DateTime nowUtc)
        {
            return IsDue(usage, state, nowUtc, Threshold, RemindEvery);
        }

        public static bool IsDue(UsageSnapshot usage, AppState state, DateTime nowUtc, TimeSpan threshold, TimeSpan remindEvery)
        {
            if (usage.Uptime <= threshold) return false;
            return state.LastUptimeToastUtc == null || nowUtc - state.LastUptimeToastUtc.Value >= remindEvery;
        }

        /// <summary>Picks the one action most likely to help, based on how the computer is being used.</summary>
        public static UptimeAdvice Recommend(UsageSnapshot usage)
        {
            var onFor = "Your computer has been on for " + Describe(usage.Uptime) + ".";
            var restartTip = usage.FastStartupOn ? " Choose Restart, because Shut down doesn't fully refresh it." : "";

            if (usage.RestartPending)
                return new UptimeAdvice
                {
                    Title = "A restart will finish your updates",
                    Body = onFor + " Restarting finishes installing updates and keeps it running well.",
                    Action = UptimeAction.Restart
                };

            if (usage.MemoryLoadPercent >= HighMemoryPercent)
            {
                var close = string.IsNullOrEmpty(usage.BiggestProgram)
                    ? "Closing programs you aren't using"
                    : "Closing " + usage.BiggestProgram + " if you aren't using it";
                return new UptimeAdvice
                {
                    Title = "Your computer could use a refresh",
                    Body = onFor + " Its memory is nearly full. " + close + ", or restarting, should help it feel faster.",
                    Action = UptimeAction.Restart
                };
            }

            if (usage.SystemDriveFreePercent < LowDiskPercent)
                return new UptimeAdvice
                {
                    Title = "Your computer could use some tidying",
                    Body = onFor + " Its drive is nearly full, so clearing temporary files should help the most.",
                    Action = UptimeAction.OpenStorage
                };

            return new UptimeAdvice
            {
                Title = "A restart will keep things running well",
                Body = onFor + " Please restart when you finish what you're doing." + restartTip,
                Action = UptimeAction.Restart
            };
        }

        public static string Describe(TimeSpan uptime)
        {
            int days = (int)Math.Floor(uptime.TotalDays);
            return days >= 2 ? "more than " + days + " days" : days == 1 ? "more than a day" : "less than a day";
        }
    }

    /// <summary>Reads current usage. Nothing here is saved or sent anywhere.</summary>
    public static class SystemUsage
    {
        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatus
        {
            public uint Length, MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

        ///<summary> Costs almost nothing to read. Includes sleep and ignores clock changes.</summary>
        public static TimeSpan GetUpTime() { return TimeSpan.FromMilliseconds(GetTickCount64()); }

        public static UsageSnapshot Capture()
        {
            var usage = new UsageSnapshot
            {
                Uptime = GetUpTime(),
                RestartPending = UpdateChecker.RebootPending(),
                FastStartupOn = IsFastStartupOn()
            };

            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
            if (GlobalMemoryStatusEx(ref memory)) usage.MemoryLoadPercent = (int)memory.MemoryLoad;

            if (usage.MemoryLoadPercent >= UptimeAdvisor.HighMemoryPercent) usage.BiggestProgram = FindBiggestProgram();

            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
                if (drive.IsReady && drive.TotalSize > 0) usage.SystemDriveFreePercent = 100.0 * drive.TotalFreeSpace / drive.TotalSize;
            }
            catch (Exception ex) { Log.Write("Drive space check failed: " + ex.GetType().Name); }

            return usage;
        }

        private static bool IsFastStartupOn()
        {
            try
            {
                var value = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 0);
                return value is int && (int)value == 1;
            }
            catch (Exception) { return false; }
        }

        /// <summary>The open program using the most memory, by the name people recognize.</summary>
        private static string FindBiggestProgram()
        {
            var processes = Process.GetProcesses();
            try
            {
                var self = Process.GetCurrentProcess().ProcessName;
                var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                var withWindow = new Dictionary<string, Process>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in processes)
                {
                    try
                    {
                        long size;
                        sizes.TryGetValue(p.ProcessName, out size);
                        sizes[p.ProcessName] = size + p.WorkingSet64;
                        if (p.MainWindowHandle != IntPtr.Zero) withWindow[p.ProcessName] = p;
                    }
                    catch (Exception) { /* Some processes can't be read without admin rights. */ }
                }

                var biggest = withWindow.Keys
                    .Where(n => !n.Equals(self, StringComparison.OrdinalIgnoreCase) && !n.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(n => sizes[n])
                    .FirstOrDefault();
                if (biggest == null) return null;

                try
                {
                    var description = withWindow[biggest].MainModule.FileVersionInfo.FileDescription;
                    if (!string.IsNullOrWhiteSpace(description)) return description.Trim();
                }
                catch (Exception) { /* Fall back to the process name. */ }
                return biggest;
            }
            finally { foreach (var p in processes) p.Dispose(); }
        }
    }
}
