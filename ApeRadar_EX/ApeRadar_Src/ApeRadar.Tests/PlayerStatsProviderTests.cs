using ApeRadar.History;
using ApeRadar.Models;
using ApeRadar.Services;
using ApeRadar.Utils;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Collections.Concurrent;
using Xunit;

namespace ApeRadar.Tests;

public sealed class PlayerStatsProviderTests : IDisposable
{
    private readonly JObject? previousCatalog = ShipInfoUtils.ShipInfo;
    private readonly PlayerStatisticsOptions options = new("offline", 1, 1, 1, 50, 20);
    private readonly StatsCache cache = new();
    private static PlayerIdentity Entry(string id, string ship = "101") => new("Tester" + id, id, Server.EU, "1", ship);

    public PlayerStatsProviderTests() => ShipInfoUtils.ShipInfo = JObject.Parse("""
        {"ships":{"101":{"type":"Cruiser","tier":10,"name_en-us":"Test","name_zh-cn":"测试"},
                  "102":{"type":"Destroyer","tier":8,"name_en-us":"Second","name_zh-cn":"第二艘"}}}
        """);

    public void Dispose() => ShipInfoUtils.ShipInfo = previousCatalog;

    private sealed class StatsCache : IStatsCache
    {
        public ConcurrentDictionary<(string Account, string Ship), PlayerDataSnapshot> Entries { get; } = new();
        public bool TryGet(Server server, string playerId, string shipId, out PlayerDataSnapshot? snapshot) =>
            Entries.TryGetValue((playerId, shipId), out snapshot);
        public void Set(Server server, string playerId, string shipId, PlayerDataSnapshot snapshot) =>
            Entries[(playerId, shipId)] = snapshot;
    }

    private Task<BattleRosterLoadResult> Load(APIType api, Func<string, CancellationToken, Task<string>> get,
        IReadOnlyList<PlayerIdentity> entries, bool force = false, CancellationToken token = default,
        PlayerIDCache? identities = null)
    {
        var resolver = new PlayerStatsProviderResolver(new VortexPlayerStatsProvider(cache, get, identities),
            new WgPlayerStatsProvider(false, cache, get), new WgPlayerStatsProvider(true, cache, get));
        return new BattleRosterCoordinator(resolver).LoadAsync(new BattleRosterRequest(entries, api, force, options), token);
    }

    private static string Reply(string url)
    {
        static object Stats(int wins, int battles) => new { wins, battles, damage_dealt = battles * 70000, frags = battles };
        static object Vortex(int wins, int battles) => new { wins, battles_count = battles, original_exp = battles * 1100, damage_dealt = battles * 70000, frags = battles };
        static string Ok(object data) => JsonConvert.SerializeObject(new { status = "ok", data });
        var uri = new Uri(url);
        string[] parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var ids = new[] { "11", "22", "33" };
        if (parts[0] == "api")
        {
            string id = parts[2];
            if (parts.Length == 3)
                return Ok(new Dictionary<string,object> { [id] = new { statistics = new {
                    basic = new { karma = 14 }, pvp = Vortex(60, 100), pvp_solo = Vortex(30, 60),
                    pvp_div2 = Vortex(22, 30), pvp_div3 = Vortex(8, 10) } } });
            if (parts[3] == "clans") return Ok(new { clan_id = 100, clan = new { tag = "EU" } });
            var stats = new Dictionary<string,object>();
            if (parts[4] == "pvp") stats["101"] = new { pvp = Vortex(12, 20) };
            else stats[parts[4]] = new Dictionary<string,object> {
                [parts[5]] = parts[5] switch { "pvp_solo" => Vortex(7, 12), "pvp_div2" => Vortex(3, 5), _ => Vortex(2, 3) } };
            return Ok(new Dictionary<string,object> { [id] = new { statistics = stats } });
        }

        if (uri.AbsolutePath.Contains("/clans/"))
            return Ok(ids.ToDictionary(x => x, _ => new { clan_id = 100, clan = new { tag = "EU" } }));
        if (uri.AbsolutePath.Contains("/account/info/"))
            return Ok(ids.ToDictionary(x => x, _ => new { hidden_profile = false, statistics = new {
                pvp = Stats(60, 100), pvp_solo = Stats(30, 60), pvp_div2 = Stats(22, 30), pvp_div3 = Stats(8, 10) } }));
        if (uri.AbsolutePath.Contains("/ships/stats/"))
        {
            string id = uri.Query.Split("account_id=")[1].Split('&')[0];
            if (uri.Query.Contains("extra=pvp_solo"))
                return Ok(new Dictionary<string,object> { [id] = new[] { new { pvp_solo = Stats(7,12), pvp_div2 = Stats(3,5), pvp_div3 = Stats(2,3) } } });
            return Ok(new Dictionary<string,object> { [id] = new[] { new { ship_id = 101, pvp = Stats(12,20) } } });
        }
        throw new InvalidOperationException("Unexpected account request");
    }

    [Theory]
    [InlineData(APIType.WG_PUBLIC)]
    [InlineData(APIType.WG_PUBLIC_WITH_YUYUKO_PROXY)]
    [InlineData(APIType.VORTEX)]
    public async Task AllModesAndCurrentShipUseTheSameStatistics(APIType api)
    {
        ConcurrentBag<Uri> requests = [];
        Task<string> Get(string url, CancellationToken token)
        {
            requests.Add(new Uri(url));
            return Task.FromResult(Reply(url));
        }
        var result = await Load(api, Get, [Entry("11")]);
        Assert.Empty(result.Failures);
        Player player = Assert.Single(result.Players);
        Assert.False(player.Availability.IsPartial);
        Assert.Equal((100d, 60d, .60d), (player.Battles, player.Wins, player.AccountWinrate));
        Assert.Equal((60d, 30d, 10d), (player.Battles_Solo, player.Battles_Div2, player.Battles_Div3));
        Assert.Equal((20d, 12d, 70000d), (player.ShipBattles, player.ShipWins, player.ShipAvgDmgPerBattle));
        Assert.Equal((12d, 5d, 3d), (player.ShipBattles_Solo, player.ShipBattles_Div2, player.ShipBattles_Div3));
        Assert.Equal((7d, 3d, 2d), (player.ShipWins_Solo, player.ShipWins_Div2, player.ShipWins_Div3));
        Assert.Equal(.6, player.WeightedWinrate, 6);
        Assert.Equal("[EU]", player.ClanTag);
        Assert.Equal(api == APIType.VORTEX ? 14 : -1, player.Karma);
        Assert.Equal(api == APIType.VORTEX ? 1100 : -1, player.AvgExpPerBattle_Div2);
        Assert.Equal(api == APIType.VORTEX ? 1100 : -1, player.ShipAvgExpPerBattle_Div3);
        Assert.Single(cache.Entries);
        Assert.Equal(api == APIType.VORTEX ? 6 : 4, requests.Count);
        Assert.All(requests, uri => Assert.Equal(api == APIType.WG_PUBLIC, uri.Query.Contains("application_id=offline")));
    }

    [Theory]
    [InlineData(APIType.WG_PUBLIC)]
    [InlineData(APIType.WG_PUBLIC_WITH_YUYUKO_PROXY)]
    [InlineData(APIType.VORTEX)]
    public async Task FailureForOnePlayerKeepsNeighborsAndOnlyMissingEntryNeedsRetry(APIType api)
    {
        static bool IsTarget(string url) => url.Contains("/accounts/22/ships/") || (url.Contains("/ships/stats/") && url.Contains("account_id=22"));
        Task<string> Get(string url, CancellationToken token) => IsTarget(url)
            ? Task.FromException<string>(new NetworkRequestException(ApiFailureKind.Timeout))
            : Task.FromResult(Reply(url));
        var entries = new[] { Entry("11"), Entry("22"), Entry("33") };
        var result = await Load(api, Get, entries);
        Assert.Equal(ApiFailureKind.Timeout, Assert.Single(result.Failures));
        Assert.False(result.IsFailed);
        Assert.True(result.IsPartial);
        Assert.Equal(new[] { 100d, -1d, 100d }, result.Players.Select(p => p.Battles));
        Assert.True(result.Players[1].IsDataFetchFailed);
        Assert.Equal(2, cache.Entries.Count);
        Assert.False(cache.Entries.ContainsKey(("22", "101")));

        ConcurrentBag<string> retried = [];
        var retry = await Load(api, (url, _) => { retried.Add(url); return Task.FromResult(Reply(url)); }, entries);
        Assert.False(retry.IsPartial);
        Assert.All(retried, url => Assert.True(url.Contains("/accounts/22/") || url.Contains("account_id=22")));
        Assert.Equal(api == APIType.VORTEX ? 6 : 4, retried.Count);
        Assert.Equal(3, cache.Entries.Count);
    }

    [Theory]
    [InlineData(APIType.WG_PUBLIC)]
    [InlineData(APIType.WG_PUBLIC_WITH_YUYUKO_PROXY)]
    [InlineData(APIType.VORTEX)]
    public async Task MissingShipForSameAccountLeavesCachedShipAlone(APIType api)
    {
        Player cached = Entry("11", "102").CreatePlayer();
        cached.Battles = 99;
        cached.ShipBattles = 8;
        cache.Set(Server.EU, cached.ID, cached.ShipID, PlayerDataSnapshot.FromPlayer(cached));
        ConcurrentBag<string> requests = [];
        var result = await Load(api, (url, _) =>
        {
            requests.Add(url);
            return Task.FromResult(Reply(url));
        }, [cached.Identity, Entry("11")]);
        Assert.Equal(8, result.Players[0].ShipBattles);
        Assert.Equal(20, result.Players[1].ShipBattles);
        Assert.DoesNotContain(requests, url => url.Contains("/102/") || url.Contains("ship_id=102"));
        Assert.Equal(api == APIType.VORTEX ? 6 : 4, requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClearDoesNotReimportLegacyStatisticsAfterRestart(bool loadBeforeClear)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("ApeRadarCache-");
        try
        {
            string current = Path.Combine(directory.FullName, "PlayerDataCache.v2.json");
            string legacy = Path.Combine(directory.FullName, "PlayerDataCache.json");
            var now = DateTimeOffset.UtcNow;
            object Entry(string id, int days) => new
            {
                Server = "ASIA", PlayerID = id, ShipID = "707",
                Snapshot = new { Battles = 21, FetchedAt = now.AddDays(-40), LastAccessedAt = now.AddDays(-days) }
            };
            File.WriteAllText(legacy, JsonConvert.SerializeObject(new { Entries = new[] { Entry("1", 29), Entry("2", 31) } }));
            byte[] original = File.ReadAllBytes(legacy);
            PlayerDataCache cache = new(current, legacy);
            if (loadBeforeClear)
            {
                Assert.True(cache.TryGet(Server.ASIA, "1", "707", out var row));
                Assert.Equal(21, row!.Battles);
                Assert.True(row.IsExpired());
                Assert.False(cache.TryGet(Server.ASIA, "2", "707", out _));
                Assert.True(new PlayerDataCache(current).TryGet(Server.ASIA, "1", "707", out _));
            }
            Assert.True(cache.TryClear());
            Assert.False(cache.TryGet(Server.ASIA, "1", "707", out _));
            Assert.False(new PlayerDataCache(current, legacy).TryGet(Server.ASIA, "1", "707", out _));
            Assert.Empty(JObject.Parse(File.ReadAllText(current))["Entries"]!.Children());
            Assert.Equal(original, File.ReadAllBytes(legacy));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task ConcurrentNameSearchReopensFromOneCacheWithoutRepeatedLookups()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ApeRadarTest-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, """{"EU":{"Earlier":"42"},"ASIA":{"Earlier":"99"}}""");
            var identities = new PlayerIDCache(path);
            int searches = 0;
            var entries = Enumerable.Range(1, 24)
                .Select(i => Entry("-1") with { Name = $"Test.{i}" }).ToArray();
            async Task<string> Get(string url, CancellationToken token)
            {
                if (!url.Contains("/search/")) return Reply(url);
                Interlocked.Increment(ref searches);
                var name = Uri.UnescapeDataString(url.Split('/').Last());
                int id = int.Parse(name.Split('.').Last());
                await Task.Delay(25 - id, token);
                return JsonConvert.SerializeObject(new { status = "ok", data = new[] { new { name, spa_id = id } } });
            }
            var result = await Load(APIType.VORTEX, Get, entries, identities: identities);
            Assert.Empty(result.Failures);
            Assert.Equal(24, searches);
            Assert.Equal(Enumerable.Range(1, 24).Select(i => i.ToString()), result.Players.Select(p => p.ID));
            var reopened = new PlayerIDCache(path);
            Assert.True(reopened.TryGetID(Server.ASIA, "Earlier", out var asia));
            Assert.Equal("99", asia);
            Assert.True(reopened.TryGetID(Server.EU, "Earlier", out var previous));
            Assert.Equal("42", previous);
            var modified = File.GetLastWriteTimeUtc(path);
            var cached = await Load(APIType.VORTEX, Get, entries, identities: reopened);
            Assert.Equal(24, searches);
            Assert.Equal(result.Players.Select(p => p.Identity), cached.Players.Select(p => p.Identity));
            Assert.Equal(modified, File.GetLastWriteTimeUtc(path));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(APIType.WG_PUBLIC)]
    [InlineData(APIType.WG_PUBLIC_WITH_YUYUKO_PROXY)]
    [InlineData(APIType.VORTEX)]
    public async Task InvalidShipPayloadIsRetryableAndNeverCachedAsZero(APIType api)
    {
        static Task<string> Get(string url, CancellationToken token)
        {
            bool bad = url.Contains("/accounts/22/ships/pvp/") || url.Contains("/ships/stats/") && url.Contains("account_id=22");
            return Task.FromResult(bad ? "<html>busy</html>" : Reply(url));
        }

        var result = await Load(api, Get, [Entry("11"), Entry("22")]);
        Assert.False(result.IsFailed);
        Assert.Equal(ApiFailureKind.InvalidResponse, Assert.Single(result.Failures));
        Assert.Equal(20, result.Players[0].ShipBattles);
        Assert.True(result.Players[1].IsDataFetchFailed);
        Assert.Equal(-1, result.Players[1].ShipBattles);
        Assert.Equal(("11", "101"), Assert.Single(cache.Entries).Key);
    }

    [Theory]
    [InlineData(APIType.WG_PUBLIC)]
    [InlineData(APIType.WG_PUBLIC_WITH_YUYUKO_PROXY)]
    [InlineData(APIType.VORTEX)]
    public async Task NoCurrentShipHistoryKeepsAccountWinrateWithoutInvalidAverages(APIType api)
    {
        static Task<string> Get(string url, CancellationToken token)
        {
            if (url.Contains("/accounts/11/ships/102/") || url.Contains("ship_id=102"))
                return Task.FromResult(url.Contains("ship_id=")
                    ? """{"status":"ok","data":{"11":[]}}"""
                    : """{"status":"ok","data":{"11":{"statistics":{}}}}""");
            return Task.FromResult(Reply(url));
        }
        var result = await Load(api, Get, [Entry("11", "102")]);
        var player = Assert.Single(result.Players);
        Assert.False(result.IsPartial);
        Assert.Equal(0, player.ShipBattles);
        Assert.Equal(0, player.ShipAvgDmgPerBattle);
        Assert.Equal(0, player.ShipBattles_Div3);
        Assert.Equal(-1, player.ShipPR);
        Assert.Equal(0.6, player.WeightedWinrate);
        Assert.Equal(10, player.MostPlayedTier);
    }

    [Theory]
    [InlineData(APIType.WG_PUBLIC)]
    [InlineData(APIType.WG_PUBLIC_WITH_YUYUKO_PROXY)]
    [InlineData(APIType.VORTEX)]
    public async Task CancelledRosterDoesNotPublishEvenTheFirstCompletedPlayer(APIType api)
    {
        using var source = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<string> Get(string url, CancellationToken token)
        {
            if (url.Contains("/accounts/22/ships/") || (url.Contains("/ships/stats/") && url.Contains("account_id=22")))
            {
                started.TrySetResult();
                await resume.Task;
            }
            return Reply(url);
        }
        var load = Load(api, Get, [Entry("11"), Entry("22")], token: source.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        source.Cancel();
        resume.TrySetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => load);
        Assert.Empty(cache.Entries);
    }

    [Theory]
    [InlineData(APIType.WG_PUBLIC)]
    [InlineData(APIType.WG_PUBLIC_WITH_YUYUKO_PROXY)]
    public async Task WgExactSearchDoesNotSendHiddenAccountsToShipLookup(APIType api)
    {
        ConcurrentBag<string> requests = [];
        Task<string> Get(string url, CancellationToken token)
        {
            requests.Add(url);
            if (url.Contains("/search/") || url.Contains("/account/list/"))
                return Task.FromResult("""{"status":"ok","data":[{"nickname":"Other","account_id":"33"},{"nickname":"A+B","account_id":"22"}]}""");
            if (url.Contains("/account/info/"))
                return Task.FromResult("""{"status":"ok","data":{"22":{"hidden_profile":true}}}""");
            return Task.FromResult(Reply(url));
        }
        var result = await Load(api, Get, [Entry("-1") with { Name = "A+B" }]);
        var hidden = Assert.Single(result.Players);
        Assert.Equal("22", hidden.ID);
        Assert.True(hidden.IsHidden);
        Assert.False(result.IsPartial);
        Assert.Equal(-1, hidden.ShipBattles);
        Assert.Contains(requests, url => url.Contains("search=A%2BB"));
        Assert.DoesNotContain(requests, url => url.Contains("/ships/"));
        Assert.Single(cache.Entries);
    }

    [Theory]
    [InlineData(APIType.WG_PUBLIC)]
    [InlineData(APIType.WG_PUBLIC_WITH_YUYUKO_PROXY)]
    [InlineData(APIType.VORTEX)]
    public async Task RateLimitedServerKeepsCacheButNeverLabelsItFresh(APIType api)
    {
        Player cached = Entry("11").CreatePlayer();
        cached.Battles = 41;
        var snapshot = PlayerDataSnapshot.FromPlayer(cached);
        snapshot.FetchedAt = DateTimeOffset.UtcNow.AddDays(-1);
        cache.Set(Server.EU, "11", "101", snapshot);
        static Task<string> Get(string _, CancellationToken token) =>
            Task.FromException<string>(new NetworkRequestException(ApiFailureKind.RateLimited));
        var result = await Load(api, Get, [cached.Identity, Entry("22")]);
        Assert.False(result.IsFailed);
        Assert.True(result.IsPartial);
        Assert.True(result.Players[0].IsDataStale);
        Assert.Equal(41, result.Players[0].Battles);
        Assert.True(result.Players[1].IsDataFetchFailed);
        Assert.Equal(ApiFailureKind.RateLimited, Assert.Single(result.Failures));
        var retry = await Load(api, Get, [cached.Identity], force: true);
        Assert.True(retry.IsFailed);
        Assert.Equal(ApiFailureKind.RateLimited, Assert.Single(retry.Failures));
        Assert.Same(snapshot, Assert.Single(cache.Entries).Value);
    }

    [Fact]
    public async Task MissingVortexModeDoesNotHidePublicStatsOrTurnAnUnknownAccountIntoAPrivateOne()
    {
        Task<string> Get(string url, CancellationToken token)
        {
            if (url.EndsWith("/pvp_div3/") || url.EndsWith("/accounts/22/"))
                return Task.FromException<string>(new NetworkRequestException(ApiFailureKind.NotFound));
            if (url.EndsWith("/accounts/33/"))
                return Task.FromResult("""{"status":"ok","data":{"33":{"hidden_profile":true}}}""");
            return Task.FromResult(Reply(url));
        }

        var result = await Load(APIType.VORTEX, Get, [Entry("11"), Entry("22"), Entry("33")]);
        Assert.Equal(ApiFailureKind.NotFound, Assert.Single(result.Failures));
        Assert.Equal(20, result.Players[0].ShipBattles);
        Assert.Equal(0, result.Players[0].ShipBattles_Div3);
        Assert.True(result.Players[1].IsDataFetchFailed);
        Assert.False(result.Players[1].IsHidden);
        Assert.True(result.Players[2].IsHidden);
        Assert.False(result.Players[2].Availability.IsPartial);
        Assert.False(cache.Entries.ContainsKey(("22", "101")));
    }

    [Fact]
    public async Task LogsContainTheRosterSummaryWithoutPlayerDetailsOrRawReplies()
    {
        var logger = (log4net.Repository.Hierarchy.Logger)LogUtils.log_info.Logger;
        var level = logger.Level;
        var memory = new log4net.Appender.MemoryAppender();
        memory.ActivateOptions();
        logger.AddAppender(memory);
        try
        {
            logger.Level = log4net.Core.Level.Debug;
            foreach (var source in new[] { APIType.VORTEX, APIType.WG_PUBLIC, APIType.WG_PUBLIC_WITH_YUYUKO_PROXY })
            {
                var result = await Load(source, (url, _) => Task.FromResult(Reply(url)), [Entry("11")], force: true);
                Player player = Assert.Single(result.Players);
                player.Note = "Private annotation";
                _ = new Battlefield("random", DateTimeOffset.UtcNow, [player]);
                Assert.Equal("Private annotation", player.Note);
            }
            var log = memory.GetEvents().Select(e => e.RenderedMessage ?? "").ToArray();
            Assert.Contains(log, line => line.Contains("Roster load completed"));
            Assert.DoesNotContain(log, line => line.Contains("Tester11") || line.Contains("Private annotation") ||
                line.Contains("pvp_solo") || line.Contains("application_id="));
        }
        finally
        {
            logger.RemoveAppender(memory);
            memory.Close();
            logger.Level = level;
        }
    }

    [Theory]
    [InlineData(APIType.WG_PUBLIC)]
    [InlineData(APIType.WG_PUBLIC_WITH_YUYUKO_PROXY)]
    [InlineData(APIType.VORTEX)]
    public async Task HistoryCheckPropagatesCancellationToTheRequest(APIType api)
    {
        var settings = ApeRadar.Properties.Settings.Default;
        var original = settings.APITypeSelection;
        try
        {
            settings.APITypeSelection = APITypeExt.GetNameByAPIType(api);
            using var source = new CancellationTokenSource();
            var battle = new BattleRecord { Server = "EU", AccountId = "11", ShipId = "101" };
            var called = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            var provider = new TrackedPlayerStatsProvider(async (_, token) =>
            {
                called.TrySetResult(token);
                await Task.Delay(TimeSpan.FromSeconds(3), token);
                return "{}";
            });
            Task<ShipStatSnapshot?> reading = provider.GetCurrentShipStatsAsync(battle, source.Token);
            var observed = await called.Task.WaitAsync(TimeSpan.FromSeconds(1));
            source.Cancel();
            Assert.Equal(source.Token, observed);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(TimeSpan.FromSeconds(1)));
            var prior = new TrackedPlayerStatsProvider((url, _) => Task.FromResult(Reply(url)));
            var snapshot = await prior.GetCurrentShipStatsAsync(battle);
            Assert.NotNull(snapshot);
            Assert.Equal((20d, 12d), (snapshot.Battles, snapshot.Wins));
        }
        finally { settings.APITypeSelection = original; }
    }
}
