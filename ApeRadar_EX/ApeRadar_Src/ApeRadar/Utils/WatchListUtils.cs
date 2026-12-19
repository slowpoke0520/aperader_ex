using ApeRadar.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.IO;
using System.Linq;

namespace ApeRadar.Utils
{
    static internal class WatchListUtils
    {
        internal const string DefaultPath = @".\WatchList.json";

        public static void CreateNewWatchList(string filename)
        {
            JObject JObjectWatchList = JsonUtils.Parse("{\"RU\":{},\"EU\":{},\"NA\":{},\"ASIA\":{},\"CN\":{}}");
            WriteWatchList(filename, JObjectWatchList);
        }

        public static JObject ReadWatchList(string filename)
        {
            if (!File.Exists(filename))
            {
                CreateNewWatchList(filename);
            }
            using FileStream fs = new(filename, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using StreamReader sr = new(fs);
            string strWatchList = sr.ReadToEnd();
            return JsonUtils.Parse(strWatchList);
        }

        public static void SaveWatchList(Player p, string filename) =>
            UpdateRecord(p, filename, row =>
            {
                row["status"] = WatchStatusExt.GetNameByStatus(p.WatchStatus);
                row["customMarker"] = p.IsCustomMarked;
                SetNote(row, p.Note);
            });

        public static void SaveWatchStatus(Player p, string filename) =>
            UpdateRecord(p, filename, row => row["status"] = WatchStatusExt.GetNameByStatus(p.WatchStatus));

        public static void SaveCustomMarker(Player p, string filename) =>
            UpdateRecord(p, filename, row => row["customMarker"] = p.IsCustomMarked);

        public static void SaveWatchListNote(Player p, string filename) =>
            UpdateRecord(p, filename, row => SetNote(row, p.Note));

        private static void SetNote(JObject row, string note)
        {
            if (string.IsNullOrEmpty(note)) row.Remove("note");
            else row["note"] = note;
        }

        // The on-screen roster may predate a note edit. Merge only the selected action into the latest record.
        private static void UpdateRecord(Player p, string filename, System.Action<JObject> edit)
        {
            if (!p.CanManageWatchList) return;
            JObject watchList = ReadWatchList(filename);
            string realm = ServerExt.GetNameByServer(p.Server);
            if (watchList[realm] == null) watchList[realm] = new JObject();
            if (watchList[realm] is not JObject entries)
                throw new InvalidDataException("Invalid watch list server entry.");
            JToken? existing = entries[p.ID];
            if (existing != null && existing is not JObject)
                throw new InvalidDataException("Invalid watch list player entry.");
            string none = WatchStatusExt.GetNameByStatus(WatchStatus.NONE);
            JObject row = existing as JObject ?? new JObject { ["name"] = p.Name, ["status"] = none };
            edit(row);

            bool empty = (row.Value<string>("status") ?? none) == none &&
                string.IsNullOrEmpty(row.Value<string>("note")) && row.Value<bool?>("customMarker") != true &&
                row.Properties().All(field => field.Name is "name" or "status" or "note" or "customMarker");
            if (empty)
            {
                if (!entries.Remove(p.ID)) return;
            }
            else if (existing == null)
            {
                entries.Add(p.ID, row);
            }
            WriteWatchList(filename, watchList);
        }

        public static string GetPlayerNote(JObject JObjectWatchList, Server server, string playerID)
        {
            JToken? JObjectPlayer = JObjectWatchList[ServerExt.GetNameByServer(server)]!.SelectToken(playerID);
            if (JObjectPlayer == null)
            {
                return "";
            }
            return JObjectPlayer["note"]?.Value<string>() ?? "";
        }

        public static bool GetPlayerCustomMarker(JObject watchList, Server server, string playerID)
        {
            return watchList[ServerExt.GetNameByServer(server)]?.SelectToken(playerID)?["customMarker"]?.Value<bool>() ?? false;
        }

        internal static void WriteWatchList(string filename, JObject watchList)
        {
            AtomicFileUtils.WriteAllText(filename, JsonConvert.SerializeObject(watchList, Formatting.Indented));
        }
    }
}
