using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace PCCheckup.Core
{
    /// <summary>All events of one error type found in a log.</summary>
    public sealed class ErrorGroup
    {
        public string Log;
        public string Provider;
        public int Id;
        public string Subject = "";
        public int Count;
        public DateTime LastUtc;
        public EventSample Sample;

        public string Key
        {
            get { return (Log + "|" + Provider + "|" + Id + "|" + Subject).ToLowerInvariant(); }
        }
    }

    public sealed class NoteText
    {
        public string Title;
        public string Meaning;
        public string Advice;
        /// <summary>Common and usually harmless, so its notification plays no sound.</summary>
        public bool Routine;
        /// <summary>We don't recognize the source, so we can't say whether it's harmless.</summary>
        public bool Unrecognized;
        /// <summary>Recognized as harmless: it goes to the notification center without popping up.</summary>
        public bool CenterOnly { get { return Routine && !Unrecognized; } }
    }

    public sealed class Note
    {
        public ErrorGroup Group;
        public NoteText Text;
        public string Key { get { return ErrorExplainer.NotifyKey(Group); } }
    }

    [DataContract]
    public sealed class NoteRecord
    {
        [DataMember] public string Title;
        [DataMember] public string Meaning;
        [DataMember] public string Advice;
        [DataMember] public DateTime WhenUtc;
        /// <summary>A message the person's IT team sent, rather than one about an error.</summary>
        [DataMember] public bool FromIt;
    }

    [DataContract]
    public sealed class NotifiedType
    {
        [DataMember] public string Key;
        [DataMember] public DateTime LastUtc;
    }

    /// <summary>
    /// Plain-English explanations for errors from any log. The wording stays calm and honest:
    /// where we can't know the cause, it says so instead of guessing.
    /// </summary>
    public static class ErrorExplainer
    {
        private sealed class Entry
        {
            public string[] Providers;
            public string Title, Meaning, Advice;
            public bool Routine;
        }

        private const string NoActionNeeded = "If your computer is working normally, you don't need to do anything.";

        private static readonly Entry[] Catalog =
        {
            new Entry { Providers = new[] { "Application Error", "Windows Error Reporting" }, Routine = true,
                Title = "{subject} closed unexpectedly",
                Meaning = "A program stopped working and Windows closed it.",
                Advice = "Open it again. If it keeps happening, check for an update to that program." },
            new Entry { Providers = new[] { "Application Hang" }, Routine = true,
                Title = "{subject} stopped responding",
                Meaning = "A program froze for a while and had to be closed.",
                Advice = "Open it again. If it keeps happening, restarting your computer may help." },
            new Entry { Providers = new[] { ".NET Runtime" }, Routine = true,
                Title = "A program ran into a problem",
                Meaning = "A program recorded a problem while it was running.",
                Advice = NoActionNeeded },
            new Entry { Providers = new[] { "Service Control Manager" }, Routine = true,
                Title = "A background task had trouble",
                Meaning = "\"{subject}\", which runs behind the scenes, had trouble starting or stopped. Windows often recovers from this.",
                Advice = NoActionNeeded },
            new Entry { Providers = new[] { "Microsoft-Windows-DistributedCOM", "DCOM" }, Routine = true,
                Title = "A Windows component was slow to respond",
                Meaning = "One part of Windows didn't answer another part in time. This is common and usually harmless.",
                Advice = NoActionNeeded },
            new Entry { Providers = new[] { "Microsoft-Windows-HAL" }, Routine = true,
                Title = "Your computer logged a hardware message",
                Meaning = "Windows noted something about how it talks to your computer's hardware. This is often harmless.",
                Advice = NoActionNeeded },
            new Entry { Providers = new[] { "Application Popup" }, Routine = true,
                Title = "Windows noted a problem with a program",
                Meaning = "A program or device driver had trouble, and Windows recorded a message about it.",
                Advice = NoActionNeeded },
            new Entry { Providers = new[] { "Microsoft-Windows-WindowsUpdateClient" },
                Title = "An update didn't install",
                Meaning = "Windows tried to install an update and it didn't finish. It will usually try again by itself.",
                Advice = "Restarting your computer often helps. We'll let you know if it keeps happening." },
            new Entry { Providers = new[] { "disk", "Ntfs", "Microsoft-Windows-Ntfs", "volmgr", "storahci", "stornvme", "iaStorAC", "iaStorA" },
                Title = "Your storage drive reported a problem",
                Meaning = "The drive that holds your files recorded a problem reading or saving something.",
                Advice = "It's a good idea to make sure your important files are backed up." },
            new Entry { Providers = new[] { "Microsoft-Windows-Kernel-Power", "Microsoft-Windows-WER-SystemErrorReporting", "EventLog" },
                Title = "Your computer didn't shut down normally",
                Meaning = "Your computer restarted or lost power without shutting down the usual way. A power cut or holding the power button can cause this.",
                Advice = "If you know why it happened, you can ignore this. We'll let you know if it keeps happening." },
            new Entry { Providers = new[] { "Microsoft-Windows-WHEA-Logger" },
                Title = "Your computer reported a hardware problem",
                Meaning = "A physical part of your computer recorded a problem.",
                Advice = "It's a good idea to make sure your important files are backed up. We'll let you know if it happens again." },
            new Entry { Providers = new[] { "Display", "nvlddmkm", "amdkmdag", "amdwddmg", "igfx", "igfxn" },
                Title = "Your screen software had a hiccup",
                Meaning = "The software that runs your display had a problem. Your screen may have flickered for a moment.",
                Advice = "If your screen looks normal, you don't need to do anything." },
            new Entry { Providers = new[] { "Microsoft-Windows-BitLocker-Driver", "Microsoft-Windows-BitLocker-API", "BitLocker-Driver" },
                Title = "Drive encryption recorded a problem",
                Meaning = "The Windows feature that can protect the files on your drive recorded a problem.",
                Advice = "If your computer starts normally and your files open, you don't need to do anything right now." },
            new Entry { Providers = new[] { "Microsoft-Windows-Windows Firewall With Advanced Security", "Microsoft-Windows-Windows Defender", "Microsoft-Windows-Security-Center" },
                Title = "Windows security software recorded a problem",
                Meaning = "A part of the protection built into Windows recorded a problem.",
                Advice = "Open Windows Security and check that it shows green check marks." },
            new Entry { Providers = new[] { "Microsoft-Windows-NDIS", "Tcpip", "Microsoft-Windows-DNS-Client", "Dhcp-Client", "Microsoft-Windows-Dhcp-Client", "Microsoft-Windows-WLAN-AutoConfig", "Netwtw10", "Netwtw14", "e1iexpress" }, Routine = true,
                Title = "Your network connection had a hiccup",
                Meaning = "Your computer recorded a brief problem with its internet or network connection.",
                Advice = "If the internet is working, you don't need to do anything. If not, try restarting your router." },
            new Entry { Providers = new[] { "Microsoft-Windows-Kernel-PnP", "Microsoft-Windows-DriverFrameworks-UserMode", "Microsoft-Windows-UserPnp" }, Routine = true,
                Title = "A device had trouble connecting",
                Meaning = "Something connected to your computer, or built into it, had trouble starting.",
                Advice = "If your devices are working, you don't need to do anything." },
            new Entry { Providers = new[] { "Microsoft-Windows-Servicing", "Microsoft-Windows-CBS", "MsiInstaller", "Microsoft-Windows-WUSA" },
                Title = "An installation didn't finish",
                Meaning = "Windows or a program tried to install something and recorded a problem.",
                Advice = "Restarting your computer often helps. It will usually try again by itself." }
        };

        /// <summary>The part of an error type that identifies what it's about, such as the program name.</summary>
        public static string SubjectFor(EventSample e)
        {
            var provider = e.Provider ?? "";
            if (provider.Equals("Microsoft-Windows-WindowsUpdateClient", StringComparison.OrdinalIgnoreCase))
                return Rules.IsStoreAppUpdate(e) ? "store-app" : "";
            bool named = provider.Equals("Application Error", StringComparison.OrdinalIgnoreCase)
                || provider.Equals("Application Hang", StringComparison.OrdinalIgnoreCase);
            return named && e.Properties.Length > 0 && e.Properties[0] != null ? e.Properties[0] : "";
        }

        /// <summary>
        /// Which errors share one notification. Related errors look the same to the person reading,
        /// so they count as one. Each separate program still gets its own.
        /// </summary>
        public static string NotifyKey(ErrorGroup group)
        {
            if (group.Subject == "store-app") return "family|store-app";
            var entry = FindEntry(group.Provider);
            if (entry != null) return ("family|" + entry.Providers[0] + "|" + group.Subject).ToLowerInvariant();
            return group.Key;
        }

        private static Entry FindEntry(string provider)
        {
            foreach (var entry in Catalog)
                foreach (var p in entry.Providers)
                    if (p.Equals(provider, StringComparison.OrdinalIgnoreCase)) return entry;
            return null;
        }

        /// <summary>Most service events start with the name, but timeout events start with a number of milliseconds.</summary>
        private static string ServiceNameOf(EventSample e)
        {
            if (e == null) return null;
            int index = e.Id == 7009 || e.Id == 7011 ? 1 : 0;
            return e.Properties.Length > index ? e.Properties[index] : null;
        }

        public static NoteText Explain(ErrorGroup group)
        {
            if (group.Subject == "store-app")
                return new NoteText
                {
                    Routine = true,
                    Title = "An app couldn't update",
                    Meaning = "A Microsoft Store app didn't update. This often happens when the app is open, and it will try again later.",
                    Advice = NoActionNeeded
                };

            var found = FindEntry(group.Provider);
            if (found != null)
            {
                bool isService = string.Equals(group.Provider, "Service Control Manager", StringComparison.OrdinalIgnoreCase);
                var subject = isService ? ServiceNameOf(group.Sample) : group.Subject;
                if (string.IsNullOrEmpty(subject)) subject = isService ? "A background service" : "A program";
                return new NoteText
                {
                    Routine = found.Routine,
                    Title = Clip(found.Title.Replace("{subject}", subject), 60),
                    Meaning = found.Meaning.Replace("{subject}", subject),
                    Advice = found.Advice
                };
            }

            return new NoteText
            {
                Routine = true,
                Unrecognized = true,
                Title = FallbackTitle(group.Log),
                Meaning = "It came from \"" + group.Provider + "\". We don't have a specific explanation for this one.",
                Advice = NoActionNeeded + " If something seems wrong, the report in PC Checkup can help anyone assisting you."
            };
        }

        private static string FallbackTitle(string log)
        {
            switch ((log ?? "").ToLowerInvariant())
            {
                case "application": return "A program recorded a problem";
                case "security": return "Windows security recorded a problem";
                case "setup": return "An installation recorded a problem";
                default: return "Windows recorded a problem";
            }
        }

        private static string Clip(string text, int max)
        {
            return text.Length <= max ? text : text.Substring(0, max - 3) + "...";
        }
    }

    /// <summary>
    /// Decides which errors to mention. Every new occurrence gets a notification. Each check sends
    /// a few at a time so a burst stays readable, and related errors share one notification.
    /// </summary>
    public static class NoteEngine
    {
        public const int MaxPerCheck = 3;
        public const int MaxRecent = 30;

        public static List<Note> Pick(IEnumerable<ErrorGroup> groups, IList<Issue> issues, AppState state)
        {
            bool more;
            return Pick(groups, issues, state, out more);
        }

        /// <summary>When <paramref name="more"/> is true, others are waiting for the next check.</summary>
        public static List<Note> Pick(IEnumerable<ErrorGroup> groups, IList<Issue> issues, AppState state, out bool more)
        {
            return Pick(groups, issues, state, NotePolicy.Default, DateTime.MinValue, out more);
        }

        /// <summary>
        /// Applies the organization's settings too. Errors the settings leave out are remembered as
        /// already told, so turning them back on later doesn't bring up old errors. While the
        /// pacing gap hasn't passed, nothing is picked and the errors wait for a later check.
        /// </summary>
        public static List<Note> Pick(IEnumerable<ErrorGroup> groups, IList<Issue> issues, AppState state, NotePolicy policy, DateTime nowUtc, out bool more)
        {
            more = false;
            var picks = Candidates(groups, issues, state);
            foreach (var left in picks.Where(n => !policy.Allows(n.Text)).ToList())
            {
                MarkTold(state, left);
                picks.Remove(left);
            }
            if (picks.Count == 0) return picks;
            if (policy.ErrorNoteGap > TimeSpan.Zero && state.LastErrorNoteUtc != null && nowUtc - state.LastErrorNoteUtc.Value < policy.ErrorNoteGap)
                return new List<Note>();

            more = picks.Count > policy.MaxErrorNotesPerCheck;
            return picks
                .OrderBy(n => n.Text.Routine)
                .ThenBy(n => n.Text.CenterOnly)
                .ThenByDescending(n => n.Group.LastUtc)
                .Take(policy.MaxErrorNotesPerCheck)
                .ToList();
        }

        private static List<Note> Candidates(IEnumerable<ErrorGroup> groups, IList<Issue> issues, AppState state)
        {
            if (state.NotesBaselineUtc == null) return new List<Note>();

            var picks = new List<Note>();
            var seen = new HashSet<string>();
            foreach (var group in groups.OrderByDescending(g => g.LastUtc))
            {
                if (group.LastUtc <= state.NotesBaselineUtc.Value) continue;
                if (CoveredByKnownProblem(group, issues, state)) continue;

                var note = new Note { Group = group, Text = ErrorExplainer.Explain(group) };
                if (!seen.Add(note.Key)) continue; // A related error was already picked in this check.

                var previous = state.Notified.FirstOrDefault(n => n.Key == note.Key);
                if (previous != null && group.LastUtc <= previous.LastUtc) continue; // Already told about this one.
                picks.Add(note);
            }
            return picks;
        }

        /// <summary>Remembers the event's own time, so the very next occurrence counts as new.</summary>
        public static void Record(AppState state, Note note, DateTime nowUtc)
        {
            MarkTold(state, note);
            state.LastErrorNoteUtc = nowUtc;

            // A repeat moves to the top, so one busy error can't push everything else off the list.
            state.RecentNotes.RemoveAll(r => r.Title == note.Text.Title && r.Meaning == note.Text.Meaning);
            state.RecentNotes.Insert(0, new NoteRecord { Title = note.Text.Title, Meaning = note.Text.Meaning, Advice = note.Text.Advice, WhenUtc = nowUtc });
            if (state.RecentNotes.Count > MaxRecent) state.RecentNotes.RemoveRange(MaxRecent, state.RecentNotes.Count - MaxRecent);
        }

        private static void MarkTold(AppState state, Note note)
        {
            var told = SavedTime(note.Group.LastUtc);
            var previous = state.Notified.FirstOrDefault(n => n.Key == note.Key);
            if (previous == null) state.Notified.Add(new NotifiedType { Key = note.Key, LastUtc = told });
            else previous.LastUtc = told;
        }

        /// <summary>An IT message joins the recent notes, so the person can read it again later.</summary>
        public static void RecordItMessage(AppState state, string title, string body, DateTime nowUtc)
        {
            state.RecentNotes.Insert(0, new NoteRecord { Title = title, Meaning = body, Advice = "", WhenUtc = nowUtc, FromIt = true });
            if (state.RecentNotes.Count > MaxRecent) state.RecentNotes.RemoveRange(MaxRecent, state.RecentNotes.Count - MaxRecent);
        }

        /// <summary>True when a known problem's events have happened again since the person was last told.</summary>
        public static bool HappenedAgain(Issue issue, IssueState saved)
        {
            return saved.NotifiedUtc != null && issue.LastUtc > saved.NotifiedUtc.Value;
        }

        /// <summary>
        /// The state file keeps whole milliseconds but event times are finer. Rounding up stops
        /// an event from looking new again after the app restarts.
        /// </summary>
        public static DateTime SavedTime(DateTime utc)
        {
            long extra = utc.Ticks % TimeSpan.TicksPerMillisecond;
            return extra == 0 ? utc : new DateTime(utc.Ticks - extra + TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
        }

        /// <summary>A known problem gets its own notification, so don't mention its events twice.</summary>
        private static bool CoveredByKnownProblem(ErrorGroup group, IList<Issue> issues, AppState state)
        {
            foreach (var rule in Rules.All)
            {
                if (group.Sample == null || !rule.Matches(group.Sample)) continue;
                if (issues.Any(i => i.Rule == rule)) return true;
                foreach (var saved in state.Issues)
                {
                    if (saved.Key != rule.Id && !saved.Key.StartsWith(rule.Id + ":", StringComparison.Ordinal)) continue;
                    if (saved.Ignored) return true;
                    if (saved.ClearedUtc != null && group.LastUtc <= saved.ClearedUtc.Value) return true;
                }
            }
            return false;
        }
    }
}
