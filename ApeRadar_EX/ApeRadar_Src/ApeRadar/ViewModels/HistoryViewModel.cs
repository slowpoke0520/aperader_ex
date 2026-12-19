using ApeRadar.History;
using ApeRadar.Utils;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Threading;

namespace ApeRadar.ViewModels
{
    internal enum HistorySampleTier { None, VerySmall, Short, Established }

    internal sealed partial class HistoryViewModel : INotifyPropertyChanged, IDisposable
    {
        private readonly IHistoryRepository repository;
        private readonly IHistoryAnalysisService analysis;
        private readonly ISessionAnalysisService sessionAnalysis;
        private readonly IImprovementInsightService insightService;
        private IBattleTrackingCoordinator coordinator;
        private readonly string chartFontFamily;
        private readonly HistoryAnalysisLoader analysisLoader;
        private HistoryAnalysisSnapshot? analysisSnapshot;
        private AnalysisKey? analysisKey;
        private int snapshotRecordCount;
        private sealed record AnalysisKey(string? Server, string? Account, string? Ship, DateTimeOffset? From,
            DateTimeOffset? To, string Metric, int Window, bool Experimental, IReadOnlyList<string>? MatchingShipIds, bool FavoritesOnly);

        private HistoryFilterOption? selectedServer;
        private HistoryFilterOption? selectedAccount;
        private HistoryFilterOption? selectedShip;
        private HistoryFilterOption? selectedMetric;
        private HistoryFilterOption? selectedRollingWindow;
        private DateTime? fromDate;
        private DateTime? toDate;
        private string? statusText;
        private string listStatus = "";
        private bool isBusy;
        private ISeries[] chartSeries = Array.Empty<ISeries>();
        private Axis[] chartXAxes = Array.Empty<Axis>();
        private Axis[] chartYAxes = Array.Empty<Axis>();
        private SessionRowViewModel? selectedSession;
        private HistoryRowViewModel? selectedSessionBattle;
        private HistoryRowViewModel? selectedBattle;
        private bool isBattleDetailOpen;
        private bool isBattleDetailLoading;
        private BattleReview? loadedBattleReview;
        private readonly Dictionary<long, BattleReview> reviewDrafts = new();
        private string reviewNote = "";
        private string battleDetailError = "";
        private bool isFavorite;
        private CancellationTokenSource? detailLoad;
        private int reloadVersion;
        private CancellationTokenSource? reloadCancellation;
        private int currentPage;
        private int totalPages = 1;
        private const int PageSize = 100;

        public HistoryViewModel(IHistoryRepository repository, IHistoryAnalysisService analysis, ISessionAnalysisService sessionAnalysis,
            IImprovementInsightService insightService, IBattleTrackingCoordinator coordinator, string chartFontFamily)
        {
            this.repository = repository;
            this.analysis = analysis;
            this.sessionAnalysis = sessionAnalysis;
            this.insightService = insightService;
            this.coordinator = coordinator;
            this.chartFontFamily = chartFontFamily;
            analysisLoader = new HistoryAnalysisLoader(repository, analysis, sessionAnalysis);
            MetricOptions.Add(new HistoryFilterOption { Value = "Winrate", Display = Resource("HistoryMetricWinrate", "Win rate") });
            MetricOptions.Add(new HistoryFilterOption { Value = "Damage", Display = Resource("HistoryMetricDamage", "Damage") });
            MetricOptions.Add(new HistoryFilterOption { Value = "Frags", Display = Resource("HistoryMetricFrags", "Frags") });
            MetricOptions.Add(new HistoryFilterOption { Value = "PR", Display = "PR" });
            MetricOptions.Add(new HistoryFilterOption { Value = "Survival", Display = Resource("HistoryMetricSurvival", "Survival rate") });
            MetricOptions.Add(new HistoryFilterOption { Value = "PotentialDamage", Display = Resource("HistoryMetricPotentialDamage", "Potential damage") });
            MetricOptions.Add(new HistoryFilterOption { Value = "SpottingDamage", Display = Resource("HistoryMetricSpottingDamage", "Spotting damage") });
            MetricOptions.Add(new HistoryFilterOption { Value = "DamagePerMinute", Display = Resource("HistoryMetricDamagePerMinute", "Damage/min") });
            if (Properties.Settings.Default.ShowExperimentalReplayMetrics)
            {
                MetricOptions.Add(new HistoryFilterOption { Value = "DamageTaken", Display = Resource("HistoryMetricDamageTakenExperimental", "Damage taken (experimental)") });
                MetricOptions.Add(new HistoryFilterOption { Value = "TradeRatio", Display = Resource("HistoryMetricTradeRatioExperimental", "Trade ratio (experimental)") });
            }
            coordinator.ReplayMonitor.ImportProgressChanged += ReplayMonitor_ImportProgressChanged;
            UpdateReplayProgress(coordinator.ReplayMonitor.Progress);
            foreach (string tag in new[] { "GoodPerformance", "EarlyDeath", "LowOpportunity", "Positioning", "Clutch", "ReviewReplay" })
                ReviewTags.Add(new ReviewTagOption(tag, Resource($"HistoryReviewTag{tag}", tag)));
            foreach (ReviewTagOption tag in ReviewTags) tag.PropertyChanged += ReviewTagChanged;
            InitializeHistoryCenterOptions();
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public ObservableCollection<HistoryFilterOption> Servers { get; } = new();
        public ObservableCollection<HistoryFilterOption> Accounts { get; } = new();
        public ObservableCollection<HistoryFilterOption> MetricOptions { get; } = new();
        public ObservableCollection<HistoryFilterOption> RollingWindowOptions { get; } = new();
        public ObservableCollection<HistoryRowViewModel> Rows { get; } = new();
        public ObservableCollection<SessionRowViewModel> Sessions { get; } = new();
        public ObservableCollection<HistoryRowViewModel> SessionBattles { get; } = new();
        public ObservableCollection<InsightRowViewModel> Insights { get; } = new();
        public ObservableCollection<DamageBreakdownRowViewModel> DamageBreakdowns { get; } = new();
        public bool HasBattlePlayers => AllyPlayers.Count > 0 || EnemyPlayers.Count > 0;
        public ObservableCollection<ReviewTagOption> ReviewTags { get; } = new();

        public HistoryFilterOption? SelectedServer { get => selectedServer; set => Set(ref selectedServer, value); }
        public HistoryFilterOption? SelectedAccount { get => selectedAccount; set => Set(ref selectedAccount, value); }
        public HistoryFilterOption? SelectedShip { get => selectedShip; set => Set(ref selectedShip, value); }
        public HistoryFilterOption? SelectedMetric
        {
            get => selectedMetric;
            set
            {
                bool wasRate = IsRateMetric;
                if (!Set(ref selectedMetric, value) || wasRate == IsRateMetric) return;
                if (IsRateMetric)
                {
                    SelectedRollingWindow = RollingWindowOptions.First(x => x.Value == "5");
                    RollingWindowOptions.Remove(perBattle);
                }
                else
                {
                    RollingWindowOptions.Insert(0, perBattle);
                    SelectedRollingWindow = perBattle;
                }
            }
        }
        public HistoryFilterOption? SelectedRollingWindow
        {
            get => selectedRollingWindow;
            set
            {
                if (IsRateMetric && value?.Value == "1") value = RollingWindowOptions.First(x => x.Value == "5");
                if (Set(ref selectedRollingWindow, value)) OnPropertyChanged(nameof(TrendCalculationHint));
            }
        }
        public DateTime? FromDate
        {
            get => fromDate;
            set { if (Set(ref fromDate, value)) OnPropertyChanged(nameof(DateRangeValid)); }
        }
        public DateTime? ToDate
        {
            get => toDate;
            set { if (Set(ref toDate, value)) OnPropertyChanged(nameof(DateRangeValid)); }
        }
        public bool DateRangeValid => !FromDate.HasValue || !ToDate.HasValue || FromDate.Value.Date <= ToDate.Value.Date;
        public string StatusText
        {
            get => statusText ?? (!IsBattleDetailOpen ? (sessionsActive ? SessionStats?.Hint ?? "" : listStatus) :
                !sessionsActive && SelectedBattle != null && !Rows.Contains(SelectedBattle)
                    ? Resource("HistoryOutsidePage", "This battle is outside the current page. Back returns to your filtered list.") : "");
            private set => Set(ref statusText, value);
        }
        public bool IsBusy
        {
            get => isBusy;
            private set { if (Set(ref isBusy, value)) OnPropertyChanged(nameof(CanRetryPending)); }
        }
        public ISeries[] ChartSeries { get => chartSeries; private set => Set(ref chartSeries, value); }
        public Axis[] ChartXAxes { get => chartXAxes; private set => Set(ref chartXAxes, value); }
        public Axis[] ChartYAxes { get => chartYAxes; private set => Set(ref chartYAxes, value); }
        public bool ShowExperimentalMetrics => Properties.Settings.Default.ShowExperimentalReplayMetrics;
        public SessionRowViewModel? SelectedSession
        {
            get => selectedSession;
            set { if (Set(ref selectedSession, value)) _ = LoadSelectedSessionAsync(value); }
        }
        public HistoryRowViewModel? SelectedSessionBattle { get => selectedSessionBattle; set => Set(ref selectedSessionBattle, value); }
        public HistoryRowViewModel? SelectedBattle
        {
            get => selectedBattle;
            set => SelectBattle(value, open: true);
        }

        private void SelectBattle(HistoryRowViewModel? row, bool open)
        {
            if (ReferenceEquals(selectedBattle, row))
            {
                IsBattleDetailOpen = open && row != null;
                if (IsBattleDetailOpen && HasBattleDetailError) StartDetailLoad(row);
                return;
            }
            Set(ref selectedBattle, row, nameof(SelectedBattle));
            OnPropertyChanged(nameof(HasSelectedBattle));
            IsBattleDetailOpen = open && row != null;
            OnPropertyChanged(nameof(StatusText));
            StartDetailLoad(row);
        }

        private void StartDetailLoad(HistoryRowViewModel? row)
        {
            detailLoad?.Cancel();
            BattleDetailError = "";
            IsBattleDetailLoading = row != null;
            ClearBattleDetails();
            OnPropertyChanged(nameof(CanEditBattleReview));
            OnPropertyChanged(nameof(CanSaveReview));
            BattleDetailLoadTask = row == null ? Task.CompletedTask : LoadBattleDetailsAsync(row);
        }

        internal Task RetryBattleDetailAsync()
        {
            if (HasBattleDetailError && IsBattleDetailOpen && SelectedBattle != null) StartDetailLoad(SelectedBattle);
            return BattleDetailLoadTask;
        }

        public string BattleDetailError
        {
            get => battleDetailError;
            private set { if (Set(ref battleDetailError, value)) OnPropertyChanged(nameof(HasBattleDetailError)); }
        }
        public bool HasBattleDetailError => BattleDetailError.Length > 0;
        public bool HasSelectedBattle => SelectedBattle != null;
        public bool IsBattleDetailOpen
        {
            get => isBattleDetailOpen;
            set { if (Set(ref isBattleDetailOpen, value)) OnPropertyChanged(nameof(StatusText)); }
        }
        public bool IsBattleDetailLoading
        {
            get => isBattleDetailLoading;
            private set
            {
                if (!Set(ref isBattleDetailLoading, value)) return;
                OnPropertyChanged(nameof(CanEditBattleReview));
                OnPropertyChanged(nameof(CanSaveReview));
            }
        }
        public bool CanEditBattleReview => HasSelectedBattle && !IsBattleDetailLoading && loadedBattleReview != null;
        internal Task BattleDetailLoadTask { get; private set; } = Task.CompletedTask;
        public string ReviewNote { get => reviewNote; set { if (Set(ref reviewNote, value)) QueueReviewDraft(); } }
        public bool IsFavorite { get => isFavorite; private set => Set(ref isFavorite, value); }

        public string RecordedBattlesText { get; private set; } = "0";
        public string WinrateText { get; private set; } = "—";
        public string AverageDamageText { get; private set; } = "—";
        public string AveragePrText { get; private set; } = "—";
        public double? AveragePrValue { get; private set; }
        public string BattleDetailAdvancedSummary { get; private set; } = "";
        public string BattleDamageSummary { get; private set; } = "";
        public string BattleDamageEmptyText { get; private set; } = "";
        public string ChartGuidanceText { get; private set; } = "";
        public string PrDataVersionText => PRUtils.GetExpectedValuesDateString();
        public string PageText => $"{CurrentPage + 1} / {TotalPages}";
        public int CurrentPage { get => currentPage; private set { if (Set(ref currentPage, value)) { OnPropertyChanged(nameof(PageText)); OnPropertyChanged(nameof(CanGoPrevious)); OnPropertyChanged(nameof(CanGoNext)); } } }
        public int TotalPages { get => totalPages; private set { if (Set(ref totalPages, value)) { OnPropertyChanged(nameof(PageText)); OnPropertyChanged(nameof(CanGoPrevious)); OnPropertyChanged(nameof(CanGoNext)); } } }
        public bool CanGoPrevious => CurrentPage > 0;
        public bool CanGoNext => CurrentPage + 1 < TotalPages;

        public async Task InitializeAsync(bool deferRecords = false)
        {
            IsBusy = true;
            try
            {
                await repository.InitializeAsync();
                await LoadServersAsync();
            }
            catch (Exception ex)
            {
                ReportLoadError(ex);
                IsBusy = false;
                throw;
            }
            ApplyDateRange("week");
            recordsDeferred = deferRecords;
            if (deferRecords) IsBusy = false;
            else await ReloadAsync();
        }

        public async Task RefreshDependentFiltersAsync(bool serverChanged)
        {
            if (serverChanged)
            {
                await LoadOptionsAsync(Accounts, await repository.GetAccountsAsync(SelectedServer?.Value), Resource("HistoryAllAccounts", "All accounts"));
                SelectedAccount = Accounts.FirstOrDefault();
            }
            await LoadShipFiltersAsync(keepShip: false);
            if (sessionsActive && !IsBattleDetailOpen)
            {
                recordsDeferred = true;
                await LoadSessionsAsync();
            }
            else await ReloadAsync();
        }

        public Task ReloadAsync(bool debounce = false) => ReloadCoreAsync(debounce, reuseAnalysis: false);

        private async Task ReloadCoreAsync(bool debounce, bool reuseAnalysis)
        {
            recordsDeferred = false;
            int version = Interlocked.Increment(ref reloadVersion);
            CancellationTokenSource cancellation = new();
            CancellationTokenSource? previous = reloadCancellation;
            reloadCancellation = cancellation;
            previous?.Cancel();
            previous?.Dispose();
            CancellationToken cancellationToken = cancellation.Token;
            // A refresh invalidates the snapshot even if an import changed the same query.
            if (!reuseAnalysis) { analysisSnapshot = null; analysisKey = null; }
            IsBusy = true;
            try
            {
                if (!DateRangeValid)
                {
                    StatusText = "";
                    return;
                }
                if (debounce) await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
                HistoryQuery query = new()
                {
                    Server = EmptyToNull(SelectedServer?.Value),
                    AccountId = EmptyToNull(SelectedAccount?.Value),
                    ShipId = EmptyToNull(SelectedShip?.Value),
                    MatchingShipIds = matchingShipIds,
                    From = FromDate.HasValue ? new DateTimeOffset(FromDate.Value.Date) : null,
                    To = ToDate.HasValue && ToDate.Value.Date < DateTime.MaxValue.Date
                        ? new DateTimeOffset(ToDate.Value.Date.AddDays(1)) : null,
                    SingleBattlesOnly = true,
                    FavoritesOnly = FavoritesOnly
                };
                string metricName = SelectedMetric?.Value ?? "Winrate";
                string metricDisplay = SelectedMetric?.Display ?? metricName;
                int window = TrendWindow;
                bool experimental = ShowExperimentalMetrics;
                AnalysisKey key = new(query.Server, query.AccountId, query.ShipId, query.From, query.To,
                    metricName, window, experimental, query.MatchingShipIds, query.FavoritesOnly);
                HistoryAnalysisSnapshot? snapshot = reuseAnalysis && key == analysisKey ? analysisSnapshot : null;
                int recordCount = snapshot != null ? snapshotRecordCount :
                    await Task.Run(() => repository.CountBattlesAsync(query, cancellationToken), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (version != reloadVersion) return;
                int pageCount = Math.Max(1, (int)Math.Ceiling(recordCount / (double)PageSize));
                int requestedPage = Math.Min(CurrentPage, pageCount - 1);
                HistoryQuery pageQuery = query with
                {
                    Limit = PageSize,
                    Offset = requestedPage * PageSize,
                    Descending = true
                };
                IReadOnlyList<BattleRecord> page = await Task.Run(() => repository.GetBattlesAsync(pageQuery, cancellationToken), cancellationToken);
                bool analysisChanged = snapshot == null;
                // Show the page first; large trend calculations do not hold the table blank.
                cancellationToken.ThrowIfCancellationRequested();
                if (version != reloadVersion) return;
                TotalPages = pageCount;
                CurrentPage = requestedPage;
                IReadOnlyDictionary<long,BattleReview> reviews = await repository.GetReviewSummariesAsync(page.Select(x=>x.Id),cancellationToken);
                if (version != reloadVersion) return;
                // An encounter or chart can open a battle outside the visible page.
                HistoryRowViewModel? original = SelectedBattle;
                HistoryRowViewModel? external = null;
                if (IsBattleDetailOpen && original != null && page.All(x => x.Id != original.Battle.Id))
                {
                    external = await ReadSingleBattleAsync(original.Battle.Id, cancellationToken);
                    if (version != reloadVersion) return;
                }
                long? selectedId = SelectedBattle?.Battle.Id;
                bool detailWasOpen = IsBattleDetailOpen;
                Rows.Clear();
                foreach (BattleRecord battle in page)
                {
                    var row = new HistoryRowViewModel(battle, analysis.CalculateBattlePr(battle));
                    row.ApplyReview(reviews.GetValueOrDefault(battle.Id));
                    Rows.Add(row);
                }
                var replacement = selectedId.HasValue ? Rows.FirstOrDefault(x => x.Battle.Id == selectedId.Value) : null;
                if (detailWasOpen && ReferenceEquals(SelectedBattle, original)) replacement ??= external;
                SelectBattle(replacement, detailWasOpen);
                listStatus = string.Format(Resource("HistoryLoadedStatus", "Loaded {0} records"), recordCount)
                    + (TotalPages > 1 ? $" · {PageText}" : "");
                statusText = null;
                OnPropertyChanged(nameof(StatusText));
                if (analysisChanged)
                {
                    snapshot = await analysisLoader.LoadAsync(query, metricName, window, experimental, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (version != reloadVersion) return;
                    analysisSnapshot = snapshot;
                    analysisKey = key;
                    snapshotRecordCount = recordCount;
                    ApplySummary(snapshot.Summary);
                    ApplyChart(snapshot.Points, metricName, metricDisplay);
                    ApplyMetricSamples(snapshot.Summary);
                }
                await LoadApiIntervalsAsync(query, cancellationToken, version);
                if (version == reloadVersion) UpdateRecordsState(failed: false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (version == reloadVersion) ReportLoadError(ex);
            }
            finally
            {
                if (version == reloadVersion) IsBusy = false;
            }
        }

        public void ResetPage() => CurrentPage = 0;

        public async Task PreviousPageAsync()
        {
            if (!CanGoPrevious) return;
            CurrentPage--;
            await ReloadCoreAsync(debounce: false, reuseAnalysis: true);
        }

        public async Task NextPageAsync()
        {
            if (!CanGoNext) return;
            CurrentPage++;
            await ReloadCoreAsync(debounce: false, reuseAnalysis: true);
        }

        internal void UseCoordinator(IBattleTrackingCoordinator current)
        {
            if (ReferenceEquals(coordinator, current)) return;
            if (checkCancellation != null)
            {
                checkCancellation.Cancel();
                statusText = null;
                OnPropertyChanged(nameof(StatusText));
            }
            scanCancellation?.Cancel();
            coordinator.ReplayMonitor.ImportProgressChanged -= ReplayMonitor_ImportProgressChanged;
            coordinator = current;
            coordinator.ReplayMonitor.ImportProgressChanged += ReplayMonitor_ImportProgressChanged;
            UpdateReplayProgress(current.ReplayMonitor.Progress);
        }

        public async Task ClearAsync()
        {
            SelectedBattle = null;
            await FlushReviewDraftsAsync();
            await repository.DeleteAllAsync();
            reviewDrafts.Clear();
            await LoadServersAsync();
            await RefreshAllAsync();
        }

        public async Task RefreshAllAsync()
        {
            await LoadShipFiltersAsync(keepShip: true);
            await ReloadAsync();
            await LoadSessionsAsync();
        }

        public void OpenDataDirectory()
        {
            string directory = System.IO.Path.GetDirectoryName(repository.DatabasePath)!;
            System.IO.Directory.CreateDirectory(directory);
            Process.Start(new ProcessStartInfo { FileName = "explorer.exe", ArgumentList = { directory }, UseShellExecute = true });
        }

        private void ReportLoadError(Exception exception)
        {
            ReportError(exception);
            UpdateRecordsState(failed: true);
        }

        public void ReportError(Exception exception) =>
            StatusText = string.Format(Resource("HistoryLoadFailed", "Unable to load history: {0}"), exception.Message);

        public Task SaveReviewAsync()
        {
            if (!CanSaveReview || SelectedBattle == null) return Task.CompletedTask;
            return activeReviewSave = SaveCurrentReviewAsync(SelectedBattle);
        }

        private async Task SaveCurrentReviewAsync(HistoryRowViewModel row)
        {
            long id = row.Battle.Id;
            var review = CurrentReview(id);
            savingReview = true;
            OnPropertyChanged(nameof(CanSaveReview));
            try
            {
                await FlushDraftBatchAsync();
                await repository.SaveBattleReviewAsync(review);
                row.ApplyReview(review);
                OtherRecordRow(row)?.ApplyReview(review);
                if (SelectedBattle?.Battle.Id == id && CanEditBattleReview)
                {
                    loadedBattleReview = review;
                    if (ReviewsEqual(CurrentReview(id), review))
                        ReviewFeedback = Resource("HistoryReviewSaved", "Review saved.");
                }
                if (reviewDrafts.TryGetValue(id, out var draft))
                {
                    if (ReviewsEqual(draft, review)) reviewDrafts.Remove(id);
                    else QueueCapturedDraft(draft);
                }
            }
            catch (Exception ex)
            {
                LogUtils.WriteError("Could not save battle review.", ex);
                var message = string.Format(Resource("HistoryReviewSaveFailed", "Review not saved. Try again. {0}"), ex.Message);
                if (SelectedBattle?.Battle.Id == id && IsBattleDetailOpen) ReviewFeedback = message;
                else StatusText = message;
            }
            finally
            {
                savingReview = false;
                OnPropertyChanged(nameof(CanSaveReview));
            }
        }

        private BattleReview CurrentReview(long battleId) => new()
        {
            BattleId = battleId, IsFavorite = IsFavorite, Note = ReviewNote,
            Tags = ReviewTags.Where(x => x.IsSelected).Select(x => x.Key).ToList()
        };

        private static bool ReviewsEqual(BattleReview left, BattleReview right) =>
            left.IsFavorite == right.IsFavorite && left.Note == right.Note &&
            new HashSet<string>(left.Tags, StringComparer.Ordinal).SetEquals(right.Tags);

        public async Task MergeSessionsAsync(IEnumerable<SessionRowViewModel> selected)
        {
            long[] ids = selected.Select(x => x.Session.Id).Distinct().ToArray();
            if (ids.Length < 2) return;
            try
            {
                await repository.MergeSessionsAsync(ids);
                await LoadSessionsAsync();
                StatusText = Resource("HistorySessionsMerged", "Sessions merged.");
            }
            catch (Exception ex) { StatusText = string.Format(Resource("HistorySessionEditFailed", "Unable to edit sessions: {0}"), ex.Message); }
        }

        public async Task SplitSelectedSessionAsync()
        {
            if (SelectedSession == null || SelectedSessionBattle == null) return;
            try
            {
                await repository.SplitSessionAsync(SelectedSession.Session.Id, SelectedSessionBattle.Battle.Id);
                await LoadSessionsAsync();
                StatusText = Resource("HistorySessionSplit", "Session split.");
            }
            catch (Exception ex) { StatusText = string.Format(Resource("HistorySessionEditFailed", "Unable to edit sessions: {0}"), ex.Message); }
        }

        private async Task LoadBattleDetailsAsync(HistoryRowViewModel row)
        {
            using var source = new CancellationTokenSource();
            detailLoad = source;
            var token = source.Token;
            long id = row.Battle.Id;
            try
            {
                var advanced = await repository.GetAdvancedMetricsAsync([id], token);
                advanced.TryGetValue(id, out var metric);
                var breakdowns = await repository.GetDamageBreakdownsAsync(id, token);
                var players = await repository.GetBattlePlayersAsync(id, token);
                var review = await repository.GetBattleReviewAsync(id, token);
                token.ThrowIfCancellationRequested();
                var storedDraft = await repository.GetReviewDraftAsync(id, token);
                var pending = row.Battle.Completeness == BattleCompleteness.Complete
                    ? null : await repository.GetPendingCheckAsync(id, token);
                token.ThrowIfCancellationRequested();

                BattleDamageEmptyText = !ShowExperimentalMetrics && breakdowns.Any(x => x.Availability == MetricAvailability.Experimental)
                    ? Resource("HistoryDamageDetailsHidden", "This battle's damage breakdown is experimental and currently hidden. Enable experimental replay metrics in Settings → Advanced to view it.")
                    : Resource("HistoryNoDamageDetails", "No damage breakdown was saved for this battle. Some replays cannot provide this data.");
                foreach (BattleDamageBreakdown item in breakdowns)
                {
                    if (item.Availability == MetricAvailability.Unavailable) continue;
                    if (item.Availability == MetricAvailability.Experimental && !ShowExperimentalMetrics) continue;
                    DamageBreakdowns.Add(new DamageBreakdownRowViewModel(item));
                }
                foreach (BattlePlayerRecord player in players)
                {
                    (player.Relation is "0" or "1" ? AllyPlayers : EnemyPlayers).Add(new BattlePlayerRowViewModel(player));
                }
                OnPropertyChanged(nameof(HasBattlePlayers));
                loadedBattleReview = review ?? new BattleReview { BattleId = row.Battle.Id };
                BattleReview displayedReview = reviewDrafts.TryGetValue(row.Battle.Id, out BattleReview? draft) ? draft : storedDraft ?? loadedBattleReview;
                IsFavorite = displayedReview.IsFavorite;
                ReviewNote = displayedReview.Note;
                foreach (ReviewTagOption tag in ReviewTags) tag.IsSelected = displayedReview.Tags.Contains(tag.Key, StringComparer.Ordinal);
                foreach (string tag in displayedReview.Tags.Where(x => ReviewTags.All(t => t.Key != x)))
                    AddReviewTagOption(tag, tag, true);
                if (!ReviewsEqual(displayedReview, loadedBattleReview))
                    ReviewFeedback = Resource("HistoryDraftRestored", "Your last draft was restored.");
                ApplyDetailMetrics(row, metric);
                SetPendingCheck(pending);
                OnPropertyChanged(nameof(BattleDamageEmptyText));
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;
                ClearBattleDetails();
                BattleDetailError = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
            }
            finally
            {
                if (ReferenceEquals(source, detailLoad))
                {
                    detailLoad = null;
                    if (!token.IsCancellationRequested) IsBattleDetailLoading = false;
                }
            }
        }

        private void ClearBattleDetails()
        {
            SetPendingCheck(null);
            loadedBattleReview = null;
            DamageBreakdowns.Clear();
            AllyPlayers.Clear(); EnemyPlayers.Clear();
            OnPropertyChanged(nameof(HasBattlePlayers));
            foreach (ReviewTagOption tag in ReviewTags.ToArray())
            {
                if (builtInReviewTags.Contains(tag.Key)) tag.IsSelected = false;
                else { tag.PropertyChanged -= ReviewTagChanged; ReviewTags.Remove(tag); }
            }
            ReviewNote = "";
            CustomReviewTag = "";
            ReviewFeedback = "";
            IsFavorite = false;
            ApplyDetailMetrics(null, null);
            BattleDamageEmptyText = "";
            OnPropertyChanged(nameof(BattleDamageEmptyText));
        }

        private static string FormatDuration(double? seconds) => seconds.HasValue && double.IsFinite(seconds.Value) && seconds.Value >= 0 && seconds.Value <= 3600
            ? $"{(int)(seconds.Value / 60):00}:{(int)(seconds.Value % 60):00}" : "-";

        private async Task LoadServersAsync()
        {
            await LoadOptionsAsync(Servers, await repository.GetServersAsync(), Resource("HistoryAllServers", "All servers"));
            BattleRecord? recent = !string.IsNullOrEmpty(preferredServer) && !string.IsNullOrEmpty(preferredAccount)
                ? null : (await repository.GetBattlesAsync(new HistoryQuery { Descending = true, Limit = 1, SingleBattlesOnly = true })).FirstOrDefault();
            SelectedServer = Servers.FirstOrDefault(x => x.Value == preferredServer) ?? Servers.FirstOrDefault(x => x.Value == recent?.Server) ?? Servers.FirstOrDefault();
            await LoadOptionsAsync(Accounts, await repository.GetAccountsAsync(EmptyToNull(SelectedServer?.Value)), Resource("HistoryAllAccounts", "All accounts"));
            SelectedAccount = Accounts.FirstOrDefault(x => x.Value == preferredAccount) ?? Accounts.FirstOrDefault(x => x.Value == recent?.AccountId) ?? Accounts.FirstOrDefault();
            await LoadShipFiltersAsync(keepShip: false);
        }

        private static Task LoadOptionsAsync(ObservableCollection<HistoryFilterOption> target, IReadOnlyList<HistoryFilterOption> values, string allLabel)
        {
            target.Clear();
            target.Add(new HistoryFilterOption { Value = "", Display = allLabel });
            foreach (HistoryFilterOption value in values.Where(x => !string.IsNullOrWhiteSpace(x.Value))) target.Add(value);
            return Task.CompletedTask;
        }

        private void ApplySummary(HistorySummary summary)
        {
            RecordedBattlesText = summary.RecordedBattles.ToString(CultureInfo.CurrentCulture);
            WinrateText = summary.Winrate?.ToString("P1") ?? "—";
            AverageDamageText = summary.AverageDamage?.ToString("N0") ?? "—";
            AveragePrText = summary.AveragePr?.ToString("0") ?? "—";
            AveragePrValue = summary.AveragePr;
            OnPropertyChanged(nameof(RecordedBattlesText)); OnPropertyChanged(nameof(WinrateText));
            OnPropertyChanged(nameof(AverageDamageText));
            OnPropertyChanged(nameof(AveragePrText)); OnPropertyChanged(nameof(AveragePrValue));
            OnPropertyChanged(nameof(PrDataVersionText));
        }

        private void ApplyChart(IReadOnlyList<HistoryTrendPoint> points, string metric, string metricDisplay)
        {
            ChartGuidanceText = points.Count switch
            {
                < 3 => Resource("HistoryChartNeedThree", "Fewer than 3 valid points are available, so no trend line is drawn."),
                < 10 => string.Format(Resource("HistoryChartShortSample", "Only {0} valid points are available. This curve is highly volatile and is for reference only."), points.Count),
                _ => ""
            };
            OnPropertyChanged(nameof(ChartGuidanceText));
            ChartSeries = !ShouldRenderTrend(points.Count)
                ? Array.Empty<ISeries>()
                : new ISeries[]
                {
                    new LineSeries<HistoryTrendPoint>
                    {
                        Values = points,
                        Mapping = (history, point) =>
                        {
                            point.PrimaryValue = history.Value;
                            point.SecondaryValue = history.Index;
                        },
                        TooltipLabelFormatter = point => FormatChartValue(metric, point.PrimaryValue),
                        GeometrySize = 6,
                        Stroke = new SolidColorPaint(SKColor.Parse("#225FC3")) { StrokeThickness = 2 },
                        GeometryStroke = new SolidColorPaint(SKColor.Parse("#225FC3")) { StrokeThickness = 2 },
                        GeometryFill = new SolidColorPaint(SKColors.White),
                        LineSmoothness = points.Count < 6 ? 0 : 0.25,
                        Fill = null,
                        Name = metricDisplay
                    }
                };
            ChartXAxes = new[]
            {
                new Axis
                {
                    Labels = points.Select(x => x.Label).ToArray(),
                    LabelsRotation = 25,
                    TextSize = 12,
                    LabelsPaint = CreateChartTextPaint()
                }
            };
            ChartYAxes = new[]
            {
                new Axis
                {
                    TextSize = 12,
                    Labeler = metric is "Winrate" or "Survival" ? value => value.ToString("P0") :
                        metric == "TradeRatio" ? value => value.ToString("0.00") : value => value.ToString("0"),
                    LabelsPaint = CreateChartTextPaint()
                }
            };
        }

        private SolidColorPaint CreateChartTextPaint() => new()
        {
            Color = ChartUtils.AxisTextColor,
            FontFamily = chartFontFamily
        };

        private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
        internal static HistorySampleTier ClassifySample(int battleCount) => battleCount switch
        {
            <= 0 => HistorySampleTier.None,
            < 5 => HistorySampleTier.VerySmall,
            < 20 => HistorySampleTier.Short,
            _ => HistorySampleTier.Established
        };

        private static string FormatChartValue(string metric, double value) =>
            metric is "Winrate" or "Survival"
                ? value.ToString("P1", CultureInfo.CurrentCulture)
                : metric == "TradeRatio"
                    ? value.ToString("0.00", CultureInfo.CurrentCulture)
                    : value.ToString("0", CultureInfo.CurrentCulture);
        internal static bool ShouldRenderTrend(int validPointCount) => validPointCount >= 3;
        private static string Resource(string key, string fallback) => Application.Current?.TryFindResource(key) as string ?? fallback;
        private bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value; OnPropertyChanged(name); return true;
        }
        private void OnPropertyChanged([CallerMemberName] string name = "") => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        public void Dispose()
        {
            ++sessionsVersion;
            sessionLoad?.Cancel();
            comparisonLoad?.Cancel();
            scanCancellation?.Cancel();
            checkCancellation?.Cancel();
            detailLoad?.Cancel();
            Interlocked.Increment(ref reloadVersion);
            reloadCancellation?.Cancel();
            reloadCancellation?.Dispose();
            reloadCancellation = null;
            coordinator.ReplayMonitor.ImportProgressChanged -= ReplayMonitor_ImportProgressChanged;
        }
    }

    internal sealed partial class HistoryRowViewModel : INotifyPropertyChanged
    {
        public HistoryRowViewModel(BattleRecord battle, double? pr)
        {
            Battle = battle;
            StartedAt = battle.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            MapName = HistoryMapNameLocalizer.GetDisplayName(battle.MapName);
            ShipName = battle.ShipName;
            Result = LocalizeResult(battle.Result); Damage = battle.Damage?.ToString("N0") ?? "—";
            Frags = battle.Frags?.ToString("0") ?? "—"; Pr = pr?.ToString("0") ?? "—";
            ResultValue = battle.Result;
            PrValue = pr;
        }
        public BattleRecord Battle { get; }
        public string StartedAt { get; }
        public string DetailTitle => string.IsNullOrWhiteSpace(MapName) ? StartedAt : $"{StartedAt} · {MapName}";
        public string MapName { get; }
        public string ShipName { get; }
        public string Result { get; }
        public BattleResult ResultValue { get; }
        public string Damage { get; }
        public string Frags { get; }
        public string Pr { get; }
        public double? PrValue { get; }
        public string SourceDetail
        {
            get
            {
                string text = LocalizeSource(Battle.Source) + " · " + LocalizeCompleteness(Battle.Completeness);
                if (Battle.BattleCount > 1)
                    text += Environment.NewLine + string.Format(Resource("HistorySourceIntervalHint", "Combined totals from {0} battles, not individual battle results."), Battle.BattleCount);
                if (Battle.Source == BattleMetricSource.ApiExact && !string.IsNullOrWhiteSpace(Battle.ReplayHash))
                    text += " · " + Resource("HistorySourceCombined", "API + Replay");
                return text;
            }
        }

        private static string LocalizeResult(BattleResult value) => Resource($"HistoryResult{value}", value.ToString());
        private static string LocalizeSource(BattleMetricSource value) => Resource($"HistorySource{value}", value.ToString());
        private static string LocalizeCompleteness(BattleCompleteness value) => Resource($"HistoryCompleteness{value}", value.ToString());
        private static string Resource(string key, string fallback) => Application.Current?.TryFindResource(key) as string ?? fallback;
    }

    internal sealed class DamageBreakdownRowViewModel
    {
        public DamageBreakdownRowViewModel(BattleDamageBreakdown value)
        {
            Direction = value.Direction switch
            {
                DamageDirection.Dealt => Resource("HistoryDamageDealt", "Dealt"),
                DamageDirection.Received => Resource("HistoryDamageReceived", "Received"),
                DamageDirection.Spotting => Resource("HistoryDamageSpotting", "Spotting"),
                _ => "-"
            };
            Type = value.Category == DamageCategory.Unknown ? $"{Resource("HistoryRawDamageType", "Type")} #{value.RawTypeCode}" : value.Category.ToString();
            Damage = value.Damage.ToString("0");
            Quality = value.Availability == MetricAvailability.Experimental ? Resource("HistoryExperimental", "Experimental") : Resource("HistoryStable", "Stable");
        }
        public string Direction { get; }
        public string Type { get; }
        public string Damage { get; }
        public string Quality { get; }
        private static string Resource(string key, string fallback) => Application.Current?.TryFindResource(key) as string ?? fallback;
    }

    internal sealed class BattlePlayerRowViewModel
    {
        public string PlayerKey { get; }
        public bool CanOpenEncounter { get; }
        public BattlePlayerRowViewModel(BattlePlayerRecord value)
        {
            PlayerKey = value.PlayerKey;
            CanOpenEncounter = value.Relation is "1" or "2" && PlayerEncounter.ValidPlayer(value.PlayerKey, value.AccountId);
            Relation = value.Relation == "0" ? Resource("HistorySelf", "Self") : value.Relation == "1" ? Resource("EncounterAlly", "Ally") : Resource("EncounterEnemy", "Enemy");
            PrValue = value.AccountPr;
            Player = value.AccountName; Ship = value.ShipName; ShipType = value.ShipType;
            Winrate = value.AccountWinrate?.ToString("P2") ?? "-";
            Pr = value.AccountPr?.ToString("0") ?? "-";
        }
        public string Relation { get; }
        public double? PrValue { get; }
        public string Player { get; }
        public string Ship { get; }
        public string ShipType { get; }
        public string Winrate { get; }
        public string Pr { get; }
        private static string Resource(string key, string fallback) => Application.Current?.TryFindResource(key) as string ?? fallback;
    }

    internal sealed class ReviewTagOption : INotifyPropertyChanged
    {
        private bool isSelected;
        public ReviewTagOption(string key, string display) { Key = key; Display = display; }
        public string Key { get; }
        public string Display { get; }
        public bool IsSelected
        {
            get => isSelected;
            set { if (isSelected == value) return; isSelected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
