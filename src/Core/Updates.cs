using System;
using System.Collections.Generic;
using System.Linq;

namespace PCCheckup.Core
{
    public sealed class UpdateInfo
    {
        public string Id;
        public string Title;
        public bool IsDriver;
        public bool IsOptional;
        public string Maker;
        public string[] Categories = new string[0];
    }

    /// <summary>
    /// Asks Windows Update what's available. It only searches and never downloads or installs.
    /// Makers publish drivers and firmware through Windows Update, which is the one source that
    /// works on every brand. Updates available only in a maker's own app aren't visible here.
    /// </summary>
    public static class UpdateChecker
    {
        private const string Criteria = "IsInstalled=0 and IsHidden=0 and Type='Software' or IsInstalled=0 and IsHidden=0 and Type='Driver'";
        private const int DriverType = 2;
        private const int ResultSucceeded = 2;
        private const int ResultSucceededWithErrors = 3;

        /// <summary>Returns null if the search couldn't finish, for example with no internet.</summary>
        public static List<UpdateInfo> Search()
        {
            try
            {
                dynamic session = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session"));
                dynamic searcher = session.CreateUpdateSearcher();
                dynamic result = searcher.Search(Criteria);
                int code = (int)result.ResultCode;
                if (code != ResultSucceeded && code != ResultSucceededWithErrors)
                {
                    Log.Write("Update search ended with result " + code);
                    return null;
                }

                var found = new List<UpdateInfo>();
                foreach (dynamic u in result.Updates)
                {
                    var cats = new List<string>();
                    foreach (dynamic c in u.Categories) cats.Add((string)c.Name);
                    var info = new UpdateInfo
                    {
                        Id = (string)u.Identity.UpdateID,
                        Title = (string)u.Title,
                        IsDriver = (int)u.Type == DriverType,
                        IsOptional = (bool)u.BrowseOnly,
                        Categories = cats.ToArray()
                    };
                    if (info.IsDriver)
                    {
                        try { info.Maker = (string)u.DriverManufacturer; }
                        catch (Exception) { info.Maker = null; }
                    }
                    found.Add(info);
                }
                return found.Where(IsWanted).ToList();
            }
            catch (Exception ex)
            {
                Log.Write("Update search failed: " + ex.GetType().Name);
                return null;
            }
        }

        /// <summary>Windows and manufacturer updates only. Antivirus definitions install on their own.</summary>
        public static bool IsWanted(UpdateInfo u)
        {
            if (u.Categories.Any(c => c.Equals("Definition Updates", StringComparison.OrdinalIgnoreCase))) return false;
            if (u.IsDriver) return true;
            return u.Categories.Any(c => c.IndexOf("Windows", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        public static bool RebootPending()
        {
            try
            {
                dynamic info = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.SystemInfo"));
                return (bool)info.RebootRequired;
            }
            catch (Exception ex)
            {
                Log.Write("Restart check failed: " + ex.GetType().Name);
                return false;
            }
        }
    }

    public sealed class UpdateMessage
    {
        public string Title;
        public string Body;
        public string SettingsUri;
    }

    public static class UpdatePolicy
    {
        public static readonly TimeSpan FirstCheckDelay = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan CheckEvery = TimeSpan.FromDays(1);
        public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(1);
        public static readonly TimeSpan RemindEvery = TimeSpan.FromDays(7);

        public static bool IsCheckDue(AppState state, DateTime startedUtc, DateTime nowUtc)
        {
            if (nowUtc - startedUtc < FirstCheckDelay) return false;
            if (state.LastUpdateAttemptUtc != null && nowUtc - state.LastUpdateAttemptUtc.Value < RetryAfterFailure) return false;
            return state.LastUpdateCheckUtc == null || nowUtc - state.LastUpdateCheckUtc.Value >= CheckEvery;
        }

        public static string Fingerprint(IEnumerable<UpdateInfo> updates)
        {
            return string.Join(",", updates.Select(u => u.Id).OrderBy(i => i, StringComparer.Ordinal));
        }

        /// <summary>Tell the person when something new appears, then remind them weekly.</summary>
        public static bool ShouldNotify(IList<UpdateInfo> updates, AppState state, DateTime nowUtc)
        {
            return ShouldNotify(updates, state, nowUtc, RemindEvery);
        }

        public static bool ShouldNotify(IList<UpdateInfo> updates, AppState state, DateTime nowUtc, TimeSpan remindEvery)
        {
            if (updates.Count == 0) return false;
            if (Fingerprint(updates) != state.LastUpdateIds) return true;
            return state.LastUpdateToastUtc == null || nowUtc - state.LastUpdateToastUtc.Value >= remindEvery;
        }

        public static UpdateMessage Describe(IList<UpdateInfo> updates)
        {
            int windows = updates.Count(u => !u.IsDriver);
            int drivers = updates.Count(u => u.IsDriver);
            var makers = updates.Where(u => u.IsDriver && !string.IsNullOrWhiteSpace(u.Maker))
                .Select(u => u.Maker.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var parts = new List<string>();
            if (windows > 0) parts.Add(windows == 1 ? "1 Windows update" : windows + " Windows updates");
            if (drivers > 0)
            {
                var source = makers.Count == 1 ? "from " + makers[0] : "from your computer's manufacturers";
                parts.Add((drivers == 1 ? "1 hardware update " : drivers + " hardware updates ") + source);
            }

            return new UpdateMessage
            {
                Title = updates.Count == 1 ? "An update is available" : "Updates are available",
                Body = string.Join(" and ", parts) + ". Updates help keep your computer safe and running well.",
                SettingsUri = updates.All(u => u.IsOptional) ? "ms-settings:windowsupdate-optionalupdates" : "ms-settings:windowsupdate"
            };
        }
    }
}
