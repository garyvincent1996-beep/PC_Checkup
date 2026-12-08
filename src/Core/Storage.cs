using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;

namespace PCCheckup.Core
{
    public static class Paths
    {
        public static string DataDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCCheckup"); }
        }
    }

    /// <summary>A small local log with no event text, so it holds no personal details.</summary>
    public static class Log
    {
        private const long MaxBytes = 512 * 1024;
        private static readonly object Gate = new object();

        public static void Write(string line)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Paths.DataDir);
                    var path = Path.Combine(Paths.DataDir, "activity.log");
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length > MaxBytes)
                    {
                        var old = path + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(path, old);
                    }
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line + Environment.NewLine);
                }
            }
            catch (Exception) { /* Logging must never disturb the user. */ }
        }
    }

    public sealed class StateStore
    {
        private readonly string _path;
        public AppState State { get; private set; }

        public StateStore(string path)
        {
            _path = path;
            State = Load();
        }

        public static StateStore OpenDefault()
        {
            return new StateStore(Path.Combine(Paths.DataDir, "state.json"));
        }

        private AppState Load()
        {
            try
            {
                if (File.Exists(_path)) return FromJson(File.ReadAllText(_path, Encoding.UTF8));
            }
            catch (Exception ex)
            {
                // A damaged file costs only reminders and snoozes, so start fresh without bothering the user.
                Log.Write("State file unreadable, starting fresh: " + ex.GetType().Name);
            }
            return new AppState();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                var temp = _path + ".tmp";
                File.WriteAllText(temp, ToJson(State), new UTF8Encoding(false));
                if (File.Exists(_path)) File.Replace(temp, _path, null);
                else File.Move(temp, _path);
            }
            catch (Exception ex) { Log.Write("Could not save state: " + ex.GetType().Name); }
        }

        public static AppState Clone(AppState state) { return FromJson(ToJson(state)); }

        private static string ToJson(AppState state)
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(AppState)).WriteObject(ms, state);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static AppState FromJson(string json)
        {
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            {
                var state = (AppState)new DataContractJsonSerializer(typeof(AppState)).ReadObject(ms);
                if (state == null) throw new InvalidDataException("Empty state");
                state.FillMissingLists();
                return state;
            }
        }
    }
}
