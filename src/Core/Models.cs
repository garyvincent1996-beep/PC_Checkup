using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace PCCheckup.Core
{
    /// <summary>Important opens the window. Notice only changes the tray icon.</summary>
    public enum Severity { Notice, Important }

    public enum SubjectKind { None, Service, App, Drive, Disk }

    public enum FixKind
    {
        None, RepairSystemFiles, ResetWindowsUpdate, CheckDisk, StartService, RestartPc,
        OpenWindowsUpdate, OpenStorage, OpenWindowsSecurity, OpenBackup, TestElevation
    }

    public sealed class EventSample
    {
        public DateTime TimeUtc;
        public string Log;
        public string Provider;
        public int Id;
        public int Level;
        public string[] Properties = new string[0];
        public string Message;
    }

    public sealed class Rule
    {
        public string Id;
        public string Log = "System";
        public string[] Providers;
        public int[] EventIds;
        public int Threshold = 1;
        public int WindowDays = 7;
        public Severity Severity = Severity.Important;
        public SubjectKind Subject = SubjectKind.None;
        public FixKind Fix = FixKind.None;
        public string Title;
        public string Meaning;
        public string Recommendation;
        /// <summary>Optional. Events this returns true for don't count toward the problem.</summary>
        public Func<EventSample, bool> Exclude;

        public bool Matches(EventSample e)
        {
            if (!string.Equals(e.Log, Log, StringComparison.OrdinalIgnoreCase)) return false;
            if (Array.IndexOf(EventIds, e.Id) < 0) return false;
            foreach (var p in Providers)
                if (string.Equals(p, e.Provider, StringComparison.OrdinalIgnoreCase))
                    return Exclude == null || !Exclude(e);
            return false;
        }
    }

    public sealed class Issue
    {
        public string Key;
        public Rule Rule;
        /// <summary>Machine value passed to a fix: a service name or a drive letter.</summary>
        public string Subject;
        /// <summary>The words shown to the user in place of {subject}.</summary>
        public string SubjectText;
        public int Count;
        public DateTime FirstUtc;
        public DateTime LastUtc;
        public List<EventSample> Samples = new List<EventSample>();
        public int PriorFixAttempts;
        public bool IsSnoozed;

        public string Title { get { return Fill(Rule.Title); } }
        public string Meaning { get { return Fill(Rule.Meaning); } }
        public string Recommendation { get { return Fill(Rule.Recommendation); } }

        private string Fill(string text) { return text.Replace("{subject}", SubjectText ?? ""); }
    }

    public sealed class WatchedService
    {
        public string Name;
        public string Friendly;
    }

    /// <summary>Checks the PC as it is now, so problems that already cleared up stay quiet.</summary>
    public interface ISystemProbe
    {
        /// <summary>Returns the service only if it is on our list, set to start automatically, and stopped.</summary>
        WatchedService FindStoppedWatchedService(string displayName);
        bool IsDriveLowOnSpace(string driveLetter);
        bool IsRemovableDisk(int diskIndex);
    }

    [DataContract]
    public sealed class IssueState
    {
        [DataMember] public string Key;
        /// <summary>Events at or before this time no longer count toward the problem.</summary>
        [DataMember] public DateTime? ClearedUtc;
        [DataMember] public DateTime? SnoozedUntilUtc;
        [DataMember] public bool Ignored;
        [DataMember] public int FixAttempts;
        /// <summary>When the person was last told through the notification center.</summary>
        [DataMember] public DateTime? NotifiedUtc;
    }

    [DataContract]
    public sealed class AppState
    {
        [DataMember] public DateTime? LastScanUtc;
        [DataMember] public List<IssueState> Issues = new List<IssueState>();
        /// <summary>Only errors after this time get a notification. Set by the first check.</summary>
        [DataMember] public DateTime? NotesBaselineUtc;
        [DataMember] public List<NotifiedType> Notified = new List<NotifiedType>();
        [DataMember] public List<NoteRecord> RecentNotes = new List<NoteRecord>();
        [DataMember] public DateTime? LastUpdateCheckUtc;
        [DataMember] public DateTime? LastUpdateAttemptUtc;
        [DataMember] public DateTime? LastUpdateToastUtc;
        [DataMember] public string LastUpdateIds;
        [DataMember] public DateTime? LastUptimeToastUtc;

        /// <summary>Files saved by older versions lack the newer lists, which load as null.</summary>
        public void FillMissingLists()
        {
            if (Issues == null) Issues = new List<IssueState>();
            if (Notified == null) Notified = new List<NotifiedType>();
            if (RecentNotes == null) RecentNotes = new List<NoteRecord>();
        }

        public IssueState Find(string key)
        {
            foreach (var s in Issues) if (s.Key == key) return s;
            return null;
        }

        public IssueState GetOrAdd(string key)
        {
            var s = Find(key);
            if (s != null) return s;
            s = new IssueState { Key = key };
            Issues.Add(s);
            return s;
        }
    }

    public sealed class ScanResult
    {
        public bool Succeeded;
        public List<Issue> Issues = new List<Issue>();
        /// <summary>Critical events no rule explains. They go in the report but never alert the user.</summary>
        public List<EventSample> UnmatchedCritical = new List<EventSample>();
        /// <summary>Every error type found in the Application, Security, Setup, and System logs.</summary>
        public List<ErrorGroup> ErrorGroups = new List<ErrorGroup>();
        public bool SecurityReadable = true;
        public UsageSnapshot Usage;
        public DateTime TimeUtc;
    }
}
