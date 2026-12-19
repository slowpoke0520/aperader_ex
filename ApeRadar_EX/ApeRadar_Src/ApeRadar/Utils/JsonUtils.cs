using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.IO;
using System;

namespace ApeRadar.Utils
{
    static internal class JsonUtils
    {
        internal static bool IsLocalDataError(Exception ex) => ex is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or InvalidCastException or FormatException or JsonException or OverflowException;

        internal static JObject ParseLocalObject(string text)
        {
            using var input = new StringReader(text);
            using var reader = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None };
            var data = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read()) throw new InvalidDataException("Unexpected data after the JSON object.");
            return data;
        }

        public static JObject Parse(string jsonString)
        {
            try
            {
                return JObject.Parse(jsonString);
            }
            catch (Exception ex)
            {
                throw new ArgumentException("JsonStringNotValid", ex);
            }
        }
    }
}
