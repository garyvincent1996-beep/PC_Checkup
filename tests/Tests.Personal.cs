using System;
using System.IO;
using System.Linq;
using System.Reflection;
using PCCheckup.App;
using PCCheckup.Core;

namespace PCCheckup.Tests
{
    public static partial class TestProgram
    {
        static partial void EditionTests()
        {
            Check("personal label", AppInfo.Label == "PC Checkup " + AppInfo.Version + " Personal");
            Check("personal version has the survey", Edition.HasSurvey);

            // The personal exe must not be able to contact an organization at all.
            var names = typeof(TrayApp).Assembly.GetTypes().Select(t => t.Name).ToList();
            foreach (var name in new[] { "EnterpriseConfig", "EnterpriseClient", "RealWebClient", "HealthReport", "AdminMessages" })
                Check("personal version doesn't contain " + name, !names.Contains(name));

            // Settings left behind by the enterprise version mustn't change what people see.
            var temp = Path.Combine(Path.GetTempPath(), "pccheckup-test-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var store = new StateStore(temp);
                store.State.PolicyJson = "{\"errorNotes\":\"off\"}";
                store.Save();
                var tray = new TrayApp(StartupAction.Background, new StateStore(temp), new FakeNotifier());
                Check("personal tray ignores saved policy", tray.Policy.ErrorNotes == ErrorNoteMode.All);
                typeof(TrayApp).GetMethod("Shutdown", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(tray, null);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
