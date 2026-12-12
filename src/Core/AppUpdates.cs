using System;
using System.IO;
using System.Net;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// The JSON reader fills in the private file classes' fields, which the compiler can't see.
#pragma warning disable 649

namespace PCCheckup.Core
{
    /// <summary>A newer version of PC Checkup itself. (Windows updates are in Updates.cs.)</summary>
    [DataContract]
    public sealed class AppUpdate
    {
        [DataMember(Name = "edition")] public string Edition;
        [DataMember(Name = "version")] public string Version;
        [DataMember(Name = "sha256")] public string Sha256;
        [DataMember(Name = "size")] public int Size;
        /// <summary>One or two plain sentences about what's new. May be empty.</summary>
        [DataMember(Name = "notes")] public string Notes;
    }

    public enum AppUpdateStatus { UpToDate, Available, CouldNotCheck }

    public sealed class AppUpdateResult
    {
        public AppUpdateStatus Status;
        public AppUpdate Update;
    }

    /// <summary>Kept behind an interface so the tests never go online.</summary>
    public interface IDownloader
    {
        /// <summary>Returns null if the file doesn't exist. Throws if it can't be fetched.</summary>
        byte[] Get(string url, int maxBytes);
    }

    /// <summary>
    /// Finds and downloads new versions from the project's GitHub releases. Each release has a small
    /// signed file per edition that names the version and the program's SHA-256 hash. Only the
    /// holder of the private signing key can make one, so a hijacked download page or GitHub
    /// account can't deliver a fake program. release.ps1 makes these files.
    /// </summary>
    public static class AppUpdates
    {
        private const string Releases = "https://github.com/garyvincent1996-beep/PC_Checkup/releases";
        private const int MaxInfoBytes = 64 * 1024;
        public const int MaxProgramBytes = 50 * 1024 * 1024;
        public const int MaxNotes = 500;

        public static string InfoUrl { get { return Releases + "/latest/download/update-" + Edition.Name + ".json"; } }

        public static string Folder { get { return Path.Combine(Paths.DataDir, "update"); } }

        /// <summary>Built from the signed version, so the program and its details always come from the same release.</summary>
        public static string ProgramUrl(AppUpdate update)
        {
            return Releases + "/download/v" + update.Version + "/PCCheckup-" + Edition.Name + ".exe";
        }

        public static AppUpdateResult Check(IDownloader downloader, string publicKey, string currentVersion)
        {
            try
            {
                var bytes = downloader.Get(InfoUrl, MaxInfoBytes);
                if (bytes == null) return new AppUpdateResult { Status = AppUpdateStatus.UpToDate }; // Nothing has been released yet.
                var update = Read(Encoding.UTF8.GetString(bytes), publicKey);
                if (update == null)
                {
                    Log.Write("New version details weren't valid, so they were ignored");
                    return new AppUpdateResult { Status = AppUpdateStatus.CouldNotCheck };
                }
                if (!IsNewer(update.Version, currentVersion)) return new AppUpdateResult { Status = AppUpdateStatus.UpToDate };
                return new AppUpdateResult { Status = AppUpdateStatus.Available, Update = update };
            }
            catch (Exception ex)
            {
                Log.Write("New version check failed: " + ex.GetType().Name);
                return new AppUpdateResult { Status = AppUpdateStatus.CouldNotCheck };
            }
        }

        /// <summary>Returns null unless the details are signed with our key, complete, and for this edition.</summary>
        public static AppUpdate Read(string json, string publicKey)
        {
            try
            {
                var file = Json.Read<SignedFile>(json);
                var payload = Convert.FromBase64String(file.Payload);
                using (var rsa = new RSACryptoServiceProvider())
                {
                    rsa.PersistKeyInCsp = false;
                    rsa.FromXmlString(publicKey);
                    if (!rsa.VerifyData(payload, "SHA256", Convert.FromBase64String(file.Signature))) return null;
                }
                var update = Json.Read<AppUpdate>(Encoding.UTF8.GetString(payload));
                if (update.Edition != Edition.Name) return null;
                if (!Regex.IsMatch(update.Version ?? "", @"^\d{1,5}\.\d{1,5}\.\d{1,5}\z")) return null;
                if (!Regex.IsMatch(update.Sha256 ?? "", @"^[0-9A-Fa-f]{64}\z")) return null;
                if (update.Size <= 0 || update.Size > MaxProgramBytes) return null;
                if (update.Notes != null && update.Notes.Length > MaxNotes) update.Notes = update.Notes.Substring(0, MaxNotes);
                return update;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Never goes back to an older version, even if its details are properly signed.</summary>
        public static bool IsNewer(string version, string currentVersion)
        {
            return new Version(version) > new Version(currentVersion);
        }

        /// <summary>Returns the saved program's path, or null if it couldn't be fetched or isn't exactly what was signed.</summary>
        public static string Download(AppUpdate update, IDownloader downloader, string folder)
        {
            try
            {
                var bytes = downloader.Get(ProgramUrl(update), update.Size);
                if (bytes == null || bytes.Length != update.Size || !HashMatches(bytes, update.Sha256))
                {
                    Log.Write("The new version's program didn't match its details, so it wasn't used");
                    return null;
                }
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, "PCCheckup-" + Edition.Name + ".exe");
                File.WriteAllBytes(path, bytes);
                return path;
            }
            catch (Exception ex)
            {
                Log.Write("New version download failed: " + ex.GetType().Name);
                return null;
            }
        }

        private static bool HashMatches(byte[] bytes, string expected)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").Equals(expected, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The payload is kept as encoded bytes, so what was signed is exactly what gets checked.</summary>
        [DataContract]
        private sealed class SignedFile
        {
            [DataMember(Name = "payload")] public string Payload;
            [DataMember(Name = "signature")] public string Signature;
        }
    }

    public static class AppUpdateSchedule
    {
        public static readonly TimeSpan FirstCheckDelay = TimeSpan.FromMinutes(10);
        public static readonly TimeSpan CheckEvery = TimeSpan.FromDays(1);
        public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(1);
        public static readonly TimeSpan RemindEvery = TimeSpan.FromDays(7);

        public static bool IsCheckDue(AppState state, DateTime startedUtc, DateTime nowUtc)
        {
            if (nowUtc - startedUtc < FirstCheckDelay) return false;
            if (state.LastAppUpdateAttemptUtc != null && nowUtc - state.LastAppUpdateAttemptUtc.Value < RetryAfterFailure) return false;
            return state.LastAppUpdateCheckUtc == null || nowUtc - state.LastAppUpdateCheckUtc.Value >= CheckEvery;
        }

        /// <summary>Tell the person once about each version, then remind them weekly.</summary>
        public static bool ShouldNotify(string version, AppState state, DateTime nowUtc)
        {
            if (version != state.LastAppUpdateToastVersion) return true;
            return state.LastAppUpdateToastUtc == null || nowUtc - state.LastAppUpdateToastUtc.Value >= RemindEvery;
        }
    }

    public sealed class WebDownloader : IDownloader
    {
        public byte[] Get(string url, int maxBytes)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "PCCheckup";
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;
            try
            {
                using (var response = (HttpWebResponse)request.GetResponse()) // GitHub redirects to its download servers.
                using (var stream = response.GetResponseStream())
                using (var ms = new MemoryStream())
                {
                    var buffer = new byte[81920];
                    int n;
                    while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        ms.Write(buffer, 0, n);
                        if (ms.Length > maxBytes) throw new InvalidDataException("Download too large");
                    }
                    return ms.ToArray();
                }
            }
            catch (WebException ex)
            {
                var r = ex.Response as HttpWebResponse;
                if (r == null) throw;
                using (r) if (r.StatusCode == HttpStatusCode.NotFound) return null;
                throw;
            }
        }
    }
}
