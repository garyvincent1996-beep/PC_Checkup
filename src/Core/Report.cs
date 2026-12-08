using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PCCheckup.Core
{
    /// <summary>A text report the user can choose to save and share. Nothing is ever sent automatically.</summary>
    public static class Report
    {
        public static string Build(IList<Issue> issues, IList<EventSample> otherCritical, IList<NoteRecord> notes, DateTime nowUtc)
        {
            var b = new StringBuilder();
            b.AppendLine("PC Checkup report");
            b.AppendLine("Created: " + nowUtc.ToLocalTime().ToString("f"));
            b.AppendLine("Windows: " + Environment.OSVersion.VersionString);
            b.AppendLine();
            b.AppendLine("PROBLEMS FOUND: " + issues.Count);
            foreach (var i in issues) b.Append(Describe(i));
            if (otherCritical != null && otherCritical.Count > 0)
            {
                b.AppendLine();
                b.AppendLine("OTHER CRITICAL EVENTS (not shown to the user)");
                foreach (var e in otherCritical) AppendSample(b, e);
            }
            if (notes != null && notes.Count > 0)
            {
                b.AppendLine();
                b.AppendLine("RECENT NOTES SHOWN TO THE USER");
                foreach (var n in notes)
                    b.AppendLine("  - " + n.WhenUtc.ToLocalTime().ToString("g") + "  " + n.Title);
            }
            return b.ToString();
        }

        public static string Describe(Issue i)
        {
            var b = new StringBuilder();
            b.AppendLine();
            b.AppendLine(i.Title);
            b.AppendLine("  Rule: " + i.Key);
            b.AppendLine("  Times seen: " + i.Count);
            b.AppendLine("  First seen: " + i.FirstUtc.ToLocalTime().ToString("g"));
            b.AppendLine("  Last seen: " + i.LastUtc.ToLocalTime().ToString("g"));
            b.AppendLine("  Earlier fix attempts: " + i.PriorFixAttempts);
            foreach (var e in i.Samples) AppendSample(b, e);
            return b.ToString();
        }

        private static void AppendSample(StringBuilder b, EventSample e)
        {
            b.AppendLine("  - " + e.TimeUtc.ToLocalTime().ToString("g") + "  " + e.Log + " / " + e.Provider + " / Event " + e.Id);
            if (string.IsNullOrEmpty(e.Message)) return;
            var text = e.Message.Replace("\r", " ").Replace("\n", " ").Trim();
            b.AppendLine("    " + (text.Length > 400 ? text.Substring(0, 400) + "..." : text));
        }

        public static string SaveToDesktop(string content, DateTime nowUtc)
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var path = Path.Combine(desktop, "PC Checkup report " + nowUtc.ToLocalTime().ToString("yyyy-MM-dd HH-mm") + ".txt");
            File.WriteAllText(path, content, Encoding.UTF8);
            return path;
        }
    }
}
