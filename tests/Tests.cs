using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using PCCheckup.App;
using PCCheckup.Core;

namespace PCCheckup.Tests
{
    internal sealed class FakeProbe : ISystemProbe
    {
        public WatchedService Stopped;
        public bool DriveLow;
        public bool Removable;
        public WatchedService FindStoppedWatchedService(string displayName) { return Stopped; }
        public bool IsDriveLowOnSpace(string driveLetter) { return DriveLow; }
        public bool IsRemovableDisk(int diskIndex) { return Removable; }
    }

    internal sealed class FakeHost : IAppHost
    {
        public bool IsPractice { get { return false; } }
        public DateTime? LastScanUtc { get { return DateTime.UtcNow; } }
        public bool ScanOk = true;
        public bool LastScanSucceeded { get { return ScanOk; } }
        public List<NoteRecord> Notes = new List<NoteRecord>();
        public IList<NoteRecord> RecentNotes { get { return Notes; } }
        public Task<FixOutcome> RunFix(Issue issue) { return new TaskCompletionSource<FixOutcome>().Task; }
        public void MarkHandled(Issue issue, bool fixWasAttempted) { }
        public void RecordFailedAttempt(Issue issue) { }
        public void Snooze(Issue issue) { }
        public void Ignore(Issue issue) { }
        public string SaveReport() { return ""; }
        public void RequestScan() { }
        public Task<AppUpdateResult> FindAppUpdate() { return new TaskCompletionSource<AppUpdateResult>().Task; }
        public Task<bool> InstallAppUpdate(AppUpdate update) { return new TaskCompletionSource<bool>().Task; }
    }

    internal sealed class FakeNotifier : INotifier
    {
        public List<ToastRequest> Shown = new List<ToastRequest>();
        public List<string> Removed = new List<string>();
        public bool Works = true;
        public bool Show(ToastRequest request) { if (Works) Shown.Add(request); return Works; }
        public void Remove(string tag) { Removed.Add(tag); }
    }

    internal sealed class FakeDownloader : IDownloader
    {
        public Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>();
        public bool Offline;
        public byte[] Get(string url, int maxBytes)
        {
            if (Offline) throw new System.Net.WebException("offline");
            byte[] bytes;
            return Files.TryGetValue(url, out bytes) ? bytes : null;
        }
    }

    public static partial class TestProgram
    {
        private static int _passed, _failed;
        private static readonly DateTime Now = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

        private static void Check(string name, bool ok)
        {
            if (ok) { _passed++; return; }
            _failed++;
            Console.WriteLine("FAIL: " + name);
        }

        private static EventSample Ev(string provider, int id, double hoursAgo, string log = "System", params string[] props)
        {
            return new EventSample { Provider = provider, Id = id, Log = log, Level = 2, TimeUtc = Now.AddHours(-hoursAgo), Properties = props };
        }

        private static List<Issue> Eval(AppState state, ISystemProbe probe, params EventSample[] events)
        {
            return RuleEngine.Evaluate(events, state ?? new AppState(), Now, probe ?? new FakeProbe());
        }

        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length >= 2 && args[0] == "--render") { Render(args[1]); return 0; }
            if (args.Length >= 1 && args[0] == "--scan") { RealScan(); return 0; }
            if (args.Length >= 1 && args[0] == "--popup") return PopupFlow();
            if (args.Length >= 1 && args[0] == "--updates") { RealUpdates(); return 0; }
            if (args.Length >= 1 && args[0] == "--center") { Console.WriteLine(WindowsNotifier.CountInCenter()); return 0; }
            if (args.Length == 3 && args[0] == "--check-release") return CheckRelease(args[1], args[2]);
            if (args.Length == 2 && args[0] == "--test-survey-send") return TestSurveySend(args[1]);
            int? editionResult = null;
            RunEditionCommand(args, ref editionResult);
            if (editionResult != null) return editionResult.Value;

            RuleTests();
            RuleCatalogTests();
            NoteTests();
            UpdateTests();
            AppUpdateTests();
            AppUpdateTrayTests();
            UptimeTests();
            ToastTests();
            SurveyTests();
            SurveyFormTests();
            LiveTests();
            ScheduleTests();
            StateTests();
            LabelTests();
            EditionTests();
            ThemeTests();
            InstallerCopyTests();
            WorkerTests();
            RealScanSmokeTest();

            Console.WriteLine("Passed " + _passed + ", failed " + _failed);
            return _failed == 0 ? 0 : 1;
        }

        // Each edition's own commands and tests are in Tests.Personal.cs and Tests.Enterprise.cs.
        static partial void RunEditionCommand(string[] args, ref int? result);
        static partial void EditionTests();

        private static void LabelTests()
        {
            var info = FileVersionInfo.GetVersionInfo(typeof(TrayApp).Assembly.Location);
            Check("file version matches", info.FileVersion == AppInfo.FileVersion);
            Check("file details name the edition", info.ProductVersion == AppInfo.Version + " " + Edition.Name && info.ProductName == AppInfo.NameWithEdition);
            var manifest = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "app.manifest");
            Check("app.manifest has the same version", File.ReadAllText(manifest).Contains("version=\"" + AppInfo.FileVersion + "\""));
        }

        private static void RuleTests()
        {
            Check("no events, no problems", Eval(null, null).Count == 0);
            Check("unknown event ignored", Eval(null, null, Ev("Microsoft-Windows-HAL", 20, 1)).Count == 0);
            Check("same id from a different provider ignored", Eval(null, null, Ev("SomethingElse", 1001, 1)).Count == 0);
            Check("right event in the wrong log ignored", Eval(null, null, Ev("Microsoft-Windows-WER-SystemErrorReporting", 1001, 1, "Application")).Count == 0);

            Check("one blue screen alerts", Eval(null, null, Ev("Microsoft-Windows-WER-SystemErrorReporting", 1001, 1)).Single().Rule.Id == "blue-screen");
            Check("provider match ignores case", Eval(null, null, Ev("DISK", 7, 1, "System", @"\Device\Harddisk0\DR0")).Count == 1);

            Check("one unexpected shutdown stays quiet", Eval(null, null, Ev("Microsoft-Windows-Kernel-Power", 41, 1)).Count == 0);
            Check("two unexpected shutdowns alert", Eval(null, null, Ev("Microsoft-Windows-Kernel-Power", 41, 1), Ev("Microsoft-Windows-Kernel-Power", 41, 2)).Count == 1);

            var hours = 24 * 7;
            Check("event just inside the window counts", Eval(null, null, Ev("Microsoft-Windows-Kernel-Power", 41, 1), Ev("Microsoft-Windows-Kernel-Power", 41, hours - 1)).Count == 1);
            Check("event outside the window doesn't count", Eval(null, null, Ev("Microsoft-Windows-Kernel-Power", 41, 1), Ev("Microsoft-Windows-Kernel-Power", 41, hours + 1)).Count == 0);

            // Handled and returning problems.
            var bs = "Microsoft-Windows-WER-SystemErrorReporting";
            var cleared = new AppState();
            var s = cleared.GetOrAdd("blue-screen");
            s.ClearedUtc = Now.AddHours(-5);
            s.FixAttempts = 1;
            Check("event before the fix doesn't alert", Eval(cleared, null, Ev(bs, 1001, 6)).Count == 0);
            var back = Eval(cleared, null, Ev(bs, 1001, 6), Ev(bs, 1001, 1));
            Check("event after the fix alerts again", back.Count == 1);
            Check("returning problem counts only new events", back.Count == 1 && back[0].Count == 1);
            Check("returning problem remembers the earlier fix", back.Count == 1 && back[0].PriorFixAttempts == 1);

            var ignored = new AppState();
            ignored.GetOrAdd("blue-screen").Ignored = true;
            Check("ignored problem stays quiet", Eval(ignored, null, Ev(bs, 1001, 1)).Count == 0);

            var snoozed = new AppState();
            snoozed.GetOrAdd("blue-screen").SnoozedUntilUtc = Now.AddHours(1);
            Check("snoozed problem is marked", Eval(snoozed, null, Ev(bs, 1001, 1)).Single().IsSnoozed);
            snoozed.GetOrAdd("blue-screen").SnoozedUntilUtc = Now.AddHours(-1);
            Check("expired snooze is not marked", !Eval(snoozed, null, Ev(bs, 1001, 1)).Single().IsSnoozed);

            // Windows Update versus Microsoft Store apps. The store values are from a real PC.
            var wu = "Microsoft-Windows-WindowsUpdateClient";
            Func<int, string, string, EventSample[]> three = (hoursAgo, code, title) => Enumerable.Range(0, 3)
                .Select(i => Ev(wu, 20, hoursAgo + i, "System", code, title)).ToArray();
            Check("store app update failures stay quiet", Eval(null, null, three(1, "-2147009278", "9PLM9XGG6VKS-OpenAI.Codex")).Count == 0);
            Check("store title alone is enough", Eval(null, null, three(1, "-2145124322", "9WZDNCRFJBMP-MICROSOFT.WINDOWSSTORE")).Count == 0);
            Check("app install error alone is enough", Eval(null, null, three(1, "-2147009278", "Some App")).Count == 0);
            var cumulative = "2026-11 Cumulative Update for Windows 11 (KB5000000)";
            Check("real Windows update failures alert", Eval(null, null, three(1, "-2146498302", cumulative)).Single().Rule.Id == "windows-update-failing");
            Check("store failures don't add to real ones", Eval(null, null,
                three(1, "-2147009278", "9PLM9XGG6VKS-OpenAI.Codex").Concat(three(5, "-2146498302", cumulative).Take(2)).ToArray()).Count == 0);
            Check("update event with no data still counts", Eval(null, null, Ev(wu, 20, 1), Ev(wu, 20, 2), Ev(wu, 20, 3)).Count == 1);

            // Services.
            var scm = "Service Control Manager";
            Check("service that recovered stays quiet", Eval(null, new FakeProbe(), Ev(scm, 7031, 1, "System", "Print Spooler")).Count == 0);
            var stopped = new FakeProbe { Stopped = new WatchedService { Name = "Spooler", Friendly = "Printing" } };
            var svc = Eval(null, stopped, Ev(scm, 7031, 1, "System", "Print Spooler")).Single();
            Check("stopped service alerts in plain words", svc.Title == "Printing stopped working");
            Check("stopped service passes the real name to the fix", svc.Subject == "Spooler" && FixCatalog.WorkerArgs(svc) == "/fix start-service Spooler");

            // Disks.
            var diskEvent = Ev("disk", 7, 1, "System", @"\Device\Harddisk1\DR1");
            Check("USB stick error stays quiet", Eval(null, new FakeProbe { Removable = true }, diskEvent).Count == 0);
            Check("internal disk error alerts", Eval(null, new FakeProbe(), diskEvent).Count == 1);
            Check("failing disk never offers a risky repair", Eval(null, new FakeProbe(), diskEvent).Single().Rule.Fix == FixKind.OpenBackup);
            Check("unidentifiable disk is treated as internal", Eval(null, new FakeProbe { Removable = true }, Ev("disk", 7, 1)).Count == 1);

            var ntfs = Eval(null, null, Ev("Microsoft-Windows-Ntfs", 55, 1, "System", "D:", "x"));
            Check("file system problem finds its drive", ntfs.Single().Subject == "D" && ntfs[0].Title.Contains("D:"));
            Check("file system problem without a drive assumes C", Eval(null, null, Ev("Ntfs", 55, 1)).Single().Subject == "C");

            Check("low space that was resolved stays quiet", Eval(null, new FakeProbe { DriveLow = false }, Ev("srv", 2013, 1, "System", "C:")).Count == 0);
            Check("low space alerts when still low", Eval(null, new FakeProbe { DriveLow = true }, Ev("srv", 2013, 1, "System", "C:")).Count == 1);

            // Crashing programs group per program.
            var ae = "Application Error";
            var four = Enumerable.Range(1, 4).Select(i => Ev(ae, 1000, i, "Application", "a.exe"));
            Check("four crashes stay quiet", Eval(null, null, four.ToArray()).Count == 0);
            var mixed = four.Concat(Enumerable.Range(1, 3).Select(i => Ev(ae, 1000, i, "Application", "b.exe")));
            Check("crashes in different programs don't add up", Eval(null, null, mixed.ToArray()).Count == 0);
            var five = Enumerable.Range(1, 5).Select(i => Ev(ae, 1000, i, "Application", "a.exe")).ToArray();
            var crash = Eval(null, null, five).Single();
            Check("five crashes give a Notice", crash.Rule.Severity == Severity.Notice && crash.Meaning.Contains("a.exe"));

            var sorted = Eval(null, null, five.Concat(new[] { Ev("Microsoft-Windows-WER-SystemErrorReporting", 1001, 100) }).ToArray());
            Check("important problems come first", sorted.Count == 2 && sorted[0].Rule.Severity == Severity.Important);
        }

        private static void RuleCatalogTests()
        {
            Check("rule ids are unique", Rules.All.Select(r => r.Id).Distinct().Count() == Rules.All.Count);
            var jargon = new[] { "event viewer", "dism", "sfc", "ntfs", "kernel", "registry", "bsod", "chkdsk" };
            foreach (var r in Rules.All)
            {
                var text = (r.Title + " " + r.Meaning + " " + r.Recommendation).ToLowerInvariant();
                foreach (var j in jargon) Check(r.Id + " avoids the word '" + j + "'", !text.Contains(j));
                Check(r.Id + " has text", r.Title.Length > 0 && r.Meaning.Length > 0 && r.Recommendation.Length > 0);
                var fix = FixCatalog.Get(r.Fix);
                Check(r.Id + " has a button", !string.IsNullOrEmpty(fix.Button));
                if (fix.NeedsAdmin)
                    Check(r.Id + " warns about the Windows prompt", fix.Prompt != null && fix.Prompt.Contains("Windows will ask"));
            }
            foreach (FixKind k in Enum.GetValues(typeof(FixKind)))
            {
                var fix = FixCatalog.Get(k);
                if (!fix.NeedsAdmin && k != FixKind.None && k != FixKind.RestartPc)
                    Check(k + " can open a page", FixCatalog.SettingsUri(k) != null);
            }
        }

        private static readonly string[] AlarmingWords = { "error", "critical", "fatal", "failure", "failed", "danger", "urgent", "warning", "immediately", "!" };

        private static void CheckCalm(string name, params string[] texts)
        {
            foreach (var text in texts)
                foreach (var word in AlarmingWords)
                    Check(name + " avoids '" + word + "'", (text ?? "").ToLowerInvariant().IndexOf(word, StringComparison.Ordinal) < 0);
        }

        private static ErrorGroup Err(string provider, double hoursAgo, string log = "System", int id = 5, string subject = "", params string[] props)
        {
            return new ErrorGroup
            {
                Log = log, Provider = provider, Id = id, Subject = subject, Count = 1, LastUtc = Now.AddHours(-hoursAgo),
                Sample = new EventSample { Log = log, Provider = provider, Id = id, TimeUtc = Now.AddHours(-hoursAgo), Properties = props }
            };
        }

        private static void NoteTests()
        {
            // Every source this PC really logged, every catalog family, and the unknown fallbacks.
            var providers = new[] { "Application Error", "Application Hang", ".NET Runtime", "Service Control Manager", "Microsoft-Windows-DistributedCOM",
                "Microsoft-Windows-HAL", "Application Popup", "Microsoft-Windows-WindowsUpdateClient", "disk", "Ntfs", "Microsoft-Windows-Kernel-Power",
                "Microsoft-Windows-WHEA-Logger", "Display", "Microsoft-Windows-BitLocker-Driver", "Microsoft-Windows-Windows Firewall With Advanced Security",
                "Microsoft-Windows-NDIS", "Microsoft-Windows-Kernel-PnP", "Microsoft-Windows-Servicing", "CodexSandboxService.OpenAI.Codex", "Totally Unknown Source" };
            foreach (var log in new[] { "Application", "Security", "Setup", "System" })
                foreach (var provider in providers)
                {
                    var t = ErrorExplainer.Explain(Err(provider, 1, log, 5, "Example.exe"));
                    Check(provider + " has an explanation", !string.IsNullOrEmpty(t.Title) && !string.IsNullOrEmpty(t.Meaning) && !string.IsNullOrEmpty(t.Advice));
                    Check(provider + " has a short title", t.Title.Length <= 60);
                    CheckCalm(provider, t.Title, t.Advice, provider == "Totally Unknown Source" || provider == "CodexSandboxService.OpenAI.Codex" ? "" : t.Meaning);
                }
            Check("unknown source admits it", ErrorExplainer.Explain(Err("Totally Unknown Source", 1)).Meaning.Contains("don't have a specific explanation"));
            Check("Security log gets its own wording", ErrorExplainer.Explain(Err("Unknown", 1, "Security")).Title.Contains("security"));
            Check("Setup log gets its own wording", ErrorExplainer.Explain(Err("Unknown", 1, "Setup")).Title.Contains("installation"));
            Check("long program names are shortened", ErrorExplainer.Explain(Err("Application Error", 1, "Application", 1000, new string('x', 200))).Title.Length <= 60);
            Check("drive problems aren't routine", !ErrorExplainer.Explain(Err("disk", 1)).Routine);
            Check("DCOM noise is routine", ErrorExplainer.Explain(Err("Microsoft-Windows-DistributedCOM", 1)).Routine);

            // Only errors we recognize as harmless skip the pop-up.
            Func<ErrorGroup, ToastRequest> toastFor = g => ToastText.ForNote(new Note { Group = g, Text = ErrorExplainer.Explain(g) });
            foreach (var source in new[] { "Application Error", "Application Hang", ".NET Runtime", "Service Control Manager", "Microsoft-Windows-DistributedCOM", "DCOM", "Microsoft-Windows-HAL", "Application Popup", "Tcpip", "Microsoft-Windows-Kernel-PnP" })
                Check("harmless source goes to the center only: " + source, toastFor(Err(source, 1)).CenterOnly);
            Check("store app updates go to the center only", toastFor(Err("Microsoft-Windows-WindowsUpdateClient", 1, "System", 20, "store-app")).CenterOnly);
            foreach (var source in new[] { "disk", "Ntfs", "Microsoft-Windows-WHEA-Logger", "Microsoft-Windows-Kernel-Power", "Microsoft-Windows-BitLocker-Driver", "Microsoft-Windows-Windows Defender", "Microsoft-Windows-WindowsUpdateClient", "Display", "MsiInstaller" })
                Check("serious source still pops up: " + source, !toastFor(Err(source, 1)).CenterOnly);
            var unknownToast = toastFor(Err("IncidentSimTest", 1, "Application", 9999));
            Check("unknown source still pops up", !unknownToast.CenterOnly);
            Check("unknown source pops up without a sound", !unknownToast.PlaySound);
            Check("practice notifications all pop up", ToastText.Samples().All(s => !s.CenterOnly));

            var wu = new EventSample { Provider = "Microsoft-Windows-WindowsUpdateClient", Log = "System", Id = 20, Properties = new[] { "-2147009278", "9PLM9XGG6VKS-OpenAI.Codex" } };
            Check("store app failure is identified", ErrorExplainer.SubjectFor(wu) == "store-app");
            Check("store app failure has its own wording", ErrorExplainer.Explain(new ErrorGroup { Provider = wu.Provider, Log = "System", Subject = "store-app" }).Title == "An app couldn't update");

            // Service events put the name in different places. These values are from a real PC.
            var timeout = Err("Service Control Manager", 1, "System", 7009, "", "45000", "Example Service");
            Check("timeout event uses the service name, not the number", ErrorExplainer.Explain(timeout).Meaning.Contains("Example Service") && !ErrorExplainer.Explain(timeout).Meaning.Contains("45000"));
            var transaction = Err("Service Control Manager", 1, "System", 7011, "", "30000", "Other Service");
            Check("slow service event uses the service name", ErrorExplainer.Explain(transaction).Meaning.Contains("Other Service"));
            var stoppedService = Err("Service Control Manager", 1, "System", 7023, "", "Downloaded Maps Manager", "text");
            Check("other service events use the first value", ErrorExplainer.Explain(stoppedService).Meaning.Contains("Downloaded Maps Manager"));
            Check("service event without data still reads well", ErrorExplainer.Explain(Err("Service Control Manager", 1)).Meaning.Contains("A background service"));

            // Related errors share one notification.
            Func<ErrorGroup, string> key = ErrorExplainer.NotifyKey;
            Check("related hardware messages merge", key(Err("Microsoft-Windows-HAL", 1, "System", 20)) == key(Err("Microsoft-Windows-HAL", 1, "System", 21)));
            Check("all background services merge", key(timeout) == key(stoppedService));
            Check("drive sources merge", key(Err("disk", 1)) == key(Err("Ntfs", 1)));
            Check("each program stays separate", key(Err("Application Error", 1, "Application", 1000, "a.exe")) != key(Err("Application Error", 1, "Application", 1000, "b.exe")));
            Check("store apps stay separate from Windows updates", key(Err("Microsoft-Windows-WindowsUpdateClient", 1, "System", 20, "store-app")) != key(Err("Microsoft-Windows-WindowsUpdateClient", 1, "System", 20)));
            Check("unknown sources stay separate", key(Err("Unknown A", 1)) != key(Err("Unknown B", 1)));
            var mergedState = new AppState { NotesBaselineUtc = Now.AddHours(-10) };
            var merged = NoteEngine.Pick(new[] { Err("Microsoft-Windows-HAL", 2, "System", 20), Err("Microsoft-Windows-HAL", 1, "System", 21) }, new Issue[0], mergedState);
            Check("merged errors send one notification", merged.Count == 1 && merged[0].Group.Id == 21);
            NoteEngine.Record(mergedState, merged[0], Now);
            Check("merged errors stay quiet afterward", NoteEngine.Pick(new[] { Err("Microsoft-Windows-HAL", 2, "System", 20), Err("Microsoft-Windows-HAL", 1, "System", 21) }, new Issue[0], mergedState).Count == 0);

            // Baseline: installing mustn't bring up old history.
            Func<AppState> fresh = () => new AppState { NotesBaselineUtc = Now.AddHours(-10) };
            var none = new Issue[0];
            Check("no baseline, no notes", NoteEngine.Pick(new[] { Err("disk", 1) }, none, new AppState()).Count == 0);
            Check("error before the baseline stays quiet", NoteEngine.Pick(new[] { Err("disk", 20) }, none, fresh()).Count == 0);
            Check("error after the baseline is noted", NoteEngine.Pick(new[] { Err("disk", 1) }, none, fresh()).Count == 1);

            // One notification per type, not per event.
            var state = fresh();
            var group = Err("disk", 1);
            NoteEngine.Record(state, NoteEngine.Pick(new[] { group }, none, state)[0], Now);
            Check("same event isn't noted twice", NoteEngine.Pick(new[] { group }, none, state).Count == 0);
            var again = Err("disk", -1);
            Check("next occurrence is noted right away", NoteEngine.Pick(new[] { again }, none, state).Count == 1);
            NoteEngine.Record(state, NoteEngine.Pick(new[] { again }, none, state)[0], Now);
            Check("that occurrence isn't noted twice", NoteEngine.Pick(new[] { again }, none, state).Count == 0);
            Check("and the one after it is noted too", NoteEngine.Pick(new[] { Err("disk", -2) }, none, state).Count == 1);

            state = fresh();
            var routine = Err("Microsoft-Windows-HAL", 1);
            NoteEngine.Record(state, NoteEngine.Pick(new[] { routine }, none, state)[0], Now);
            Check("routine errors repeat right away too", NoteEngine.Pick(new[] { Err("Microsoft-Windows-HAL", -1) }, none, state).Count == 1);

            state = fresh();
            var unknownSource = Err("IncidentSimTest", 1, "Application", 9999);
            NoteEngine.Record(state, NoteEngine.Pick(new[] { unknownSource }, none, state)[0], Now);
            Check("unknown source repeats right away", NoteEngine.Pick(new[] { Err("IncidentSimTest", -1, "Application", 9999) }, none, state).Count == 1);

            // Event times are finer than the state file keeps, so a restart mustn't repeat one.
            state = fresh();
            var fine = Err("disk", 1);
            fine.LastUtc = fine.LastUtc.AddTicks(1234);
            NoteEngine.Record(state, NoteEngine.Pick(new[] { fine }, none, state)[0], Now);
            var reloaded = StateStore.Clone(state);
            Check("a restart doesn't repeat an event", NoteEngine.Pick(new[] { fine }, none, reloaded).Count == 0);
            var finer = Err("disk", 1);
            finer.LastUtc = fine.LastUtc.AddMilliseconds(2);
            Check("a restart doesn't hide the next event", NoteEngine.Pick(new[] { finer }, none, reloaded).Count == 1);

            // A repeat keeps one line in the recent list.
            state = fresh();
            NoteEngine.Record(state, new Note { Group = Err("A", 1), Text = new NoteText { Title = "Other" } }, Now);
            for (int i = 0; i < 40; i++) NoteEngine.Record(state, new Note { Group = Err("S", 1), Text = new NoteText { Title = "Busy" } }, Now);
            Check("a busy error doesn't crowd the recent list", state.RecentNotes.Count == 2 && state.RecentNotes[0].Title == "Busy");

            // A known problem's new event goes out right away.
            var known = new Issue { LastUtc = Now };
            Check("known problem happened again", NoteEngine.HappenedAgain(known, new IssueState { NotifiedUtc = Now.AddMinutes(-5) }));
            Check("known problem with no new event waits", !NoteEngine.HappenedAgain(known, new IssueState { NotifiedUtc = Now.AddMinutes(5) }));

            // Limits, including 19 types like this PC has.
            var many = Enumerable.Range(1, 19).Select(i => Err("Source" + i, 1, "System", i)).ToArray();
            state = fresh();
            var first = NoteEngine.Pick(many, none, state);
            Check("at most 3 in one check", first.Count == NoteEngine.MaxPerCheck);
            foreach (var n in first) NoteEngine.Record(state, n, Now);
            var second = NoteEngine.Pick(many, none, state);
            Check("the rest wait for a later check", second.Count == NoteEngine.MaxPerCheck && !second.Any(n => first.Any(f => f.Group.Key == n.Group.Key)));
            foreach (var n in second) NoteEngine.Record(state, n, Now.AddHours(1));
            bool more;
            Check("there's no daily limit", NoteEngine.Pick(many, none, state, out more).Count == NoteEngine.MaxPerCheck && more);
            foreach (var n in NoteEngine.Pick(many, none, state)) NoteEngine.Record(state, n, Now.AddHours(2));
            foreach (var n in NoteEngine.Pick(many, none, state)) NoteEngine.Record(state, n, Now.AddHours(2));
            foreach (var n in NoteEngine.Pick(many, none, state)) NoteEngine.Record(state, n, Now.AddHours(2));
            foreach (var n in NoteEngine.Pick(many, none, state)) NoteEngine.Record(state, n, Now.AddHours(2));
            NoteEngine.Pick(many, none, state, out more);
            Check("every type gets its turn", NoteEngine.Pick(many, none, state).Count == 1 && !more);

            var mixed = new[] { Err("Microsoft-Windows-HAL", 1), Err("A", 1), Err("B", 1), Err("C", 1), Err("disk", 5) };
            Check("drive problems go first", NoteEngine.Pick(mixed, none, fresh())[0].Group.Provider == "disk");

            state = fresh();
            for (int i = 0; i < 40; i++) NoteEngine.Record(state, new Note { Group = Err("S" + i, 1), Text = new NoteText { Title = "T" + i } }, Now);
            Check("recent list stays small", state.RecentNotes.Count == NoteEngine.MaxRecent && state.RecentNotes[0].Title == "T39");

            // A known problem has its own notification.
            var bsEvent = new[] { new EventSample { Provider = "Microsoft-Windows-WER-SystemErrorReporting", Id = 1001, Log = "System", TimeUtc = Now.AddHours(-1) } };
            var bsGroup = Err("Microsoft-Windows-WER-SystemErrorReporting", 1, "System", 1001);
            state = fresh();
            var active = RuleEngine.Evaluate(bsEvent, state, Now, new FakeProbe());
            Check("known problem isn't mentioned twice", NoteEngine.Pick(new[] { bsGroup }, active, state).Count == 0);
            state = fresh();
            state.GetOrAdd("blue-screen").Ignored = true;
            Check("hidden problem stays hidden", NoteEngine.Pick(new[] { bsGroup }, none, state).Count == 0);
            state = fresh();
            state.GetOrAdd("blue-screen").ClearedUtc = Now;
            Check("fixed problem's old event stays quiet", NoteEngine.Pick(new[] { bsGroup }, none, state).Count == 0);
            var oneShutdown = Err("Microsoft-Windows-Kernel-Power", 1, "System", 41);
            Check("below a rule's threshold it's still noted", NoteEngine.Pick(new[] { oneShutdown }, none, fresh()).Count == 1);
        }

        private static void UpdateTests()
        {
            Func<string[], bool, UpdateInfo> u = (cats, driver) => new UpdateInfo { Id = Guid.NewGuid().ToString(), Categories = cats, IsDriver = driver };
            Check("Windows update is wanted", UpdateChecker.IsWanted(u(new[] { "Security Updates", "Windows 11" }, false)));
            Check("driver from a manufacturer is wanted", UpdateChecker.IsWanted(u(new[] { "Drivers" }, true)));
            Check("firmware driver is wanted", UpdateChecker.IsWanted(u(new string[0], true)));
            Check("Defender definitions aren't wanted", !UpdateChecker.IsWanted(u(new[] { "Definition Updates", "Microsoft Defender Antivirus" }, false)));
            Check("Office isn't wanted", !UpdateChecker.IsWanted(u(new[] { "Critical Updates", "Office 2016" }, false)));
            Check("other software isn't wanted", !UpdateChecker.IsWanted(u(new[] { "Updates", "Visual Studio 2022" }, false)));

            var start = Now;
            var state = new AppState();
            Check("no update check right at startup", !UpdatePolicy.IsCheckDue(state, start, start.AddMinutes(1)));
            Check("first update check after 5 minutes", UpdatePolicy.IsCheckDue(state, start, start.AddMinutes(5)));
            state.LastUpdateAttemptUtc = start.AddMinutes(5);
            Check("failed search waits an hour", !UpdatePolicy.IsCheckDue(state, start, start.AddMinutes(30)));
            Check("failed search retries after an hour", UpdatePolicy.IsCheckDue(state, start, start.AddMinutes(66)));
            state.LastUpdateCheckUtc = start.AddMinutes(66);
            state.LastUpdateAttemptUtc = start.AddMinutes(66);
            Check("successful search waits a day", !UpdatePolicy.IsCheckDue(state, start, start.AddHours(12)));
            Check("search runs daily", UpdatePolicy.IsCheckDue(state, start, start.AddHours(26)));

            var a = new UpdateInfo { Id = "a" };
            var b = new UpdateInfo { Id = "b" };
            state = new AppState();
            Check("nothing available, no notification", !UpdatePolicy.ShouldNotify(new UpdateInfo[0], state, Now));
            Check("new update notifies", UpdatePolicy.ShouldNotify(new[] { a }, state, Now));
            state.LastUpdateIds = UpdatePolicy.Fingerprint(new[] { a, b });
            state.LastUpdateToastUtc = Now;
            Check("order doesn't matter", UpdatePolicy.Fingerprint(new[] { b, a }) == state.LastUpdateIds);
            Check("same updates stay quiet", !UpdatePolicy.ShouldNotify(new[] { b, a }, state, Now.AddDays(3)));
            Check("same updates remind weekly", UpdatePolicy.ShouldNotify(new[] { a, b }, state, Now.AddDays(7)));
            Check("another update notifies right away", UpdatePolicy.ShouldNotify(new[] { a, b, new UpdateInfo { Id = "c" } }, state, Now.AddDays(1)));

            var both = UpdatePolicy.Describe(new[] { new UpdateInfo { Id = "1" }, new UpdateInfo { Id = "2" }, new UpdateInfo { Id = "3", IsDriver = true, Maker = "Samsung", IsOptional = true } });
            Check("counts both kinds", both.Body.StartsWith("2 Windows updates and 1 hardware update from Samsung", StringComparison.Ordinal));
            Check("mixed updates open the main page", both.SettingsUri == "ms-settings:windowsupdate");
            var drivers = UpdatePolicy.Describe(new[] { new UpdateInfo { Id = "1", IsDriver = true, Maker = "Intel", IsOptional = true }, new UpdateInfo { Id = "2", IsDriver = true, Maker = "Samsung", IsOptional = true } });
            Check("several makers stay simple", drivers.Body.StartsWith("2 hardware updates from your computer's manufacturers", StringComparison.Ordinal));
            Check("optional drivers open the optional page", drivers.SettingsUri == "ms-settings:windowsupdate-optionalupdates");
            Check("one update reads naturally", UpdatePolicy.Describe(new[] { new UpdateInfo { Id = "1" } }).Title == "An update is available");
            CheckCalm("update wording", both.Title, both.Body, drivers.Body);
        }

        private static void UptimeTests()
        {
            Func<double, UsageSnapshot> on = days => new UsageSnapshot { Uptime = TimeSpan.FromDays(days), MemoryLoadPercent = 40 };
            var state = new AppState();
            Check("under 2 days stays quiet", !UptimeAdvisor.IsDue(on(1.9), state, Now));
            Check("exactly 2 days stays quiet", !UptimeAdvisor.IsDue(on(2), state, Now));
            Check("over 2 days speaks up", UptimeAdvisor.IsDue(on(2.1), state, Now));
            state.LastUptimeToastUtc = Now;
            Check("not repeated the same day", !UptimeAdvisor.IsDue(on(3), state, Now.AddHours(23)));
            Check("repeated the next day", UptimeAdvisor.IsDue(on(3), state, Now.AddHours(24)));

            Check("says how long", UptimeAdvisor.Recommend(on(4.9)).Body.Contains("more than 4 days"));

            var plain = UptimeAdvisor.Recommend(on(3));
            Check("light use suggests a restart", plain.Action == UptimeAction.Restart && plain.Title.Contains("restart"));
            var fast = on(3); fast.FastStartupOn = true;
            Check("Fast Startup says Restart, not Shut down", UptimeAdvisor.Recommend(fast).Body.Contains("Shut down"));
            Check("no Fast Startup, no extra advice", !plain.Body.Contains("Shut down"));

            var memory = on(3); memory.MemoryLoadPercent = 90; memory.BiggestProgram = "Google Chrome";
            Check("high memory names the program", UptimeAdvisor.Recommend(memory).Body.Contains("Closing Google Chrome"));
            memory.BiggestProgram = null;
            Check("high memory works without a name", UptimeAdvisor.Recommend(memory).Body.Contains("Closing programs"));
            var disk = on(3); disk.SystemDriveFreePercent = 5;
            Check("full drive suggests clearing space", UptimeAdvisor.Recommend(disk).Action == UptimeAction.OpenStorage);
            var pending = on(3); pending.RestartPending = true; pending.MemoryLoadPercent = 95; pending.SystemDriveFreePercent = 5;
            Check("pending updates come first", UptimeAdvisor.Recommend(pending).Title.Contains("finish your updates"));
            var both = on(3); both.MemoryLoadPercent = 95; both.SystemDriveFreePercent = 5;
            Check("memory comes before disk", UptimeAdvisor.Recommend(both).Action == UptimeAction.Restart);

            foreach (var usage in new[] { plain, UptimeAdvisor.Recommend(fast), UptimeAdvisor.Recommend(memory), UptimeAdvisor.Recommend(disk), UptimeAdvisor.Recommend(pending) })
                CheckCalm("uptime wording", usage.Title, usage.Body);

            var real = SystemUsage.Capture();
            Check("real uptime is readable", real.Uptime > TimeSpan.Zero);
            Check("real memory is readable", real.MemoryLoadPercent > 0 && real.MemoryLoadPercent <= 100);
            Console.WriteLine("Real usage: up " + real.Uptime.TotalDays.ToString("0.0") + " days, memory " + real.MemoryLoadPercent + "%, drive free " + real.SystemDriveFreePercent.ToString("0") + "%, restart pending " + real.RestartPending + ", Fast Startup " + real.FastStartupOn);
            Console.WriteLine("Advice now: " + UptimeAdvisor.Recommend(real).Title + " / " + UptimeAdvisor.Recommend(real).Body);
        }

        // ----- New versions of PC Checkup itself -----

        private static string Sign(System.Security.Cryptography.RSACryptoServiceProvider key, string payload)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(payload);
            return "{\"payload\":\"" + Convert.ToBase64String(bytes) + "\",\"signature\":\"" + Convert.ToBase64String(key.SignData(bytes, "SHA256")) + "\"}";
        }

        private static string Details(byte[] program, string version = "9.0.0", string edition = Edition.Name)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return "{\"edition\":\"" + edition + "\",\"version\":\"" + version + "\",\"sha256\":\"" + BitConverter.ToString(sha.ComputeHash(program)).Replace("-", "")
                    + "\",\"size\":" + program.Length + ",\"notes\":\"Better.\"}";
        }

        private static void AppUpdateTests()
        {
            using (var key = new System.Security.Cryptography.RSACryptoServiceProvider(2048) { PersistKeyInCsp = false })
            using (var otherKey = new System.Security.Cryptography.RSACryptoServiceProvider(2048) { PersistKeyInCsp = false })
            {
                var pub = key.ToXmlString(false);
                var program = new byte[] { 1, 2, 3, 4, 5 };
                var good = Sign(key, Details(program));
                var update = AppUpdates.Read(good, pub);
                Check("signed details read", update != null && update.Version == "9.0.0" && update.Size == 5 && update.Notes == "Better.");
                Check("another key's signature is refused", AppUpdates.Read(Sign(otherKey, Details(program)), pub) == null);
                Check("the built-in key refuses a test signature", AppUpdates.Read(good, UpdateKey.Public) == null);
                Check("the built-in key has no private half", !UpdateKey.Public.Contains("<D>") && !UpdateKey.Public.Contains("<P>"));
                var changed = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(Details(program, "9.0.1")));
                var original = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(Details(program)));
                Check("changed details are refused", AppUpdates.Read(good.Replace(original, changed), pub) == null);
                Check("the other edition is refused", AppUpdates.Read(Sign(key, Details(program, "9.0.0", Edition.Name == "Personal" ? "Enterprise" : "Personal")), pub) == null);
                foreach (var v in new[] { "9.0", "9.0.0/../../evil", "9.0.0\\n", "", "latest" })
                    Check("odd version is refused: " + v, AppUpdates.Read(Sign(key, Details(program, v)), pub) == null);
                foreach (var text in new[] { "", "{}", "not json", "{\"payload\":\"!\",\"signature\":\"!\"}" })
                    Check("damaged details are refused: " + text, AppUpdates.Read(text, pub) == null);

                Check("newer versions compare as numbers", AppUpdates.IsNewer("0.10.0", "0.9.0") && !AppUpdates.IsNewer("0.9.0", "0.10.0") && !AppUpdates.IsNewer("0.5.0", "0.5.0"));

                var web = new FakeDownloader();
                Check("nothing released means up to date", AppUpdates.Check(web, pub, "0.5.0").Status == AppUpdateStatus.UpToDate);
                web.Files[AppUpdates.InfoUrl] = System.Text.Encoding.UTF8.GetBytes(good);
                Check("a newer version is found", AppUpdates.Check(web, pub, "0.5.0").Status == AppUpdateStatus.Available);
                Check("the same version is up to date", AppUpdates.Check(web, pub, "9.0.0").Status == AppUpdateStatus.UpToDate);
                Check("never goes back to an older version", AppUpdates.Check(web, pub, "9.0.1").Status == AppUpdateStatus.UpToDate);
                web.Offline = true;
                Check("offline isn't the same as up to date", AppUpdates.Check(web, pub, "0.5.0").Status == AppUpdateStatus.CouldNotCheck);
                web.Offline = false;
                web.Files[AppUpdates.InfoUrl] = System.Text.Encoding.UTF8.GetBytes(Sign(otherKey, Details(program)));
                Check("a fake release is never offered", AppUpdates.Check(web, pub, "0.5.0").Status == AppUpdateStatus.CouldNotCheck);

                Check("addresses are https and for this edition", AppUpdates.InfoUrl.StartsWith("https://") && AppUpdates.InfoUrl.EndsWith("update-" + Edition.Name + ".json")
                    && AppUpdates.ProgramUrl(update).EndsWith("/download/v9.0.0/PCCheckup-" + Edition.Name + ".exe"));
                var dir = Path.Combine(Path.GetTempPath(), "pccheckup-test-" + Guid.NewGuid().ToString("N"));
                try
                {
                    Check("missing program isn't used", AppUpdates.Download(update, web, dir) == null);
                    web.Files[AppUpdates.ProgramUrl(update)] = new byte[] { 1, 2, 3, 4, 6 };
                    Check("a swapped program isn't used or saved", AppUpdates.Download(update, web, dir) == null && !Directory.Exists(dir));
                    web.Files[AppUpdates.ProgramUrl(update)] = program;
                    var path = AppUpdates.Download(update, web, dir);
                    Check("the signed program is saved", path != null && File.ReadAllBytes(path).SequenceEqual(program));
                }
                finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            }

            var state = new AppState();
            var started = Now.AddHours(-2);
            Check("new version check waits after startup", !AppUpdateSchedule.IsCheckDue(state, Now.AddMinutes(-9), Now) && AppUpdateSchedule.IsCheckDue(state, started, Now));
            state.LastAppUpdateAttemptUtc = Now.AddMinutes(-30);
            Check("a check that didn't work waits an hour", !AppUpdateSchedule.IsCheckDue(state, started, Now) && AppUpdateSchedule.IsCheckDue(state, started, Now.AddMinutes(31)));
            state.LastAppUpdateCheckUtc = state.LastAppUpdateAttemptUtc;
            Check("new version check is daily", !AppUpdateSchedule.IsCheckDue(state, started, Now.AddHours(20)) && AppUpdateSchedule.IsCheckDue(state, started, Now.AddHours(24)));
            Check("each new version is mentioned", AppUpdateSchedule.ShouldNotify("9.0.0", state, Now));
            state.LastAppUpdateToastVersion = "9.0.0";
            state.LastAppUpdateToastUtc = Now.AddDays(-6);
            Check("then a weekly reminder", !AppUpdateSchedule.ShouldNotify("9.0.0", state, Now) && AppUpdateSchedule.ShouldNotify("9.0.0", state, Now.AddDays(1)) && AppUpdateSchedule.ShouldNotify("9.0.1", state, Now));

            foreach (var toast in new[] { ToastText.ForAppUpdate(new AppUpdate { Version = "9.0.0" }), ToastText.ForAppUpdateResult(true), ToastText.ForAppUpdateResult(false) })
                CheckCalm("new version notification", toast.Title, toast.Body, toast.Footer);
        }

        /// <summary>The tray app's side: telling the person, and saying how it went after the restart.</summary>
        private static void AppUpdateTrayTests()
        {
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var temp = Path.Combine(Path.GetTempPath(), "pccheckup-test-" + Guid.NewGuid().ToString("N") + ".json");
            Func<FakeNotifier, TrayApp> start = n => new TrayApp(StartupAction.Background, new StateStore(temp), n);
            Action<TrayApp> stop = t => typeof(TrayApp).GetMethod("Shutdown", flags).Invoke(t, null);
            try
            {
                using (var key = new System.Security.Cryptography.RSACryptoServiceProvider(2048) { PersistKeyInCsp = false })
                {
                    var notifier = new FakeNotifier();
                    var tray = start(notifier);
                    var web = new FakeDownloader();
                    web.Files[AppUpdates.InfoUrl] = System.Text.Encoding.UTF8.GetBytes(Sign(key, Details(new byte[] { 1 })));
                    tray.Downloader = web;
                    tray.UpdatePublicKey = key.ToXmlString(false);
                    Action look = () =>
                    {
                        typeof(TrayApp).GetMethod("LookForAppUpdate", flags).Invoke(tray, null);
                        var until = DateTime.UtcNow.AddSeconds(5);
                        var busy = typeof(TrayApp).GetField("_checkingAppUpdate", flags);
                        while (DateTime.UtcNow < until && (bool)busy.GetValue(tray)) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                        for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                    };
                    look();
                    Check("a new version sends one notification", notifier.Shown.Count == 1 && notifier.Shown[0].ButtonTarget == Links.Update);
                    look();
                    Check("the next day's check doesn't repeat it", notifier.Shown.Count == 1);
                    var refused = tray.InstallAppUpdate(new AppUpdate { Version = "9.0.0", Size = 1, Sha256 = new string('0', 64) });
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (!refused.IsCompleted && DateTime.UtcNow < deadline) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                    Check("a download that can't be used installs nothing", refused.IsCompleted && !refused.Result && new StateStore(temp).State.UpdatingToVersion == null);
                    stop(tray);
                }

                foreach (var target in new[] { AppInfo.Version, "9.0.0" })
                {
                    var store = new StateStore(temp);
                    store.State.UpdatingToVersion = target;
                    store.Save();
                    var after = new FakeNotifier();
                    stop(start(after));
                    Check("says how the update went: " + target, after.Shown.Count == 1 && after.Shown[0].Title == ToastText.ForAppUpdateResult(target == AppInfo.Version).Title);
                    var again = new FakeNotifier();
                    stop(start(again));
                    Check("and says it only once: " + target, again.Shown.Count == 0);
                }
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        /// <summary>For release.ps1: would an installed copy with the built-in key accept these files?</summary>
        private static int CheckRelease(string infoPath, string programPath)
        {
            var update = AppUpdates.Read(File.ReadAllText(infoPath), UpdateKey.Public);
            if (update == null) { Console.WriteLine("NOT VALID: the details aren't signed with this app's key, or aren't complete"); return 1; }
            var web = new FakeDownloader();
            web.Files[AppUpdates.ProgramUrl(update)] = File.ReadAllBytes(programPath);
            var dir = Path.Combine(Path.GetTempPath(), "pccheckup-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                bool ok = update.Version == AppInfo.Version && AppUpdates.Download(update, web, dir) != null;
                Console.WriteLine((ok ? "Valid: " : "NOT VALID: ") + update.Edition + " " + update.Version);
                return ok ? 0 : 1;
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        private static void ToastTests()
        {
            var plain = new ToastRequest { Tag = "t", Title = "A & B <c>", Body = "\"quoted\"", Footer = "f", Launch = Links.Notes, ButtonText = "See", ButtonTarget = Links.Restart };
            var xml = ToastXml.Build(plain, @"C:\Users\Some One\note.png");
            var doc = new System.Xml.XmlDocument();
            doc.LoadXml(xml);
            Check("special characters stay valid", doc.SelectSingleNode("//text").InnerText == "A & B <c>");
            Check("logo path is a valid address", xml.Contains("file:///C:/Users/Some%20One/note.png"));
            Check("never an alarm-style notification", doc.DocumentElement.Attributes["scenario"] == null);
            Check("silent by default", xml.Contains("<audio silent=\"true\"/>"));
            plain.PlaySound = true;
            Check("sound is the gentle default", ToastXml.Build(plain, null).Contains("Notification.Default"));
            Check("no logo file still works", !ToastXml.Build(plain, null).Contains("<image"));
            Check("tags stay short enough for Windows", ToastXml.TagFor("issue", new string('x', 500)).Length <= 64);
            Check("tags are stable", ToastXml.TagFor("a", "k") == ToastXml.TagFor("a", "k"));

            foreach (var s in ToastText.Samples())
            {
                new System.Xml.XmlDocument().LoadXml(ToastXml.Build(s, null));
                Check("examples can't reach a real restart", s.Launch == Links.Open && s.ButtonText == null);
                Check("examples are labeled", s.Title.StartsWith("Example:", StringComparison.Ordinal));
            }

            foreach (var rule in Rules.All)
            {
                var issue = new Issue { Key = rule.Id, Rule = rule, SubjectText = "Example" };
                var toast = ToastText.ForIssue(issue);
                CheckCalm(rule.Id + " notification", toast.Title, toast.Body, toast.Footer);
            }

            // Links can come from any web page, so only the exact known ones may work.
            Check("known link works", Links.Parse("pc-checkup:notes") == StartupAction.Notes);
            Check("browsers may add a slash", Links.Parse("pc-checkup:restart/") == StartupAction.Restart);
            Check("update link only opens the page that asks", Links.Parse("pc-checkup:update") == StartupAction.Update);
            Check("unknown link is ignored", Links.Parse("pc-checkup:format-c") == null);
            Check("link with extras is ignored", Links.Parse("pc-checkup:restart?x=1") == null);
            Check("empty link is ignored", Links.Parse(null) == null);

            // Uniform icons: one blue everywhere, and nothing red.
            Check("tray check is the window check", Icons.Good == Icons.App);
            using (var app = Icons.RenderApp(64))
            using (var note = Icons.RenderNote(64))
            {
                var edge = app.GetPixel(32, 6);
                Check("app icon uses the brand color", edge.ToArgb() == Icons.Brand.ToArgb());
                Check("notification icon uses the brand color", note.GetPixel(32, 6).ToArgb() == Icons.Brand.ToArgb());
                Check("brand color isn't red", edge.B > edge.R);
            }

            Check("real user account is accepted", FixWorker.IsUserAccountSid(System.Security.Principal.WindowsIdentity.GetCurrent().User.Value));
            Check("Everyone is refused", !FixWorker.IsUserAccountSid("S-1-1-0"));
            Check("all users is refused", !FixWorker.IsUserAccountSid("S-1-5-32-545"));
            Check("injection is refused", !FixWorker.IsUserAccountSid("S-1-5-21-1-2-3-1001 & calc"));
            Check("worker refuses a bad account", FixWorker.Run(new[] { "allow-security-log", "S-1-1-0" }) == FixWorker.BadArguments);
            if (!FixWorker.IsAdmin())
                Check("security log access refuses without admin", FixWorker.Run(new[] { "allow-security-log", "S-1-5-21-1-2-3-1001" }) == FixWorker.NotAdmin);
        }

        private static void SurveyTests()
        {
            Check("three questions", Survey.Questions.Length == 3);
            foreach (var q in Survey.Questions)
            {
                Check(q.Key + " can be declined", q.Choices.Any(c => c.Code == Survey.PreferNotToSay));
                Check(q.Key + " has unique choices", q.Choices.Select(c => c.Code).Distinct().Count() == q.Choices.Length);
            }
            var usage = Survey.Questions.Single(q => q.Key == "use");
            Check("use covers everyday tasks", usage.Choices.Any(c => c.Text.Contains("Email")));
            Check("use covers a specific program", usage.Choices.Any(c => c.Text.Contains("specific program")));
            Check("use covers heavy use", usage.Choices.Any(c => c.Text.Contains("Heavy use")));
            Check("the survey address is empty or https", Survey.Endpoint == "" || Survey.WillSend);
            Check("no address means nothing is sent", Survey.WillSend == (Survey.Endpoint != ""));

            // The server must accept exactly the choices the app can send, and never "Under 18".
            var serverChoices = (Dictionary<string, object>)new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(
                File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "survey-server", "src", "choices.json")));
            Check("server knows the same questions", serverChoices.Count == Survey.Questions.Length);
            foreach (var q in Survey.Questions)
                Check("server accepts the same choices: " + q.Key, ((object[])serverChoices[q.Key]).Cast<string>().SequenceEqual(q.Choices.Select(c => c.Code).Where(Survey.MaySendAge)));

            Check("first install asks", Survey.ShouldAsk(true, null));
            Check("upgrade doesn't ask", !Survey.ShouldAsk(false, null));
            Check("already answered doesn't ask", !Survey.ShouldAsk(true, new SurveyRecord { Status = SurveyRecord.Answered }));
            Check("already skipped doesn't ask", !Survey.ShouldAsk(true, new SurveyRecord { Status = SurveyRecord.Skipped }));

            Check("https address is allowed", Survey.IsAllowedEndpoint("https://example.com/survey"));
            Check("http address is refused", !Survey.IsAllowedEndpoint("http://example.com/survey"));
            Check("empty address is refused", !Survey.IsAllowedEndpoint(""));
            Check("missing address is refused", !Survey.IsAllowedEndpoint(null));

            var dir = Path.Combine(Path.GetTempPath(), "pccheckup-survey-" + Guid.NewGuid().ToString("N"));
            var path = Path.Combine(dir, "survey.json");
            var url = "https://example.com/survey";
            try
            {
                int calls = 0;
                string sentJson = null;
                bool serverWorks = true;
                Func<string, string, bool> post = (u, json) => { calls++; sentJson = json; return serverWorks; };
                Func<SurveyRecord> answered = () => new SurveyRecord { Status = SurveyRecord.Answered, Age = "65-74", Experience = "basic", Use = "everyday", WhenUtc = Now, AgreedToSend = true };

                Check("no survey file sends nothing", !SurveySender.SendPending(path, url, "1", post) && calls == 0);
                Check("missing file reads as not asked", SurveyStore.Load(path) == null);

                SurveyStore.Save(path, new SurveyRecord { Status = SurveyRecord.Skipped });
                Check("skipping sends nothing", !SurveySender.SendPending(path, url, "1", post) && calls == 0);

                SurveyStore.Save(path, answered());
                Check("no address sends nothing", !SurveySender.SendPending(path, "", "1", post) && calls == 0);
                Check("http address sends nothing", !SurveySender.SendPending(path, "http://example.com", "1", post) && calls == 0);
                Check("attempts aren't used up without an address", SurveyStore.Load(path).SendAttempts == 0);

                // A real file from 0.4.2, when the survey said answers stay on this computer.
                File.WriteAllText(path, "{\"Age\":\"65-74\",\"Experience\":\"basic\",\"SendAttempts\":0,\"Sent\":false,\"Status\":\"answered\",\"Use\":\"everyday\",\"WhenUtc\":\"\\/Date(1796000000000)\\/\"}");
                Check("older answers that were promised to stay here aren't sent", SurveyStore.Load(path).Status == SurveyRecord.Answered && !SurveySender.SendPending(path, url, "1", post) && calls == 0);
                var child = answered();
                child.Age = Survey.Under18;
                SurveyStore.Save(path, child);
                Check("answers from anyone under 18 aren't sent", !SurveySender.SendPending(path, url, "1", post) && calls == 0);
                SurveyStore.Save(path, answered());

                Check("answers are sent", SurveySender.SendPending(path, url, "0.3", post) && calls == 1);
                var fields = (Dictionary<string, object>)new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(sentJson);
                Check("exactly the expected fields leave the computer", fields.Count == 4 && fields.ContainsKey("age") && fields.ContainsKey("experience") && fields.ContainsKey("use") && fields.ContainsKey("appVersion"));
                Check("sent values are the codes", (string)fields["age"] == "65-74" && (string)fields["use"] == "everyday");
                foreach (var personal in new[] { Environment.UserName, Environment.MachineName })
                    Check("user and computer names aren't sent", sentJson.IndexOf(personal, StringComparison.OrdinalIgnoreCase) < 0);
                Check("sent only once", !SurveySender.SendPending(path, url, "0.3", post) && calls == 1);

                calls = 0;
                serverWorks = false;
                SurveyStore.Save(path, answered());
                Check("offline attempt reports not sent", !SurveySender.SendPending(path, url, "0.3", post));
                Check("offline attempt is remembered", !SurveyStore.Load(path).Sent && SurveyStore.Load(path).SendAttempts == 1);
                serverWorks = true;
                Check("offline answers send later", SurveySender.SendPending(path, url, "0.3", post) && SurveyStore.Load(path).Sent);

                calls = 0;
                serverWorks = false;
                SurveyStore.Save(path, answered());
                for (int i = 0; i < Survey.MaxSendAttempts + 5; i++) SurveySender.SendPending(path, url, "0.3", post);
                Check("eventually stops trying", calls == Survey.MaxSendAttempts);

                calls = 0;
                serverWorks = true;
                SurveyStore.Save(path, new SurveyRecord { Status = SurveyRecord.Answered, Age = "my name is Jane", Experience = "basic", Use = "everyday", AgreedToSend = true });
                Check("edited answers aren't sent", !SurveySender.SendPending(path, url, "0.3", post) && calls == 0);
                Check("edited answers aren't retried", SurveyStore.Load(path).Sent);

                File.WriteAllText(path, "{ damaged");
                var damaged = SurveyStore.Load(path);
                Check("damaged file doesn't ask again or send", damaged != null && damaged.Status == SurveyRecord.Skipped);
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

            // The real send code against a small local stand-in server.
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            string received = null;
            Func<string, Task> serve = status => Task.Run(() =>
            {
                using (var client = listener.AcceptTcpClient())
                using (var stream = client.GetStream())
                {
                    stream.ReadTimeout = 5000;
                    var all = new System.Text.StringBuilder();
                    var buffer = new byte[4096];
                    while (true)
                    {
                        var text = all.ToString();
                        int headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        if (headerEnd >= 0)
                        {
                            var m = System.Text.RegularExpressions.Regex.Match(text, @"Content-Length: (\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                            if (m.Success && text.Length >= headerEnd + 4 + int.Parse(m.Groups[1].Value)) break;
                        }
                        int read = stream.Read(buffer, 0, buffer.Length);
                        if (read == 0) break;
                        all.Append(System.Text.Encoding.UTF8.GetString(buffer, 0, read));
                    }
                    received = all.ToString();
                    var reply = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    stream.Write(reply, 0, reply.Length);
                }
            });
            var local = "http://127.0.0.1:" + port + "/survey";
            var payload = new SurveyPayload { Age = "75-plus", Experience = "new", Use = "everyday", AppVersion = "0.3" }.ToJson();
            var ok = serve("204 No Content");
            Check("real send succeeds on a good reply", SurveySender.Post(local, payload));
            ok.Wait(5000);
            Check("real send uses POST and JSON", received != null && received.StartsWith("POST /survey", StringComparison.Ordinal) && received.IndexOf("application/json", StringComparison.OrdinalIgnoreCase) >= 0);
            Check("real send carries the answers", received != null && received.Contains("75-plus"));
            Check("real send doesn't name the user or computer", received != null && received.IndexOf(Environment.UserName, StringComparison.OrdinalIgnoreCase) < 0 && received.IndexOf(Environment.MachineName, StringComparison.OrdinalIgnoreCase) < 0);
            var bad = serve("500 Server Error");
            Check("server error counts as not sent", !SurveySender.Post(local, payload));
            bad.Wait(5000);
            listener.Stop();
            Check("unreachable server counts as not sent", !SurveySender.Post(local, payload));
        }

        /// <summary>Sends one example answer with the app's real code, to check a server. It's stored as version 0.0.</summary>
        private static int TestSurveySend(string url)
        {
            bool ok = SurveySender.Post(url, new SurveyPayload { Age = Survey.PreferNotToSay, Experience = Survey.PreferNotToSay, Use = Survey.PreferNotToSay, AppVersion = "0.0" }.ToJson());
            Console.WriteLine(ok ? "Received" : "NOT RECEIVED");
            return ok ? 0 : 1;
        }

        private static SurveyForm OpenSurvey(bool willSend)
        {
            var form = new SurveyForm(willSend);
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-5000, -5000);
            form.ShowInTaskbar = false;
            form.Show();
            Application.DoEvents();
            return form;
        }

        private static void SurveyFormTests()
        {
            using (var form = OpenSurvey(false))
            {
                Check("nothing is chosen for the person", form.CurrentAnswer == null);
                Check("can't continue without a choice", !form.CanContinue);
                form.PressNext();
                Check("next does nothing without a choice", form.QuestionIndex == 0);

                form.Choose("65-74");
                Check("choosing allows continuing", form.CanContinue);
                form.PressNext();
                Check("moves to question 2", form.QuestionIndex == 1 && form.CurrentAnswer == null && !form.CanContinue);

                form.Choose("new");
                form.PressNext();
                Check("moves to question 3", form.QuestionIndex == 2);
                Check("local mode says Finish", form.NextButtonText == "Finish");
                Check("no result before finishing", form.Result == null);

                form.Choose(Survey.PreferNotToSay);
                form.PressNext();
                Check("finished survey has a result", form.Result != null && form.Result.Status == SurveyRecord.Answered);
                Check("local mode doesn't agree to send", !form.Result.AgreedToSend);
                Check("answers go to the right fields", form.Result.Age == "65-74" && form.Result.Experience == "new" && form.Result.Use == Survey.PreferNotToSay);
            }

            using (var form = OpenSurvey(true))
            {
                form.Choose("18-34"); form.PressNext();
                form.Choose("advanced"); form.PressNext();
                Check("sending mode asks clearly", form.NextButtonText == "Send my answers");
                form.Choose("heavy"); form.PressNext();
                Check("finishing agrees to send", form.Result != null && form.Result.AgreedToSend);
            }

            using (var form = OpenSurvey(true))
            {
                form.Choose(Survey.Under18); form.PressNext();
                form.Choose("basic"); form.PressNext();
                Check("under 18 isn't asked to send", form.NextButtonText == "Finish");
                form.Choose("everyday"); form.PressNext();
                Check("under 18 doesn't agree to send", form.Result != null && !form.Result.AgreedToSend);
            }

            using (var form = OpenSurvey(false))
            {
                form.Choose("55-64");
                form.Close();
                Check("closing early gives no answers", form.Result == null);
            }
        }

        private static void LiveTests()
        {
            var live = new LiveSchedule();
            Check("no errors, no live check", !live.IsDue(Now));
            live.ErrorLogged(Now);
            Check("waits briefly for a burst to finish", !live.IsDue(Now.AddSeconds(2)));
            Check("checks within seconds", live.IsDue(Now.AddSeconds(5)));

            live.CheckStarted(Now.AddSeconds(5));
            Check("the check clears what it covered", !live.IsDue(Now.AddMinutes(5)));

            live.ErrorLogged(Now.AddSeconds(6));
            Check("next error respects the gap", !live.IsDue(Now.AddSeconds(30)));
            Check("next error checks after the gap", live.IsDue(Now.AddSeconds(66)));

            live = new LiveSchedule();
            live.ErrorLogged(Now);
            live.ErrorLogged(Now.AddSeconds(30));
            live.CheckStarted(Now.AddSeconds(10));
            Check("an error during a check isn't lost", live.IsDue(Now.AddSeconds(71)));

            live = new LiveSchedule();
            for (int i = 0; i < 1000; i++) live.ErrorLogged(Now.AddMilliseconds(i));
            int checks = 0;
            for (int s = 0; s < 300; s++)
            {
                var t = Now.AddSeconds(s);
                live.ErrorLogged(t);
                if (live.IsDue(t)) { live.CheckStarted(t); checks++; }
            }
            Check("a flood of errors can't cause constant checks", checks <= 5);

            // Important errors go first when a burst is more than one check sends.
            var state = new AppState { NotesBaselineUtc = Now.AddHours(-10) };
            var none = new Issue[0];
            var burst = new[] { Err("Source W", 1), Err("Source X", 1), Err("Source Y", 1), Err("Source Z", 1), Err("disk", 5) };
            Check("important errors still get through", NoteEngine.Pick(burst, none, state)[0].Group.Provider == "disk");
            var quietFirst = new[] { Err("Microsoft-Windows-HAL", 0), Err("Tcpip", 0), Err("DCOM", 0), Err("Application Popup", 0), Err("Source Q", 2) };
            Check("unknown errors go ahead of harmless ones", NoteEngine.Pick(quietFirst, none, state)[0].Group.Provider == "Source Q");

            // A real watch on the real logs.
            using (var watcher = new LiveWatcher(() => { }))
            {
                Check("watches the readable logs", watcher.WatchedLogCount >= 3);
                Console.WriteLine("Watching live: " + watcher.WatchedLogCount + " of " + LiveWatcher.Logs.Length + " logs");
            }
        }

        private static void ScheduleTests()
        {
            var s = new ScanSchedule(Now);
            Check("no check right at startup", !s.IsDue(Now));
            Check("first check one minute after startup", s.IsDue(Now.AddSeconds(60)));
            s.MarkStarted(Now.AddSeconds(60));
            Check("not due again 59 minutes later", !s.IsDue(Now.AddSeconds(60).AddMinutes(59)));
            Check("due again after an hour", s.IsDue(Now.AddSeconds(60).AddHours(1)));
            Check("due right after waking from long sleep", s.IsDue(Now.AddDays(3)));
            s.MarkStarted(Now.AddDays(3));
            Check("long sleep causes only one catch-up check", !s.IsDue(Now.AddDays(3).AddMinutes(1)));
        }

        private static void StateTests()
        {
            var dir = Path.Combine(Path.GetTempPath(), "pccheckup-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var path = Path.Combine(dir, "state.json");
                var a = new StateStore(path);
                Check("missing file starts empty", a.State.Issues.Count == 0);
                a.State.LastScanUtc = Now;
                var saved = a.State.GetOrAdd("k");
                saved.Ignored = true;
                saved.FixAttempts = 2;
                saved.ClearedUtc = Now;
                a.Save();
                a.Save(); // The second save replaces an existing file.

                var b = new StateStore(path);
                var s = b.State.Find("k");
                Check("state survives a reload", s != null && s.Ignored && s.FixAttempts == 2);
                Check("times survive as UTC", s != null && s.ClearedUtc.Value.ToUniversalTime() == Now);
                Check("no temp file left behind", !File.Exists(path + ".tmp"));

                var clone = StateStore.Clone(b.State);
                clone.GetOrAdd("k").Ignored = false;
                Check("clone is independent", b.State.Find("k").Ignored);

                // A real file saved by version 0.1, so upgrading keeps people's choices.
                File.WriteAllText(path, "{\"Issues\":[{\"ClearedUtc\":null,\"FixAttempts\":1,\"Ignored\":true,\"Key\":\"blue-screen\",\"SnoozedUntilUtc\":null}],\"LastScanUtc\":\"\\/Date(1796000000000)\\/\"}");
                var upgraded = new StateStore(path).State;
                Check("old file keeps its choices", upgraded.Find("blue-screen") != null && upgraded.Find("blue-screen").Ignored);
                Check("old file gets the new lists", upgraded.Notified != null && upgraded.RecentNotes != null);
                Check("old file has no baseline yet", upgraded.NotesBaselineUtc == null);

                // Version 0.4.0 also saved a daily count, which is no longer used.
                File.WriteAllText(path, "{\"Issues\":[],\"NoteTimesUtc\":[\"\\/Date(1796000000000)\\/\"],\"Notified\":[{\"Key\":\"a\",\"LastUtc\":\"\\/Date(1796000000000)\\/\"}]}");
                Check("0.4.0 file keeps its history", new StateStore(path).State.Notified.Count == 1);

                File.WriteAllText(path, "{ this is not valid");
                Check("damaged file starts fresh", new StateStore(path).State.Issues.Count == 0);
                File.WriteAllText(path, "");
                Check("empty file starts fresh", new StateStore(path).State.Issues.Count == 0);
                File.WriteAllText(path, "{}");
                var empty = new StateStore(path).State;
                Check("file without a list doesn't crash", empty.Find("x") == null && empty.GetOrAdd("x") != null);
            }
            finally { Directory.Delete(dir, true); }
        }

        private static void ThemeTests()
        {
            Check("match Windows follows dark", Theme.Resolve(ThemeChoice.System, true) == Theme.Dark);
            Check("match Windows follows light", Theme.Resolve(ThemeChoice.System, false) == Theme.Light);
            Check("light choice wins over dark Windows", Theme.Resolve(ThemeChoice.Light, true) == Theme.Light);
            Check("dark choice wins over light Windows", Theme.Resolve(ThemeChoice.Dark, false) == Theme.Dark);
            Check("saved choices read back", Theme.Parse(Theme.ToSaved(ThemeChoice.Dark)) == ThemeChoice.Dark && Theme.Parse(Theme.ToSaved(ThemeChoice.Light)) == ThemeChoice.Light
                && Theme.Parse(Theme.ToSaved(ThemeChoice.System)) == ThemeChoice.System);
            Check("unknown or missing choice matches Windows", Theme.Parse(null) == ThemeChoice.System && Theme.Parse("purple") == ThemeChoice.System && Theme.Parse(" DARK ") == ThemeChoice.Dark);
            Check("palettes have the same roles", Theme.Light.Roles.Length == Theme.Dark.Roles.Length);

            // Every text color must be easy to read on its background, in both looks (WCAG AA, 4.5 to 1).
            foreach (var p in new[] { Theme.Light, Theme.Dark })
            {
                Func<string, Color, Color, bool> readable = (what, fg, bg) => { var ok = Theme.Contrast(fg, bg) >= 4.5; Check(p.Name + " " + what + " is readable", ok); return ok; };
                readable("text", p.Ink, p.Background);
                readable("secondary text", p.Muted, p.Background);
                readable("links", p.Accent, p.Background);
                readable("main button", p.AccentText, p.Accent);
                readable("good news", p.Good, p.Background);
                readable("headings that need a look", p.Warn, p.Background);
                readable("text boxes", p.Ink, p.Field);
                readable("disabled button", p.DisabledText, p.Disabled);
            }
            Check("light look keeps the original colors", Theme.Light.Background == Color.White && Theme.Light.Ink == Color.FromArgb(32, 32, 32) && Theme.Light.Accent == Color.FromArgb(0, 84, 166));

            if (SystemInformation.HighContrast) return; // High contrast uses the system's colors instead.
            var before = Theme.Choice;
            try
            {
                Theme.Choice = ThemeChoice.Dark;
                using (var form = new MainForm(new FakeHost(), new Issue[0]))
                {
                    Func<Control, IEnumerable<Control>> all = null;
                    all = c => new[] { c }.Concat(c.Controls.Cast<Control>().SelectMany(x => all(x)));
                    var labels = all(form).OfType<Label>().Where(l => !(l is LinkLabel)).ToList();
                    var primary = all(form).OfType<Button>().First(b => (string)b.Tag == "primary");
                    var secondary = all(form).OfType<Button>().First(b => (string)b.Tag == "secondary");
                    Check("dark window background", form.BackColor == Theme.Dark.Background);
                    Check("dark window text", labels.Count > 0 && labels.All(l => l.ForeColor == Theme.Dark.Ink || l.ForeColor == Theme.Dark.Good || l.ForeColor == Theme.Dark.Muted));
                    Check("dark main button", primary.BackColor == Theme.Dark.Accent && primary.ForeColor == Theme.Dark.AccentText);
                    Check("dark other buttons", secondary.BackColor == Theme.Dark.Field && secondary.ForeColor == Theme.Dark.Ink);

                    Theme.Choice = ThemeChoice.Light; // An open window changes straight away.
                    Check("switched window background", form.BackColor == Theme.Light.Background);
                    Check("switched window text", labels.All(l => l.ForeColor == Theme.Light.Ink || l.ForeColor == Theme.Light.Good || l.ForeColor == Theme.Light.Muted));
                    Check("switched main button", primary.BackColor == Theme.Light.Accent && primary.ForeColor == Theme.Light.AccentText);
                    Check("switched other buttons are standard again", secondary.FlatStyle == FlatStyle.Standard);
                }
                Theme.Choice = ThemeChoice.Light;
                using (var form = new MainForm(new FakeHost(), new Issue[0]))
                {
                    Theme.Choice = ThemeChoice.Dark;
                    Func<Control, IEnumerable<Control>> all = null;
                    all = c => new[] { c }.Concat(c.Controls.Cast<Control>().SelectMany(x => all(x)));
                    var light = all(form).Where(c => !(c is Button) && c.BackColor.GetBrightness() > 0.5f).ToList();
                    Check("light to dark leaves no light backgrounds", light.Count == 0);
                    foreach (var c in light) Console.WriteLine("  still light: " + c.GetType().Name + " " + c.BackColor + " parent=" + (c.Parent == null ? "-" : c.Parent.GetType().Name));
                }
                Theme.Choice = ThemeChoice.Dark;
                using (var survey = new SurveyForm(false))
                    Check("survey follows the look", survey.BackColor == Theme.Dark.Background);

                var temp = Path.Combine(Path.GetTempPath(), "pccheckup-test-" + Guid.NewGuid().ToString("N") + ".json");
                try
                {
                    var store = new StateStore(temp);
                    var tray = new TrayApp(StartupAction.Background, store, new FakeNotifier());
                    tray.SetTheme(ThemeChoice.Dark);
                    Check("choice is saved", new StateStore(temp).State.Theme == "dark" && Theme.Choice == ThemeChoice.Dark);
                    tray.SetTheme(ThemeChoice.System);
                    Check("match Windows saves nothing", new StateStore(temp).State.Theme == null);
                    typeof(TrayApp).GetMethod("Shutdown", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(tray, null);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            finally { Theme.Choice = before; }
        }

        /// <summary>An upgrade must wait for the old copy to let go of its file, instead of failing.</summary>
        private static void InstallerCopyTests()
        {
            var dir = Path.Combine(Path.GetTempPath(), "pccheckup-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var from = Path.Combine(dir, "new.exe");
                var to = Path.Combine(dir, "installed.exe");
                File.WriteAllText(from, "new");
                File.WriteAllText(to, "old");
                var held = new FileStream(to, FileMode.Open, FileAccess.Read, FileShare.Read); // Like a running program.
                var release = new System.Threading.Thread(() => { System.Threading.Thread.Sleep(1200); held.Dispose(); });
                release.Start();
                bool copied;
                try { Installer.CopyWithRetry(from, to); copied = true; } catch (Exception) { copied = false; }
                release.Join();
                Check("upgrade waits for the file to be free", copied && File.ReadAllText(to) == "new");
            }
            finally { Directory.Delete(dir, true); }
        }

        private static void WorkerTests()
        {
            Check("worker rejects no arguments", FixWorker.Run(new string[0]) == FixWorker.BadArguments);
            Check("worker rejects unknown action", FixWorker.Run(new[] { "format-c" }) == FixWorker.BadArguments);
            Check("worker rejects unlisted service", FixWorker.Run(new[] { "start-service", "evil" }) == FixWorker.BadArguments);
            Check("worker rejects missing service", FixWorker.Run(new[] { "start-service" }) == FixWorker.BadArguments);
            Check("worker rejects extra arguments", FixWorker.Run(new[] { "repair-system", "x" }) == FixWorker.BadArguments);
            Check("worker rejects extra service arguments", FixWorker.Run(new[] { "start-service", "Spooler", "x" }) == FixWorker.BadArguments);
            Check("worker rejects injection in drive", FixWorker.Run(new[] { "check-disk", "C: & calc" }) == FixWorker.BadArguments);
            if (!Directory.Exists(@"Q:\"))
                Check("worker rejects a missing drive", FixWorker.Run(new[] { "check-disk", "Q" }) == FixWorker.BadArguments);
            if (!FixWorker.IsAdmin())
            {
                Check("valid fix refuses without admin", FixWorker.Run(new[] { "start-service", "Spooler" }) == FixWorker.NotAdmin);
                Check("repair refuses without admin", FixWorker.Run(new[] { "repair-system" }) == FixWorker.NotAdmin);
                Check("elevation test refuses without admin", FixWorker.Run(new[] { "test-elevation" }) == FixWorker.NotAdmin);
            }
        }

        private static void RealScanSmokeTest()
        {
            var clock = Stopwatch.StartNew();
            var result = Scanner.Run(new AppState(), DateTime.UtcNow, new RealSystemProbe());
            clock.Stop();
            Check("can read the real System log without admin", result.Succeeded);
            Check("reports whether the Security log is readable", result.SecurityReadable == Scanner.CanRead("Security"));
            Check("finds error types in the real logs", result.ErrorGroups.Count > 0);
            Console.WriteLine("Real scan: " + clock.ElapsedMilliseconds + " ms, " + result.Issues.Count + " problem(s), " + result.ErrorGroups.Count + " error type(s), Security readable: " + result.SecurityReadable);
        }

        private static void RealUpdates()
        {
            var clock = Stopwatch.StartNew();
            var updates = UpdateChecker.Search();
            Console.WriteLine("Search took " + clock.Elapsed.TotalSeconds.ToString("0") + " s");
            if (updates == null) { Console.WriteLine("Search didn't finish"); return; }
            Console.WriteLine("Wanted updates: " + updates.Count);
            foreach (var u in updates) Console.WriteLine((u.IsDriver ? "driver (" + u.Maker + "): " : "windows: ") + u.Title);
            if (updates.Count > 0) Console.WriteLine(UpdatePolicy.Describe(updates).Body);
        }

        private static void RealScan()
        {
            var result = Scanner.Run(new AppState(), DateTime.UtcNow, new RealSystemProbe());
            Console.WriteLine("Succeeded: " + result.Succeeded);
            foreach (var i in result.Issues)
                Console.WriteLine(string.Format("[{0}] {1} | key={2} | count={3} | last={4:g} | fix={5}", i.Rule.Severity, i.Title, i.Key, i.Count, i.LastUtc.ToLocalTime(), i.Rule.Fix));
            foreach (var g in result.UnmatchedCritical.GroupBy(e => e.Provider + " " + e.Id))
                Console.WriteLine("Other critical: " + g.Key + " x" + g.Count());
            Console.WriteLine("Security readable: " + result.SecurityReadable);
            foreach (var g in result.ErrorGroups.OrderByDescending(e => e.Count))
            {
                var t = ErrorExplainer.Explain(g);
                Console.WriteLine(string.Format("{0,4}x [{1}] {2} {3}{4} => {5}: {6}", g.Count, t.Routine ? "routine" : "ATTENTION", g.Provider, g.Id, g.Subject == "" ? "" : " (" + g.Subject + ")", t.Title, t.Meaning));
            }
        }

        // ----- Drives the real tray app with temporary state and no real notifications -----

        private static int PopupFlow()
        {
            Application.EnableVisualStyles();
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var tempState = Path.Combine(Path.GetTempPath(), "pccheckup-test-" + Guid.NewGuid().ToString("N") + ".json");
            var store = new StateStore(tempState);
            var notifier = new FakeNotifier();
            var tray = new TrayApp(StartupAction.Background, store, notifier);
            var apply = typeof(TrayApp).GetMethod("Apply", flags);
            var now = DateTime.UtcNow;
            var events = new[] { new EventSample { Provider = "Microsoft-Windows-WER-SystemErrorReporting", Id = 1001, Log = "System", TimeUtc = now.AddHours(-1) } };
            Func<ScanResult> scan = () => new ScanResult { Succeeded = true, TimeUtc = DateTime.UtcNow, Issues = RuleEngine.Evaluate(events, store.State, DateTime.UtcNow, new FakeProbe()) };
            Action<int> pump = seconds =>
            {
                var until = DateTime.UtcNow.AddSeconds(seconds);
                while (DateTime.UtcNow < until) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
            };
            Func<MainForm> open = () => Application.OpenForms.OfType<MainForm>().FirstOrDefault();

            pump(2);
            Check("stays silent with no problems", open() == null);

            apply.Invoke(tray, new object[] { new ScanResult { Succeeded = true, TimeUtc = DateTime.UtcNow } });
            pump(2);
            Check("clean check opens no window", open() == null);

            Check("clean check sends no notification", notifier.Shown.Count == 0);
            Check("errors count from the moment the app starts", store.State.NotesBaselineUtc != null && store.State.NotesBaselineUtc <= now);

            // A known problem: calm notification first, no window.
            apply.Invoke(tray, new object[] { scan() });
            pump(3);
            Check("known problem sends a notification", notifier.Shown.Count == 1 && notifier.Shown[0].Launch == Links.Open);
            Check("known problem doesn't open the window at first", open() == null);
            var saved = store.State.Find("blue-screen");
            Check("notification time is remembered", saved != null && saved.NotifiedUtc != null);

            apply.Invoke(tray, new object[] { scan() });
            pump(2);
            Check("next check doesn't repeat the notification", notifier.Shown.Count == 1 && open() == null);

            // The same known problem happens again: tell them now, without waiting for the daily reminder.
            events[0].TimeUtc = DateTime.UtcNow.AddSeconds(5);
            apply.Invoke(tray, new object[] { scan() });
            pump(1);
            Check("known problem happening again notifies right away", notifier.Shown.Count == 2 && open() == null);
            apply.Invoke(tray, new object[] { scan() });
            pump(1);
            Check("that same event doesn't notify twice", notifier.Shown.Count == 2);

            // Repeats of an ordinary error, and a burst too big for one check.
            var liveField = typeof(TrayApp).GetField("_live", flags);
            var live = (LiveSchedule)liveField.GetValue(tray);
            Func<string, int, ErrorGroup> errorNow = (source, id) => new ErrorGroup { Log = "Application", Provider = source, Id = id, Count = 1, LastUtc = DateTime.UtcNow.AddSeconds(1) };
            Func<ErrorGroup[], ScanResult> errorScan = groups => new ScanResult { Succeeded = true, TimeUtc = DateTime.UtcNow, Issues = scan().Issues, ErrorGroups = groups.ToList() };
            int beforeErrors = notifier.Shown.Count;
            apply.Invoke(tray, new object[] { errorScan(new[] { errorNow("IncidentSimTest", 9999) }) });
            pump(2);
            apply.Invoke(tray, new object[] { errorScan(new[] { errorNow("IncidentSimTest", 9999) }) });
            Check("the same error notifies every time it happens", notifier.Shown.Count == beforeErrors + 2 && open() == null);
            live.CheckStarted(DateTime.UtcNow.AddSeconds(5));
            Check("nothing extra is scheduled for a small check", !live.IsDue(DateTime.UtcNow.AddHours(1)));
            beforeErrors = notifier.Shown.Count;
            var burst = Enumerable.Range(1, 5).Select(i => errorNow("Burst" + i, i)).ToArray();
            apply.Invoke(tray, new object[] { errorScan(burst) });
            Check("a burst sends a few at a time", notifier.Shown.Count == beforeErrors + NoteEngine.MaxPerCheck);
            Check("the rest of a burst get another check soon", live.IsDue(DateTime.UtcNow.AddMinutes(2)));
            live.CheckStarted(DateTime.UtcNow.AddSeconds(5)); // Keep this test from starting a real check.
            apply.Invoke(tray, new object[] { errorScan(burst) });
            Check("the rest of a burst follow", notifier.Shown.Count == beforeErrors + 5);
            live.CheckStarted(DateTime.UtcNow.AddSeconds(5));
            notifier.Shown.RemoveRange(2, notifier.Shown.Count - 2);

            // Still unanswered after a day: a reminder notification, never a window.
            saved.NotifiedUtc = DateTime.UtcNow.AddHours(-25);
            apply.Invoke(tray, new object[] { scan() });
            pump(3);
            Check("unanswered after a day sends a reminder", notifier.Shown.Count == 3);
            Check("unanswered after a day opens no window", open() == null);

            // The person opens it from the notification, then closes it.
            typeof(TrayApp).GetMethod("OpenWindow", flags).Invoke(tray, null);
            pump(1);
            var window = open();
            Check("the window opens when asked for", window != null && window.Visible);
            if (window != null) window.Close();
            pump(1);
            Check("closing the window closes it", open() == null);
            Check("closing the window snoozes the problem", saved.SnoozedUntilUtc > DateTime.UtcNow.AddHours(23));

            int beforeSnooze = notifier.Shown.Count;
            saved.NotifiedUtc = DateTime.UtcNow.AddHours(-25);
            apply.Invoke(tray, new object[] { scan() });
            pump(2);
            Check("snoozed problem stays quiet", notifier.Shown.Count == beforeSnooze && open() == null);

            saved.SnoozedUntilUtc = DateTime.UtcNow.AddHours(-1);
            apply.Invoke(tray, new object[] { scan() });
            pump(2);
            Check("reminder returns after the snooze ends", notifier.Shown.Count == beforeSnooze + 1);
            Check("still no window after the snooze ends", open() == null);

            // Delays: they end on time, and closing the window doesn't replace them.
            beforeSnooze = notifier.Shown.Count;
            events[0].TimeUtc = DateTime.UtcNow.AddHours(-3); // No new event, so only the delay can bring it back.
            saved.NotifiedUtc = DateTime.UtcNow.AddHours(-2);
            saved.SnoozedUntilUtc = DateTime.UtcNow.AddMinutes(-1);
            apply.Invoke(tray, new object[] { scan() });
            Check("a short delay ends on time", notifier.Shown.Count == beforeSnooze + 1);
            apply.Invoke(tray, new object[] { scan() });
            Check("an ended delay notifies only once", notifier.Shown.Count == beforeSnooze + 1);

            saved.SnoozedUntilUtc = DateTime.UtcNow.AddHours(1);
            typeof(TrayApp).GetMethod("OpenWindow", flags).Invoke(tray, null);
            open().Close();
            Check("closing lets the tray release the window", typeof(TrayApp).GetField("_window", flags).GetValue(tray) == null);
            Check("closing keeps a delay already chosen", saved.SnoozedUntilUtc < DateTime.UtcNow.AddHours(2));

            var first = new Issue { Key = "seen-test", Rule = Rules.Find("blue-screen") };
            var second = new Issue { Key = "unseen-test", Rule = Rules.Find("low-memory") };
            var two = new MainForm(tray, new[] { first, second });
            two.Show();
            two.Close();
            Check("closing snoozes only the problem that was seen", first.IsSnoozed && !second.IsSnoozed);

            var issue = scan().Issues.First();
            tray.MarkHandled(issue, true);
            Check("handling a problem clears its notification", notifier.Removed.Contains(ToastXml.TagFor("issue", issue.Key)));
            apply.Invoke(tray, new object[] { scan() });
            pump(3);
            Check("handled problem doesn't come back without new events", open() == null);

            // Opening the notes must not count as having seen a problem.
            events = new[] { new EventSample { Provider = "disk", Id = 7, Log = "System", TimeUtc = DateTime.UtcNow, Properties = new[] { @"\Device\Harddisk0\DR0" } } };
            apply.Invoke(tray, new object[] { scan() });
            typeof(TrayApp).GetMethod("OpenNotes", flags).Invoke(tray, null);
            pump(1);
            window = open();
            if (window != null) window.Close();
            pump(1);
            var unseen = store.State.Find("disk-failing:0");
            Check("looking at notes doesn't snooze a problem", unseen != null && unseen.SnoozedUntilUtc == null);

            // Notifications turned off: never a window. It's tried again later.
            notifier.Works = false;
            events = new[] { new EventSample { Provider = "Microsoft-Windows-WHEA-Logger", Id = 18, Log = "System", TimeUtc = DateTime.UtcNow } };
            apply.Invoke(tray, new object[] { scan() });
            pump(3);
            Check("with notifications off, no window opens", open() == null);
            var heldBack = store.State.Find("hardware-fatal");
            Check("with notifications off, it isn't marked as told", heldBack != null && heldBack.NotifiedUtc == null);
            notifier.Works = true;
            int beforeRetry = notifier.Shown.Count;
            apply.Invoke(tray, new object[] { scan() });
            Check("once notifications work, it's sent", notifier.Shown.Count > beforeRetry && notifier.Shown.Any(s => s.Title.Contains("hardware")));

            // A check can start at any moment, so it mustn't disturb someone reading.
            events = new EventSample[0];
            foreach (var key in store.State.Issues) key.Ignored = true;
            apply.Invoke(tray, new object[] { scan() });
            typeof(TrayApp).GetMethod("OpenNotes", flags).Invoke(tray, null);
            pump(1);
            apply.Invoke(tray, new object[] { scan() });
            pump(1);
            window = open();
            Check("a check doesn't move someone off the notes", window != null && window.IsViewingNotes);
            if (window != null) window.Close();
            pump(1);

            // Everyday errors: notification only, kept in the notes.
            int before = notifier.Shown.Count;
            var error = new ErrorGroup { Log = "Application", Provider = "Application Hang", Id = 1002, Subject = "Example.exe", Count = 1, LastUtc = DateTime.UtcNow, Sample = new EventSample { Log = "Application", Provider = "Application Hang", Id = 1002 } };
            apply.Invoke(tray, new object[] { new ScanResult { Succeeded = true, TimeUtc = DateTime.UtcNow, ErrorGroups = new List<ErrorGroup> { error } } });
            pump(1);
            Check("everyday error sends a notification", notifier.Shown.Count == before + 1 && notifier.Shown.Last().Launch == Links.Notes);
            Check("everyday error opens no window", open() == null);
            Check("everyday error is kept in the notes", store.State.RecentNotes[0].Title.Contains("Example.exe"));
            Check("everyday error stays silent", !notifier.Shown.Last().PlaySound);
            Check("everyday error doesn't pop up", notifier.Shown.Last().CenterOnly);

            // Run time.
            before = notifier.Shown.Count;
            var notifyUptime = typeof(TrayApp).GetMethod("NotifyUptime", flags);
            Action<double> runTime = days => notifyUptime.Invoke(tray, new object[] { new UsageSnapshot { Uptime = TimeSpan.FromDays(days), MemoryLoadPercent = 40 }, DateTime.UtcNow });
            runTime(1);
            Check("under 2 days, no suggestion", notifier.Shown.Count == before);
            runTime(3);
            Check("over 2 days sends a suggestion", notifier.Shown.Count == before + 1 && notifier.Shown.Last().Tag == "uptime");
            Check("suggestion offers a restart safely", notifier.Shown.Last().ButtonTarget == Links.Restart);
            runTime(3);
            Check("suggestion isn't repeated hourly", notifier.Shown.Count == before + 1);
            runTime(0.1);
            Check("restarting clears the suggestion", notifier.Removed.Contains("uptime") && store.State.LastUptimeToastUtc == null);
            pump(1);

            // Restart offer: the notification button must only lead to a confirmation.
            typeof(TrayApp).GetMethod("OpenRestartOffer", flags).Invoke(tray, null);
            pump(1);
            window = open();
            Check("restart button opens a window, not a restart", window != null);
            if (window != null) window.Close();
            pump(1);

            // Updates.
            var applyUpdates = typeof(TrayApp).GetMethod("ApplyUpdates", flags);
            before = notifier.Shown.Count;
            var available = new List<UpdateInfo> { new UpdateInfo { Id = "1", Categories = new[] { "Windows 11" } } };
            applyUpdates.Invoke(tray, new object[] { null, DateTime.UtcNow });
            Check("no internet stays silent", notifier.Shown.Count == before && store.State.LastUpdateCheckUtc == null);
            applyUpdates.Invoke(tray, new object[] { available, DateTime.UtcNow });
            Check("available update sends a notification", notifier.Shown.Count == before + 1 && notifier.Shown.Last().Tag == "updates");
            Check("update button opens Windows Update", notifier.Shown.Last().ButtonTarget == "ms-settings:windowsupdate");
            applyUpdates.Invoke(tray, new object[] { available, DateTime.UtcNow.AddDays(1) });
            Check("same update isn't repeated the next day", notifier.Shown.Count == before + 1);
            applyUpdates.Invoke(tray, new object[] { new List<UpdateInfo>(), DateTime.UtcNow.AddDays(2) });
            Check("once installed, the notification clears", notifier.Removed.Contains("updates"));

            typeof(TrayApp).GetMethod("Shutdown", flags).Invoke(tray, null);
            File.Delete(tempState);
            Console.WriteLine("Popup flow: passed " + _passed + ", failed " + _failed);
            return _failed == 0 ? 0 : 1;
        }

        // ----- Screenshots of each page, for checking layout by eye -----

        private static void Render(string dir)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Directory.CreateDirectory(dir);
            Theme.Choice = ThemeChoice.Light; // The usual pictures are the light look, whatever this PC uses.

            var now = DateTime.UtcNow;
            Func<string, string, Issue> make = (id, subject) => new Issue { Key = id, Rule = Rules.Find(id), Subject = subject, SubjectText = subject, Count = 1, FirstUtc = now, LastUtc = now };
            var host = new FakeHost();

            Snap(new MainForm(host, new Issue[0]), dir, "all-good", null);
            Snap(new MainForm(new FakeHost { ScanOk = false }, new Issue[0]), dir, "could-not-check", null);

            // Every problem, to catch any text that doesn't fit.
            foreach (var r in Rules.All)
            {
                string subject = r.Subject == SubjectKind.Drive ? "C:" : r.Subject == SubjectKind.App ? "ExampleProgram.exe" : r.Subject == SubjectKind.Service ? "Printing" : "";
                Snap(new MainForm(host, new[] { make(r.Id, subject) }), dir, "issue-" + r.Id, null);
            }

            var returning = make("unexpected-shutdown", "");
            returning.PriorFixAttempts = 1;
            Snap(new MainForm(host, new[] { returning, make("blue-screen", "") }), dir, "returning-two-problems", null);

            var issue = make("blue-screen", "");
            var fix = FixCatalog.Get(issue.Rule.Fix);
            Snap(new MainForm(host, new[] { issue }), dir, "confirm", f => f.ShowConfirm(issue, fix));
            Snap(new MainForm(host, new[] { issue }), dir, "working", f => f.ShowWorking(fix));
            foreach (FixOutcome o in new[] { FixOutcome.Done, FixOutcome.Declined, FixOutcome.Problems, FixOutcome.Failed })
            {
                var outcome = o;
                Snap(new MainForm(host, new[] { issue }), dir, "result-" + o, f => f.ShowResult(issue, fix, outcome));
            }
            Snap(new MainForm(new PracticeHost(), PracticeHost.SampleIssues()), dir, "practice", null);

            var notesHost = new FakeHost();
            var hang = ErrorExplainer.Explain(new ErrorGroup { Provider = "Application Hang", Subject = "ExampleProgram.exe" });
            var drive = ErrorExplainer.Explain(new ErrorGroup { Provider = "disk" });
            var dcom = ErrorExplainer.Explain(new ErrorGroup { Provider = "Microsoft-Windows-DistributedCOM" });
            foreach (var t in new[] { hang, drive, dcom })
                notesHost.Notes.Add(new NoteRecord { Title = t.Title, Meaning = t.Meaning, Advice = t.Advice, WhenUtc = now });
            Snap(new MainForm(notesHost, new Issue[0], true), dir, "notes", null);
            Snap(new MainForm(notesHost, new Issue[0]), dir, "all-good-with-notes", null);
            Snap(new MainForm(new FakeHost(), new Issue[0], true), dir, "notes-empty", null);

            foreach (var mode in new[] { false, true })
            {
                var label = mode ? "send" : "local";
                Snap(new SurveyForm(mode), dir, "survey-1-" + label, null);
                var two = new SurveyForm(mode);
                Snap(two, dir, "survey-2-" + label, null, f => { f.Choose("65-74"); f.PressNext(); });
                var three = new SurveyForm(mode);
                if (mode)
                {
                    var child = new SurveyForm(true);
                    Snap(child, dir, "survey-3-under-18", null, f => { f.Choose(Survey.Under18); f.PressNext(); f.Choose("basic"); f.PressNext(); f.Choose("everyday"); });
                }
                Snap(three, dir, "survey-3-" + label, null, f => { f.Choose("65-74"); f.PressNext(); f.Choose("basic"); f.PressNext(); f.Choose("everyday"); });
            }

            var newer = new AppUpdateResult { Status = AppUpdateStatus.Available, Update = new AppUpdate { Version = "9.8.7", Notes = "Clearer wording for drive problems, and a faster hourly check." } };
            Snap(new MainForm(host, new Issue[0]), dir, "update-available", f => f.ShowAppUpdateResult(newer));
            Snap(new MainForm(host, new Issue[0]), dir, "update-newest", f => f.ShowAppUpdateResult(new AppUpdateResult()));
            Snap(new MainForm(host, new Issue[0]), dir, "update-could-not-check", f => f.ShowAppUpdateResult(new AppUpdateResult { Status = AppUpdateStatus.CouldNotCheck }));
            Snap(new MainForm(host, new Issue[0]), dir, "update-working", f => f.ShowAppUpdating());
            Snap(new MainForm(host, new Issue[0]), dir, "update-problem", f => f.ShowAppUpdateProblem());

            var offer = new Issue { Key = "offer", Rule = UptimeAdvisor.RestartRule, Count = 1, FirstUtc = now, LastUtc = now };
            Snap(new MainForm(host, new[] { offer }), dir, "restart-offer", f => f.ShowCurrentFix());

            using (var logo = Icons.RenderNote(256)) logo.Save(Path.Combine(dir, "toast-note-icon.png"), System.Drawing.Imaging.ImageFormat.Png);
            using (var logo = Icons.RenderApp(256)) logo.Save(Path.Combine(dir, "toast-app-icon.png"), System.Drawing.Imaging.ImageFormat.Png);
            Snap(new MoreOptionsForm(host, issue), dir, "more-options", null);

            // The same key screens in the dark look.
            var look = Theme.Choice;
            Theme.Choice = ThemeChoice.Dark;
            try
            {
                Snap(new MainForm(host, new Issue[0]), dir, "dark-all-good", null);
                Snap(new MainForm(host, new Issue[0]), dir, "dark-update-available", f => f.ShowAppUpdateResult(newer));
                Snap(new MainForm(host, new[] { returning, make("blue-screen", "") }), dir, "dark-returning-two-problems", null);
                Snap(new MainForm(host, new[] { issue }), dir, "dark-confirm", f => f.ShowConfirm(issue, fix));
                Snap(new MainForm(host, new[] { issue }), dir, "dark-result-Done", f => f.ShowResult(issue, fix, FixOutcome.Done));
                Snap(new MainForm(notesHost, new Issue[0], true), dir, "dark-notes", null);
                Snap(new MoreOptionsForm(host, issue), dir, "dark-more-options", null);
                Snap(new SurveyForm(false), dir, "dark-survey-1", null);
                // Opened in light, then switched while open.
                Theme.Choice = ThemeChoice.Light;
                var live = new MainForm(host, new[] { issue });
                Snap(live, dir, "dark-switched-while-open", f => { Theme.Choice = ThemeChoice.Dark; });
            }
            finally { Theme.Choice = look; }
        }

        private static void Snap(Form form, string dir, string name, Action<MainForm> prepare, Action<SurveyForm> prepareSurvey = null)
        {
            using (form)
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-5000, -5000);
                form.ShowInTaskbar = false;
                form.Show();
                if (prepare != null) prepare((MainForm)form);
                if (prepareSurvey != null) prepareSurvey((SurveyForm)form);
                Application.DoEvents();

                bool overflow = false;
                foreach (var scroll in form.Controls.OfType<Panel>())
                    if (scroll.VerticalScroll.Visible) overflow = true;
                if (overflow) Console.WriteLine("Needs scrolling: " + name);

                using (var bmp = new Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                    bmp.Save(Path.Combine(dir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                // The window isn't really closing, so don't let it count as a choice.
                form.Hide();
            }
        }
    }
}
