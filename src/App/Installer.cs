using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using PCCheckup.Core;

namespace PCCheckup.App
{
    /// <summary>
    /// Per-user install that needs no administrator rights, so it works on any account. Both
    /// editions install to the same place, so installing one replaces the other and keeps its data.
    /// </summary>
    public static class Installer
    {
        public const string InstanceMutexName = "Local\\PCCheckup.Instance";
        private const string AppName = "PC Checkup";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PCCheckup";
        private const string RunValue = "PCCheckup";

        public const string SecurityLogQuestion = "PC Checkup can also watch the Windows Security log. Windows keeps that log private, so it needs your permission once.\n\nThis only lets your account read the log. Nothing else changes, and it takes effect the next time you sign in.\n\nAllow it? If you choose No, everything else still works.";
        public const string SecurityLogDone = "Thank you. PC Checkup will start checking the Security log the next time you sign in.";

        private static string InstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "PCCheckup"); }
        }

        private static string InstalledExe { get { return Path.Combine(InstallDir, "PCCheckup.exe"); } }

        private static string ShortcutPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk"); }
        }

        public static bool IsRunningFromInstallDir
        {
            get { return string.Equals(Path.GetFullPath(Application.ExecutablePath), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase); }
        }

        public static int PromptAndInstall()
        {
            var answer = MessageBox.Show(
                "PC Checkup quietly looks for serious problems on your computer once an hour. You'll only hear from it if something needs your attention, and it never changes anything without asking.\n\nInstall it now?",
                AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return 0;
            try
            {
                bool firstInstall = !File.Exists(InstalledExe);
                Install();
                MessageBox.Show("All set! PC Checkup is now running.\n\nLook for its small round icon near the clock.", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                AskSurvey(firstInstall);
                if (!Scanner.CanRead("Security") && MessageBox.Show(SecurityLogQuestion, AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    if (FixRunner.AllowSecurityLog() == FixOutcome.Done)
                        MessageBox.Show(SecurityLogDone, AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return 0;
            }
            catch (Exception ex)
            {
                Log.Write("Install failed: " + ex.GetType().Name);
                MessageBox.Show("Sorry, PC Checkup couldn't be installed. Please try again after restarting your computer.", AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
        }

        /// <summary>The install has already succeeded, so nothing about the survey can affect it.</summary>
        private static void AskSurvey(bool firstInstall)
        {
            try
            {
                if (!Edition.HasSurvey) return;
                var path = SurveyStore.DefaultPath;
                if (!Survey.ShouldAsk(firstInstall, SurveyStore.Load(path))) return;
                using (var form = new SurveyForm(Survey.WillSend))
                {
                    form.ShowDialog();
                    SurveyStore.Save(path, form.Result ?? new SurveyRecord { Status = SurveyRecord.Skipped, WhenUtc = DateTime.UtcNow });
                }
            }
            catch (Exception ex) { Log.Write("Survey failed: " + ex.GetType().Name); }
        }

        public static void Install()
        {
            StopRunningCopy();
            Directory.CreateDirectory(InstallDir);
            try
            {
                if (!IsRunningFromInstallDir) CopyWithRetry(Application.ExecutablePath, InstalledExe);
            }
            catch (Exception)
            {
                // Don't leave the person without the app: bring the copy that was running back.
                if (File.Exists(InstalledExe))
                    using (Process.Start(new ProcessStartInfo(InstalledExe, "/background") { UseShellExecute = false, WorkingDirectory = InstallDir })) { }
                throw;
            }

            using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
                run.SetValue(RunValue, "\"" + InstalledExe + "\" /background");

            using (var u = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                u.SetValue("DisplayName", AppInfo.NameWithEdition);
                u.SetValue("DisplayVersion", AppInfo.Version);
                u.SetValue("Publisher", AppName);
                u.SetValue("InstallLocation", InstallDir);
                u.SetValue("DisplayIcon", InstalledExe);
                u.SetValue("UninstallString", "\"" + InstalledExe + "\" /uninstall");
                u.SetValue("QuietUninstallString", "\"" + InstalledExe + "\" /uninstall /silent");
                u.SetValue("NoModify", 1, RegistryValueKind.DWord);
                u.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }

            CreateShortcut();
            WindowsNotifier.Register(InstalledExe);
            using (Process.Start(new ProcessStartInfo(InstalledExe, "/background") { UseShellExecute = false, WorkingDirectory = InstallDir })) { }
            Log.Write("Installed");
        }

        public static int Uninstall(bool silent)
        {
            if (!silent)
            {
                var answer = MessageBox.Show("Remove PC Checkup from this computer?", AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes) return 0;
            }

            StopRunningCopy();
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (run != null) run.DeleteValue(RunValue, false);
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
            if (File.Exists(ShortcutPath)) File.Delete(ShortcutPath);
            WindowsNotifier.Unregister();

            // This program can't delete itself while running, so a short delayed command finishes the job.
            string command = "/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"" + InstallDir + "\" & rmdir /s /q \"" + Paths.DataDir + "\"";
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), command)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath()
            };
            using (Process.Start(psi)) { }

            if (!silent) MessageBox.Show("PC Checkup has been removed.", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        /// <summary>Asks a running tray copy to close, then waits until it has.</summary>
        private static void StopRunningCopy()
        {
            EventWaitHandle signal;
            if (!EventWaitHandle.TryOpenExisting(TrayApp.ExitEventName, out signal)) return;
            using (signal) signal.Set();

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                Mutex m;
                if (!Mutex.TryOpenExisting(InstanceMutexName, out m)) break;
                m.Dispose();
                Thread.Sleep(200);
            }
            // The copy lets go of its lock a moment before its process ends, and Windows keeps
            // the file in use until then. So wait for the process itself too.
            WaitForInstalledCopyToExit(deadline);
        }

        private static void WaitForInstalledCopyToExit(DateTime deadline)
        {
            int self = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(InstalledExe)))
            {
                using (p)
                {
                    try
                    {
                        if (p.Id == self) continue;
                        if (!string.Equals(Path.GetFullPath(p.MainModule.FileName), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase)) continue;
                        var left = deadline - DateTime.UtcNow;
                        p.WaitForExit((int)Math.Max(1000, left.TotalMilliseconds));
                    }
                    catch (Exception) { /* It already exited, or it isn't ours to read. */ }
                }
            }
        }

        /// <summary>Copies over the installed file, allowing a few seconds for Windows to release it.</summary>
        internal static void CopyWithRetry(string from, string to)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Copy(from, to, true);
                    return;
                }
                catch (IOException ex)
                {
                    if (attempt >= 15) { Log.Write("Could not replace the installed copy: " + ex.GetType().Name); throw; }
                    Thread.Sleep(400);
                }
                catch (UnauthorizedAccessException)
                {
                    if (attempt >= 15) throw;
                    Thread.Sleep(400);
                }
            }
        }

        /// <summary>Also runs at each startup, so upgrading from an older version gets the notification ID.</summary>
        public static void CreateShortcut()
        {
            try
            {
                Shortcut.Create(ShortcutPath, InstalledExe, "Checks your computer for serious problems", WindowsNotifier.AppId);
            }
            catch (Exception ex)
            {
                // The tray icon still works, so a missing Start menu entry shouldn't stop the install.
                Log.Write("Shortcut failed: " + ex.GetType().Name + " 0x" + ex.HResult.ToString("X8"));
            }
        }
    }
}
