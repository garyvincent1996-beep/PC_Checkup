namespace PCCheckup.Core
{
    /// <summary>
    /// The one place to change the version (app.manifest must match, and a test checks it).
    /// Edition comes from src/Personal or src/Enterprise, whichever is being built.
    /// </summary>
    public static class AppInfo
    {
        public const string Version = "0.5.0";
        public const string FileVersion = Version + ".0";
        public const string Name = "PC Checkup";
        public const string NameWithEdition = Name + " " + Edition.Name;
        public const string Label = Name + " " + Version + " " + Edition.Name;
    }

    /// <summary>A connection to an IT team. Only the enterprise version has one.</summary>
    public interface IOrganizationLink { }
}
