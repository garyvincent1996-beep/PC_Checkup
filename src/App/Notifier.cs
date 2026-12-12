using System;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using PCCheckup.Core;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace PCCheckup.App
{
    public sealed class ToastRequest
    {
        public string Tag;
        public string Title;
        public string Body;
        /// <summary>A small, quiet line that sets the tone, such as "No need to rush".</summary>
        public string Footer;
        /// <summary>Where a click goes: one of the Links below, or a Windows settings page.</summary>
        public string Launch;
        public string ButtonText;
        public string ButtonTarget;
        public bool PlaySound;
        /// <summary>Goes straight to the notification center without popping up on screen.</summary>
        public bool CenterOnly;
    }

    public interface INotifier
    {
        /// <summary>Returns false if the notification couldn't be shown, for example if they're turned off.</summary>
        bool Show(ToastRequest request);
        void Remove(string tag);
    }

    /// <summary>The fixed set of links the app answers to. Anything else is ignored.</summary>
    public static class Links
    {
        public const string Scheme = "pc-checkup";
        public const string Open = "pc-checkup:open";
        public const string Notes = "pc-checkup:notes";
        public const string Restart = "pc-checkup:restart";
        /// <summary>Only opens the page that asks. It never installs anything by itself.</summary>
        public const string Update = "pc-checkup:update";

        public static StartupAction? Parse(string link)
        {
            switch ((link ?? "").Trim().TrimEnd('/').ToLowerInvariant())
            {
                case Open: return StartupAction.OpenWindow;
                case Notes: return StartupAction.Notes;
                case Restart: return StartupAction.Restart;
                case Update: return StartupAction.Update;
                default: return null;
            }
        }
    }

    /// <summary>
    /// Builds the notification. The design is deliberately calm: a blue "i" (never red and never a
    /// warning sign), normal priority, and no alarm sound. Plain, specific wording makes it serious.
    /// </summary>
    public static class ToastXml
    {
        public static string Build(ToastRequest r, string logoPath)
        {
            var b = new StringBuilder();
            b.Append("<toast activationType=\"protocol\" launch=\"").Append(Esc(r.Launch)).Append("\">");
            b.Append("<visual><binding template=\"ToastGeneric\">");
            b.Append("<text>").Append(Esc(r.Title)).Append("</text>");
            b.Append("<text>").Append(Esc(r.Body)).Append("</text>");
            if (!string.IsNullOrEmpty(r.Footer))
                b.Append("<text placement=\"attribution\">").Append(Esc(r.Footer)).Append("</text>");
            if (!string.IsNullOrEmpty(logoPath))
                b.Append("<image placement=\"appLogoOverride\" src=\"").Append(Esc(new Uri(logoPath).AbsoluteUri)).Append("\"/>");
            b.Append("</binding></visual>");
            if (!string.IsNullOrEmpty(r.ButtonText))
            {
                b.Append("<actions>");
                b.Append("<action activationType=\"protocol\" content=\"").Append(Esc(r.ButtonText))
                    .Append("\" arguments=\"").Append(Esc(r.ButtonTarget)).Append("\"/>");
                b.Append("<action activationType=\"system\" arguments=\"dismiss\" content=\"Not now\"/>");
                b.Append("</actions>");
            }
            b.Append(r.PlaySound ? "<audio src=\"ms-winsoundevent:Notification.Default\"/>" : "<audio silent=\"true\"/>");
            b.Append("</toast>");
            return b.ToString();
        }

        private static string Esc(string text) { return SecurityElement.Escape(text ?? ""); }

        /// <summary>A short stable tag, so a repeat replaces the old notification instead of piling up.</summary>
        public static string TagFor(string prefix, string key)
        {
            using (var md5 = MD5.Create())
            {
                var hash = md5.ComputeHash(Encoding.UTF8.GetBytes(key));
                return prefix + "-" + BitConverter.ToString(hash, 0, 8).Replace("-", "");
            }
        }
    }

    public sealed class WindowsNotifier : INotifier
    {
        public const string AppId = "PCCheckup.App";
        private const string Group = "pccheckup";
        private const string AppIdKey = @"Software\Classes\AppUserModelId\" + AppId;
        private const string ProtocolKey = @"Software\Classes\" + Links.Scheme;

        private static string IconDir { get { return Path.Combine(Paths.DataDir, "icons"); } }
        private static string NoteLogo { get { return Path.Combine(IconDir, "note.png"); } }
        private static string AppLogo { get { return Path.Combine(IconDir, "app.png"); } }

        /// <summary>Tells Windows who we are. Safe to repeat, and also runs when upgrading from an older version.</summary>
        public static void Register(string exePath)
        {
            try
            {
                Directory.CreateDirectory(IconDir);
                using (var bmp = Icons.RenderApp(256)) bmp.Save(AppLogo, ImageFormat.Png);
                using (var bmp = Icons.RenderNote(256)) bmp.Save(NoteLogo, ImageFormat.Png);

                using (var key = Registry.CurrentUser.CreateSubKey(AppIdKey))
                {
                    key.SetValue("DisplayName", "PC Checkup");
                    key.SetValue("IconUri", AppLogo);
                }
                using (var key = Registry.CurrentUser.CreateSubKey(ProtocolKey))
                {
                    key.SetValue("", "URL:PC Checkup");
                    key.SetValue("URL Protocol", "");
                    using (var command = key.CreateSubKey(@"shell\open\command"))
                        command.SetValue("", "\"" + exePath + "\" /link \"%1\"");
                }
            }
            catch (Exception ex) { Log.Write("Notification setup failed: " + ex.GetType().Name); }
        }

        public static void Unregister()
        {
            try { ToastNotificationManager.History.Clear(AppId); } catch (Exception) { /* Nothing to clear. */ }
            Registry.CurrentUser.DeleteSubKeyTree(AppIdKey, false);
            Registry.CurrentUser.DeleteSubKeyTree(ProtocolKey, false);
        }

        public bool Show(ToastRequest request)
        {
            try
            {
                var notifier = ToastNotificationManager.CreateToastNotifier(AppId);
                if (IsTurnedOff(notifier)) return false;

                var xml = new XmlDocument();
                xml.LoadXml(ToastXml.Build(request, File.Exists(NoteLogo) ? NoteLogo : null));
                var toast = new ToastNotification(xml) { Tag = request.Tag, Group = Group, SuppressPopup = request.CenterOnly };
                notifier.Show(toast);
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("Could not show a notification: " + ex.GetType().Name + " 0x" + ex.HResult.ToString("X8"));
                return false;
            }
        }

        /// <summary>
        /// Windows can't answer this for an app that hasn't sent a notification yet (it reports "element
        /// not found"), and sending still works then. So only an explicit answer counts as turned off.
        /// </summary>
        private static bool IsTurnedOff(ToastNotifier notifier)
        {
            try
            {
                var setting = notifier.Setting;
                if (setting == NotificationSetting.Enabled) return false;
                Log.Write("Notifications are turned off: " + setting);
                return true;
            }
            catch (Exception) { return false; }
        }

        public void Remove(string tag)
        {
            try { ToastNotificationManager.History.Remove(tag, Group, AppId); }
            catch (Exception ex) { Log.Write("Could not remove a notification: " + ex.GetType().Name + " 0x" + ex.HResult.ToString("X8")); }
        }

        /// <summary>How many of our notifications are in the notification center. Used by the tests.</summary>
        public static int CountInCenter()
        {
            return ToastNotificationManager.History.GetHistory(AppId).Count;
        }
    }

    /// <summary>Turns each kind of finding into calm wording for a notification.</summary>
    public static partial class ToastText
    {
        private const string SeeDetails = "See details";

        public static ToastRequest ForNote(Note note)
        {
            return new ToastRequest
            {
                Tag = ToastXml.TagFor("note", note.Key),
                Title = note.Text.Title,
                Body = note.Text.Meaning,
                Footer = note.Text.Routine ? "Usually nothing to worry about" : "Please take a look when you have a moment",
                Launch = Links.Notes,
                ButtonText = SeeDetails,
                ButtonTarget = Links.Notes,
                PlaySound = !note.Text.Routine,
                CenterOnly = note.Text.CenterOnly
            };
        }

        public static ToastRequest ForIssue(Issue issue)
        {
            return new ToastRequest
            {
                Tag = ToastXml.TagFor("issue", issue.Key),
                Title = issue.Title,
                Body = FirstSentence(issue.Meaning),
                Footer = "Please take a look when you have a moment",
                Launch = Links.Open,
                ButtonText = "See what to do",
                ButtonTarget = Links.Open,
                PlaySound = true
            };
        }

        public const string FromItFooter = "From your IT team";

        public static ToastRequest ForUpdates(UpdateMessage message)
        {
            return new ToastRequest
            {
                Tag = "updates",
                Title = message.Title,
                Body = message.Body,
                Footer = "Please install these when you have a moment",
                Launch = message.SettingsUri,
                ButtonText = "Open Windows Update",
                ButtonTarget = message.SettingsUri
            };
        }

        public const string AppUpdateTag = "app-update";

        public static ToastRequest ForAppUpdate(AppUpdate update)
        {
            return new ToastRequest
            {
                Tag = AppUpdateTag,
                Title = "A new version of PC Checkup is ready",
                Body = "Version " + update.Version + " is available. Updating takes less than a minute and keeps your settings.",
                Footer = "No need to rush",
                Launch = Links.Update,
                ButtonText = "Update...",
                ButtonTarget = Links.Update
            };
        }

        public static ToastRequest ForAppUpdateResult(bool updated)
        {
            return new ToastRequest
            {
                Tag = AppUpdateTag,
                Title = updated ? "PC Checkup is up to date" : "PC Checkup wasn't updated",
                Body = updated ? "You now have version " + AppInfo.Version + ". Your settings were kept."
                    : "You still have version " + AppInfo.Version + ", and it's working normally. You can try the update again at any time.",
                Footer = updated ? "There's nothing you need to do" : "No need to rush",
                Launch = updated ? Links.Open : Links.Update
            };
        }

        public static ToastRequest ForUptime(UptimeAdvice advice)
        {
            bool restart = advice.Action == UptimeAction.Restart;
            var target = restart ? Links.Restart : FixCatalog.SettingsUri(FixKind.OpenStorage);
            return new ToastRequest
            {
                Tag = "uptime",
                Title = advice.Title,
                Body = advice.Body,
                Footer = "No need to rush",
                Launch = target,
                ButtonText = restart ? "Restart..." : "Open storage screen",
                ButtonTarget = target
            };
        }

        private static string FirstSentence(string text)
        {
            int end = text.IndexOf(". ", StringComparison.Ordinal);
            return end > 0 ? text.Substring(0, end + 1) : text;
        }

        /// <summary>Examples for /demo-notifications, so people can see what these look like.</summary>
        public static ToastRequest[] Samples()
        {
            var routine = new ErrorGroup { Log = "Application", Provider = "Application Error", Id = 1000, Subject = "ExampleProgram.exe" };
            var drive = new ErrorGroup { Log = "System", Provider = "disk", Id = 11 };
            var updates = UpdatePolicy.Describe(new[]
            {
                new UpdateInfo { Id = "1" },
                new UpdateInfo { Id = "2", IsDriver = true, Maker = "Example Maker" }
            });
            var advice = UptimeAdvisor.Recommend(new UsageSnapshot { Uptime = TimeSpan.FromDays(4.2), FastStartupOn = true });

            var samples = new[]
            {
                ForNote(new Note { Group = routine, Text = ErrorExplainer.Explain(routine) }),
                ForNote(new Note { Group = drive, Text = ErrorExplainer.Explain(drive) }),
                ForUpdates(updates),
                ForUptime(advice)
            };
            foreach (var s in samples)
            {
                s.Tag = "practice-" + s.Tag;
                s.Title = "Example: " + s.Title;
                s.PlaySound = false;
                s.CenterOnly = false; // Examples are meant to be seen.
                // Examples must not lead to a real restart prompt.
                s.Launch = Links.Open;
                s.ButtonText = null;
            }
            return samples;
        }
    }
}
