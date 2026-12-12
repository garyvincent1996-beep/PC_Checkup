using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;

namespace PCCheckup.Core
{
    internal static class Json
    {
        public static T Read<T>(string json) where T : class
        {
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json.TrimStart('\uFEFF'))))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(ms);
        }

        public static string Write<T>(T value)
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(ms, value);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }
    }
}
