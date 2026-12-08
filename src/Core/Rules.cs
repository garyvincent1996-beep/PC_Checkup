using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace PCCheckup.Core
{
    /// <summary>
    /// The known problems. Anything not listed here never alerts the user, because
    /// healthy PCs log many harmless errors and false alarms would teach people to ignore the app.
    /// </summary>
    public static class Rules
    {
        public const string DefenderLog = "Microsoft-Windows-Windows Defender/Operational";

        /// <summary>Services a user would notice losing, and that normally run all the time.</summary>
        public static readonly Dictionary<string, string> WatchedServices =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Audiosrv", "Your computer's sound" },
            { "Spooler", "Printing" },
            { "Dhcp", "Part of your internet connection" },
            { "Dnscache", "Part of your internet connection" },
            { "WlanSvc", "Wi-Fi" },
            { "mpssvc", "The Windows firewall" },
            { "BFE", "Part of the Windows firewall" },
            { "Schedule", "The Windows task scheduler" },
            { "EventLog", "The Windows event log" },
            { "Winmgmt", "A core part of Windows" }
        };

        public static readonly IList<Rule> All = new List<Rule>
        {
            new Rule {
                Id = "disk-failing", Providers = new[] { "disk" }, EventIds = new[] { 7, 52 },
                WindowDays = 30, Subject = SubjectKind.Disk, Fix = FixKind.OpenBackup,
                Title = "Your storage drive may be wearing out",
                Meaning = "The drive that holds your files and photos has reported damage or warned that it may fail. It could keep working for a while, but it could also stop without warning.",
                Recommendation = "Please back up your important files today, then ask someone you trust or a repair shop to check the drive."
            },
            new Rule {
                Id = "disk-read-errors", Providers = new[] { "disk" }, EventIds = new[] { 11, 51, 153 },
                Threshold = 5, WindowDays = 14, Subject = SubjectKind.Disk, Fix = FixKind.OpenBackup,
                Title = "Your storage drive is having trouble",
                Meaning = "Your computer has repeatedly had trouble reading from or writing to its drive. This can be an early sign that the drive is wearing out.",
                Recommendation = "Please back up your important files soon, then ask someone you trust or a repair shop to check the drive."
            },
            new Rule {
                Id = "disk-file-system", Providers = new[] { "Ntfs", "Microsoft-Windows-Ntfs" }, EventIds = new[] { 55, 98 },
                WindowDays = 14, Subject = SubjectKind.Drive, Fix = FixKind.CheckDisk,
                Title = "Windows found a problem on drive {subject}",
                Meaning = "The way files are organized on this drive may be damaged. This can happen after a power cut or if the computer was not shut down normally.",
                Recommendation = "Let Windows check the drive. You can keep using your computer while it runs."
            },
            new Rule {
                Id = "blue-screen", Providers = new[] { "Microsoft-Windows-WER-SystemErrorReporting" }, EventIds = new[] { 1001 },
                WindowDays = 14, Fix = FixKind.RepairSystemFiles,
                Title = "Your computer crashed and restarted",
                Meaning = "Windows ran into a serious problem and had to restart. You may have seen a blue screen. Damaged Windows files are one possible cause.",
                Recommendation = "Let Windows check its own files and repair any damage. Your documents and photos are not touched."
            },
            new Rule {
                Id = "unexpected-shutdown", Providers = new[] { "Microsoft-Windows-Kernel-Power" }, EventIds = new[] { 41 },
                Threshold = 2, Fix = FixKind.RepairSystemFiles,
                Title = "Your computer has been shutting off unexpectedly",
                Meaning = "It has turned off without shutting down properly more than once this week. If you had a power cut or held down the power button, that may be the reason and you can ignore this.",
                Recommendation = "If you don't know why it happened, let Windows check its own files and repair any damage. Your documents and photos are not touched."
            },
            new Rule {
                Id = "hardware-fatal", Providers = new[] { "Microsoft-Windows-WHEA-Logger" }, EventIds = new[] { 18, 46 },
                WindowDays = 30, Fix = FixKind.OpenBackup,
                Title = "Your computer reported a hardware problem",
                Meaning = "A physical part of the computer, such as its memory or processor, reported a serious problem. This is not something software can repair.",
                Recommendation = "Please back up your important files, then ask someone you trust or a repair shop to take a look."
            },
            new Rule {
                Id = "windows-update-failing", Providers = new[] { "Microsoft-Windows-WindowsUpdateClient" }, EventIds = new[] { 20 },
                Threshold = 3, WindowDays = 14, Fix = FixKind.ResetWindowsUpdate, Exclude = IsStoreAppUpdate,
                Title = "Windows Update keeps failing",
                Meaning = "Your computer has tried to install updates several times without success. Updates help keep your computer safe.",
                Recommendation = "Let us reset Windows Update so it can try again. Your files are not touched, but the list of past updates may look empty afterward."
            },
            new Rule {
                Id = "service-stopped", Providers = new[] { "Service Control Manager" }, EventIds = new[] { 7000, 7023, 7024, 7031, 7034 },
                Subject = SubjectKind.Service, Fix = FixKind.StartService,
                Title = "{subject} stopped working",
                Meaning = "A part of Windows that should always be running has stopped.",
                Recommendation = "Let us start it again. This only takes a moment."
            },
            new Rule {
                Id = "low-disk-space", Providers = new[] { "srv" }, EventIds = new[] { 2013 },
                Subject = SubjectKind.Drive, Fix = FixKind.OpenStorage,
                Title = "Drive {subject} is almost full",
                Meaning = "When a drive runs out of room, your computer can slow down and updates can fail.",
                Recommendation = "We can open the Windows storage screen, where you can see what's using the space and safely clear temporary files."
            },
            new Rule {
                Id = "defender-failed", Log = DefenderLog, Providers = new[] { "Microsoft-Windows-Windows Defender" }, EventIds = new[] { 1118, 1119 },
                Fix = FixKind.OpenWindowsSecurity,
                Title = "Windows Security couldn't remove a threat",
                Meaning = "Your built-in antivirus found something harmful but couldn't finish dealing with it.",
                Recommendation = "Open Windows Security and look at the Protection history. If you aren't sure what to do, ask someone you trust. Be careful of anyone who calls you offering to help."
            },
            new Rule {
                Id = "low-memory", Providers = new[] { "Microsoft-Windows-Resource-Exhaustion-Detector" }, EventIds = new[] { 2004 },
                WindowDays = 3, Severity = Severity.Notice, Fix = FixKind.RestartPc,
                Title = "Your computer ran low on memory",
                Meaning = "Too many programs were competing for memory, which can make your computer slow or make programs close.",
                Recommendation = "Restarting your computer usually clears this up."
            },
            new Rule {
                Id = "display-driver", Providers = new[] { "Display" }, EventIds = new[] { 4101 },
                Threshold = 3, Severity = Severity.Notice, Fix = FixKind.OpenWindowsUpdate,
                Title = "Your screen has been flickering or freezing",
                Meaning = "The software that runs your display stopped responding and had to recover. Your screen may have gone black for a moment.",
                Recommendation = "Checking for updates may provide a newer version of this software."
            },
            new Rule {
                Id = "app-crashing", Log = "Application", Providers = new[] { "Application Error" }, EventIds = new[] { 1000 },
                Threshold = 5, Severity = Severity.Notice, Subject = SubjectKind.App,
                Title = "A program keeps closing unexpectedly",
                Meaning = "The program \"{subject}\" has closed unexpectedly several times this week.",
                Recommendation = "Try restarting your computer. If it keeps happening, check whether the program has an update, or ask someone you trust to take a look."
            }
        };

        /// <summary>
        /// Microsoft Store app updates are logged as Windows Update failures, often just because the
        /// app was open at the time. They retry on their own and a Windows Update reset wouldn't help.
        /// Event data: [0] error code, [1] update title.
        /// </summary>
        public static bool IsStoreAppUpdate(EventSample e)
        {
            int code;
            if (e.Properties.Length > 0 && int.TryParse(e.Properties[0], out code))
            {
                uint family = unchecked((uint)code) & 0xFFFFFF00;
                if (family == 0x80073C00 || family == 0x80073D00) return true; // App install errors.
            }
            // Store titles look like "9WZDNCRFJBMP-Microsoft.WindowsStore".
            return e.Properties.Length > 1 && e.Properties[1] != null
                && Regex.IsMatch(e.Properties[1], "^[0-9A-Z]{12}-");
        }

        public static int LongestWindowDays
        {
            get { int d = 1; foreach (var r in All) if (r.WindowDays > d) d = r.WindowDays; return d; }
        }

        public static Rule Find(string id)
        {
            foreach (var r in All) if (r.Id == id) return r;
            return null;
        }
    }
}
