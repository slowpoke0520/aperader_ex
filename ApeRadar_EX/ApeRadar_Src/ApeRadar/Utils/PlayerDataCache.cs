using ApeRadar.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace ApeRadar.Utils
{
    //snapshot of all player statistics shown in the UI, used to serve cached data instantly
    internal class PlayerDataSnapshot : PlayerStatistics
    {
        public DateTimeOffset FetchedAt { get; set; }
        public DateTimeOffset LastAccessedAt { get; set; }

        public bool IsExpired()
        {
            return DateTimeOffset.Now - FetchedAt > PlayerDataCache.CurrentShipTtl;
        }

        public static PlayerDataSnapshot FromPlayer(Player p)
        {
            PlayerDataSnapshot snapshot = new()
            {
                FetchedAt = DateTimeOffset.Now,
                LastAccessedAt = DateTimeOffset.Now
            };
            snapshot.CopyStatisticsFrom(p);
            return snapshot;
        }

        public void ApplyTo(Player p) => p.CopyStatisticsFrom(this);
    }

    internal interface IStatsCache
    {
        bool TryGet(Server server, string playerId, string shipId, out PlayerDataSnapshot? snapshot);
        void Set(Server server, string playerId, string shipId, PlayerDataSnapshot snapshot);
    }

    internal sealed class PlayerDataCache(string filename, string? legacyFilename = null) : IStatsCache
    {
        public static PlayerDataCache Default { get; } = new(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ApeRadar EX", "Cache", "PlayerDataCache.v2.json"),
            @".\PlayerDataCache.json");
        public static readonly TimeSpan CurrentShipTtl = TimeSpan.FromHours(1);
        private static readonly TimeSpan Retention = TimeSpan.FromDays(30);

        private readonly Dictionary<(Server, string, string), PlayerDataSnapshot> cache = new();
        private readonly object syncRoot = new();
        private bool loaded;
        private long lookupCount;
        private long hitCount;

        private class CacheEntry
        {
            public string Server { get; set; } = "";
            public string PlayerID { get; set; } = "";
            public string ShipID { get; set; } = "";
            public PlayerDataSnapshot? Snapshot { get; set; }
        }

        private class PlayerDataCacheFile
        {
            public int SchemaVersion { get; set; } = 2;
            public List<CacheEntry> Entries { get; set; } = new();
        }

        private void EnsureLoaded()
        {
            lock (syncRoot)
            {
                if (loaded) return;
                loaded = true;
                try
                {
                    string? source = File.Exists(filename) ? filename : legacyFilename;
                    if (!File.Exists(source)) return;
                    PlayerDataCacheFile? file = JsonConvert.DeserializeObject<PlayerDataCacheFile>(File.ReadAllText(source));
                    if (file?.Entries != null)
                    {
                        foreach (CacheEntry entry in file.Entries)
                        {
                            if (entry.Snapshot == null)
                            {
                                continue;
                            }
                            if (entry.Snapshot.LastAccessedAt == default) entry.Snapshot.LastAccessedAt = entry.Snapshot.FetchedAt;
                            cache[(ServerExt.GetServerByName(entry.Server), entry.PlayerID, entry.ShipID)] = entry.Snapshot;
                        }
                    }
                    PruneStaleCore(DateTimeOffset.Now);
                    if (!source.Equals(filename, StringComparison.OrdinalIgnoreCase)) SaveCore();
                }
                catch (Exception ex)
                {
                    LogUtils.WriteError("Failed to load PlayerDataCache", ex);
                    cache.Clear();
                }
            }
        }

        public void Save()
        {
            EnsureLoaded();
            lock (syncRoot)
            {
                PruneStaleCore(DateTimeOffset.Now);
                SaveCore();
            }
        }

        public bool TryGet(Server server, string playerID, string shipID, out PlayerDataSnapshot? snapshot)
        {
            EnsureLoaded();
            Interlocked.Increment(ref lookupCount);
            lock (syncRoot)
            {
                if (!cache.TryGetValue((server, playerID, shipID), out snapshot)) return false;
                Interlocked.Increment(ref hitCount);
                snapshot.LastAccessedAt = DateTimeOffset.Now;
                return true;
            }
        }

        public void Set(Server server, string playerID, string shipID, PlayerDataSnapshot snapshot)
        {
            EnsureLoaded();
            lock (syncRoot)
            {
                snapshot.LastAccessedAt = DateTimeOffset.Now;
                cache[(server, playerID, shipID)] = snapshot;
            }
        }

        public bool TryClear()
        {
            lock (syncRoot)
            {
                // Deleting the v2 file would import the old cache again at the next launch.
                if (!TryWrite(new PlayerDataCacheFile())) return false;
                loaded = true;
                cache.Clear();
                return true;
            }
        }

        private void PruneStaleCore(DateTimeOffset now)
        {
            (Server, string, string)[] expired = cache
                .Where(entry => now - (entry.Value.LastAccessedAt == default ? entry.Value.FetchedAt : entry.Value.LastAccessedAt) > Retention)
                .Select(entry => entry.Key)
                .ToArray();
            foreach ((Server, string, string) key in expired) cache.Remove(key);
        }

        private void SaveCore()
        {
            PlayerDataCacheFile file = new();
            foreach (KeyValuePair<(Server, string, string), PlayerDataSnapshot> kv in cache)
            {
                file.Entries.Add(new CacheEntry
                {
                    Server = ServerExt.GetNameByServer(kv.Key.Item1),
                    PlayerID = kv.Key.Item2,
                    ShipID = kv.Key.Item3,
                    Snapshot = kv.Value
                });
            }
            TryWrite(file);
        }

        private bool TryWrite(PlayerDataCacheFile file)
        {
            try
            {
                AtomicFileUtils.WriteAllText(filename, JsonConvert.SerializeObject(file, Formatting.Indented));
                return true;
            }
            catch (Exception ex) when (JsonUtils.IsLocalDataError(ex))
            {
                LogUtils.WriteError("Failed to save PlayerDataCache", ex);
                return false;
            }
        }

        public (long Lookups, long Hits, double HitRate) GetMetricsSnapshot()
        {
            long lookups = Interlocked.Read(ref lookupCount);
            long hits = Interlocked.Read(ref hitCount);
            return (lookups, hits, lookups == 0 ? 0 : (double)hits / lookups);
        }
    }

    // Shared with history lookup. Resolve a roster concurrently, then persist its IDs together.
    internal sealed class PlayerIDCache(string filename)
    {
        public static PlayerIDCache Default { get; } = new(@".\PlayerIDCache.json");
        private readonly object sync = new();
        private JObject? data;

        private static JObject Empty() => JObject.Parse("""{"RU":{},"EU":{},"NA":{},"ASIA":{},"CN":{}}""");

        private JObject Data
        {
            get
            {
                if (data != null) return data;
                try
                {
                    if (File.Exists(filename)) data = JsonUtils.Parse(File.ReadAllText(filename));
                }
                catch (Exception ex) { LogUtils.WriteError("Failed to load PlayerIDCache", ex); }
                return data ??= Empty();
            }
        }

        public bool TryGetID(Server server, string name, out string playerID)
        {
            lock (sync)
            {
                // A nickname is a literal dictionary key, including any dots or brackets.
                var value = (Data[ServerExt.GetNameByServer(server)] as JObject)?[name];
                playerID = value is JValue ? value.Value<string>() ?? "" : "";
                return ulong.TryParse(playerID, out var id) && id > 0;
            }
        }

        public void Remember(Server server, IEnumerable<Player> players)
        {
            lock (sync)
            {
                string region = ServerExt.GetNameByServer(server);
                bool changed = false;
                foreach (var player in players)
                {
                    if (player.Server != server || !player.Identity.HasAccountId) continue;
                    if (Data[region] is not JObject users) Data[region] = users = new JObject();
                    if (users[player.Name]?.ToString() == player.ID) continue;
                    users[player.Name] = player.ID;
                    changed = true;
                }
                if (changed) TryWrite(Data);
            }
        }

        private bool TryWrite(JObject contents)
        {
            try
            {
                AtomicFileUtils.WriteAllText(filename, contents.ToString(Formatting.Indented));
                return true;
            }
            catch (Exception ex) when (JsonUtils.IsLocalDataError(ex))
            {
                LogUtils.WriteError("Failed to save PlayerIDCache", ex);
                return false;
            }
        }

        public bool TryClear()
        {
            lock (sync)
            {
                var empty = Empty();
                if (!TryWrite(empty)) return false;
                data = empty;
                return true;
            }
        }
    }
}
