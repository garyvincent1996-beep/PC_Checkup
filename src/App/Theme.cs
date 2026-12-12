using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using PCCheckup.Core;

namespace PCCheckup.App
{
    public enum ThemeChoice { System, Light, Dark }

    /// <summary>The colors for one look. Every palette has the same roles, so one can be swapped for another.</summary>
    public sealed class Palette
    {
        public string Name;
        public bool IsDark;
        public Color Background;
        /// <summary>Text boxes and secondary buttons.</summary>
        public Color Field;
        public Color FieldBorder;
        public Color Ink;
        public Color Muted;
        /// <summary>Links and the main button.</summary>
        public Color Accent;
        /// <summary>Text on the main button.</summary>
        public Color AccentText;
        public Color Good;
        public Color Warn;
        public Color Disabled;
        public Color DisabledText;

        public Color[] Roles
        {
            get { return new[] { Background, Field, FieldBorder, Ink, Muted, Accent, AccentText, Good, Warn, Disabled, DisabledText }; }
        }

        /// <summary>
        /// Only the colors text uses. Text is matched against these alone, because one look's text
        /// color can equal the other look's background (dark gray is both).
        /// </summary>
        public Color[] TextRoles
        {
            get { return new[] { Ink, Muted, Accent, Good, Warn, DisabledText }; }
        }
    }

    /// <summary>
    /// Light and dark looks. "Match Windows" follows the Windows app mode setting. High contrast
    /// always wins: then the app uses the system's own colors and none of these.
    /// </summary>
    public static class Theme
    {
        public static readonly Palette Light = new Palette
        {
            Name = "light",
            Background = Color.White,
            Field = SystemColors.Window,
            FieldBorder = Color.FromArgb(160, 160, 160),
            Ink = Color.FromArgb(32, 32, 32),
            Muted = Color.FromArgb(80, 80, 80),
            Accent = Color.FromArgb(0, 84, 166),
            AccentText = Color.White,
            Good = Color.FromArgb(16, 110, 60),
            Warn = Color.FromArgb(160, 70, 0),
            Disabled = Color.FromArgb(225, 225, 225),
            DisabledText = Color.FromArgb(90, 90, 90)
        };

        public static readonly Palette Dark = new Palette
        {
            Name = "dark",
            IsDark = true,
            Background = Color.FromArgb(32, 32, 32),
            Field = Color.FromArgb(48, 48, 48),
            FieldBorder = Color.FromArgb(100, 100, 100),
            Ink = Color.FromArgb(240, 240, 240),
            Muted = Color.FromArgb(190, 190, 190),
            Accent = Color.FromArgb(96, 165, 250),
            AccentText = Color.FromArgb(16, 16, 16),
            Good = Color.FromArgb(108, 203, 138),
            Warn = Color.FromArgb(255, 170, 90),
            Disabled = Color.FromArgb(60, 60, 60),
            DisabledText = Color.FromArgb(170, 170, 170)
        };

        private static ThemeChoice _choice = ThemeChoice.System;

        /// <summary>Raised on the UI thread when the look changes, from the menu or from Windows.</summary>
        public static event EventHandler Changed;

        public static ThemeChoice Choice
        {
            get { return _choice; }
            set
            {
                if (_choice == value) return;
                var before = Current;
                _choice = value;
                if (Current != before && Changed != null) Changed(null, EventArgs.Empty);
            }
        }

        private static bool? _windowsDark;

        /// <summary>The look to use now. Windows' setting is read once, then kept up to date by <see cref="WatchWindows"/>.</summary>
        public static Palette Current
        {
            get
            {
                if (_windowsDark == null) _windowsDark = WindowsUsesDark();
                return Resolve(_choice, _windowsDark.Value);
            }
        }

        public static Palette Resolve(ThemeChoice choice, bool windowsDark)
        {
            if (choice == ThemeChoice.Dark) return Dark;
            if (choice == ThemeChoice.Light) return Light;
            return windowsDark ? Dark : Light;
        }

        public static ThemeChoice Parse(string saved)
        {
            switch ((saved ?? "").Trim().ToLowerInvariant())
            {
                case "light": return ThemeChoice.Light;
                case "dark": return ThemeChoice.Dark;
                default: return ThemeChoice.System;
            }
        }

        public static string ToSaved(ThemeChoice choice)
        {
            return choice == ThemeChoice.System ? null : choice.ToString().ToLowerInvariant();
        }

        /// <summary>Uses the saved choice without changing anything, for windows shown outside the tray app.</summary>
        public static void LoadSaved()
        {
            try
            {
                var path = System.IO.Path.Combine(Paths.DataDir, "state.json");
                if (System.IO.File.Exists(path)) _choice = Parse(new StateStore(path).State.Theme);
            }
            catch (Exception) { /* The default look is fine. */ }
        }

        public static bool WindowsUsesDark()
        {
            try
            {
                var value = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
                return value is int && (int)value == 0;
            }
            catch (Exception) { return false; }
        }

        private static bool _watching;

        /// <summary>Follows Windows when someone switches between light and dark there.</summary>
        public static void WatchWindows()
        {
            if (_watching) return;
            _watching = true;
            _windowsDark = WindowsUsesDark();
            SystemEvents.UserPreferenceChanged += (s, e) =>
            {
                if (e.Category != UserPreferenceCategory.General) return;
                bool dark = WindowsUsesDark();
                if (dark == _windowsDark) return;
                var before = Current;
                _windowsDark = dark;
                if (Current != before && Changed != null) Changed(null, EventArgs.Empty);
            };
        }

        // ----- Applying a look -----

        public static void StyleButton(Button button, bool primary, Palette p)
        {
            button.Tag = primary ? "primary" : "secondary";
            if (SystemInformation.HighContrast) return;
            if (primary)
            {
                button.BackColor = button.Enabled ? p.Accent : p.Disabled;
                button.ForeColor = button.Enabled ? p.AccentText : p.DisabledText;
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderSize = 0;
            }
            else if (p.IsDark)
            {
                button.BackColor = p.Field;
                button.ForeColor = p.Ink;
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderSize = 1;
                button.FlatAppearance.BorderColor = p.FieldBorder;
            }
            else
            {
                // The light look keeps the standard Windows button.
                button.UseVisualStyleBackColor = true;
                button.ForeColor = SystemColors.ControlText;
                button.FlatStyle = FlatStyle.Standard;
            }
        }

        public static void StyleLink(LinkLabel link, Palette p)
        {
            if (SystemInformation.HighContrast) return;
            link.LinkColor = link.ActiveLinkColor = link.VisitedLinkColor = p.Accent;
        }

        /// <summary>Background, title bar, and scrollbars for a window. Call once its handle exists, and again on a change.</summary>
        public static void StyleWindow(Form form, Palette p)
        {
            if (SystemInformation.HighContrast) return;
            form.BackColor = p.Background;
            if (form.IsHandleCreated) SetDarkFrame(form.Handle, p.IsDark);
            else form.HandleCreated += delegate { SetDarkFrame(form.Handle, Current.IsDark); };
        }

        /// <summary>Moves every control from one look to the other, keeping each color's role.</summary>
        public static void Recolor(Control root, Palette from, Palette to)
        {
            if (SystemInformation.HighContrast) return;
            var form = root as Form;
            if (form != null) StyleWindow(form, to);
            RecolorTree(root, from, to);
            root.Invalidate(true);
        }

        private static void RecolorTree(Control c, Palette from, Palette to)
        {
            var button = c as Button;
            var link = c as LinkLabel;
            if (button != null) StyleButton(button, (string)button.Tag == "primary", to);
            else if (link != null) StyleLink(link, to);
            else if (c is TextBox) { c.BackColor = to.Field; c.ForeColor = to.Ink; }
            else if (!(c is Form)) c.ForeColor = Swap(c.ForeColor, from, to);
            // Panels and labels inherit the window's background, so they follow it on their own.
            if (c.IsHandleCreated && (c is ScrollableControl || c is TextBoxBase)) SetDarkScrollbars(c.Handle, to.IsDark);
            foreach (Control child in c.Controls) RecolorTree(child, from, to);
        }

        private static Color Swap(Color color, Palette from, Palette to)
        {
            var a = from.TextRoles;
            var b = to.TextRoles;
            for (int i = 0; i < a.Length; i++) if (a[i].ToArgb() == color.ToArgb()) return b[i];
            return color;
        }

        /// <summary>Dark scrollbars for a scrolling area. They follow its handle, so apply once it's created.</summary>
        public static void StyleScrolling(Control c, Palette p)
        {
            if (SystemInformation.HighContrast) return;
            if (c.IsHandleCreated) SetDarkScrollbars(c.Handle, p.IsDark);
            else c.HandleCreated += delegate { SetDarkScrollbars(c.Handle, Current.IsDark); };
        }

        public static void StyleMenu(ToolStrip menu, Palette p)
        {
            if (SystemInformation.HighContrast) return;
            menu.Renderer = p.IsDark ? new ToolStripProfessionalRenderer(new DarkMenuColors()) : new ToolStripProfessionalRenderer();
            menu.BackColor = p.IsDark ? DarkMenuColors.Back : SystemColors.Menu;
            foreach (ToolStripItem item in menu.Items) StyleMenuItem(item, p);
        }

        private static void StyleMenuItem(ToolStripItem item, Palette p)
        {
            item.ForeColor = p.IsDark ? p.Ink : SystemColors.MenuText;
            var drop = item as ToolStripMenuItem;
            if (drop == null) return;
            if (drop.HasDropDownItems)
            {
                drop.DropDown.BackColor = p.IsDark ? DarkMenuColors.Back : SystemColors.Menu;
                foreach (ToolStripItem child in drop.DropDownItems) StyleMenuItem(child, p);
            }
        }

        private sealed class DarkMenuColors : ProfessionalColorTable
        {
            public static readonly Color Back = Color.FromArgb(43, 43, 43);
            private static readonly Color Hover = Color.FromArgb(65, 65, 65);
            private static readonly Color Line = Color.FromArgb(80, 80, 80);
            public override Color ToolStripDropDownBackground { get { return Back; } }
            public override Color ImageMarginGradientBegin { get { return Back; } }
            public override Color ImageMarginGradientMiddle { get { return Back; } }
            public override Color ImageMarginGradientEnd { get { return Back; } }
            public override Color MenuBorder { get { return Line; } }
            public override Color MenuItemBorder { get { return Hover; } }
            public override Color MenuItemSelected { get { return Hover; } }
            public override Color MenuItemSelectedGradientBegin { get { return Hover; } }
            public override Color MenuItemSelectedGradientEnd { get { return Hover; } }
            public override Color SeparatorDark { get { return Line; } }
            public override Color SeparatorLight { get { return Back; } }
            public override Color CheckBackground { get { return Hover; } }
            public override Color CheckSelectedBackground { get { return Hover; } }
            public override Color CheckPressedBackground { get { return Hover; } }
        }

        // ----- Windows calls. Each one simply does nothing on versions that lack it. -----

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        private const int DarkModeAttribute = 20;        // Windows 10 20H1 and later
        private const int DarkModeAttributeOld = 19;     // Earlier Windows 10
        private const uint FrameChanged = 0x0020 | 0x0001 | 0x0002 | 0x0004 | 0x0010; // FRAMECHANGED, NOSIZE, NOMOVE, NOZORDER, NOACTIVATE

        private static void SetDarkFrame(IntPtr hwnd, bool dark)
        {
            try
            {
                int on = dark ? 1 : 0;
                if (DwmSetWindowAttribute(hwnd, DarkModeAttribute, ref on, 4) != 0)
                    DwmSetWindowAttribute(hwnd, DarkModeAttributeOld, ref on, 4);
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, FrameChanged); // Redraw the title bar now.
            }
            catch (Exception) { /* An older Windows keeps a light title bar. */ }
        }

        private static void SetDarkScrollbars(IntPtr hwnd, bool dark)
        {
            try { SetWindowTheme(hwnd, dark ? "DarkMode_Explorer" : "Explorer", null); }
            catch (Exception) { /* Light scrollbars are fine. */ }
        }

        /// <summary>WCAG contrast ratio, used by the tests to keep every palette readable.</summary>
        public static double Contrast(Color a, Color b)
        {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        private static double Luminance(Color c)
        {
            Func<int, double> ch = v =>
            {
                double s = v / 255.0;
                return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            };
            return 0.2126 * ch(c.R) + 0.7152 * ch(c.G) + 0.0722 * ch(c.B);
        }
    }
}
