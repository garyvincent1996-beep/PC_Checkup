using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using PCCheckup.Core;

namespace PCCheckup.App
{
    public interface IAppHost
    {
        bool IsPractice { get; }
        DateTime? LastScanUtc { get; }
        bool LastScanSucceeded { get; }
        IList<NoteRecord> RecentNotes { get; }
        Task<FixOutcome> RunFix(Issue issue);
        /// <summary>The problem has been dealt with. Only newer events can bring it back.</summary>
        void MarkHandled(Issue issue, bool fixWasAttempted);
        /// <summary>The fix didn't fully work, so keep the problem and remind the person tomorrow.</summary>
        void RecordFailedAttempt(Issue issue);
        void Snooze(Issue issue);
        void Ignore(Issue issue);
        string SaveReport();
        void RequestScan();
        Task<AppUpdateResult> FindAppUpdate();
        /// <summary>Returns false if the update didn't happen. If it works, this copy closes before it can return.</summary>
        Task<bool> InstallAppUpdate(AppUpdate update);
    }

    /// <summary>
    /// The only window people see. It shows one problem at a time, in plain words,
    /// with one clear recommended button.
    /// </summary>
    public sealed class MainForm : Form
    {
        // Colors come from the current look (light or dark), so a change applies to the next page drawn.
        private static Color Ink { get { return Theme.Current.Ink; } }
        private static Color Muted { get { return Theme.Current.Muted; } }
        private static Color Accent { get { return Theme.Current.Accent; } }
        private static Color Good { get { return Theme.Current.Good; } }
        private static Color Warn { get { return Theme.Current.Warn; } }

        private readonly IAppHost _host;
        private readonly List<Issue> _queue = new List<Issue>();
        private readonly HashSet<Issue> _handled = new HashSet<Issue>();
        private readonly Panel _scroll;
        private readonly FlowLayoutPanel _content;
        private readonly Panel _footer;
        private readonly FlowLayoutPanel _buttons;
        private readonly float _scale;
        private int _index;
        private bool _working;
        private bool _checking;
        private bool _issueShown;
        private bool _viewingNotes;
        private bool _viewingUpdate;
        private int _updateVisit;

        public bool IsWorking { get { return _working; } }
        internal bool IsViewingNotes { get { return _viewingNotes; } }

        public MainForm(IAppHost host, IEnumerable<Issue> issues, bool startWithNotes = false)
        {
            _host = host;
            _queue.AddRange(issues);

            Text = "PC Checkup";
            Icon = Icons.App;
            Font = new Font("Segoe UI", 13f);
            using (var g = CreateGraphics()) _scale = g.DpiX / 96f;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(S(760), S(620));
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            FollowTheme();

            _footer = new Panel { Dock = DockStyle.Bottom, Height = S(96), Padding = new Padding(S(24), S(16), S(24), S(16)) };
            _buttons = new FlowLayoutPanel { Dock = DockStyle.Right, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            _footer.Controls.Add(_buttons);

            _scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(S(32), S(24), S(32), S(8)) };
            _content = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(S(32), S(24)) };
            _scroll.Controls.Add(_content);
            Theme.StyleScrolling(_scroll, _palette);

            Controls.Add(_footer);
            Controls.Add(_scroll);
            _scroll.BringToFront();

            if (startWithNotes) ShowNotes();
            else ShowCurrent();
        }

        private int S(int value) { return (int)Math.Round(value * _scale); }

        private Palette _palette;

        private void FollowTheme()
        {
            _palette = Theme.Current;
            Theme.StyleWindow(this, _palette);
            EventHandler changed = delegate
            {
                if (IsDisposed) return;
                var next = Theme.Current;
                Theme.Recolor(this, _palette, next);
                _palette = next;
            };
            Theme.Changed += changed;
            Disposed += delegate { Theme.Changed -= changed; };
        }

        private int TextWidth { get { return ClientSize.Width - S(32) * 2 - SystemInformation.VerticalScrollBarWidth; } }

        /// <summary>Replaces the problem list, unless the person is partway through one.</summary>
        public void UpdateIssues(IEnumerable<Issue> issues)
        {
            _checking = false;
            if (_working || _viewingNotes || _viewingUpdate) return; // A check can start at any moment, so don't move someone off the page.
            if (_index < _queue.Count && _queue.Count > 0) return;
            _queue.Clear();
            _handled.Clear();
            _queue.AddRange(issues);
            _index = 0;
            ShowCurrent();
        }

        // ----- Pages -----

        internal void ShowCurrent()
        {
            _viewingNotes = false;
            _viewingUpdate = false;
            if (_index >= _queue.Count) ShowAllDone();
            else ShowIssue(_queue[_index]);
        }

        private void ShowAllDone()
        {
            ClearPage();
            bool handledSome = _handled.Count > 0;
            if (_checking)
            {
                AddHeading("Checking your computer...", Ink);
                AddBody("This usually takes a few seconds.");
            }
            else if (!handledSome && !_host.LastScanSucceeded && _host.LastScanUtc != null)
            {
                AddHeading("We couldn't check your computer", Warn);
                AddBody("Windows didn't let us read its records this time. We'll try again within the hour. There's nothing you need to do.");
            }
            else if (handledSome)
            {
                AddHeading("That's everything for now", Good);
                AddBody("We'll keep watching and let you know if anything else needs your attention.");
            }
            else
            {
                AddHeading("Your computer looks good", Good);
                AddBody("Nothing needs your attention right now.");
                AddBody(LastCheckedText());
            }

            var close = AddButton("Close", true, delegate { Close(); });
            if (!_checking)
                AddButton("Check now", false, delegate
                {
                    _checking = true;
                    _handled.Clear();
                    ShowCurrent();
                    _host.RequestScan();
                });
            if (!_checking && _host.RecentNotes.Count > 0)
                AddButton("Recent notes", false, delegate { ShowNotes(); });
            AcceptButton = close;
        }

        /// <summary>Everything the notifications have mentioned, with the full explanation.</summary>
        internal void ShowNotes()
        {
            ClearPage();
            _viewingNotes = true;
            _viewingUpdate = false;
            AddHeading("Recent notes", Ink);
            var notes = _host.RecentNotes;
            if (notes.Count == 0)
                AddBody("There's nothing here yet. When Windows records a problem, we'll explain it here.");
            foreach (var note in notes)
            {
                var local = note.WhenUtc.ToLocalTime();
                AddLabel(note.Title, 14f, FontStyle.Bold, Ink, 20);
                var when = local.ToString("MMMM d") + " at " + local.ToString("t");
                AddSmall(note.FromIt ? ToastText.FromItFooter + ", " + when : when, Muted, false);
                AddLabel(note.Meaning, 13f, FontStyle.Regular, Ink, 4);
                if (!string.IsNullOrEmpty(note.Advice)) AddLabel(note.Advice, 13f, FontStyle.Regular, Ink, 4);
            }
            var back = AddBackButton(_index < _queue.Count ? "Back" : "Close", true);
            if (notes.Count > 0)
                AddButton("Save a report", false, delegate
                {
                    try
                    {
                        var path = _host.SaveReport();
                        MessageBox.Show(this, "Saved to your desktop as:\n\n" + System.IO.Path.GetFileName(path) + "\n\nIt may include your computer's user name or file names, so share it only with someone you trust.", "Report saved", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    catch (Exception ex)
                    {
                        Log.Write("Could not save report: " + ex.GetType().Name);
                        MessageBox.Show(this, "We couldn't save the report.", "PC Checkup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                });
            AcceptButton = back;
        }

        private Button AddBackButton(string text, bool primary)
        {
            return AddButton(text, primary, delegate
            {
                if (_index < _queue.Count) ShowCurrent();
                else Close();
            });
        }

        // ----- New versions of PC Checkup itself -----

        internal async void ShowAppUpdate()
        {
            _viewingNotes = false;
            _viewingUpdate = true;
            int visit = ++_updateVisit;
            ClearPage();
            AddHeading("Looking for a new version...", Ink);
            AddBody("This usually takes a few seconds.");
            AcceptButton = AddBackButton(_index < _queue.Count ? "Back" : "Close", true);

            var result = await _host.FindAppUpdate();
            // The person may have closed the window, moved on, or asked again in the meantime.
            if (IsDisposed || !_viewingUpdate || visit != _updateVisit) return;
            ShowAppUpdateResult(result);
        }

        internal void ShowAppUpdateResult(AppUpdateResult result)
        {
            ClearPage();
            if (result.Status == AppUpdateStatus.Available)
            {
                AddHeading("A new version is ready", Ink);
                AddBody("You have version " + AppInfo.Version + ". Version " + result.Update.Version + " is available.");
                if (!string.IsNullOrWhiteSpace(result.Update.Notes)) AddSection("What's new", result.Update.Notes.Trim());
                AddSection("What happens next", "PC Checkup will close for a moment and come back by itself. Your settings are kept.");
                AcceptButton = AddButton("Update now", true, delegate { StartAppUpdate(result.Update); });
                AddBackButton("Not now", false);
                return;
            }
            if (result.Status == AppUpdateStatus.UpToDate)
            {
                AddHeading("You have the newest version", Good);
                AddBody("This is " + AppInfo.Label + ".");
            }
            else
            {
                AddHeading("We couldn't look for a new version", Warn);
                AddBody("Please check that you're connected to the internet, then try again. We'll also try again later by ourselves.");
            }
            AcceptButton = AddBackButton(_index < _queue.Count ? "Back" : "Close", true);
        }

        private async void StartAppUpdate(AppUpdate update)
        {
            _working = true;
            ShowAppUpdating();
            try { await _host.InstallAppUpdate(update); }
            catch (Exception ex) { Log.Write("Update failed: " + ex.GetType().Name); }
            _working = false;
            if (IsDisposed) return; // It worked, and this copy is closing.
            if (!Visible) Show();
            ShowAppUpdateProblem();
            Activate();
        }

        internal void ShowAppUpdating()
        {
            ClearPage();
            AddHeading("Updating PC Checkup...", Ink);
            AddBody("This window will close when the new version is ready. PC Checkup will come back by itself, near the clock.");
            _content.Controls.Add(new ProgressBar { Style = ProgressBarStyle.Marquee, Width = TextWidth, Height = S(20), Margin = new Padding(0, S(20), 0, 0) });
        }

        internal void ShowAppUpdateProblem()
        {
            ClearPage();
            AddHeading("The update didn't finish", Warn);
            AddBody("You still have version " + AppInfo.Version + ", and it's working normally. Please check your internet connection and try again later.");
            AcceptButton = AddBackButton(_index < _queue.Count ? "Back" : "Close", true);
        }

        /// <summary>Skips straight to the "Before we start" step, for a choice already made on a notification.</summary>
        internal void ShowCurrentFix()
        {
            if (_index >= _queue.Count) return;
            _issueShown = true;
            OnPrimary(_queue[_index]);
        }

        private string LastCheckedText()
        {
            if (_host.LastScanUtc == null) return "We'll check again every hour while your computer is on.";
            var local = _host.LastScanUtc.Value.ToLocalTime();
            var when = local.Date == DateTime.Today ? "today at " + local.ToString("t") : local.ToString("MMMM d") + " at " + local.ToString("t");
            return "Last checked " + when + ". We check every hour while your computer is on.";
        }

        private void ShowIssue(Issue issue)
        {
            ClearPage();
            _issueShown = true;
            var fix = FixCatalog.Get(issue.Rule.Fix);

            if (_host.IsPractice) AddSmall("PRACTICE MODE: this is an example. Nothing on your computer will change.", Warn, true);
            if (_queue.Count > 1) AddSmall("Problem " + (_index + 1) + " of " + _queue.Count, Muted, false);

            AddHeading(issue.Title, issue.Rule.Severity == Severity.Important ? Warn : Ink);
            if (issue.PriorFixAttempts > 0)
                AddBody("We tried to fix this before, but it's still showing up. Please consider asking someone you trust or a repair shop for help.", true);
            AddSection("What this means", issue.Meaning);
            AddSection("What we recommend", issue.Recommendation);

            var primary = AddButton(fix.Button, true, delegate { OnPrimary(issue); });
            if (issue.Rule.Fix != FixKind.None)
                AddButton("Remind me tomorrow", false, delegate { _host.Snooze(issue); Next(); });
            AcceptButton = primary;

            var more = new LinkLabel { Text = "More options", AutoSize = true, Dock = DockStyle.Left, TextAlign = ContentAlignment.MiddleLeft };
            Theme.StyleLink(more, Theme.Current);
            more.LinkClicked += delegate { ShowMoreOptions(issue); };
            _footer.Controls.Add(more);
        }

        internal void ShowConfirm(Issue issue, FixInfo fix)
        {
            ClearPage();
            AddHeading("Before we start", Ink);
            AddBody(fix.Prompt);
            var go = AddButton("Continue", true, delegate { StartFix(issue, fix); });
            AddButton("Go back", false, delegate { ShowCurrent(); });
            AcceptButton = go;
        }

        internal void ShowWorking(FixInfo fix)
        {
            ClearPage();
            AddHeading("Working on it...", Ink);
            if (!string.IsNullOrEmpty(fix.Working)) AddBody(fix.Working);
            var bar = new ProgressBar { Style = ProgressBarStyle.Marquee, Width = TextWidth, Height = S(20), Margin = new Padding(0, S(20), 0, 0) };
            _content.Controls.Add(bar);
            AddBody("You can close this window. It will come back when the work is finished.");
            AddButton("Close", true, delegate { Close(); });
        }

        internal void ShowResult(Issue issue, FixInfo fix, FixOutcome outcome)
        {
            ClearPage();
            switch (outcome)
            {
                case FixOutcome.Done:
                    AddHeading("All finished", Good);
                    AddBody(fix.Success ?? "All finished.");
                    AddNextButton("OK");
                    break;
                case FixOutcome.Declined:
                    AddHeading("Nothing was changed", Ink);
                    AddBody("Windows didn't get permission, so we stopped. That's okay. You can try again whenever you're ready.");
                    AddButton("Try again", true, delegate { StartFix(issue, fix); });
                    AddButton("Remind me tomorrow", false, delegate { _host.Snooze(issue); Next(); });
                    break;
                case FixOutcome.Problems:
                    AddHeading("This needs a little more help", Warn);
                    AddBody(fix.Problems ?? "The fix didn't finish. Please ask someone you trust or a repair shop for help.");
                    AddBody("If someone is helping you, choose \"More options\" on the problem screen to save a report for them.");
                    AddNextButton("OK");
                    break;
                default:
                    AddHeading("That didn't work", Warn);
                    AddBody("We couldn't finish this. Restarting your computer may help. If this message keeps coming back, please ask someone you trust or a repair shop for help.");
                    AddNextButton("OK");
                    break;
            }
        }

        private void AddNextButton(string text)
        {
            AcceptButton = AddButton(text, true, delegate { Next(); });
        }

        // ----- Actions -----

        private void OnPrimary(Issue issue)
        {
            var fix = FixCatalog.Get(issue.Rule.Fix);
            if (issue.Rule.Fix == FixKind.None)
            {
                _host.MarkHandled(issue, false);
                _handled.Add(issue);
                Next();
                return;
            }
            if (fix.Prompt != null) ShowConfirm(issue, fix);
            else StartFix(issue, fix);
        }

        private async void StartFix(Issue issue, FixInfo fix)
        {
            _working = true;
            ShowWorking(fix);
            FixOutcome outcome;
            try { outcome = await _host.RunFix(issue); }
            catch (Exception ex)
            {
                Log.Write("Fix failed to run: " + ex.GetType().Name);
                outcome = FixOutcome.Failed;
            }
            _working = false;
            if (IsDisposed) return;

            if (outcome == FixOutcome.Opened)
            {
                _host.MarkHandled(issue, false);
                _handled.Add(issue);
                if (!Visible) { Close(); return; }
                Next();
                return;
            }

            if (outcome == FixOutcome.Done)
            {
                _host.MarkHandled(issue, true);
                _handled.Add(issue);
            }
            else if (outcome != FixOutcome.Declined)
            {
                _host.RecordFailedAttempt(issue);
                _handled.Add(issue);
            }
            if (!Visible) Show();
            ShowResult(issue, fix, outcome);
            Activate();
        }

        private void Next()
        {
            _index++;
            ShowCurrent();
        }

        private void ShowMoreOptions(Issue issue)
        {
            using (var f = new MoreOptionsForm(_host, issue))
            {
                f.ShowDialog(this);
                if (f.Ignored)
                {
                    _handled.Add(issue);
                    Next();
                }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // While a repair runs, hide instead of closing so the result can still be shown.
            if (_working && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            // Closing the window counts as "remind me tomorrow", so it doesn't reopen every hour.
            // If the person only looked at the notes, they haven't seen these problems yet.
            if (_issueShown && _index < _queue.Count)
            {
                // Only the problem on screen, and never in place of a delay the person already chose.
                var current = _queue[_index];
                if (!current.IsSnoozed && !_handled.Contains(current)) _host.Snooze(current);
            }
            base.OnFormClosed(e);
        }
        // ----- Layout helpers -----

        private void ClearPage()
        {
            AcceptButton = null;
            _content.SuspendLayout();
            // Go backward, because disposing a control removes it from the collection.
            for (int i = _content.Controls.Count - 1; i >= 0; i--) _content.Controls[i].Dispose();
            for (int i = _buttons.Controls.Count - 1; i >= 0; i--) _buttons.Controls[i].Dispose();
            for (int i = _footer.Controls.Count - 1; i >= 0; i--)
                if (_footer.Controls[i] != _buttons) _footer.Controls[i].Dispose();
            _content.ResumeLayout();
            _scroll.AutoScrollPosition = Point.Empty;
        }

        private Label AddLabel(string text, float size, FontStyle style, Color color, int top)
        {
            var label = new Label
            {
                Text = text,
                AutoSize = true,
                MaximumSize = new Size(TextWidth, 0),
                Font = new Font("Segoe UI", size, style),
                Margin = new Padding(0, S(top), 0, 0),
                UseMnemonic = false
            };
            if (!SystemInformation.HighContrast) label.ForeColor = color;
            _content.Controls.Add(label);
            return label;
        }

        private void AddHeading(string text, Color color) { AddLabel(text, 21f, FontStyle.Bold, color, 4); }
        private void AddSmall(string text, Color color, bool bold) { AddLabel(text, 11f, bold ? FontStyle.Bold : FontStyle.Regular, color, 0); }
        private void AddBody(string text, bool bold = false) { AddLabel(text, 14f, bold ? FontStyle.Bold : FontStyle.Regular, Ink, 14); }

        private void AddSection(string heading, string body)
        {
            AddLabel(heading, 12f, FontStyle.Bold, Muted, 20);
            AddLabel(body, 14f, FontStyle.Regular, Ink, 2);
        }

        private Button AddButton(string text, bool primary, EventHandler onClick)
        {
            var button = new Button
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(S(150), S(60)),
                Font = new Font("Segoe UI", 14f, primary ? FontStyle.Bold : FontStyle.Regular),
                Margin = new Padding(S(12), 0, 0, 0),
                Padding = new Padding(S(12), 0, S(12), 0),
                UseMnemonic = false
            };
            Theme.StyleButton(button, primary, Theme.Current);
            button.Click += onClick;
            _buttons.Controls.Add(button);
            return button;
        }
    }

    /// <summary>Technical details and rarely used choices, kept away from the main screen.</summary>
    internal sealed class MoreOptionsForm : Form
    {
        public bool Ignored { get; private set; }

        public MoreOptionsForm(IAppHost host, Issue issue)
        {
            Text = "More options";
            Icon = Icons.App;
            Font = new Font("Segoe UI", 12f);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            float scale;
            using (var g = CreateGraphics()) scale = g.DpiX / 96f;
            Func<int, int> s = v => (int)Math.Round(v * scale);
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(s(680), s(480));
            var look = Theme.Current;
            Theme.StyleWindow(this, look);

            var intro = new Label { Dock = DockStyle.Top, Height = s(56), Padding = new Padding(s(16), s(12), s(16), 0), Text = "These are technical details for anyone helping you with your computer.", UseMnemonic = false };
            var details = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Text = Report.Describe(issue).Trim(), Font = new Font("Consolas", 10f), BackColor = look.Field };
            if (!SystemInformation.HighContrast)
            {
                intro.ForeColor = look.Ink;
                details.ForeColor = look.Ink;
                Theme.StyleScrolling(details, look);
            }
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = s(76), FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(s(8), s(12), s(8), 0) };

            var close = NewButton("Close", s);
            close.Click += delegate { Close(); };
            var save = NewButton("Save a report to my desktop", s);
            save.Click += delegate
            {
                try
                {
                    var path = host.SaveReport();
                    MessageBox.Show(this, "Saved to your desktop as:\n\n" + System.IO.Path.GetFileName(path) + "\n\nIt lists recent problems and may include your computer's user name or file names, so share it only with someone you trust.", "Report saved", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    Log.Write("Could not save report: " + ex.GetType().Name);
                    MessageBox.Show(this, "We couldn't save the report.", "PC Checkup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            var ignore = NewButton("Stop telling me about this", s);
            ignore.Click += delegate
            {
                var answer = MessageBox.Show(this, "We won't tell you about this problem again, even if it keeps happening.\n\nYou can turn these alerts back on by right-clicking the PC Checkup icon near the clock.\n\nAre you sure?", "Stop these alerts?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes) return;
                host.Ignore(issue);
                Ignored = true;
                Close();
            };
            bar.Controls.Add(close);
            bar.Controls.Add(save);
            bar.Controls.Add(ignore);

            Controls.Add(bar);
            Controls.Add(intro);
            Controls.Add(details);
            details.BringToFront();
            CancelButton = close;
        }

        private static Button NewButton(string text, Func<int, int> s)
        {
            var button = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(s(100), s(48)), Padding = new Padding(s(6), 0, s(6), 0), UseMnemonic = false };
            Theme.StyleButton(button, false, Theme.Current);
            return button;
        }
    }
}
