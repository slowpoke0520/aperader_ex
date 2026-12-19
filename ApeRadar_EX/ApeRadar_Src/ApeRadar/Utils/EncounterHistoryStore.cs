using ApeRadar.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;

namespace ApeRadar.Utils;

// Recent roster badges and fixed teammates live in this small file, separate from the SQLite battle history.
internal sealed class EncounterHistoryStore(string filename)
{
    internal static EncounterHistoryStore Default { get; } = new(@".\EncounterHistory.json");
    private const int RecentBattleCount = 5;
    private const int MaximumStoredBattles = 30;
    private readonly object syncRoot = new();

    private class HistoryFile
    {
        public List<BattleRecord> Battles { get; set; } = [];
        public List<FixedTeammate> FixedTeammates { get; set; } = [];
        [JsonExtensionData] public IDictionary<string, JToken>? Other { get; set; }
    }

    private class BattleRecord
    {
        public string BattleID { get; set; } = "";
        public DateTimeOffset BattleStartTime { get; set; }
        public List<string> PlayerKeys { get; set; } = [];
        public List<Encounter> Players { get; set; } = [];
        [JsonExtensionData] public IDictionary<string, JToken>? Other { get; set; }
    }

    private class Encounter
    {
        public string PlayerKey { get; set; } = "";
        public string Relation { get; set; } = "";
        public string ShipName { get; set; } = "";
        [JsonExtensionData] public IDictionary<string, JToken>? Other { get; set; }
    }

    private class FixedTeammate
    {
        public string PlayerKey { get; set; } = "";
        public string Name { get; set; } = "";
        [JsonExtensionData] public IDictionary<string, JToken>? Other { get; set; }
    }

    private static string? Key(Player player)
    {
        if (!player.IsOtherPlayer || !player.CanCopySummary || player.Server == Server.AUTO || !Enum.IsDefined(player.Server))
            return null;
        string id = player.CanManageWatchList ? player.ID : $"name:{player.Name.ToLowerInvariant()}";
        return $"{ServerExt.GetNameByServer(player.Server)}:{id}";
    }

    // Read the latest file for every edit. An inaccessible or malformed file must never become a blank writable snapshot.
    private bool TryRead(out HistoryFile data)
    {
        data = new();
        try
        {
            string text = File.ReadAllText(filename);
            data = JsonUtils.ParseLocalObject(text).ToObject<HistoryFile>() ?? throw new InvalidDataException();
            data.Battles ??= [];
            data.FixedTeammates ??= [];
            if (data.FixedTeammates.Any(t => string.IsNullOrWhiteSpace(t?.PlayerKey))) return false;
            foreach (var battle in data.Battles)
            {
                if (battle == null || string.IsNullOrWhiteSpace(battle.BattleID)) return false;
                battle.PlayerKeys ??= [];
                battle.Players ??= [];
                if (battle.Players.Any(e => string.IsNullOrWhiteSpace(e?.PlayerKey))) return false;
            }
            return true;
        }
        catch (FileNotFoundException) { return true; }
        catch (Exception ex) when (JsonUtils.IsLocalDataError(ex)) { return false; }
    }

    private bool TrySave(HistoryFile data)
    {
        try
        {
            AtomicFileUtils.WriteAllText(filename, JsonConvert.SerializeObject(data, Formatting.Indented));
            return true;
        }
        catch (Exception ex) when (JsonUtils.IsLocalDataError(ex)) { return false; }
    }

    internal HashSet<string>? GetFixedTeammateKeys()
    {
        lock (syncRoot)
            return TryRead(out var data) ? data.FixedTeammates.Select(t => t.PlayerKey).ToHashSet() : null;
    }

    internal bool ApplyRecentEncounterMarkers(IEnumerable<Player> players, string battleID, DateTimeOffset start)
    {
        lock (syncRoot)
        {
            if (!TryRead(out var data)) return false;
            var recent = data.Battles.Where(b => b.BattleID != battleID && b.BattleStartTime < start)
                .OrderByDescending(b => b.BattleStartTime).Take(RecentBattleCount).ToList();
            var teammates = data.FixedTeammates.Select(t => t.PlayerKey).ToHashSet();
            foreach (var player in players)
            {
                string? key = Key(player);
                player.IsFixedTeammate = key != null && teammates.Contains(key);
                string[] encounters = key == null || player.IsFixedTeammate ? [] : recent
                    .Where(b => b.PlayerKeys.Contains(key) || b.Players.Any(e => e.PlayerKey == key))
                    .Select(b => FormatEncounter(b, key)).ToArray();
                player.RecentEncounterDetails = string.Join(Environment.NewLine, encounters);
                player.RecentEncounterCount = encounters.Length;
            }
            return true;
        }
    }

    private static string FormatEncounter(BattleRecord battle, string playerKey)
    {
        static string Label(string key, string fallback) => Application.Current?.TryFindResource(key) as string ?? fallback;
        Encounter? encounter = battle.Players.FirstOrDefault(e => e.PlayerKey == playerKey);
        string time = battle.BattleStartTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        if (encounter == null) return $"{time} · {Label("EncounterLegacyDetails", "Earlier encounter")}";
        string side = encounter.Relation switch
        {
            "1" => Label("EncounterAlly", "Ally"),
            "2" => Label("EncounterEnemy", "Enemy"),
            _ => Label("EncounterUnknown", "Unknown")
        };
        return $"{time} · {side} · {encounter.ShipName}";
    }

    internal bool RecordBattle(IEnumerable<Player> players, string battleID, DateTimeOffset start)
    {
        lock (syncRoot)
        {
            if (string.IsNullOrWhiteSpace(battleID) || !TryRead(out var data)) return false;
            var record = data.Battles.FirstOrDefault(b => b.BattleID == battleID) ?? new BattleRecord { BattleID = battleID };
            record.BattleStartTime = start;
            var entries = new List<Encounter>();
            var seen = new HashSet<string>();
            foreach (var player in players)
            {
                if (Key(player) is not string key || !seen.Add(key)) continue;
                var entry = record.Players.FirstOrDefault(e => e.PlayerKey == key) ?? new Encounter { PlayerKey = key };
                entry.Relation = player.Relation;
                entry.ShipName = player.ShipName;
                entries.Add(entry);
            }
            record.Players = entries;
            record.PlayerKeys = entries.Select(e => e.PlayerKey).ToList();
            data.Battles = data.Battles.Where(b => b.BattleID != battleID).Append(record)
                .OrderByDescending(b => b.BattleStartTime).Take(MaximumStoredBattles).ToList();
            return TrySave(data);
        }
    }

    internal bool ToggleFixedTeammate(Player player)
    {
        if (!player.CanBeFixedTeammate || Key(player) is not string key) return false;
        lock (syncRoot)
        {
            if (!TryRead(out var data)) return false;
            bool desired = !player.IsFixedTeammate;
            bool changed = desired
                ? !data.FixedTeammates.Any(t => t.PlayerKey == key)
                : data.FixedTeammates.RemoveAll(t => t.PlayerKey == key) > 0;
            if (changed && desired) data.FixedTeammates.Add(new FixedTeammate { PlayerKey = key, Name = player.Name });
            if (changed && !TrySave(data)) return false;
            player.IsFixedTeammate = desired;
            if (desired)
            {
                player.RecentEncounterDetails = "";
                player.RecentEncounterCount = 0;
            }
            return true;
        }
    }
}
