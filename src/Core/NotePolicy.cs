using System;

namespace PCCheckup.Core
{
    public enum ErrorNoteMode { All, SkipHarmless, Off }

    /// <summary>
    /// How often people hear from the app. The defaults are exactly the personal version's behavior.
    /// In the enterprise version an IT admin can change them (see src/Enterprise).
    /// </summary>
    public sealed partial class NotePolicy
    {
        public ErrorNoteMode ErrorNotes = ErrorNoteMode.All;
        public int MaxErrorNotesPerCheck = NoteEngine.MaxPerCheck;
        /// <summary>At least this long between notifications about errors. Zero means no wait.</summary>
        public TimeSpan ErrorNoteGap = TimeSpan.Zero;
        public TimeSpan RemindImportant = TimeSpan.FromDays(1);
        public TimeSpan RemindNotice = TimeSpan.FromDays(7);
        /// <summary>Offer new versions of PC Checkup itself.</summary>
        public bool AppUpdates = true;
        public bool UpdateReminders = true;
        public TimeSpan UpdateRemindEvery = UpdatePolicy.RemindEvery;
        public bool RestartReminders = true;
        public TimeSpan RestartAfter = UptimeAdvisor.Threshold;
        public TimeSpan RestartRemindEvery = UptimeAdvisor.RemindEvery;
        /// <summary>Local hours when notifications go quietly to the notification center instead of popping up.</summary>
        public int? QuietStartHour;
        public int? QuietEndHour;
        public TimeSpan MessageCheckEvery = TimeSpan.FromMinutes(15);
        public TimeSpan ReportEvery = TimeSpan.FromMinutes(60);

        public static NotePolicy Default { get { return new NotePolicy(); } }

        public bool Allows(NoteText text)
        {
            switch (ErrorNotes)
            {
                case ErrorNoteMode.Off: return false;
                case ErrorNoteMode.SkipHarmless: return !text.CenterOnly;
                default: return true;
            }
        }

        public bool IsQuietTime(DateTime local)
        {
            if (QuietStartHour == null || QuietEndHour == null) return false;
            int start = QuietStartHour.Value, end = QuietEndHour.Value, h = local.Hour;
            return start < end ? h >= start && h < end : h >= start || h < end; // e.g. 22 to 7 spans midnight.
        }
    }
}
