using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace PCCheckup.Core
{
    /// <summary>Turns raw events into problems. No I/O of its own, so it can be fully tested.</summary>
    public static class RuleEngine
    {
        private static readonly Regex DriveRegex = new Regex(@"\b([A-Z]):(?![A-Za-z0-9])");
        private static readonly Regex DiskRegex = new Regex(@"Harddisk(\d+)", RegexOptions.IgnoreCase);

        public static List<Issue> Evaluate(IList<EventSample> events, AppState state, DateTime nowUtc, ISystemProbe probe)
        {
            var issues = new List<Issue>();
            foreach (var rule in Rules.All)
            {
                var cutoff = nowUtc.AddDays(-rule.WindowDays);
                var groups = new Dictionary<string, List<EventSample>>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in events)
                {
                    if (!rule.Matches(e) || e.TimeUtc < cutoff) continue;
                    var subject = RawSubject(rule, e);
                    List<EventSample> list;
                    if (!groups.TryGetValue(subject, out list)) groups[subject] = list = new List<EventSample>();
                    list.Add(e);
                }

                foreach (var group in groups)
                {
                    var issue = BuildIssue(rule, group.Key, probe);
                    if (issue == null) continue;

                    var saved = state.Find(issue.Key);
                    if (saved != null && saved.Ignored) continue;

                    var counted = group.Value
                        .Where(e => saved == null || saved.ClearedUtc == null || e.TimeUtc > saved.ClearedUtc.Value)
                        .OrderByDescending(e => e.TimeUtc)
                        .ToList();
                    if (counted.Count < rule.Threshold) continue;

                    issue.Count = counted.Count;
                    issue.LastUtc = counted[0].TimeUtc;
                    issue.FirstUtc = counted[counted.Count - 1].TimeUtc;
                    issue.Samples = counted.Take(5).ToList();
                    if (saved != null)
                    {
                        issue.PriorFixAttempts = saved.FixAttempts;
                        issue.IsSnoozed = saved.SnoozedUntilUtc != null && saved.SnoozedUntilUtc.Value > nowUtc;
                    }
                    issues.Add(issue);
                }
            }
            return issues
                .OrderByDescending(i => i.Rule.Severity)
                .ThenByDescending(i => i.LastUtc)
                .ToList();
        }

        private static Issue BuildIssue(Rule rule, string rawSubject, ISystemProbe probe)
        {
            var issue = new Issue { Rule = rule, Subject = rawSubject, SubjectText = rawSubject, Key = rule.Id };
            switch (rule.Subject)
            {
                case SubjectKind.Service:
                    var service = probe.FindStoppedWatchedService(rawSubject);
                    if (service == null) return null;
                    issue.Subject = service.Name;
                    issue.SubjectText = service.Friendly;
                    issue.Key = rule.Id + ":" + service.Name.ToLowerInvariant();
                    break;
                case SubjectKind.Drive:
                    if (rule.Id == "low-disk-space" && !probe.IsDriveLowOnSpace(rawSubject)) return null;
                    issue.SubjectText = rawSubject + ":";
                    issue.Key = rule.Id + ":" + rawSubject.ToLowerInvariant();
                    break;
                case SubjectKind.Disk:
                    int index;
                    if (int.TryParse(rawSubject, out index) && probe.IsRemovableDisk(index)) return null;
                    issue.Key = rule.Id + ":" + rawSubject;
                    break;
                case SubjectKind.App:
                    issue.Key = rule.Id + ":" + rawSubject.ToLowerInvariant();
                    break;
            }
            return issue;
        }

        private static string RawSubject(Rule rule, EventSample e)
        {
            switch (rule.Subject)
            {
                case SubjectKind.Service:
                case SubjectKind.App:
                    return e.Properties.Length > 0 && !string.IsNullOrEmpty(e.Properties[0]) ? e.Properties[0] : "unknown";
                case SubjectKind.Drive:
                    return FirstMatch(DriveRegex, e) ?? "C";
                case SubjectKind.Disk:
                    return FirstMatch(DiskRegex, e) ?? "unknown";
                default:
                    return "";
            }
        }

        private static string FirstMatch(Regex regex, EventSample e)
        {
            foreach (var p in e.Properties)
            {
                if (p == null) continue;
                var m = regex.Match(p);
                if (m.Success) return m.Groups[1].Value;
            }
            if (e.Message != null)
            {
                var m = regex.Match(e.Message);
                if (m.Success) return m.Groups[1].Value;
            }
            return null;
        }
    }
}
