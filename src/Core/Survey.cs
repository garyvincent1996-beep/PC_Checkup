using System;
using System.IO;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace PCCheckup.Core
{
    public sealed class SurveyChoice
    {
        /// <summary>The stable value that's stored and sent. Wording can change without affecting results.</summary>
        public string Code;
        public string Text;
    }

    public sealed class SurveyQuestion
    {
        public string Key;
        public string Text;
        public SurveyChoice[] Choices;
    }

    /// <summary>
    /// The optional survey. It uses fixed choices and ranges, with no free-text boxes,
    /// so people can't accidentally share personal details.
    /// </summary>
    public static class Survey
    {
        /// <summary>
        /// Where answers are sent. While this is empty, nothing is sent and the survey says
        /// answers stay on the computer. survey-server/README.md explains how to set up the address.
        /// </summary>
        public static readonly string Endpoint = "https://pccheckup-survey.vinceworks.workers.dev/survey";

        public const string PreferNotToSay = "prefer-not";
        public const string Under18 = "under-18";
        public const int MaxSendAttempts = 20;

        private static SurveyChoice C(string code, string text) { return new SurveyChoice { Code = code, Text = text }; }

        public static readonly SurveyQuestion[] Questions =
        {
            new SurveyQuestion
            {
                Key = "age",
                Text = "What is your age?",
                Choices = new[]
                {
                    C(Under18, "Under 18"),
                    C("18-34", "18 to 34"),
                    C("35-54", "35 to 54"),
                    C("55-64", "55 to 64"),
                    C("65-74", "65 to 74"),
                    C("75-plus", "75 or older"),
                    C(PreferNotToSay, "Prefer not to say")
                }
            },
            new SurveyQuestion
            {
                Key = "experience",
                Text = "How much experience do you have with computers?",
                Choices = new[]
                {
                    C("new", "I'm new to computers"),
                    C("basic", "I know the basics, but often need help"),
                    C("comfortable", "I'm comfortable and can solve small problems"),
                    C("advanced", "I'm very experienced"),
                    C(PreferNotToSay, "Prefer not to say")
                }
            },
            new SurveyQuestion
            {
                Key = "use",
                Text = "What do you usually use your computer for?",
                Choices = new[]
                {
                    C("everyday", "Email, the internet, and everyday tasks"),
                    C("specific-program", "Working with a specific program, such as for a job or hobby"),
                    C("heavy", "Heavy use, such as gaming, video editing, or many programs at once"),
                    C(PreferNotToSay, "Prefer not to say")
                }
            }
        };

        public static bool WillSend { get { return IsAllowedEndpoint(Endpoint); } }

        /// <summary>Answers may only travel over an encrypted connection.</summary>
        public static bool IsAllowedEndpoint(string url)
        {
            Uri uri;
            return Uri.TryCreate(url, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttps;
        }

        /// <summary>Only on a first install, and never for someone who has already answered or skipped.</summary>
        public static bool ShouldAsk(bool firstInstall, SurveyRecord existing)
        {
            return firstInstall && existing == null;
        }

        /// <summary>Children's answers never leave the computer. The server refuses them too.</summary>
        public static bool MaySendAge(string age) { return age != Under18; }

        public static bool IsValid(string questionKey, string code)
        {
            foreach (var q in Questions)
            {
                if (q.Key != questionKey) continue;
                foreach (var c in q.Choices) if (c.Code == code) return true;
            }
            return false;
        }
    }

    [DataContract]
    public sealed class SurveyRecord
    {
        public const string Answered = "answered";
        public const string Skipped = "skipped";

        [DataMember] public string Status;
        [DataMember] public string Age;
        [DataMember] public string Experience;
        [DataMember] public string Use;
        [DataMember] public DateTime WhenUtc;
        /// <summary>The survey said these answers would be sent. False for answers given when it said they'd stay here.</summary>
        [DataMember] public bool AgreedToSend;
        [DataMember] public bool Sent;
        [DataMember] public int SendAttempts;
    }

    /// <summary>The whole of what leaves the computer. Add nothing here that could identify someone.</summary>
    [DataContract]
    public sealed class SurveyPayload
    {
        [DataMember(Name = "age")] public string Age;
        [DataMember(Name = "experience")] public string Experience;
        [DataMember(Name = "use")] public string Use;
        [DataMember(Name = "appVersion")] public string AppVersion;

        public string ToJson()
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(SurveyPayload)).WriteObject(ms, this);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }
    }

    /// <summary>
    /// Kept apart from the main state file. The tray app rewrites that file while running,
    /// and the survey happens in the installer, so sharing it could lose the answers.
    /// </summary>
    public static class SurveyStore
    {
        public static string DefaultPath { get { return Path.Combine(Paths.DataDir, "survey.json"); } }

        public static SurveyRecord Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (var stream = File.OpenRead(path))
                    return (SurveyRecord)new DataContractJsonSerializer(typeof(SurveyRecord)).ReadObject(stream);
            }
            catch (Exception ex)
            {
                // Treat a damaged file as already handled, so nobody gets asked twice or sends bad data.
                Log.Write("Survey file unreadable: " + ex.GetType().Name);
                return new SurveyRecord { Status = SurveyRecord.Skipped };
            }
        }

        public static void Save(string path, SurveyRecord record)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var temp = path + ".tmp";
                using (var stream = File.Create(temp))
                    new DataContractJsonSerializer(typeof(SurveyRecord)).WriteObject(stream, record);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch (Exception ex) { Log.Write("Could not save survey: " + ex.GetType().Name); }
        }
    }

    public static class SurveySender
    {
        /// <summary>Sends answers once, retrying over later checks if the computer was offline.</summary>
        public static bool SendPending(string path, string endpoint, string appVersion, Func<string, string, bool> post)
        {
            if (!Survey.IsAllowedEndpoint(endpoint)) return false;
            var record = SurveyStore.Load(path);
            if (record == null || record.Status != SurveyRecord.Answered || record.Sent) return false;
            if (!record.AgreedToSend || !Survey.MaySendAge(record.Age)) return false;
            if (record.SendAttempts >= Survey.MaxSendAttempts) return false;

            // Check again before sending, so a damaged or edited file can't send anything unexpected.
            if (!Survey.IsValid("age", record.Age) || !Survey.IsValid("experience", record.Experience) || !Survey.IsValid("use", record.Use))
            {
                record.Sent = true; // Stop trying. There's nothing valid to send.
                SurveyStore.Save(path, record);
                Log.Write("Survey answers weren't valid, so they weren't sent");
                return false;
            }

            var payload = new SurveyPayload { Age = record.Age, Experience = record.Experience, Use = record.Use, AppVersion = appVersion };
            record.SendAttempts++;
            record.Sent = post(endpoint, payload.ToJson());
            SurveyStore.Save(path, record);
            Log.Write("Survey send attempt " + record.SendAttempts + ": " + (record.Sent ? "sent" : "not sent"));
            return record.Sent;
        }

        public static bool Post(string url, string json)
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "POST";
                request.ContentType = "application/json";
                request.UserAgent = "PCCheckup";
                request.Timeout = 20000;
                var body = Encoding.UTF8.GetBytes(json);
                request.ContentLength = body.Length;
                using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    int status = (int)response.StatusCode;
                    return status >= 200 && status < 300;
                }
            }
            catch (Exception ex)
            {
                Log.Write("Survey send failed: " + ex.GetType().Name);
                return false;
            }
        }
    }
}
