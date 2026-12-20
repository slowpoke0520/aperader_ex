using ApeRadar.History;
using ApeRadar.ViewModels;
using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace ApeRadar.Tests;

[Trait("Category", "Smoke")]
public sealed class HistoryPagingTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Paging_ReadsOnlyThePageAndKeepsSummaryAndTrend()
    {
        ReadRepository repository = new();
        using HistoryViewModel vm = CreateViewModel(repository);
        await vm.ReloadAsync();
        Assert.Equal(100, vm.Rows.Count);
        Assert.Equal(3, vm.TotalPages);
        var originalSeries = vm.ChartSeries;
        string summary = vm.RecordedBattlesText;
        await vm.NextPageAsync();
        await vm.NextPageAsync();
        await vm.PreviousPageAsync();
        Assert.Equal(1, repository.AllReads);
        Assert.Equal(1, repository.CountReads);
        Assert.Equal(4, repository.PageReads);
        Assert.Same(originalSeries, vm.ChartSeries);
        Assert.Equal(summary, vm.RecordedBattlesText);
        Assert.Equal("2 / 3", vm.PageText);
        Assert.Equal(140, vm.Rows[0].Battle.Id);
        Assert.False(vm.IsBusy);

        // Explicit refresh must see an import into an otherwise identical query.
        repository.Records.Add(Record(241));
        await vm.ReloadAsync();
        Assert.Equal(2, repository.AllReads);
        Assert.Equal(2, repository.CountReads);
        Assert.Equal("241", vm.RecordedBattlesText);
    }

    [Fact]
    public async Task FilterAndMetricChanges_CannotReuseAPreviousQuerySnapshot()
    {
        ReadRepository repository = new();
        using HistoryViewModel vm = CreateViewModel(repository);
        await vm.ReloadAsync();
        vm.SelectedServer = new HistoryFilterOption { Value = "EU", Display = "EU" };
        // Even if a navigation event follows a selection, key matching prevents reuse.
        await vm.NextPageAsync();
        Assert.Empty(vm.Rows);
        Assert.Equal(1, vm.TotalPages);
        Assert.Equal("0", vm.RecordedBattlesText);
        Assert.Equal(2, repository.AllReads);
        Assert.Empty(vm.ChartSeries);

        vm.SelectedServer = null;
        vm.SelectedMetric = vm.MetricOptions.Single(x => x.Value == "Damage");
        await vm.ReloadAsync();
        Assert.Equal(3, repository.AllReads);
        Assert.Equal("240", vm.RecordedBattlesText);
        Assert.Single(vm.ChartSeries);
    }

    [Fact]
    public async Task LateCancelledAnalysis_DoesNotOverwriteNewFilterOrBusyState()
    {
        ReadRepository repository = new();
        using HistoryViewModel vm = CreateViewModel(repository);
        repository.HoldAllReads = true;
        Task oldLoad = vm.ReloadAsync();
        await repository.AllReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.SelectedServer = new HistoryFilterOption { Value = "EU", Display = "EU" };
        repository.HoldAllReads = false;
        await vm.ReloadAsync();
        Assert.False(vm.IsBusy);
        string newestStatus = vm.StatusText;
        repository.ReleaseAllRead.SetResult(); // simulates a provider ignoring cancellation
        await oldLoad;
        Assert.Equal("0", vm.RecordedBattlesText);
        Assert.Empty(vm.Rows);
        Assert.Empty(vm.ChartSeries);
        Assert.Equal(newestStatus, vm.StatusText);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task TenThousandRecords_AnalysisRunsOnceAcrossTenPages()
    {
        ReadRepository repository = new(10_000);
        using HistoryViewModel vm = CreateViewModel(repository);
        Stopwatch timer = Stopwatch.StartNew();
        await vm.ReloadAsync();
        long initialMs = timer.ElapsedMilliseconds;
        timer.Restart();
        for (int i = 0; i < 10; i++) await vm.NextPageAsync();
        output.WriteLine($"10,000 history records: initial query/analysis {initialMs} ms; 10 pages {timer.ElapsedMilliseconds} ms; all reads {repository.AllReads}; page reads {repository.PageReads}.");
        Assert.Equal(1, repository.AllReads);
        Assert.Equal(1, repository.CountReads);
        Assert.Equal(11, repository.PageReads);
        Assert.Equal(100, vm.Rows.Count);
        Assert.Equal(100, vm.TotalPages);
    }

    [Fact]
    public async Task Refresh_KeepsSelectedBattleAndCollapsedDetail_FilterClearsSelection()
    {
        ReadRepository repository = new();
        using HistoryViewModel vm = CreateViewModel(repository);
        await vm.ReloadAsync();
        Assert.False(vm.IsBattleDetailOpen);
        vm.SelectedBattle = vm.Rows[10];
        await vm.BattleDetailLoadTask;
        long selectedId = vm.SelectedBattle.Battle.Id;
        vm.IsBattleDetailOpen = false;
        await vm.ReloadAsync();
        await vm.BattleDetailLoadTask;
        Assert.Equal(selectedId, vm.SelectedBattle!.Battle.Id);
        Assert.False(vm.IsBattleDetailOpen);
        Assert.Equal($"Review {selectedId}", vm.ReviewNote);

        vm.SelectedServer = new HistoryFilterOption { Value = "EU", Display = "EU" };
        await vm.ReloadAsync();
        Assert.Null(vm.SelectedBattle);
        Assert.False(vm.IsBattleDetailOpen);
        Assert.False(vm.CanEditBattleReview);
        Assert.Empty(vm.ReviewNote);
    }

    [Fact]
    public async Task RapidSelection_DoesNotApplyEarlierDetailOrSaveBeforeItLoads()
    {
        ReadRepository repository = new() { HeldReviewId = 240 };
        using HistoryViewModel vm = CreateViewModel(repository);
        await vm.ReloadAsync();
        vm.SelectedBattle = vm.Rows[0];
        Task earlierDetail = vm.BattleDetailLoadTask;
        Assert.True(vm.IsBattleDetailLoading);
        Assert.False(vm.CanEditBattleReview);
        await vm.SaveReviewAsync();
        Assert.Equal(0, repository.ReviewWrites);
        vm.SelectedBattle = vm.Rows[1];
        await vm.BattleDetailLoadTask;
        Assert.True(vm.CanEditBattleReview);
        Assert.Equal("Review 239", vm.ReviewNote);
        repository.ReleaseReview.SetResult(new BattleReview { BattleId = 240, Note = "Old review" });
        await earlierDetail;
        Assert.Equal("Review 239", vm.ReviewNote);
        Assert.Equal(239, vm.SelectedBattle!.Battle.Id);
        Assert.False(vm.IsBattleDetailLoading);
    }

    [Fact]
    public async Task ReviewDraft_SurvivesSelectionChangesAndRefreshWithoutWriting()
    {
        ReadRepository repository = new();
        using HistoryViewModel vm = CreateViewModel(repository);
        await vm.ReloadAsync();
        vm.SelectedBattle = vm.Rows[0];
        await vm.BattleDetailLoadTask;
        vm.ReviewNote = "Unsaved notes";
        await vm.ToggleFavoriteAsync();
        vm.ReviewTags[0].IsSelected = true;
        vm.SelectedBattle = vm.Rows[1];
        await vm.BattleDetailLoadTask;
        Assert.Equal("Review 239", vm.ReviewNote);
        vm.SelectedBattle = vm.Rows[0];
        await vm.BattleDetailLoadTask;
        await vm.ReloadAsync();
        await vm.BattleDetailLoadTask;
        Assert.Equal("Unsaved notes", vm.ReviewNote);
        Assert.True(vm.IsFavorite);
        Assert.True(vm.ReviewTags[0].IsSelected);
        Assert.Equal(0, repository.ReviewWrites);
    }

    [Fact]
    public async Task FailedDetailLoad_CannotOverwriteStoredReviewWithEmptyFields()
    {
        ReadRepository repository = new() { FailReviewRead = true };
        using HistoryViewModel vm = CreateViewModel(repository);
        await vm.ReloadAsync();
        vm.SelectedBattle = vm.Rows[0];
        await vm.BattleDetailLoadTask;
        Assert.False(vm.IsBattleDetailLoading);
        Assert.False(vm.CanEditBattleReview);
        await vm.SaveReviewAsync();
        Assert.Equal(0, repository.ReviewWrites);
        Assert.Contains("Review read failed", vm.BattleDetailError);
        repository.FailReviewRead = false;
        await vm.RetryBattleDetailAsync();
        Assert.True(vm.CanEditBattleReview);
        Assert.Equal("Review 240", vm.ReviewNote);
        Assert.Empty(vm.BattleDetailError);
        Assert.Equal(1, repository.PageReads);
    }

    [Fact]
    public async Task ReturningToAFailedBattleRetriesOnlyThatRow()
    {
        var repository = new ReadRepository { FailReviewRead = true };
        using var vm = CreateViewModel(repository);
        await vm.ReloadAsync();
        vm.SelectedBattle = vm.Rows[0];
        await vm.BattleDetailLoadTask;
        Assert.False(vm.CanEditBattleReview);
        vm.IsBattleDetailOpen = false;
        repository.FailReviewRead = false;
        vm.SelectedBattle = vm.Rows[0];
        await vm.BattleDetailLoadTask;
        Assert.True(vm.IsBattleDetailOpen);
        Assert.True(vm.CanEditBattleReview);
        Assert.Equal("Review 240", vm.ReviewNote);
        Assert.Equal(1, repository.PageReads);
    }

    private sealed class ReviewRepository : ReadRepository
    {
        public List<BattleReview> Drafts { get; } = [];
        public TaskCompletionSource Saving { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource DraftDuringSave { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool FailDraft;
        public override Task SaveReviewDraftAsync(BattleReview draft, CancellationToken cancellationToken = default)
        {
            if (FailDraft) throw new IOException("Draft write failed");
            Drafts.Add(draft);
            if (Saving.Task.IsCompleted && !Resume.Task.IsCompleted) DraftDuringSave.TrySetResult();
            return Task.CompletedTask;
        }
        public override async Task SaveBattleReviewAsync(BattleReview review, CancellationToken cancellationToken = default)
        {
            ReviewWrites++;
            Saving.TrySetResult();
            await Resume.Task;
            // Like SQLite, a committed review clears this battle's draft.
            Drafts.RemoveAll(draft => draft.BattleId == review.BattleId);
        }
    }

    [Fact]
    public async Task RapidEditsKeepOnlyTheLatestDraftForEachBattleAndFlushOnClose()
    {
        var repository = new ReviewRepository();
        var vm = CreateViewModel(repository);
        await vm.ReloadAsync();
        vm.SelectedBattle = vm.Rows[0];
        await vm.BattleDetailLoadTask;
        for (int i = 0; i < 100; i++) vm.ReviewNote = $"Note {i}";
        vm.CustomReviewTag = "unfinished";
        vm.SelectedBattle = vm.Rows[1];
        await vm.BattleDetailLoadTask;
        Assert.Empty(vm.CustomReviewTag);
        vm.ReviewNote = "Last edit";
        vm.Dispose();
        await vm.FlushReviewDraftsAsync();
        Assert.Equal("Note 99", repository.Drafts.Last(d => d.BattleId == 240).Note);
        Assert.Equal("Last edit", repository.Drafts.Last(d => d.BattleId == 239).Note);
        output.WriteLine($"101 edits across two battles produced {repository.Drafts.Count} draft writes.");
        Assert.InRange(repository.Drafts.Count, 2, 3);
        Assert.Equal(0, repository.ReviewWrites);
    }

    [Fact]
    public async Task SavingTwiceDoesNotOverwriteAnEditThatArrivedDuringSave()
    {
        var repository = new ReviewRepository();
        using var vm = CreateViewModel(repository);
        await vm.ReloadAsync();
        vm.SelectedBattle = vm.Rows[0];
        await vm.BattleDetailLoadTask;
        vm.ReviewNote = "Save this";
        Task saving = vm.SaveReviewAsync();
        await repository.Saving.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.ReviewNote = "Newer draft";
        Task repeat = vm.SaveReviewAsync();
        repository.Resume.SetResult();
        await Task.WhenAll(saving, repeat);
        await vm.FlushReviewDraftsAsync();
        Assert.Equal(1, repository.ReviewWrites);
        Assert.Equal("Newer draft", repository.Drafts.Last().Note);
        Assert.Equal("Newer draft", vm.ReviewNote);
        Assert.DoesNotContain("Review saved", vm.StatusText);
    }

    [Fact]
    public async Task ClosingDuringSaveWaitsAndPreservesAnEditBackToTheOldValue()
    {
        var repository = new ReviewRepository();
        using var vm = CreateViewModel(repository);
        await vm.ReloadAsync();
        vm.SelectedBattle = vm.Rows[0];
        await vm.BattleDetailLoadTask;
        string original = vm.ReviewNote;
        vm.ReviewNote = "Save this";
        Task saving = vm.SaveReviewAsync();
        await repository.Saving.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.ReviewNote = original;
        vm.SelectedBattle = vm.Rows[1];
        await repository.DraftDuringSave.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.Dispose();
        Task closing = vm.FlushReviewDraftsAsync();
        bool waitedForSave = !closing.IsCompleted;
        repository.Resume.TrySetResult();
        await Task.WhenAll(saving, closing).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(waitedForSave);
        Assert.Equal(original, repository.Drafts.Last(draft => draft.BattleId == 240).Note);
    }

    [Fact]
    public async Task FailedDraftCanBeWrittenAgainWithoutLosingTheNote()
    {
        var repository = new ReviewRepository { FailDraft = true };
        using var vm = CreateViewModel(repository);
        await vm.ReloadAsync();
        vm.SelectedBattle = vm.Rows[0];
        await vm.BattleDetailLoadTask;
        vm.ReviewNote = "Keep this";
        await Assert.ThrowsAsync<IOException>(vm.FlushReviewDraftsAsync);
        Assert.Equal("Keep this", vm.ReviewNote);
        repository.FailDraft = false;
        await vm.FlushReviewDraftsAsync();
        Assert.Equal("Keep this", Assert.Single(repository.Drafts).Note);
    }

    [Fact]
    public async Task HiddenExperimentalDamage_IsExplainedRatherThanReportedAsMissing()
    {
        bool previous = ApeRadar.Properties.Settings.Default.ShowExperimentalReplayMetrics;
        try
        {
            ApeRadar.Properties.Settings.Default.ShowExperimentalReplayMetrics = false;
            ReadRepository repository = new();
            repository.DamageDetails.Add(new BattleDamageBreakdown { Damage = 12000, Availability = MetricAvailability.Experimental });
            using HistoryViewModel vm = CreateViewModel(repository);
            await vm.ReloadAsync();
            vm.SelectedBattle = vm.Rows[0];
            await vm.BattleDetailLoadTask;
            Assert.Empty(vm.DamageBreakdowns);
            Assert.Contains("experimental", vm.BattleDamageEmptyText, StringComparison.OrdinalIgnoreCase);
            vm.SelectedBattle = null;
            ApeRadar.Properties.Settings.Default.ShowExperimentalReplayMetrics = true;
            vm.SelectedBattle = vm.Rows[0];
            await vm.BattleDetailLoadTask;
            Assert.Single(vm.DamageBreakdowns);
        }
        finally { ApeRadar.Properties.Settings.Default.ShowExperimentalReplayMetrics = previous; }
    }

    [Fact]
    public async Task AnalysisCancellation_StopsTheCumulativeCurve()
    {
        var records = Enumerable.Range(1, 10_000).Select(Record).ToArray();
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => new HistoryAnalysisService().CalculateTrend(records, "Damage", 0, cancellation.Token));
        SessionAnalysisService advanced = new(new HistoryAnalysisService());
        Assert.Throws<OperationCanceledException>(() => advanced.CalculateAdvancedTrend(records,
            new Dictionary<long, BattleAdvancedMetrics>(), "PotentialDamage", 0, false, cancellation.Token));
        await Task.CompletedTask;
    }

    private static HistoryViewModel CreateViewModel(ReadRepository repository)
    {
        HistoryAnalysisService analysis = new();
        return new(repository, analysis, new SessionAnalysisService(analysis),
            new ImprovementInsightService(analysis), new IdleTrackingCoordinator(), "Microsoft YaHei");
    }

    internal static BattleRecord Record(int id) => new()
    {
        Id = id, BattleKey = $"battle-{id}", Server = "ASIA", AccountId = "1", AccountName = "Tester",
        ShipId = "101", ShipName = "A long ship name", ShipType = "Battleship",
        StartedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(id),
        BattleCount = 1, WinCount = id % 2, Damage = 90_000 + id, Frags = 1,
        Source = BattleMetricSource.ApiExact, Completeness = BattleCompleteness.Complete
    };

    internal class ReadRepository : HistoryReadTestRepository
    {
        public List<BattleRecord> Records { get; }
        public int AllReads, PageReads, CountReads, AdvancedReads;
        public bool HoldAllReads;
        public long? HeldReviewId;
        public int ReviewWrites;
        public bool FailReviewRead;
        public List<BattleDamageBreakdown> DamageDetails { get; } = new();
        public Dictionary<long, BattleAdvancedMetrics> AdvancedMetrics { get; } = new();
        public TaskCompletionSource<BattleReview?> ReleaseReview { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseAllRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ReadRepository(int count = 240) => Records = Enumerable.Range(1, count).Select(Record).ToList();
        public override Task<IReadOnlyDictionary<long, BattleAdvancedMetrics>> GetAdvancedMetricsAsync(IEnumerable<long> battleIds, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref AdvancedReads);
            return Task.FromResult<IReadOnlyDictionary<long, BattleAdvancedMetrics>>(AdvancedMetrics.Where(x => battleIds.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value));
        }
        public override Task<IReadOnlyList<BattleDamageBreakdown>> GetDamageBreakdownsAsync(long battleId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BattleDamageBreakdown>>(DamageDetails);
        public override Task<IReadOnlyList<BattlePlayerRecord>> GetBattlePlayersAsync(long battleId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BattlePlayerRecord>>(Array.Empty<BattlePlayerRecord>());
        public override Task<BattleReview?> GetBattleReviewAsync(long battleId, CancellationToken cancellationToken = default) =>
            FailReviewRead ? Task.FromException<BattleReview?>(new IOException("Review read failed")) :
            battleId == HeldReviewId ? ReleaseReview.Task : Task.FromResult<BattleReview?>(new BattleReview { BattleId = battleId, Note = $"Review {battleId}" });
        public override Task SaveBattleReviewAsync(BattleReview review, CancellationToken cancellationToken = default)
        {
            ReviewWrites++;
            return Task.CompletedTask;
        }
        private IEnumerable<BattleRecord> Query(HistoryQuery query) => Records.Where(x =>
            (string.IsNullOrEmpty(query.Server) || x.Server == query.Server) &&
            (string.IsNullOrEmpty(query.ShipId) || x.ShipId == query.ShipId));
        public override Task<int> CountBattlesAsync(HistoryQuery query, CancellationToken cancellationToken = default)
        {
            CountReads++;
            return Task.FromResult(Query(query).Count());
        }
        public override async Task<IReadOnlyList<BattleRecord>> GetBattlesAsync(HistoryQuery query, CancellationToken cancellationToken = default)
        {
            var result = (query.Descending ? Query(query).OrderByDescending(x => x.StartedAt) : Query(query).OrderBy(x => x.StartedAt)).ToArray();
            if (query.Limit is int limit)
            {
                PageReads++;
                return result.Skip(query.Offset).Take(limit).ToArray();
            }
            AllReads++;
            if (HoldAllReads) { AllReadStarted.TrySetResult(); await ReleaseAllRead.Task; }
            return result;
        }
    }

    internal sealed class IdleTrackingCoordinator : IBattleTrackingCoordinator, IReplayMonitor
    {
        public IReplayMonitor ReplayMonitor => this;
        public event EventHandler<ReplayImportProgress>? ImportProgressChanged { add { } remove { } }
        public Task InitializeAsync(string gamePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CapturePreBattleAsync(BattleRecord battle, IReadOnlyCollection<BattlePlayerRecord> players, ShipStatSnapshot? snapshot, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<PendingCheckSummary> RetryPendingAsync(long? battleId = null, CancellationToken cancellationToken = default) => Task.FromResult(new PendingCheckSummary());
        public Task StartAsync(string gamePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ReplayImportProgress? Progress => null;
        public Task RetryFailedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void CancelImport() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
