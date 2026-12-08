using System.Drawing;
using System.Drawing.Drawing2D;

namespace PCCheckup.App
{
    /// <summary>
    /// One brand color everywhere: the window, taskbar, tray, and notifications. Tray states also
    /// differ by shape, so they work for color-blind users. Nothing here is ever red.
    /// </summary>
    public static class Icons
    {
        private enum Glyph { Check, Exclamation, Question, Info }

        /// <summary>Must match the color used for the program's icon in build.ps1.</summary>
        public static readonly Color Brand = Color.FromArgb(0, 84, 166);
        private static readonly Color Amber = Color.FromArgb(176, 122, 0);
        private static readonly Color Gray = Color.FromArgb(100, 100, 100);

        public static readonly Icon App = ToIcon(Brand, Glyph.Check);
        public static readonly Icon Good = App;
        public static readonly Icon Notice = ToIcon(Brand, Glyph.Exclamation);
        public static readonly Icon Attention = ToIcon(Amber, Glyph.Exclamation);
        public static readonly Icon Unknown = ToIcon(Gray, Glyph.Question);

        public static Bitmap RenderApp(int size) { return Render(Brand, Glyph.Check, size); }
        public static Bitmap RenderNote(int size) { return Render(Brand, Glyph.Info, size); }

        private static Icon ToIcon(Color color, Glyph glyph)
        {
            using (var bmp = Render(color, glyph, 32))
                // Lives for the whole app, so the icon handle is intentionally never released.
                return Icon.FromHandle(bmp.GetHicon());
        }

        private static Bitmap Render(Color color, Glyph glyph, int size)
        {
            var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (var fill = new SolidBrush(color)) g.FillEllipse(fill, 1, 1, size - 2, size - 2);
                if (glyph == Glyph.Check)
                {
                    using (var pen = new Pen(Color.White, size / 8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        g.DrawLines(pen, new[] {
                            new PointF(size * .28f, size * .52f),
                            new PointF(size * .44f, size * .68f),
                            new PointF(size * .72f, size * .34f) });
                }
                else
                {
                    string text = glyph == Glyph.Exclamation ? "!" : glyph == Glyph.Info ? "i" : "?";
                    using (var font = new Font("Segoe UI", size * .52f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(text, font, Brushes.White, new RectangleF(0, 0, size, size), format);
                }
            }
            return bmp;
        }
    }
}
