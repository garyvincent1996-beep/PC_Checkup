using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using PCCheckup.Core;

[assembly: AssemblyTitle(AppInfo.NameWithEdition)]
[assembly: AssemblyProduct(AppInfo.NameWithEdition)]
[assembly: AssemblyDescription("Quietly checks for serious problems on your computer")]
[assembly: AssemblyVersion(AppInfo.FileVersion)]
[assembly: AssemblyFileVersion(AppInfo.FileVersion)]
[assembly: AssemblyInformationalVersion(AppInfo.Version + " " + Edition.Name)]

namespace PCCheckup.App
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            var first = args.Length > 0 ? args[0].ToLowerInvariant() : "";

            // The admin worker must stay separate from all UI code.
            if (first == "/fix") return FixWorker.Run(args.Skip(1).ToArray());

            Application.EnableVisualStyles();
            Theme.LoadSaved();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Log.Write("Unexpected error: " + e.Exception.GetType().Name);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("Unexpected fatal error: " + e.ExceptionObject.GetType().Name);

            bool silent = args.Any(a => a.Equals("/silent", StringComparison.OrdinalIgnoreCase));
            var startup = StartupAction.OpenWindow;
            switch (first)
            {
                case "/demo":
                    Application.Run(new MainForm(new PracticeHost(), PracticeHost.SampleIssues()));
                    return 0;
                case "/demo-notifications":
                    return ShowSampleNotifications();
                case "/demo-survey":
                    // A preview. The answers are discarded, whatever is chosen.
                    using (var survey = new SurveyForm(Survey.WillSend)) survey.ShowDialog();
                    return 0;
                case "/install":
                    if (!silent) return Installer.PromptAndInstall();
                    try { Installer.Install(); }
                    catch (Exception ex)
                    {
                        Log.Write("Silent install failed: " + ex.GetType().Name);
                        return 1;
                    }
                    return 0;
                case "/uninstall":
                    return Installer.Uninstall(silent);
                case "/background":
                    startup = StartupAction.Background;
                    break;
                case "/link":
                    // Links can come from anywhere, so only the exact known ones do anything.
                    var action = Links.Parse(args.Length > 1 ? args[1] : null);
                    if (action == null) return 0;
                    startup = action.Value;
                    break;
            }

            if (!Installer.IsRunningFromInstallDir) return Installer.PromptAndInstall();

            bool createdNew;
            using (var instance = new Mutex(true, Installer.InstanceMutexName, out createdNew))
            {
                if (!createdNew)
                {
                    SignalRunningCopy(startup);
                    return 0;
                }
                Application.Run(new TrayApp(startup));
                GC.KeepAlive(instance);
            }
            return 0;
        }

        /// <summary>Already running by the clock, so ask that copy to do it.</summary>
        private static void SignalRunningCopy(StartupAction action)
        {
            string name;
            switch (action)
            {
                case StartupAction.Background: return;
                case StartupAction.Notes: name = TrayApp.NotesEventName; break;
                case StartupAction.Restart: name = TrayApp.RestartEventName; break;
                case StartupAction.Update: name = TrayApp.UpdateEventName; break;
                default: name = TrayApp.ShowEventName; break;
            }
            EventWaitHandle signal;
            if (EventWaitHandle.TryOpenExisting(name, out signal))
                using (signal) signal.Set();
        }

        private static int ShowSampleNotifications()
        {
            WindowsNotifier.Register(Application.ExecutablePath);
            var notifier = new WindowsNotifier();
            bool all = true;
            foreach (var sample in ToastText.Samples())
            {
                all &= notifier.Show(sample);
                Thread.Sleep(1500);
            }
            if (!all)
                MessageBox.Show("Windows didn't show the examples. Please check that notifications are turned on in Settings.", "PC Checkup", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return all ? 0 : 1;
        }
    }
}
