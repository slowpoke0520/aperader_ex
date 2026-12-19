using ApeRadar.Models;
using ApeRadar.Utils;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ApeRadar.Services
{
    // A settings window owns detached rows. Changes to the game roster happen only after Save.
    internal sealed class WatchListDraft
    {
        private readonly Dictionary<Player, WatchEntry> original;
        public IReadOnlyList<Player> Players { get; }
        public IEnumerable<Player> Changes => Players.Where(p => original[p] != WatchEntry.From(p));

        public WatchListDraft(IEnumerable<Player> players)
        {
            Players = players.ToList();
            original = Players.ToDictionary(p => p, p => WatchEntry.From(p));
        }

        public static IEnumerable<Player> ReadPlayers(JObject list)
        {
            foreach (JProperty realm in list.Properties())
            {
                if (realm.Value is not JObject entries || !Enum.TryParse(realm.Name, out Server server) ||
                    server == Server.AUTO || !Enum.IsDefined(server)) continue;
                foreach (JProperty item in entries.Properties())
                {
                    if (item.Value is not JObject row) continue;
                    WatchEntry state = WatchEntry.From(row);
                    Player p = new(row.Value<string>("name") ?? item.Name, item.Name, server, state.Status);
                    state.Apply(p);
                    yield return p;
                }
            }
        }

        public void Revert()
        {
            foreach (var (player, state) in original) state.Apply(player);
        }

        public IEnumerable<Player> Search(string query)
        {
            string text = query.Trim();
            return Players.Where(p => (p.WatchStatus != WatchStatus.NONE || p.IsCustomMarked || p.Note.Length > 0) &&
                (text.Length == 0 || p.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                 p.ID.Contains(text, StringComparison.OrdinalIgnoreCase) || p.Note.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                 ServerExt.GetNameByServer(p.Server).Contains(text, StringComparison.OrdinalIgnoreCase)));
        }

        public void Save(string filename, Action saveSettings)
        {
            Player[] changed = Changes.ToArray();
            if (changed.Length == 0)
            {
                saveSettings();
                return;
            }

            // Merge into the current file, preserving every other player and unknown fields.
            string before = File.ReadAllText(filename);
            JObject current = WatchListUtils.Parse(before);
            foreach (Player player in changed)
            {
                string server = ServerExt.GetNameByServer(player.Server);
                if (current[server] is not JObject entries || entries[player.ID] is not JObject row ||
                    WatchEntry.From(row) != original[player])
                    throw new IOException("Watch list changed while editing.");
                WatchEntry baseline = original[player];
                if (player.WatchStatus != baseline.Status) row["status"] = WatchStatusExt.GetNameByStatus(player.WatchStatus);
                if (player.Note != baseline.Note) WatchListUtils.SetNote(row, player.Note);
                if (player.IsCustomMarked != baseline.Marked) row["customMarker"] = player.IsCustomMarked;
                if (WatchListUtils.IsEmpty(row)) entries.Remove(player.ID);
            }

            WatchListUtils.WriteWatchList(filename, current);
            try { saveSettings(); }
            catch
            {
                AtomicFileUtils.WriteAllText(filename, before);
                throw;
            }
        }
    }
}
