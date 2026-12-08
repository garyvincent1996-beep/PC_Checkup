using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;

namespace PCCheckup.Core
{
    /// <summary>
    /// Decides when a new error should start a check. Waiting a few seconds lets a burst of
    /// errors arrive together, and the gap keeps a noisy PC from checking constantly.
    /// </summary>
    public sealed class LiveSchedule
    {
        public static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(5);
        public static readonly TimeSpan MinimumGap = TimeSpan.FromSeconds(60);

        private readonly object _gate = new object();
        private DateTime? _firstEventUtc;
        private DateTime? _lastEventUtc;
        private DateTime? _lastCheckUtc;

        /// <summary>Called from a background thread when Windows reports a new error.</summary>
        public void ErrorLogged(DateTime nowUtc)
        {
            lock (_gate)
            {
                if (_firstEventUtc == null) _firstEventUtc = nowUtc;
                _lastEventUtc = nowUtc;
            }
        }

        public bool IsDue(DateTime nowUtc)
        {
            lock (_gate)
            {
                if (_firstEventUtc == null || nowUtc - _firstEventUtc.Value < SettleDelay) return false;
                return _lastCheckUtc == null || nowUtc - _lastCheckUtc.Value >= MinimumGap;
            }
        }

        /// <summary>Any check covers everything logged before it started. Later errors stay pending.</summary>
        public void CheckStarted(DateTime nowUtc)
        {
            lock (_gate)
            {
                _lastCheckUtc = nowUtc;
                if (_lastEventUtc != null && _lastEventUtc.Value <= nowUtc)
                {
                    _firstEventUtc = null;
                    _lastEventUtc = null;
                }
            }
        }
    }

    /// <summary>
    /// Asks Windows to report new errors as they're logged, instead of reading the logs repeatedly,
    /// so it uses almost nothing while the PC is healthy. If a log can't be watched, the hourly check still covers it.
    /// </summary>
    public sealed class LiveWatcher : IDisposable
    {
        public static readonly string[] Logs = { "Application", "System", "Setup", "Security" };
        private const string ErrorsOnly = "*[System[(Level=1 or Level=2)]]";

        private readonly List<EventLogWatcher> _watchers = new List<EventLogWatcher>();

        public LiveWatcher(Action errorLogged)
        {
            foreach (var log in Logs)
            {
                try
                {
                    var watcher = new EventLogWatcher(new EventLogQuery(log, PathType.LogName, ErrorsOnly));
                    watcher.EventRecordWritten += (sender, e) =>
                    {
                        if (e.EventRecord != null) e.EventRecord.Dispose();
                        if (e.EventException == null) errorLogged();
                        else Log.Write("Live watch problem: " + e.EventException.GetType().Name);
                    };
                    watcher.Enabled = true;
                    _watchers.Add(watcher);
                }
                catch (Exception ex)
                {
                    Log.Write("Can't watch log '" + log + "' live: " + ex.GetType().Name);
                }
            }
        }

        public int WatchedLogCount { get { return _watchers.Count; } }

        public void Dispose()
        {
            foreach (var watcher in _watchers)
            {
                try
                {
                    watcher.Enabled = false;
                    watcher.Dispose();
                }
                catch (Exception ex) { Log.Write("Could not stop a live watch: " + ex.GetType().Name); }
            }
            _watchers.Clear();
        }
    }
}
