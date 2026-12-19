using ApeRadar.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ApeRadar.Utils
{
    internal readonly record struct WatchEntry(WatchStatus Status, string Note, bool Marked)
    {
        public static WatchEntry From(Player p) => new(p.WatchStatus, p.Note, p.IsCustomMarked);
        public static WatchEntry From(JObject row) => new(
            WatchStatusExt.GetStatusByName(row.Value<string>("status") ?? "None"),
            row.Value<string>("note") ?? "", row.Value<bool?>("customMarker") ?? false);

        public void Apply(Player p)
        {
            p.WatchStatus = Status;
            p.Note = Note;
            p.IsCustomMarked = Marked;
        }
    }

    internal static class WatchListUtils
    {
        internal const string DefaultPath = @".\WatchList.json";

        internal static bool IsDataError(Exception ex) => ex is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or InvalidCastException or FormatException or JsonException or OverflowException;

        public static JObject ReadWatchList(string filename)
        {
            // First use is read-only. Only a successful edit may create the file.
            try
            {
                using FileStream file = new(filename, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using StreamReader input = new(file);
                return Parse(input.ReadToEnd());
            }
            catch (FileNotFoundException)
            {
                var empty = new JObject();
                foreach (Server server in Enum.GetValues<Server>())
                    if (server != Server.AUTO) empty[ServerExt.GetNameByServer(server)] = new JObject();
                return empty;
            }
        }

        internal static JObject Parse(string text)
        {
            using var input = new StringReader(text);
            using var reader = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None };
            var list = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read()) throw new InvalidDataException("Unexpected data after the watch list.");
            foreach (var realm in list.Properties())
            {
                if (!Enum.TryParse(realm.Name, out Server server) || server == Server.AUTO || !Enum.IsDefined(server)) continue;
                if (realm.Value is not JObject entries) throw new InvalidDataException("Invalid watch list realm.");
                foreach (var entry in entries.Properties())
                {
                    if (entry.Value is not JObject row ||
                        row["note"] is { Type: not (JTokenType.String or JTokenType.Null) } ||
                        row["name"] is { Type: not (JTokenType.String or JTokenType.Null) } ||
                        row["status"] is { Type: not (JTokenType.String or JTokenType.Null) })
                        throw new InvalidDataException("Invalid watch list entry.");
                    _ = row.Value<bool?>("customMarker");
                }
            }
            return list;
        }

        internal static bool TryApply(IEnumerable<Player> players, Func<JObject> read)
        {
            try
            {
                var list = read();
                // Resolve the whole batch before changing any visible row.
                var pending = new List<(Player Player, WatchEntry Entry)>();
                foreach (var player in players)
                {
                    if (!player.CanManageWatchList) continue;
                    var realm = list[ServerExt.GetNameByServer(player.Server)];
                    if (realm is not null and not JObject) return false;
                    var entry = realm?[player.ID];
                    if (entry is not null and not JObject) return false;
                    pending.Add((player, entry is JObject row ? WatchEntry.From(row) : new(WatchStatus.NONE, "", false)));
                }
                foreach (var (player, entry) in pending) entry.Apply(player);
                return true;
            }
            catch (Exception ex) when (IsDataError(ex)) { return false; }
        }

        public static void SaveWatchStatus(Player p, string filename) =>
            UpdateRecord(p, filename, row => row["status"] = WatchStatusExt.GetNameByStatus(p.WatchStatus));

        public static void SaveCustomMarker(Player p, string filename) =>
            UpdateRecord(p, filename, row => row["customMarker"] = p.IsCustomMarked);

        public static void SaveWatchListNote(Player p, string filename) =>
            UpdateRecord(p, filename, row => SetNote(row, p.Note));

        internal static void SetNote(JObject row, string note)
        {
            if (string.IsNullOrEmpty(note)) row.Remove("note");
            else row["note"] = note;
        }

        // The on-screen roster may predate a note edit. Merge only the selected action into the latest record.
        private static void UpdateRecord(Player p, string filename, Action<JObject> edit)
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

            if (IsEmpty(row))
            {
                if (!entries.Remove(p.ID)) return;
            }
            else if (existing == null)
            {
                entries.Add(p.ID, row);
            }
            WriteWatchList(filename, watchList);
        }

        internal static bool IsEmpty(JObject row) =>
            (row.Value<string>("status") ?? "None") == "None" &&
            string.IsNullOrEmpty(row.Value<string>("note")) && row.Value<bool?>("customMarker") != true &&
            row.Properties().All(field => field.Name is "name" or "status" or "note" or "customMarker");

        internal static void WriteWatchList(string filename, JObject watchList)
        {
            AtomicFileUtils.WriteAllText(filename, JsonConvert.SerializeObject(watchList, Formatting.Indented));
        }
    }
}
