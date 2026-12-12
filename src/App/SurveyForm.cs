using System;
using System.Drawing;
using System.Windows.Forms;
using PCCheckup.Core;

namespace PCCheckup.App
{
    /// <summary>One question per screen, with large choices and an easy way out.</summary>
    public sealed class SurveyForm : Form
    {
        // Colors come from the current look (light or dark), so a change applies to the next page drawn.
        private static Color Ink { get { return Theme.Current.Ink; } }
        private static Color Muted { get { return Theme.Current.Muted; } }
        private static Color Accent { get { return Theme.Current.Accent; } }

        private readonly bool _willSend;
        private readonly string[] _answers = new string[Survey.Questions.Length];
        private readonly FlowLayoutPanel _content;
        private readonly Panel _footer;
        private readonly FlowLayoutPanel _buttons;
        private readonly float _scale;
        private Button _next;
        private int _index;

        /// <summary>The finished survey. Closing the window any other way counts as skipping.</summary>
        public SurveyRecord Result { get; private set; }

        public SurveyForm(bool willSend)
        {
            _willSend = willSend;
            Text = "PC Checkup";
            Icon = Icons.App;
            Font = new Font("Segoe UI", 13f);
            using (var g = CreateGraphics()) _scale = g.DpiX / 96f;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(S(760), S(660));
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            FollowTheme();

            _footer = new Panel { Dock = DockStyle.Bottom, Height = S(96), Padding = new Padding(S(24), S(16), S(24), S(16)) };
            _buttons = new FlowLayoutPanel { Dock = DockStyle.Right, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            _footer.Controls.Add(_buttons);

            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            _content = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(S(32), S(24)) };
            scroll.Controls.Add(_content);
            Theme.StyleScrolling(scroll, _palette);

            Controls.Add(_footer);
            Controls.Add(scroll);
            scroll.BringToFront();

            ShowQuestion();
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

        // Exposed for the tests, which walk through the survey the way a person would.
        internal int QuestionIndex { get { return _index; } }
        internal bool CanContinue { get { return _next != null && _next.Enabled; } }
        internal string NextButtonText { get { return _next.Text; } }
        internal string CurrentAnswer { get { return _answers[_index]; } }

        internal void Choose(string code)
        {
            foreach (Control c in _content.Controls)
            {
                var radio = c as RadioButton;
                if (radio != null && (string)radio.Tag == code) radio.Checked = true;
            }
        }

        internal void PressNext() { _next.PerformClick(); }

        private bool WillSendThese { get { return _willSend && Survey.MaySendAge(_answers[0]); } }

        private void ShowQuestion()
        {
            _content.SuspendLayout();
            // Go backward, because disposing a control removes it from the collection.
            for (int i = _content.Controls.Count - 1; i >= 0; i--) _content.Controls[i].Dispose();
            for (int i = _buttons.Controls.Count - 1; i >= 0; i--) _buttons.Controls[i].Dispose();
            for (int i = _footer.Controls.Count - 1; i >= 0; i--)
                if (_footer.Controls[i] != _buttons) _footer.Controls[i].Dispose();

            var question = Survey.Questions[_index];
            if (_index == 0)
            {
                AddLabel("Would you help us with 3 quick questions?", 19f, FontStyle.Bold, Ink, 0);
                AddLabel("This is optional, and PC Checkup works the same either way. We don't ask for your name or email. "
                    + (_willSend
                        ? "If you finish, we'll send your answers so we can learn who uses PC Checkup. If you're under 18, they stay on this computer."
                        : "Your answers stay on this computer."), 13f, FontStyle.Regular, Ink, 8);
            }
            AddLabel("Question " + (_index + 1) + " of " + Survey.Questions.Length, 11f, FontStyle.Regular, Muted, _index == 0 ? 18 : 0);
            AddLabel(question.Text, _index == 0 ? 15f : 19f, FontStyle.Bold, Ink, 4);

            foreach (var choice in question.Choices)
            {
                var radio = new RadioButton
                {
                    Text = choice.Text,
                    Tag = choice.Code,
                    AutoSize = true,
                    MaximumSize = new Size(TextWidth, 0),
                    Font = new Font("Segoe UI", 14f),
                    Margin = new Padding(S(4), S(_index == 0 ? 3 : 8), 0, 0),
                    UseMnemonic = false,
                    Checked = choice.Code == _answers[_index]
                };
                radio.CheckedChanged += delegate
                {
                    if (!radio.Checked) return;
                    _answers[_index] = (string)radio.Tag;
                    _next.Enabled = true;
                };
                if (!SystemInformation.HighContrast) radio.ForeColor = Ink;
                _content.Controls.Add(radio);
            }

            bool last = _index == Survey.Questions.Length - 1;
            if (last && _willSend && !WillSendThese) AddLabel("Your answers will stay on this computer.", 13f, FontStyle.Regular, Ink, 18);
            _next = AddButton(last ? (WillSendThese ? "Send my answers" : "Finish") : "Next", true, delegate { OnNext(); });
            _next.Enabled = _answers[_index] != null;
            AcceptButton = _next;
            if (_index > 0)
                AddButton("Back", false, delegate { _index--; ShowQuestion(); });

            var skip = new LinkLabel { Text = "Skip the survey", AutoSize = true, Dock = DockStyle.Left, TextAlign = ContentAlignment.MiddleLeft };
            Theme.StyleLink(skip, Theme.Current);
            skip.LinkClicked += delegate { Close(); };
            _footer.Controls.Add(skip);
            _content.ResumeLayout();
            // Start away from the choices, because Windows can select a choice as soon as it gets focus.
            ActiveControl = skip;
        }

        private void OnNext()
        {
            if (_answers[_index] == null) return;
            if (_index < Survey.Questions.Length - 1)
            {
                _index++;
                ShowQuestion();
                return;
            }
            Result = new SurveyRecord
            {
                Status = SurveyRecord.Answered,
                Age = _answers[0],
                Experience = _answers[1],
                Use = _answers[2],
                WhenUtc = DateTime.UtcNow,
                AgreedToSend = WillSendThese
            };
            Close();
        }

        private void AddLabel(string text, float size, FontStyle style, Color color, int top)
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
        }

        private Button AddButton(string text, bool primary, EventHandler onClick)
        {
            var button = new Button
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(S(130), S(60)),
                Font = new Font("Segoe UI", 14f, primary ? FontStyle.Bold : FontStyle.Regular),
                Margin = new Padding(S(12), 0, 0, 0),
                Padding = new Padding(S(12), 0, S(12), 0),
                UseMnemonic = false
            };
            Theme.StyleButton(button, primary, Theme.Current);
            if (primary) button.EnabledChanged += delegate { Theme.StyleButton(button, true, Theme.Current); };
            button.Click += onClick;
            _buttons.Controls.Add(button);
            return button;
        }
    }
}
