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
        private readonly record struct State(WatchStatus Status, string Note, bool Marked)
        {
            public static State From(Player p) => new(p.WatchStatus, p.Note, p.IsCustomMarked);
            public static State From(JObject row) => new(
                WatchStatusExt.GetStatusByName(row.Value<string>("status") ?? "None"),
                row.Value<string>("note") ?? "", row.Value<bool?>("customMarker") ?? false);

            public void Apply(Player p)
            {
                p.WatchStatus = Status;
                p.Note = Note;
                p.IsCustomMarked = Marked;
            }
        }

        private readonly Dictionary<Player, State> original;
        public IReadOnlyList<Player> Players { get; }
        public IEnumerable<Player> Changes => Players.Where(p => original[p] != State.From(p));

        public WatchListDraft(IEnumerable<Player> players)
        {
            Players = players.ToList();
            original = Players.ToDictionary(p => p, p => State.From(p));
        }

        public static IEnumerable<Player> ReadPlayers(JObject list)
        {
            foreach (JProperty realm in list.Properties())
            {
                if (realm.Value is not JObject entries || !Enum.TryParse(realm.Name, out Server server)) continue;
                foreach (JProperty item in entries.Properties())
                {
                    if (item.Value is not JObject row) continue;
                    State state = State.From(row);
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
            JObject current = JsonUtils.Parse(before);
            foreach (Player player in changed)
            {
                string server = ServerExt.GetNameByServer(player.Server);
                if (current[server] is not JObject entries || entries[player.ID] is not JObject row ||
                    State.From(row) != original[player])
                    throw new IOException("Watch list changed while editing.");
                if (player.WatchStatus == WatchStatus.NONE && player.Note.Length == 0 && !player.IsCustomMarked)
                {
                    entries.Remove(player.ID);
                    continue;
                }
                row["status"] = WatchStatusExt.GetNameByStatus(player.WatchStatus);
                if (player.Note.Length == 0) row.Remove("note");
                else row["note"] = player.Note;
                if (player.IsCustomMarked != original[player].Marked) row["customMarker"] = player.IsCustomMarked;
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
