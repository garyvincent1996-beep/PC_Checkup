using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.RegularExpressions;

namespace PCCheckup.Core
{
    public sealed class FixInfo
    {
        public string Button;
        public bool NeedsAdmin;
        /// <summary>Shown before the fix starts. Null means no confirmation step.</summary>
        public string Prompt;
        public string Working;
        public string Success;
        public string Problems;
    }

    public static class FixCatalog
    {
        private const string WindowsWillAsk = "Next, Windows will ask for permission to make changes. This is normal. Please choose \"Yes\". If it asks for a password, it is the one you use to sign in, or the one for this computer's main account.";

        public static FixInfo Get(FixKind kind)
        {
            switch (kind)
            {
                case FixKind.RepairSystemFiles:
                    return new FixInfo {
                        Button = "Fix it for me", NeedsAdmin = true,
                        Prompt = "This usually takes 15 to 30 minutes. You can keep using your computer.\n\n" + WindowsWillAsk,
                        Working = "Checking and repairing Windows files. This usually takes 15 to 30 minutes.\n\nYou can keep using your computer, but please don't turn it off.",
                        Success = "The repair finished without reporting any errors. We'll let you know if this problem comes back.",
                        Problems = "The repair finished, but it couldn't fix everything. Please ask someone you trust or a repair shop to take a look." };
                case FixKind.ResetWindowsUpdate:
                    return new FixInfo {
                        Button = "Fix it for me", NeedsAdmin = true,
                        Prompt = "This takes about a minute.\n\n" + WindowsWillAsk,
                        Working = "Resetting Windows Update. This takes about a minute.",
                        Success = "Windows Update has been reset and will try again on its own. We'll let you know if it keeps failing.",
                        Problems = "Windows Update couldn't be fully reset. Restarting your computer may help." };
                case FixKind.CheckDisk:
                    return new FixInfo {
                        Button = "Check the drive", NeedsAdmin = true,
                        Prompt = "This can take several minutes. You can keep using your computer.\n\n" + WindowsWillAsk,
                        Working = "Checking the drive. This can take several minutes.\n\nYou can keep using your computer, but please don't turn it off.",
                        Success = "The drive check finished without finding anything it couldn't handle. We'll let you know if this problem comes back.",
                        Problems = "The check found a problem it can't repair while Windows is running. Please back up your important files and ask someone you trust or a repair shop for help." };
                case FixKind.StartService:
                    return new FixInfo {
                        Button = "Fix it for me", NeedsAdmin = true,
                        Prompt = WindowsWillAsk,
                        Working = "Starting it again. This only takes a moment.",
                        Success = "It's running again. We'll let you know if it stops again.",
                        Problems = "It couldn't be started. Restarting your computer may help." };
                case FixKind.RestartPc:
                    return new FixInfo {
                        Button = "Restart my computer",
                        Prompt = "Please save anything you're working on and close your programs first.\n\nYour computer will restart 30 seconds after you continue.",
                        Working = "Your computer is about to restart.",
                        Success = "Your computer will restart in 30 seconds." };
                case FixKind.OpenWindowsUpdate: return new FixInfo { Button = "Open Windows Update" };
                case FixKind.OpenStorage: return new FixInfo { Button = "Open storage screen" };
                case FixKind.OpenWindowsSecurity: return new FixInfo { Button = "Open Windows Security" };
                case FixKind.OpenBackup: return new FixInfo { Button = "Show me how to back up" };
                case FixKind.TestElevation:
                    return new FixInfo {
                        Button = "Try the fix (practice)", NeedsAdmin = true,
                        Prompt = "This is practice, so nothing will be changed.\n\n" + WindowsWillAsk,
                        Working = "Practicing. Nothing is being changed.",
                        Success = "Practice finished. Windows gave permission and nothing was changed." };
                default: return new FixInfo { Button = "OK, got it" };
            }
        }

        /// <summary>Settings pages this app may open. Never built from event text.</summary>
        public static string SettingsUri(FixKind kind)
        {
            switch (kind)
            {
                case FixKind.OpenWindowsUpdate: return "ms-settings:windowsupdate";
                case FixKind.OpenStorage: return "ms-settings:storagesense";
                case FixKind.OpenWindowsSecurity: return "windowsdefender://threat";
                case FixKind.OpenBackup: return "ms-settings:backup";
                default: return null;
            }
        }

        public static string WorkerArgs(Issue issue)
        {
            switch (issue.Rule.Fix)
            {
                case FixKind.RepairSystemFiles: return "/fix repair-system";
                case FixKind.ResetWindowsUpdate: return "/fix reset-update";
                case FixKind.CheckDisk: return "/fix check-disk " + issue.Subject;
                case FixKind.StartService: return "/fix start-service " + issue.Subject;
                case FixKind.TestElevation: return "/fix test-elevation";
                default: return null;
            }
        }
    }

    /// <summary>
    /// Runs as a separate administrator process after the user approves the Windows prompt.
    /// It accepts only the fixed actions below, and checks every argument against an allowlist,
    /// so its command line can't be used to run anything else.
    /// </summary>
    public static class FixWorker
    {
        public const int Ok = 0, ProblemsFound = 10, Failed = 20, BadArguments = 21, TimedOut = 22, NotAdmin = 23;
        private static readonly TimeSpan LongTimeout = TimeSpan.FromHours(2);

        public static int Run(string[] args)
        {
            if (args.Length < 1) return BadArguments;
            string action = args[0];
            string arg = args.Length > 1 ? args[1] : null;

            bool valid;
            switch (action)
            {
                case "repair-system": case "reset-update": case "test-elevation": valid = args.Length == 1; break;
                case "check-disk": valid = args.Length == 2 && IsFixedDriveLetter(arg); break;
                case "start-service": valid = args.Length == 2 && Rules.WatchedServices.ContainsKey(arg); break;
                case "allow-security-log": valid = args.Length == 2 && IsUserAccountSid(arg); break;
                default: valid = false; break;
            }
            if (!valid) return BadArguments;
            if (!IsAdmin()) return NotAdmin;

            try
            {
                switch (action)
                {
                    case "repair-system": return RepairSystem();
                    case "reset-update": return ResetUpdate();
                    case "check-disk": return CheckDisk(arg);
                    case "start-service": return StartService(arg);
                    case "allow-security-log": return AddToEventLogReaders(arg);
                    default: return Ok; // test-elevation: reaching here proves we were elevated.
                }
            }
            catch (Exception ex)
            {
                Log.Write("Fix '" + action + "' failed: " + ex.GetType().Name);
                return Failed;
            }
        }

        public static bool IsAdmin()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        public static bool IsFixedDriveLetter(string letter)
        {
            if (letter == null || !Regex.IsMatch(letter, "^[A-Za-z]$")) return false;
            try
            {
                var d = new DriveInfo(letter);
                return d.IsReady && d.DriveType == DriveType.Fixed;
            }
            catch (Exception) { return false; }
        }

        /// <summary>Accepts only local or Microsoft Entra user accounts, not groups like Everyone.</summary>
        public static bool IsUserAccountSid(string sid)
        {
            return sid != null && Regex.IsMatch(sid, @"^S-1-(5-21|12-1)(-\d+){4,5}$");
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LocalGroupMember { public IntPtr Sid; }

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int NetLocalGroupAddMembers(string server, string group, int level, ref LocalGroupMember member, int count);

        private static int AddToEventLogReaders(string sid)
        {
            const int AlreadyMember = 1378;
            // The group's name differs by language, so find it by its fixed ID.
            var account = new SecurityIdentifier("S-1-5-32-573").Translate(typeof(NTAccount)).Value;
            var group = account.Substring(account.IndexOf('\\') + 1);

            var bytes = new byte[new SecurityIdentifier(sid).BinaryLength];
            new SecurityIdentifier(sid).GetBinaryForm(bytes, 0);
            var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                var member = new LocalGroupMember { Sid = pin.AddrOfPinnedObject() };
                int code = NetLocalGroupAddMembers(null, group, 0, ref member, 1);
                Log.Write("Security log access finished. Code=" + code);
                return code == 0 || code == AlreadyMember ? Ok : Failed;
            }
            finally { pin.Free(); }
        }

        private static int RepairSystem()
        {
            int dism = RunTool("dism.exe", "/Online /Cleanup-Image /RestoreHealth /Quiet /NoRestart");
            if (dism == TimedOut) return TimedOut;
            int sfc = RunTool("sfc.exe", "/scannow");
            if (sfc == TimedOut) return TimedOut;
            Log.Write("Repair finished. DISM=" + dism + " SFC=" + sfc);
            bool dismOk = dism == 0 || dism == 3010; // 3010 means success, restart needed.
            return dismOk && sfc == 0 ? Ok : ProblemsFound;
        }

        private static int CheckDisk(string letter)
        {
            int code = RunTool("chkdsk.exe", letter.ToUpperInvariant() + ": /scan");
            if (code == TimedOut) return TimedOut;
            Log.Write("Disk check finished. Code=" + code);
            return code == 0 || code == 1 || code == 2 ? Ok : ProblemsFound;
        }

        private static int StartService(string name)
        {
            using (var s = new ServiceController(name))
            {
                if (s.Status == ServiceControllerStatus.Running) return Ok;
                s.Start();
                s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(60));
                return Ok;
            }
        }

        private static int ResetUpdate()
        {
            string[] services = { "wuauserv", "bits" };
            bool stopped = true;
            foreach (var n in services) stopped &= TryStop(n);

            bool moved = false;
            if (stopped)
            {
                // Windows rebuilds this download cache automatically. Rename rather than delete it.
                string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                string cache = Path.Combine(windows, "SoftwareDistribution");
                string old = Path.Combine(windows, "SoftwareDistribution.old");
                try
                {
                    if (Directory.Exists(old)) Directory.Delete(old, true);
                    if (Directory.Exists(cache)) Directory.Move(cache, old);
                    moved = true;
                }
                catch (Exception ex) { Log.Write("Update cache reset failed: " + ex.GetType().Name); }
            }

            // Always bring the services back, even if the reset failed.
            bool started = true;
            foreach (var n in services) started &= TryStart(n);
            return moved && started ? Ok : ProblemsFound;
        }

        private static bool TryStop(string name)
        {
            try
            {
                using (var s = new ServiceController(name))
                {
                    if (s.Status == ServiceControllerStatus.Stopped) return true;
                    s.Stop();
                    s.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
                    return true;
                }
            }
            catch (Exception ex) { Log.Write("Stop " + name + " failed: " + ex.GetType().Name); return false; }
        }

        private static bool TryStart(string name)
        {
            try
            {
                using (var s = new ServiceController(name))
                {
                    if (s.Status == ServiceControllerStatus.Running) return true;
                    s.Start();
                    s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(60));
                    return true;
                }
            }
            catch (Exception ex) { Log.Write("Start " + name + " failed: " + ex.GetType().Name); return false; }
        }

        private static int RunTool(string exe, string arguments)
        {
            // Use the full System32 path so a same-named program elsewhere can't run with admin rights.
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var p = Process.Start(psi))
            {
                if (p.WaitForExit((int)LongTimeout.TotalMilliseconds)) return p.ExitCode;
                try { p.Kill(); } catch (Exception) { }
                return TimedOut;
            }
        }
    }
}
