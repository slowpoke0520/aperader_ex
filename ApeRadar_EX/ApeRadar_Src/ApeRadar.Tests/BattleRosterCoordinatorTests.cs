using ApeRadar.Models;
using ApeRadar.Services;
using ApeRadar.Utils;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ApeRadar.Tests;

public sealed class BattleRosterCoordinatorTests
{
    [Fact]
    public void ProviderResolver_PreservesConfiguredProviderAndUnsupportedServerFallbacks()
    {
        PlayerStatsProviderResolver resolver = new();

        Assert.Equal(APIType.WG_PUBLIC, resolver.Resolve(CreateRequest(APIType.WG_PUBLIC, Server.ASIA)).Type);
        Assert.Equal(APIType.WG_PUBLIC_WITH_YUYUKO_PROXY,
            resolver.Resolve(CreateRequest(APIType.WG_PUBLIC_WITH_YUYUKO_PROXY, Server.EU)).Type);
        Assert.Equal(APIType.VORTEX, resolver.Resolve(CreateRequest(APIType.VORTEX, Server.NA)).Type);
        Assert.Equal(APIType.VORTEX, resolver.Resolve(CreateRequest(APIType.WG_PUBLIC, Server.RU)).Type);
        Assert.Equal(APIType.VORTEX,
            resolver.Resolve(CreateRequest(APIType.WG_PUBLIC, Server.ASIA, Server.CN, secondaryServerEnabled: true)).Type);
    }

    [Fact]
    public async Task Coordinator_RoutesCrossServerRefreshAndKeepsSuccessfulSideWhenOtherSideFails()
    {
        JObject arena = JObject.Parse("""
            {
              "vehicles": [
                { "id": 101, "name": "Ally", "relation": 1, "shipId": "4179601392" },
                { "id": 102, "name": "Enemy", "relation": 2, "shipId": "4179601393" }
              ]
            }
            """);
        Player ally = new("Ally", Server.ASIA, "1", "4179601392") { ID = "100", Battles = 42 };
        RecordingProvider provider = new(
            APIType.WG_PUBLIC,
            (players, server) => server == Server.ASIA
                ? ApiResult<List<Player>>.Success(new List<Player> { ally })
                : ApiResult<List<Player>>.Failed(ApiFailureKind.Network));
        BattleRosterCoordinator coordinator = new(new FixedProviderResolver(provider));
        var request = BattleRosterRequest.FromArena((JArray)arena["vehicles"]!, Server.ASIA, Server.EU, APIType.WG_PUBLIC, true);

        BattleRosterLoadResult result = await coordinator.LoadAsync(request, CancellationToken.None);

        Assert.Equal(2, provider.Calls.Count);
        Assert.Contains(provider.Calls, call => call.Server == Server.ASIA && call.Players.Single().Name == "Ally");
        Assert.Contains(provider.Calls, call => call.Server == Server.EU && call.Players.Single().Name == "Enemy");
        Assert.Equal(APIType.WG_PUBLIC, result.Provider);
        Assert.Equal(1, result.SuccessfulRequestCount);
        Assert.Equal(new[] { ApiFailureKind.Network }, result.Failures);
        Assert.Equal(42, result.Players.Single(player => player.Name == "Ally").Battles);
        Assert.Equal("-1", result.Players.Single(player => player.Name == "Enemy").ID);
        Assert.True(result.Players.Single(player => player.Name == "Enemy").IsDataFetchFailed);
        Assert.True(result.IsPartial);
        Assert.False(result.IsFailed);
    }

    [Fact]
    public async Task RetryUsesOneServerAndRejectsAChangedAccountOrShip()
    {
        Player shown = new("Visitor", Server.EU, "2", "101") { ID = "42", Battles = 17 };
        var unknown = new PlayerIdentity("Other", "-1", Server.EU, "2", "102");
        RecordingProvider provider = new(APIType.WG_PUBLIC, (players, _) =>
        {
            Assert.NotSame(shown, players[0]);
            players[0].ID = "99";
            players[1].ID = "31";
            players[1].ShipID = "101";
            return ApiResult<List<Player>>.Success(players);
        });
        BattleRosterCoordinator coordinator = new(new FixedProviderResolver(provider));
        var result = await coordinator.LoadAsync(new([shown.Identity, unknown], APIType.WG_PUBLIC, true), CancellationToken.None);
        var call = Assert.Single(provider.Calls);
        Assert.Equal(Server.EU, call.Server);
        Assert.True(call.ForceRefresh);
        Assert.Equal(2, call.Players.Count);
        Assert.Equal("42", shown.ID);
        Assert.Equal(17, shown.Battles);
        Assert.Equal([shown.Identity, unknown], result.Players.Select(p => p.Identity));
        Assert.All(result.Players, p => Assert.True(p.IsDataFetchFailed));
        Assert.True(result.IsFailed);
    }

    [Fact]
    public async Task ResolvedPlayersReadTheRightShipFromCacheOnBothProviders()
    {
        var cached = new Player("Visitor", Server.EU, "2", "101") { ID = "42", Battles = 172 };
        var cache = new ReadOnlyCache(cached);
        IPlayerStatsProvider[] providers = [new VortexPlayerStatsProvider(cache), new WgPlayerStatsProvider(false, cache),
            new WgPlayerStatsProvider(true, cache)];
        foreach (var provider in providers)
        {
            var request = new BattleRosterRequest([cached.Identity], provider.Type, false);
            var result = await provider.LoadAsync(request, Server.EU, [cached.Identity.CreatePlayer()], CancellationToken.None);
            Assert.True(result.IsSuccess);
            var player = Assert.Single(result.Value!);
            Assert.Equal(cached.Identity, player.Identity);
            Assert.Equal(172, player.Battles);
            Assert.True(player.IsDataStale);
        }
        var fresh = cached.Identity.CreatePlayer();
        Assert.Equal("42", Assert.Single(ApiUtils.ApplyCachedStatistics([fresh, fresh], forceRefresh: true, cache)));
        fresh.ID = "0";
        Assert.False(fresh.Identity.HasAccountId);
        Assert.Empty(ApiUtils.ApplyCachedStatistics([fresh], forceRefresh: false, cache));
        Assert.Equal(3, cache.Reads);
        Assert.Equal(-1, fresh.Battles);
    }

    private sealed class ReadOnlyCache(Player source) : IStatsCache
    {
        public int Reads { get; private set; }
        public bool TryGet(Server server, string playerId, string shipId, out PlayerDataSnapshot? snapshot)
        {
            Reads++;
            Assert.Equal((source.Server, source.ID, source.ShipID), (server, playerId, shipId));
            snapshot = PlayerDataSnapshot.FromPlayer(source);
            snapshot.FetchedAt = DateTimeOffset.Now.AddDays(-2);
            return true;
        }
        public void Set(Server server, string playerId, string shipId, PlayerDataSnapshot snapshot) => throw new NotSupportedException();
        public void Save() => throw new NotSupportedException();
        public int PruneStale(DateTimeOffset now) => throw new NotSupportedException();
    }

    [Fact]
    public async Task ProviderBoundaryRecognizesWrappedJsonErrors()
    {
        var result = await PlayerStatsProviderResult.CaptureAsync(() =>
        {
            JsonUtils.Parse("bad reply");
            return Task.FromResult(new List<Player>());
        }, CancellationToken.None);
        Assert.Equal(ApiFailureKind.InvalidResponse, result.Failure);
    }

    [Fact]
    public void MetadataRoster_IsAvailableWithoutNetwork_AndRoutesCrossServerEnemies()
    {
        JObject arena = JObject.Parse("""
            {
              "vehicles": [
                { "id": 101, "name": "Self", "relation": 0, "shipId": "4179601392" },
                { "id": 102, "name": "Ally", "relation": 1, "shipId": "4179601393" },
                { "id": 103, "name": "Enemy", "relation": 2, "shipId": "4179601394" },
                { "id": 2, "name": ":Bot:", "relation": 2, "shipId": "1" }
              ]
            }
            """);
        var request = BattleRosterRequest.FromArena((JArray)arena["vehicles"]!, Server.ASIA, Server.EU, APIType.VORTEX, false);
        var players = request.Entries.Select(x => x.CreatePlayer()).ToList();

        Assert.Equal(3, players.Count);
        Assert.Equal(Server.ASIA, players.Single(x => x.Name == "Self").Server);
        Assert.Equal(Server.EU, players.Single(x => x.Name == "Enemy").Server);
        Assert.All(players, player => Assert.Equal(-1, player.AccountWinrate));
    }

    [Fact]
    public async Task NetworkLayer_RejectsNonHttpsEndpointsWithTypedFailure()
    {
        NetworkRequestException exception = await Assert.ThrowsAsync<NetworkRequestException>(() =>
            NetworkUtils.HttpGet("http://example.invalid/data"));

        Assert.Equal(ApiFailureKind.InvalidResponse, exception.FailureKind);
    }

    [Fact]
    public async Task ProviderBoundary_PreservesRateLimitReasonAndRetryAfter()
    {
        TimeSpan retryAfter = TimeSpan.FromSeconds(12);
        ApiResult<List<Player>> result = await PlayerStatsProviderResult.CaptureAsync(
            () => Task.FromException<List<Player>>(new NetworkRequestException(ApiFailureKind.RateLimited, retryAfter: retryAfter)),
            CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(ApiFailureKind.RateLimited, result.Failure);
        Assert.Equal(retryAfter, result.RetryAfter);
    }

    [Fact]
    public async Task ProviderBoundary_DoesNotSwallowBattleCancellation()
    {
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PlayerStatsProviderResult.CaptureAsync(
            () => Task.FromCanceled<List<Player>>(cancellation.Token), cancellation.Token));
    }

    [Fact]
    public async Task VortexNotFound_IsolatedWithoutCancellingSuccessfulSiblingRequest()
    {
        Task<string> missing = ApiUtils.VortexHttpGetAllowNotFoundAsync(() =>
            Task.FromException<string>(new NetworkRequestException(ApiFailureKind.NotFound)));
        Task<string> successful = ApiUtils.VortexHttpGetAllowNotFoundAsync(() =>
            Task.FromResult("{\"status\":\"ok\",\"data\":{}}"));

        string[] responses = await Task.WhenAll(missing, successful);

        Assert.Contains("Not Found", responses[0]);
        Assert.Contains("\"status\":\"ok\"", responses[1]);
    }

    [Fact]
    public async Task VortexTransientFailure_RemainsRosterLevelFailure()
    {
        NetworkRequestException exception = await Assert.ThrowsAsync<NetworkRequestException>(() =>
            ApiUtils.VortexHttpGetAllowNotFoundAsync(() =>
                Task.FromException<string>(new NetworkRequestException(ApiFailureKind.Network))));

        Assert.Equal(ApiFailureKind.Network, exception.FailureKind);
    }

    [Fact]
    public void RosterResult_IsPartialForOnePlayerFailureAndFailedWhenEveryPlayerFails()
    {
        Player available = new("Available", Server.ASIA, "1", "3760142160") { ID = "100", Battles = 20 };
        Player missing = new("Missing", Server.ASIA, "1", "3760142160") { ID = "200", IsDataFetchFailed = true };

        BattleRosterLoadResult partial = new([available, missing], APIType.VORTEX, 1, []);
        BattleRosterLoadResult failed = new([missing], APIType.VORTEX, 1, []);

        Assert.True(partial.IsPartial);
        Assert.False(partial.IsFailed);
        Assert.True(failed.IsFailed);
    }

    [Fact]
    public void EmptyMetadataBattlefield_DoesNotProduceNanTeamSummaries()
    {
        Battlefield battlefield = new("random", DateTimeOffset.UtcNow, Array.Empty<Player>().ToList());

        Assert.Equal(-1, battlefield.AllyAvgAccountWinrate);
        Assert.Equal(-1, battlefield.EnemyAvgAccountWinrate);
        Assert.False(double.IsNaN(battlefield.AllyAvgBattleCount));
    }

    [Fact]
    public void ShipCache_UsesOneHourFreshnessWindow()
    {
        PlayerDataSnapshot fresh = new() { FetchedAt = DateTimeOffset.Now.AddMinutes(-59) };
        PlayerDataSnapshot stale = new() { FetchedAt = DateTimeOffset.Now.AddMinutes(-61) };

        Assert.False(fresh.IsExpired());
        Assert.True(stale.IsExpired());
        Assert.Equal(TimeSpan.FromHours(6), PlayerDataCache.AccountAndTierTtl);
        Assert.Equal(TimeSpan.FromDays(7), PlayerDataCache.IdentityTtl);
        Assert.Equal(TimeSpan.FromDays(30), PlayerDataCache.Retention);
    }

    private static BattleRosterRequest CreateRequest(
        APIType apiType,
        Server primaryServer,
        Server secondaryServer = Server.EU,
        bool secondaryServerEnabled = false) =>
        BattleRosterRequest.FromArena(JArray.Parse("""[{"id":101,"name":"A","relation":0},{"id":102,"name":"B","relation":2}]"""),
            primaryServer, secondaryServerEnabled ? secondaryServer : null, apiType, false);

    private sealed class FixedProviderResolver : IPlayerStatsProviderResolver
    {
        private readonly IPlayerStatsProvider provider;

        public FixedProviderResolver(IPlayerStatsProvider provider) => this.provider = provider;

        public IPlayerStatsProvider Resolve(BattleRosterRequest request) => provider;
    }

    private sealed class RecordingProvider : IPlayerStatsProvider
    {
        private readonly Func<List<Player>, Server, ApiResult<List<Player>>> resultFactory;

        public RecordingProvider(APIType type, Func<List<Player>, Server, ApiResult<List<Player>>> resultFactory)
        {
            Type = type;
            this.resultFactory = resultFactory;
        }

        public APIType Type { get; }
        public List<ProviderCall> Calls { get; } = new();

        public Task<ApiResult<List<Player>>> LoadAsync(
            BattleRosterRequest request,
            Server server,
            List<Player> players,
            CancellationToken cancellationToken)
        {
            Calls.Add(new ProviderCall(server, players, request.ForceRefresh));
            return Task.FromResult(resultFactory(players, server));
        }
    }

    private sealed record ProviderCall(Server Server, List<Player> Players, bool ForceRefresh);
}
