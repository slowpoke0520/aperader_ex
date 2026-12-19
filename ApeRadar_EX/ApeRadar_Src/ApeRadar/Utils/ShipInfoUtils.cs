using ApeRadar.Models;
using Newtonsoft.Json.Linq;
using System.Globalization;
using System.IO;
using System.Windows;

namespace ApeRadar.Utils
{
    static internal class ShipInfoUtils
    {
        public static JObject? ShipInfo;

        public static void ReadShipInfoFile(string filename)
        {
            using FileStream fs = new(filename, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using StreamReader sr = new(fs);
            string ShipInfoStr = sr.ReadToEnd();
            ShipInfo = JsonUtils.Parse(ShipInfoStr);
        }

        public static string GetShipInfoVersion() => Metadata("version");
        public static string GetShipInfoDate() => Metadata("date");

        private static string Metadata(string key) =>
            ShipInfo?[key] is JValue { Type: JTokenType.String or JTokenType.Integer } value &&
            !string.IsNullOrWhiteSpace(value.ToString()) ? value.ToString() : "—";

        public static string GetShipNameByID(string ID, Language language)
        {
            bool chinese = language switch
            {
                Language.ZH_CN => true,
                Language.EN_US => false,
                _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh"
            };
            string key = chinese ? "name_zh-cn" : "name_en-us";
            return (ShipInfo?["ships"]?[ID] as JObject)?.Value<string>(key)
                ?? Application.Current?.TryFindResource("StringUnknownShip") as string
                ?? (chinese ? "未知舰艇" : "Unknown Ship");
        }

        public static string TryGetShipTypeByID(string id, string fallback = "") =>
            (ShipInfo?["ships"]?[id] as JObject)?.Value<string>("type") ?? fallback;

        public static int GetShipTierByID(string id) =>
            (ShipInfo?["ships"]?[id] as JObject)?.Value<int?>("tier") ?? 0;
    }
}
