using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using PCCheckup.Core;

namespace PCCheckup.App
{
    public enum FixOutcome { Done, Opened, Declined, Problems, Failed }

    public enum StartupAction { Background, OpenWindow, Notes, Restart }

    public static class FixRunner
    {
        private const int ErrorCancelled = 1223; // The person chose "No" on the Windows prompt.

        public static Task<FixOutcome> Run(Issue issue)
        {
            return Task.Run(() =>
            {
                var kind = issue.Rule.Fix;
                var uri = FixCatalog.SettingsUri(kind);
                if (uri != null) return OpenSettings(uri);
                if (kind == FixKind.RestartPc) return Restart();
                return RunElevated(FixCatalog.WorkerArgs(issue));
            });
        }

        private static FixOutcome OpenSettings(string uri)
        {
            try
            {
                using (Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })) { }
                return FixOutcome.Opened;
            }
            catch (Exception ex)
            {
                Log.Write("Could not open settings page: " + ex.GetType().Name);
                return FixOutcome.Failed;
            }
        }

        private static FixOutcome Restart()
        {
            var path = System.IO.Path.Combine(Environment.SystemDirectory, "shutdown.exe");
            var psi = new ProcessStartInfo(path, "/r /t 30") { UseShellExecute = false, CreateNoWindow = true };
            using (var p = Process.Start(psi))
            {
                p.WaitForExit();
                return p.ExitCode == 0 ? FixOutcome.Done : FixOutcome.Failed;
            }
        }

        public static FixOutcome RunElevated(string workerArgs)
        {
            var psi = new ProcessStartInfo(Application.ExecutablePath, workerArgs) { UseShellExecute = true, Verb = "runas" };
            Process p;
            try { p = Process.Start(psi); }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == ErrorCancelled) return FixOutcome.Declined;
                Log.Write("Could not start fix: error " + ex.NativeErrorCode);
                return FixOutcome.Failed;
            }
            using (p)
            {
                p.WaitForExit();
                Log.Write("Fix '" + workerArgs.Split(' ')[1] + "' finished with code " + p.ExitCode);
                switch (p.ExitCode)
                {
                    case FixWorker.Ok: return FixOutcome.Done;
                    case FixWorker.ProblemsFound: return FixOutcome.Problems;
                    default: return FixOutcome.Failed;
                }
            }
        }

        /// <summary>
        /// One Windows prompt lets this account read the Security log. Windows blocks that log from normal
        /// programs, and read-only group membership avoids keeping any admin component on the PC.
        /// </summary>
        public static FixOutcome AllowSecurityLog()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return RunElevated("/fix allow-security-log " + id.User.Value);
        }
    }

    /// <summary>Pure timing logic for the hourly check, kept separate so it can be tested.</summary>
    public sealed class ScanSchedule
    {
        public static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(60);
        public static readonly TimeSpan Interval = TimeSpan.FromHours(1);
        private DateTime _nextUtc;

        public ScanSchedule(DateTime startedUtc) { _nextUtc = startedUtc + StartupDelay; }

        /// <summary>
        /// Uses clock time rather than a countdown, so a PC waking from sleep checks
        /// right away instead of waiting out the rest of the hour.
        /// </summary>
        public bool IsDue(DateTime nowUtc) { return nowUtc >= _nextUtc; }
        public void MarkStarted(DateTime nowUtc) { _nextUtc = nowUtc + Interval; }
    }

    /// <summary>Runs quietly by the clock. It speaks up only through notifications and never opens a window by itself.</summary>
    public sealed class TrayApp : ApplicationContext, IAppHost
    {
        public const string ShowEventName = "Local\\PCCheckup.Show";
        public const string NotesEventName = "Local\\PCCheckup.Notes";
        public const string RestartEventName = "Local\\PCCheckup.Restart";
        public const string ExitEventName = "Local\\PCCheckup.Exit";

        /// <summary>Serious problems get a daily reminder until they're dealt with, so they don't just fade away.</summary>
        public static readonly TimeSpan RemindImportant = TimeSpan.FromDays(1);
        public static readonly TimeSpan RemindNotice = TimeSpan.FromDays(7);
        private static readonly TimeSpan UpdateSearchTimeout = TimeSpan.FromMinutes(15);

        private readonly StateStore _store;
        private readonly INotifier _notifier;
        private readonly DateTime _startedUtc = DateTime.UtcNow;
        private readonly ScanSchedule _schedule = new ScanSchedule(DateTime.UtcNow);
        private readonly LiveSchedule _live = new LiveSchedule();
        private readonly LiveWatcher _watcher;
        private readonly NotifyIcon _tray;
        private readonly ToolStripMenuItem _restoreAlerts;
        private readonly ToolStripMenuItem _securityLog;
        private readonly System.Windows.Forms.Timer _tick;
        private readonly EventWaitHandle _showSignal;
        private readonly EventWaitHandle _notesSignal;
        private readonly EventWaitHandle _restartSignal;
        private readonly EventWaitHandle _exitSignal;

        private List<Issue> _issues = new List<Issue>();
        private List<EventSample> _otherCritical = new List<EventSample>();
        private MainForm _window;
        private bool _scanning;
        private bool _searchingUpdates;
        private bool _scanOk = true;
        private bool _securityReadable = true;

        public TrayApp(StartupAction startup, StateStore store = null, INotifier notifier = null)
        {
            _store = store ?? StateStore.OpenDefault();
            _notifier = notifier ?? new WindowsNotifier();
            if (notifier == null)
            {
                WindowsNotifier.Register(Application.ExecutablePath);
                if (Installer.IsRunningFromInstallDir) Installer.CreateShortcut();
                _watcher = new LiveWatcher(() => _live.ErrorLogged(DateTime.UtcNow));
            }

            // Errors count from the moment the app first runs, so old history is never brought up.
            if (_store.State.NotesBaselineUtc == null)
            {
                _store.State.NotesBaselineUtc = _startedUtc;
                _store.Save();
            }

            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            _notesSignal = new EventWaitHandle(false, EventResetMode.AutoReset, NotesEventName);
            _restartSignal = new EventWaitHandle(false, EventResetMode.AutoReset, RestartEventName);
            _exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);

            var menu = new ContextMenuStrip();
            menu.Items.Add("Open PC Checkup", null, delegate { OpenWindow(); });
            menu.Items.Add("Recent notes", null, delegate { OpenNotes(); });
            menu.Items.Add("Check now", null, delegate { StartScan(); });
            _restoreAlerts = new ToolStripMenuItem("Turn hidden alerts back on", null, delegate { RestoreAlerts(); });
            menu.Items.Add(_restoreAlerts);
            _securityLog = new ToolStripMenuItem("Also check the Security log...", null, delegate { AskForSecurityLog(); });
            menu.Items.Add(_securityLog);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Close PC Checkup", null, delegate { ConfirmExit(); });
            menu.Opening += delegate
            {
                _restoreAlerts.Enabled = _store.State.Issues.Any(i => i.Ignored);
                _securityLog.Visible = !_securityReadable;
            };

            _tray = new NotifyIcon { Icon = Icons.Good, Text = "PC Checkup", ContextMenuStrip = menu, Visible = true };
            _tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) OpenWindow(); };

            _tick = new System.Windows.Forms.Timer { Interval = 1000 };
            _tick.Tick += delegate { OnTick(); };
            _tick.Start();

            if (startup != StartupAction.Background) RunAction(startup);
            Log.Write("Started");
        }

        private void RunAction(StartupAction action)
        {
            switch (action)
            {
                case StartupAction.OpenWindow: OpenWindow(); break;
                case StartupAction.Notes: OpenNotes(); break;
                case StartupAction.Restart: OpenRestartOffer(); break;
            }
        }

        private void OnTick()
        {
            if (_exitSignal.WaitOne(0)) { Shutdown(); return; }
            if (_showSignal.WaitOne(0)) OpenWindow();
            if (_notesSignal.WaitOne(0)) OpenNotes();
            if (_restartSignal.WaitOne(0)) OpenRestartOffer();
            if (_schedule.IsDue(DateTime.UtcNow) || _live.IsDue(DateTime.UtcNow)) StartScan();
            if (!_searchingUpdates && UpdatePolicy.IsCheckDue(_store.State, _startedUtc, DateTime.UtcNow)) StartUpdateSearch();
        }

        // ----- Hourly check -----

        private async void StartScan()
        {
            if (_scanning) return;
            _scanning = true;
            var now = DateTime.UtcNow;
            _schedule.MarkStarted(now);
            _live.CheckStarted(now);
            try
            {
                var snapshot = StateStore.Clone(_store.State);
                var result = await Task.Run(() => ScanInBackground(snapshot, now));
                Apply(result);
                SendSurveyIfPending();
            }
            catch (Exception ex)
            {
                Log.Write("Check failed: " + ex.GetType().Name);
                _scanOk = false;
                UpdateTray();
                if (_window != null && !_window.IsDisposed) _window.UpdateIssues(_issues);
            }
            finally { _scanning = false; }
        }

        private static ScanResult ScanInBackground(AppState snapshot, DateTime now)
        {
            var thread = Thread.CurrentThread;
            var original = thread.Priority;
            thread.Priority = ThreadPriority.BelowNormal; // Don't slow down whatever the person is doing.
            try
            {
                var result = Scanner.Run(snapshot, now, new RealSystemProbe());
                result.Usage = SystemUsage.Capture();
                return result;
            }
            finally { thread.Priority = original; }
        }

        private void Apply(ScanResult result)
        {
            _scanOk = result.Succeeded;
            _securityReadable = result.SecurityReadable;
            var state = _store.State;
            state.LastScanUtc = result.TimeUtc;

            if (result.Succeeded)
            {
                _issues = result.Issues;
                _otherCritical = result.UnmatchedCritical;
                NotifyIssues(result.TimeUtc);
                NotifyErrors(result);
            }
            if (result.Usage != null) NotifyUptime(result.Usage, result.TimeUtc);

            _store.Save();
            Log.Write("Check finished. OK=" + result.Succeeded + " Problems=" + _issues.Count);
            UpdateTray();

            if (_window != null && !_window.IsDisposed) _window.UpdateIssues(VisibleIssues());
        }

        private void NotifyIssues(DateTime nowUtc)
        {
            foreach (var issue in _issues.Where(i => !i.IsSnoozed))
            {
                var saved = _store.State.GetOrAdd(issue.Key);
                var remindAfter = issue.Rule.Severity == Severity.Important ? RemindImportant : RemindNotice;
                if (saved.NotifiedUtc != null && !NoteEngine.HappenedAgain(issue, saved) && nowUtc - saved.NotifiedUtc.Value < remindAfter) continue;
                // If this can't be shown, it's tried again at the next check. The tray icon still shows the problem.
                if (_notifier.Show(ToastText.ForIssue(issue)))
                    saved.NotifiedUtc = issue.LastUtc > nowUtc ? NoteEngine.SavedTime(issue.LastUtc) : nowUtc;
            }
        }

        private void NotifyErrors(ScanResult result)
        {
            bool more;
            bool allShown = true;
            foreach (var note in NoteEngine.Pick(result.ErrorGroups, _issues, _store.State, out more))
            {
                if (_notifier.Show(ToastText.ForNote(note))) NoteEngine.Record(_store.State, note, result.TimeUtc);
                else allShown = false;
            }
            // Send the rest about a minute later instead of leaving them for the hourly check.
            if (more && allShown) _live.ErrorLogged(DateTime.UtcNow);
        }

        private void NotifyUptime(UsageSnapshot usage, DateTime nowUtc)
        {
            var state = _store.State;
            if (usage.Uptime <= UptimeAdvisor.Threshold)
            {
                // It has been restarted, so the old suggestion no longer applies.
                if (state.LastUptimeToastUtc != null)
                {
                    _notifier.Remove("uptime");
                    state.LastUptimeToastUtc = null;
                }
                return;
            }
            if (!UptimeAdvisor.IsDue(usage, state, nowUtc)) return;
            if (_notifier.Show(ToastText.ForUptime(UptimeAdvisor.Recommend(usage)))) state.LastUptimeToastUtc = nowUtc;
        }

        /// <summary>Does nothing unless the person finished the survey and a send address is set.</summary>
        private void SendSurveyIfPending()
        {
            if (!Survey.WillSend) return;
            var version = Application.ProductVersion;
            Task.Run(() => SurveySender.SendPending(SurveyStore.DefaultPath, Survey.Endpoint, version, SurveySender.Post));
        }

        // ----- Daily update search -----

        private async void StartUpdateSearch()
        {
            _searchingUpdates = true;
            var now = DateTime.UtcNow;
            _store.State.LastUpdateAttemptUtc = now;
            try
            {
                var search = Task.Run(() => SearchInBackground());
                var finished = await Task.WhenAny(search, Task.Delay(UpdateSearchTimeout));
                if (finished != search)
                {
                    Log.Write("Update search timed out");
                    return;
                }
                ApplyUpdates(search.Result, DateTime.UtcNow);
            }
            catch (Exception ex) { Log.Write("Update check failed: " + ex.GetType().Name); }
            finally
            {
                _searchingUpdates = false;
                _store.Save();
            }
        }

        private static List<UpdateInfo> SearchInBackground()
        {
            var thread = Thread.CurrentThread;
            var original = thread.Priority;
            thread.Priority = ThreadPriority.BelowNormal;
            try { return UpdateChecker.Search(); }
            finally { thread.Priority = original; }
        }

        private void ApplyUpdates(List<UpdateInfo> updates, DateTime nowUtc)
        {
            if (updates == null) return; // No answer, perhaps no internet. Try again later and say nothing.
            var state = _store.State;
            state.LastUpdateCheckUtc = nowUtc;
            Log.Write("Update check finished. Available=" + updates.Count);

            if (updates.Count == 0)
            {
                _notifier.Remove("updates");
                state.LastUpdateIds = null;
                return;
            }
            if (!UpdatePolicy.ShouldNotify(updates, state, nowUtc)) return;
            if (_notifier.Show(ToastText.ForUpdates(UpdatePolicy.Describe(updates))))
            {
                state.LastUpdateToastUtc = nowUtc;
                state.LastUpdateIds = UpdatePolicy.Fingerprint(updates);
            }
        }

        // ----- Windows -----

        private List<Issue> VisibleIssues() { return _issues.ToList(); }

        private bool BringExistingWindowForward()
        {
            if (_window == null || _window.IsDisposed) return false;
            _window.Show();
            if (_window.WindowState == FormWindowState.Minimized) _window.WindowState = FormWindowState.Normal;
            _window.Activate();
            return true;
        }

        private void OpenWindow()
        {
            if (!BringExistingWindowForward()) ShowWindow(new MainForm(this, VisibleIssues()));
        }

        private void OpenNotes()
        {
            if (!BringExistingWindowForward()) ShowWindow(new MainForm(this, VisibleIssues(), true));
            else if (!_window.IsWorking) _window.ShowNotes();
        }

        private void OpenRestartOffer()
        {
            if (BringExistingWindowForward()) return; // Don't replace something the person is partway through.
            var now = DateTime.UtcNow;
            var offer = new Issue { Key = UptimeAdvisor.RestartRule.Id, Rule = UptimeAdvisor.RestartRule, Count = 1, FirstUtc = now, LastUtc = now };
            ShowWindow(new MainForm(this, new[] { offer }));
            _window.ShowCurrentFix();
        }

        private void ShowWindow(MainForm window)
        {
            _window = window;
            _window.FormClosed += delegate { _window = null; UpdateTray(); };
            _window.Show();
            // Bring it to the front once without keeping it always on top.
            _window.TopMost = true;
            _window.TopMost = false;
            _window.Activate();
        }

        private void UpdateTray()
        {
            int count = _issues.Count;
            bool important = _issues.Any(i => i.Rule.Severity == Severity.Important);
            _tray.Icon = !_scanOk ? Icons.Unknown : important ? Icons.Attention : count > 0 ? Icons.Notice : Icons.Good;
            _tray.Text = !_scanOk ? "PC Checkup: couldn't check this time"
                : count == 0 ? "PC Checkup: looks good"
                : count == 1 ? "PC Checkup: 1 thing to look at"
                : "PC Checkup: " + count + " things to look at";
        }

        private void RestoreAlerts()
        {
            foreach (var s in _store.State.Issues) s.Ignored = false;
            _store.Save();
            StartScan();
        }

        private async void AskForSecurityLog()
        {
            var answer = MessageBox.Show(Installer.SecurityLogQuestion, "PC Checkup", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;
            var outcome = await Task.Run(() => FixRunner.AllowSecurityLog());
            if (outcome == FixOutcome.Done)
                MessageBox.Show(Installer.SecurityLogDone, "PC Checkup", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void ConfirmExit()
        {
            var answer = MessageBox.Show("If you close PC Checkup, it won't watch for problems until you restart your computer.\n\nClose it anyway?", "PC Checkup", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer == DialogResult.Yes) Shutdown();
        }

        private void Shutdown()
        {
            _tick.Stop();
            if (_watcher != null) _watcher.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            if (_window != null && !_window.IsDisposed) _window.Dispose();
            Log.Write("Stopped");
            ExitThread();
        }

        // ----- IAppHost -----

        public bool IsPractice { get { return false; } }
        public DateTime? LastScanUtc { get { return _store.State.LastScanUtc; } }
        public bool LastScanSucceeded { get { return _scanOk; } }
        public IList<NoteRecord> RecentNotes { get { return _store.State.RecentNotes; } }

        public Task<FixOutcome> RunFix(Issue issue) { return FixRunner.Run(issue); }

        public void MarkHandled(Issue issue, bool fixWasAttempted)
        {
            var s = _store.State.GetOrAdd(issue.Key);
            s.ClearedUtc = DateTime.UtcNow;
            s.SnoozedUntilUtc = null;
            s.NotifiedUtc = null; // If it comes back, it deserves a fresh notification.
            if (fixWasAttempted) s.FixAttempts++;
            _store.Save();
            _notifier.Remove(ToastXml.TagFor("issue", issue.Key));
            if (issue.Rule == UptimeAdvisor.RestartRule) _notifier.Remove("uptime");
            _issues.RemoveAll(i => i.Key == issue.Key);
            UpdateTray();
        }

        public void RecordFailedAttempt(Issue issue)
        {
            _store.State.GetOrAdd(issue.Key).FixAttempts++;
            Snooze(issue);
        }

        public void Snooze(Issue issue)
        {
            _store.State.GetOrAdd(issue.Key).SnoozedUntilUtc = DateTime.UtcNow.AddHours(24);
            _store.Save();
            issue.IsSnoozed = true;
        }

        public void Ignore(Issue issue)
        {
            _store.State.GetOrAdd(issue.Key).Ignored = true;
            _store.Save();
            _notifier.Remove(ToastXml.TagFor("issue", issue.Key));
            _issues.RemoveAll(i => i.Key == issue.Key);
            UpdateTray();
        }

        public string SaveReport()
        {
            var now = DateTime.UtcNow;
            return Report.SaveToDesktop(Report.Build(_issues, _otherCritical, _store.State.RecentNotes, now), now);
        }

        public void RequestScan() { StartScan(); }
    }

    /// <summary>The safe example that /demo shows. It never touches saved state.</summary>
    public sealed class PracticeHost : IAppHost
    {
        public bool IsPractice { get { return true; } }
        public DateTime? LastScanUtc { get { return DateTime.UtcNow; } }
        public bool LastScanSucceeded { get { return true; } }
        public IList<NoteRecord> RecentNotes { get { return new List<NoteRecord>(); } }
        public Task<FixOutcome> RunFix(Issue issue) { return FixRunner.Run(issue); }
        public void MarkHandled(Issue issue, bool fixWasAttempted) { }
        public void RecordFailedAttempt(Issue issue) { }
        public void Snooze(Issue issue) { }
        public void Ignore(Issue issue) { }
        public string SaveReport() { return Report.SaveToDesktop("PC Checkup practice report. This is an example with no real data.\r\n", DateTime.UtcNow); }
        public void RequestScan() { }

        public static List<Issue> SampleIssues()
        {
            var source = Rules.Find("blue-screen");
            var practiceRule = new Rule
            {
                Id = "practice",
                Providers = source.Providers,
                EventIds = source.EventIds,
                Fix = FixKind.TestElevation,
                Title = source.Title,
                Meaning = source.Meaning,
                Recommendation = source.Recommendation
            };
            var now = DateTime.UtcNow;
            return new List<Issue>
            {
                new Issue { Key = "practice", Rule = practiceRule, Count = 1, FirstUtc = now, LastUtc = now },
                new Issue { Key = "practice2", Rule = Rules.Find("app-crashing"), SubjectText = "ExampleProgram.exe", Count = 5, FirstUtc = now, LastUtc = now }
            };
        }
    }
}
