using System.IO;
using ApeRadar.History;
using ApeRadar.Models;
using ApeRadar.Services;
using ApeRadar.Utils;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ApeRadar.Tests;

[Trait("Category", "Smoke")]
public sealed class RosterLoadUseCaseTests
{
    [Theory]
    [InlineData("{broken")]
    [InlineData("""{"ASIA":"old"}""")]
    [InlineData("""{"ASIA":{"100":{"customMarker":[]}}}""")]
    public async Task UnreadableWatchListDoesNotBlockStatisticsOrTriggerNetworkRetries(string contents)
    {
        string path = Path.Combine(Path.GetTempPath(), $"ApeRadar.watch.{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, contents);
            var player = CreateLoadedPlayer("Self", "100", false);
            var coordinator = new StubRosterCoordinator(Task.FromResult(Result(player)));
            using var load = new RosterLoadUseCase(
                coordinator, _ => CreateArena("watch-test"), WatchListUtils.ReadWatchList,
                (_, _) => Task.CompletedTask, (_, _, _) => true);
            var command = CreateCommand("first", maximumRetryAttempts: 3) with { WatchListFilename = path };
            var result = Assert.IsType<RosterLoadExecution>(await load.LoadAsync(command));
            Assert.Single(coordinator.Requests);
            Assert.Same(player, Assert.Single(result.RosterResult.Players));
            Assert.False(result.RosterResult.IsFailed);
            Assert.True(result.WatchListUnavailable);
            Assert.NotNull(result.HistoryCapture);
            Assert.Equal(contents, File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task MissingServerAndLegacyNoteOnlyRowsKeepStatisticsAndLoadTheAvailableNote()
    {
        var self = CreateLoadedPlayer("Self", "100", false);
        var other = new Player("Other", "200", Server.NA, WatchStatus.NONE) { Relation = "2" };
        var coordinator = new StubRosterCoordinator(Task.FromResult(Result(self, other)));
        using var load = new RosterLoadUseCase(
            coordinator, _ => CreateArena("watch-test"),
            _ => JObject.Parse("""{"ASIA":{"100":{"note":"note-only"}}}"""),
            (_, _) => Task.CompletedTask, (_, _, _) => true);
        var result = Assert.IsType<RosterLoadExecution>(await load.LoadAsync(CreateCommand("first")));
        Assert.Single(coordinator.Requests);
        Assert.Equal(2, result.RosterResult.Players.Count);
        Assert.False(result.WatchListUnavailable);
        Assert.Equal("note-only", self.Note);
        Assert.Equal(WatchStatus.NONE, self.WatchStatus);
        Assert.Empty(other.Note);
    }

    [Fact]
    public async Task MetadataIsPublishedBeforeStatisticsAndFinalResultKeepsAnnotations()
    {
        TaskCompletionSource<BattleRosterLoadResult> statistics = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StubRosterCoordinator coordinator = new(statistics.Task);
        bool encounterMarkersApplied = false;
        using RosterLoadUseCase useCase = CreateUseCase(
            coordinator,
            _ => CreateArena("battle-1"),
            players =>
            {
                encounterMarkersApplied = true;
                Assert.Equal("arena:battle-1", players.BattleId);
            });
        RosterLoadMetadata? metadata = null;

        Task<RosterLoadExecution?> load = useCase.LoadAsync(CreateCommand("first"), metadataReady: value => metadata = value);

        Assert.NotNull(metadata);
        Assert.Equal("Self", Assert.Single(metadata.Players).Name);
        Assert.False(load.IsCompleted);

        Player loaded = CreateLoadedPlayer("Self", "100", isStale: false);
        statistics.SetResult(Result(loaded));
        RosterLoadExecution execution = Assert.IsType<RosterLoadExecution>(await load);

        Assert.True(encounterMarkersApplied);
        Assert.Equal("arena:battle-1", execution.BattleId);
        Player finalPlayer = Assert.Single(execution.RosterResult.Players);
        Assert.Equal(WatchStatus.POSITIVE, finalPlayer.WatchStatus);
        Assert.Equal("tracked", finalPlayer.Note);
        Assert.True(finalPlayer.IsCustomMarked);
        Assert.NotNull(execution.HistoryCapture);
    }

    [Fact]
    public async Task NewBattleSuppressesLateInitialResult()
    {
        TaskCompletionSource<BattleRosterLoadResult> firstInitial = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StubRosterCoordinator coordinator = new(
            firstInitial.Task,
            Task.FromResult(Result(CreateLoadedPlayer("Second", "200", isStale: false))));
        using RosterLoadUseCase useCase = CreateUseCase(
            coordinator,
            filename => CreateArena(filename == "second" ? "battle-2" : "battle-1"));

        Task<RosterLoadExecution?> firstLoad = useCase.LoadAsync(CreateCommand("first"));
        Task<RosterLoadExecution?> secondLoad = useCase.LoadAsync(CreateCommand("second"));
        RosterLoadExecution second = Assert.IsType<RosterLoadExecution>(await secondLoad);
        firstInitial.SetResult(Result(CreateLoadedPlayer("First", "100", isStale: false)));

        Assert.Null(await firstLoad);
        Assert.Equal("arena:battle-2", second.BattleId);
    }

    [Fact]
    public async Task NewBattleSuppressesLateBackgroundRefresh()
    {
        TaskCompletionSource<BattleRosterLoadResult> firstRefresh = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StubRosterCoordinator coordinator = new(
            Task.FromResult(Result(CreateLoadedPlayer("First", "100", isStale: true))),
            firstRefresh.Task,
            Task.FromResult(Result(CreateLoadedPlayer("Second", "200", isStale: false))));
        using RosterLoadUseCase useCase = CreateUseCase(
            coordinator,
            filename => CreateArena(filename == "second" ? "battle-2" : "battle-1"));

        Task<RosterLoadExecution?> staleLoad = useCase.LoadAsync(CreateCommand("first"));
        RosterLoadExecution stale = Assert.IsType<RosterLoadExecution>(await staleLoad);
        Assert.NotNull(stale.BackgroundRefresh);
        Task<RosterRefreshResult?> staleRefresh = stale.BackgroundRefresh.Start();

        RosterLoadExecution current = Assert.IsType<RosterLoadExecution>(await useCase.LoadAsync(CreateCommand("second")));
        Assert.Equal("arena:battle-2", current.BattleId);
        firstRefresh.SetResult(Result(CreateLoadedPlayer("First", "100", isStale: false)));
        Assert.Null(await staleRefresh);
    }

    [Fact]
    public async Task BackgroundRefreshUsesResolvedProviderAndPreservesLocalAnnotations()
    {
        Player stalePlayer = CreateLoadedPlayer("Self", "100", isStale: true);
        Player refreshedPlayer = CreateLoadedPlayer("Self", "100", isStale: false);
        refreshedPlayer.Battles = 321;
        StubRosterCoordinator coordinator = new(
            Task.FromResult(ResultWithProvider(APIType.WG_PUBLIC, stalePlayer)),
            Task.FromResult(Result(refreshedPlayer)));
        using RosterLoadUseCase useCase = CreateUseCase(coordinator, _ => CreateArena("battle-1"));

        RosterLoadExecution execution = Assert.IsType<RosterLoadExecution>(await useCase.LoadAsync(CreateCommand("first")));
        Assert.Single(coordinator.Requests);
        Assert.True(Assert.Single(execution.RosterResult.Players).IsDataStale);
        RosterRefreshResult refresh = Assert.IsType<RosterRefreshResult>(await execution.BackgroundRefresh!.Start());

        Assert.Equal(1, refresh.UpdatedCount);
        Player finalPlayer = Assert.Single(refresh.RosterResult.Players);
        Assert.Equal(321, finalPlayer.Battles);
        Assert.Equal("tracked", finalPlayer.Note);
        Assert.Equal(WatchStatus.POSITIVE, finalPlayer.WatchStatus);
        Assert.True(finalPlayer.IsCustomMarked);
        Assert.Equal(2, coordinator.Requests.Count);
        Assert.Equal(APIType.WG_PUBLIC, coordinator.Requests[1].ApiType);
        Assert.True(coordinator.Requests[1].ForceRefresh);
        Assert.Equal(stalePlayer.Identity, Assert.Single(coordinator.Requests[1].Entries));
    }

    [Fact]
    public async Task BackgroundRefreshOnlyRequestsExpiredPlayersAndKeepsUnmatchedOrFailedData()
    {
        var fresh = CreateLoadedPlayer("Other", "101", isStale: false);
        var stale = CreateLoadedPlayer("Self", "100", isStale: true);
        var failed = CreateLoadedPlayer("Enemy", "201", isStale: true);
        var retry = CreateLoadedPlayer("Enemy", "201", isStale: false);
        retry.IsDataFetchFailed = true;
        failed.Battles = 42;
        var update = CreateLoadedPlayer("Self", "100", isStale: false);
        update.Battles = 120;
        StubRosterCoordinator coordinator = new(Task.FromResult(Result(fresh, stale, failed)), Task.FromResult(Result(update, retry)));
        using var useCase = CreateUseCase(coordinator, _ => CreateArena("battle-1"));
        var first = (await useCase.LoadAsync(CreateCommand("first")))!;
        var task = first.BackgroundRefresh!.Start();
        Assert.Same(task, first.BackgroundRefresh.Start());
        var result = (await task)!;
        Assert.Equal(["100", "201"], coordinator.Requests[1].Entries.Select(x => x.AccountId));
        Assert.Equal(1, result.UpdatedCount);
        Assert.True(result.RosterResult.IsPartial);
        Assert.Equal(42, failed.Battles);
        Assert.True(failed.IsDataStale);
        Assert.Equal(120, stale.Battles);
        Assert.False(stale.IsDataStale);
        Assert.Equal("tracked", stale.Note);
    }

    [Theory]
    [InlineData(Server.EU, "4179601392")]
    [InlineData(Server.ASIA, "999")]
    public async Task UnrelatedBackgroundResultsLeaveTheCacheIntact(Server server, string ship)
    {
        var stale = CreateLoadedPlayer("Self", "100", isStale: true);
        stale.Battles = 123;
        Player unrelated = new("Self", server, "0", ship) { ID = "100", Battles = 567 };
        StubRosterCoordinator coordinator = new(Task.FromResult(Result(stale)), Task.FromResult(Result(unrelated)));
        using var useCase = CreateUseCase(coordinator, _ => CreateArena("battle-1"));
        var first = (await useCase.LoadAsync(CreateCommand("first")))!;
        var result = (await first.BackgroundRefresh!.Start())!;
        Assert.Equal(0, result.UpdatedCount);
        Assert.True(result.RosterResult.IsPartial);
        Assert.True(stale.IsDataStale);
        Assert.Equal(123, stale.Battles);
    }

    [Fact]
    public async Task TransientPreparationFailureRetriesButStableFileErrorDoesNot()
    {
        int reads = 0;
        int retries = 0;
        StubRosterCoordinator coordinator = new(Task.FromResult(Result(CreateLoadedPlayer("Self", "100", isStale: false))));
        using RosterLoadUseCase useCase = CreateUseCase(coordinator, _ =>
        {
            if (++reads == 1) throw new IOException("transient");
            return CreateArena("battle-1");
        });

        RosterLoadExecution retried = Assert.IsType<RosterLoadExecution>(await useCase.LoadAsync(
            CreateCommand("first", maximumRetryAttempts: 1),
            retrying: _ => retries++));

        Assert.Equal("arena:battle-1", retried.BattleId);
        Assert.Equal(2, reads);
        Assert.Equal(1, retries);

        int stableReads = 0;
        using RosterLoadUseCase stableFailure = CreateUseCase(coordinator, _ =>
        {
            stableReads++;
            throw new Exception("FileFormatIncorrect");
        });
        Exception error = await Assert.ThrowsAsync<Exception>(() => stableFailure.LoadAsync(CreateCommand("invalid", maximumRetryAttempts: 3)));

        Assert.Equal("FileFormatIncorrect", error.Message);
        Assert.Equal(1, stableReads);
    }

    [Fact]
    public async Task UnusableRosterMetadataDoesNotStartNetworkRequestsOrAutomaticRetries()
    {
        foreach (string field in new[] { "matchGroup", "dateTime", "vehicles" })
        {
            int reads = 0;
            StubRosterCoordinator coordinator = new();
            using var useCase = CreateUseCase(coordinator, _ =>
            {
                reads++;
                var arena = CreateArena("invalid");
                arena[field] = "";
                return arena;
            });
            var error = await Assert.ThrowsAsync<FileFormatException>(() =>
                useCase.LoadAsync(CreateCommand("invalid", maximumRetryAttempts: 3)));
            Assert.Equal("FileFormatIncorrect", error.Message);
            Assert.Equal(1, reads);
            Assert.Empty(coordinator.Requests);
        }
    }

    [Fact]
    public async Task SuccessfulNameRetrySurvivesLockedListAndKeepsOtherRowsIntact()
    {
        var unknown = CreateLoadedPlayer("Self", "-1", false);
        var resolved = CreateLoadedPlayer("Self", "100", false);
        var enemy = new Player("Enemy", "222", Server.EU, WatchStatus.POSITIVE) { Note = "kept" };
        var battle = new Battlefield("pvp", DateTimeOffset.Now, []) { Allies = [unknown], Enemies = [enemy] };
        var provider = new StubRosterCoordinator(Task.FromResult(Result(resolved)));
        using var load = CreateUseCase(provider, _ => throw new InvalidOperationException(), watch: _ => throw new IOException("locked"));
        var result = await load.RefreshPlayersAsync(battle, "selected", [unknown.Identity], CreateCommand("file"), CancellationToken.None);
        Assert.Equal(1, result.UpdatedCount);
        Assert.True(result.WatchListUnavailable);
        Assert.Same(resolved, result.RosterResult.Players[0]);
        Assert.Same(enemy, result.RosterResult.Players[1]);
        Assert.Equal("kept", enemy.Note);
        Assert.Single(provider.Requests);
    }

    [Fact]
    public async Task ResolvingAnUnknownNameAppliesAnnotationsWithoutRereadingTheBattleOrReplacingOtherRows()
    {
        var unknown = CreateLoadedPlayer("Self", "-1", isStale: false);
        unknown.IsDataFetchFailed = true;
        var other = new Player("Other", Server.EU, "2", "101") { ID = "101", Battles = 15 };
        var found = CreateLoadedPlayer("Self", "100", isStale: false);
        var battle = new Battlefield("pvp", DateTimeOffset.Now, []) { Allies = [unknown], Enemies = [other] };
        var coordinator = new StubRosterCoordinator(Task.FromResult(Result(found, other.Identity.CreatePlayer())));
        string? appliedTo = null;
        using var useCase = CreateUseCase(coordinator, _ => throw new InvalidOperationException(), encounter =>
        {
            Assert.Same(found, Assert.Single(encounter.Players));
            appliedTo = encounter.BattleId;
        });
        var result = await useCase.RefreshPlayersAsync(battle, "selected", [unknown.Identity],
            CreateCommand("file"), CancellationToken.None);
        Assert.Equal(unknown.Identity, Assert.Single(Assert.Single(coordinator.Requests).Entries));
        Assert.Equal("selected", appliedTo);
        Assert.Equal(1, result.UpdatedCount);
        Assert.Equal("tracked", found.Note);
        Assert.True(found.IsCustomMarked);
        Assert.Contains(found, result.RosterResult.Players);
        Assert.Contains(other, result.RosterResult.Players);
        Assert.Equal(15, other.Battles);
    }

    [Fact]
    public async Task HistoryCaptureBuildsTheExistingPendingBattleShape()
    {
        CapturingHistoryCoordinator coordinator = new();
        RosterHistoryCaptureService service = new(() => coordinator);
        Player self = CreateLoadedPlayer("Self", "100", isStale: false);
        self.Relation = "0";
        self.ShipName = "Yamato";
        self.ShipType = "Battleship";
        DateTimeOffset started = new(2026, 9, 29, 12, 0, 0, TimeSpan.Zero);
        RosterHistoryCaptureRequest request = new("arena:123", "pvp", started, "ocean", Server.ASIA, new[] { self });

        await service.CaptureAsync(request);

        BattleRecord battle = Assert.IsType<BattleRecord>(coordinator.Battle);
        Assert.Equal("arena:123", battle.BattleKey);
        Assert.Equal(BattleCompleteness.Pending, battle.Completeness);
        Assert.Equal(BattleMetricSource.MetadataOnly, battle.Source);
        Assert.Equal("WaitingForReplay", battle.StatusMessage);
        Assert.Equal("Yamato", battle.ShipName);
        Assert.Single(coordinator.Players!);
    }

    internal static RosterLoadUseCase CreateUseCase(
        StubRosterCoordinator coordinator,
        Func<string, JObject> arenaReader,
        Action<(IEnumerable<Player> Players, string BattleId, DateTimeOffset StartedAt)>? encounter = null,
        Func<string, JObject>? watch = null) =>
        new(
            coordinator,
            arenaReader,
            watch ?? (_ => JObject.Parse("""
                {"RU":{},"EU":{},"NA":{},"ASIA":{"100":{"name":"Self","status":"Positive","note":"tracked","customMarker":true}},"CN":{}}
                """)),
            (_, _) => Task.CompletedTask,
            (players, battleId, startedAt) =>
            {
                encounter?.Invoke((players, battleId, startedAt));
                return true;
            });

    private static RosterLoadCommand CreateCommand(string filename, int maximumRetryAttempts = 0) => new(
        filename,
        "C:\\Games\\WorldOfWarships",
        "ASIA",
        "RU",
        false,
        "VORTEX",
        maximumRetryAttempts,
        false,
        "WatchList.json");

    private static JObject CreateArena(string arenaId) => JObject.Parse($$"""
        {
          "arenaUniqueId": "{{arenaId}}",
          "matchGroup": "pvp",
          "dateTime": "29.09.2026 12:00:00",
          "mapName": "ocean",
          "playerName": "Self",
          "vehicles": [
            { "id": 101, "name": "Self", "relation": 0, "shipId": "4179601392" }
          ]
        }
        """);

    private static Player CreateLoadedPlayer(string name, string id, bool isStale) => new(name, Server.ASIA, "0", "4179601392")
    {
        ID = id,
        Battles = 100,
        IsDataStale = isStale
    };

    private static BattleRosterLoadResult Result(params Player[] players) => ResultWithProvider(APIType.VORTEX, players);

    private static BattleRosterLoadResult ResultWithProvider(APIType provider, params Player[] players) =>
        new(players, provider, 1, []);

    internal sealed class StubRosterCoordinator : IBattleRosterCoordinator
    {
        private readonly Queue<Task<BattleRosterLoadResult>> results;
        public List<BattleRosterRequest> Requests { get; } = new();

        public StubRosterCoordinator(params Task<BattleRosterLoadResult>[] results) => this.results = new Queue<Task<BattleRosterLoadResult>>(results);

        public Task<BattleRosterLoadResult> LoadAsync(BattleRosterRequest request, CancellationToken cancellationToken)
        {
            lock (results)
            {
                Requests.Add(request);
                return results.Dequeue();
            }
        }
    }

    private sealed class CapturingHistoryCoordinator : IBattleTrackingCoordinator
    {
        public IReplayMonitor ReplayMonitor { get; } = new NullReplayMonitor();
        public BattleRecord? Battle { get; private set; }
        public IReadOnlyCollection<BattlePlayerRecord>? Players { get; private set; }

        public Task InitializeAsync(string gamePath, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task CapturePreBattleAsync(BattleRecord battle, IReadOnlyCollection<BattlePlayerRecord> players, ShipStatSnapshot? snapshot, CancellationToken cancellationToken = default)
        {
            Battle = battle;
            Players = players;
            return Task.CompletedTask;
        }

        public Task<PendingCheckSummary> RetryPendingAsync(long? battleId = null, CancellationToken cancellationToken = default) => Task.FromResult(new PendingCheckSummary());
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NullReplayMonitor : IReplayMonitor
    {
        public event EventHandler<ReplayImportProgress>? ImportProgressChanged { add { } remove { } }
        public Task StartAsync(string gamePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ReplayImportProgress? Progress => null;
        public Task RetryFailedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void CancelImport() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
