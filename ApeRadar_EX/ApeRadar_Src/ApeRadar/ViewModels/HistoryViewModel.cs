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
        private string battleDetailShipName = "";
        private string battleDetailShipType = "";
        private bool isFavorite;
        private int sessionLoadVersion;
        private int battleDetailLoadVersion;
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
        public ObservableCollection<BattlePlayerRowViewModel> BattlePlayers { get; } = new();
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
            get => statusText ?? (!IsBattleDetailOpen ? listStatus :
                SelectedBattle != null && !Rows.Contains(SelectedBattle)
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
        public SessionRowViewModel? SelectedSession { get => selectedSession; set { if (Set(ref selectedSession, value)) _ = LoadSelectedSessionAsync(value, ++sessionLoadVersion); } }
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
                return;
            }
            KeepReviewDraft();
            Set(ref selectedBattle, row, nameof(SelectedBattle));
            OnPropertyChanged(nameof(HasSelectedBattle));
            IsBattleDetailOpen = open && row != null;
            OnPropertyChanged(nameof(StatusText));
            IsBattleDetailLoading = row != null;
            ClearBattleDetails();
            OnPropertyChanged(nameof(CanEditBattleReview));
            BattleDetailLoadTask = LoadBattleDetailsAsync(row, ++battleDetailLoadVersion);
        }
        public bool HasSelectedBattle => SelectedBattle != null;
        public bool IsBattleDetailOpen
        {
            get => isBattleDetailOpen;
            set { if (Set(ref isBattleDetailOpen, value)) OnPropertyChanged(nameof(StatusText)); }
        }
        public bool IsBattleDetailLoading
        {
            get => isBattleDetailLoading;
            private set { if (Set(ref isBattleDetailLoading, value)) OnPropertyChanged(nameof(CanEditBattleReview)); }
        }
        public bool CanEditBattleReview => HasSelectedBattle && !IsBattleDetailLoading && loadedBattleReview != null;
        internal Task BattleDetailLoadTask { get; private set; } = Task.CompletedTask;
        public string ReviewNote { get => reviewNote; set { if (Set(ref reviewNote, value)) QueueReviewDraft(); } }
        public bool IsFavorite { get => isFavorite; set => Set(ref isFavorite, value); }

        public string RecordedBattlesText { get; private set; } = "0";
        public string WinrateText { get; private set; } = "—";
        public string AverageDamageText { get; private set; } = "—";
        public double? AverageDamageRatingValue { get; private set; }
        public string AverageFragsText { get; private set; } = "-";
        public double? AverageFragsRatingValue { get; private set; }
        public string AveragePrText { get; private set; } = "—";
        public double? AveragePrValue { get; private set; }
        public string CompletenessText { get; private set; } = "0%";
        public string CurrentSessionTitle { get; private set; } = "-";
        public string CurrentSessionBattlesText { get; private set; } = "0";
        public string CurrentSessionResultLabel { get; private set; } = "-";
        public string CurrentSessionWinrateText { get; private set; } = "-";
        public string CurrentSessionSampleText { get; private set; } = "-";
        public string CurrentSessionSampleHint { get; private set; } = "";
        public string CurrentSessionDamageText { get; private set; } = "-";
        public string CurrentSessionPrText { get; private set; } = "-";
        public string CurrentSessionSurvivalText { get; private set; } = "-";
        public string CurrentSessionPotentialText { get; private set; } = "-";
        public string CurrentSessionPendingText { get; private set; } = "0";
        public string BattleDetailTitle { get; private set; } = "-";
        public string BattleDetailShipName { get => battleDetailShipName; private set => Set(ref battleDetailShipName, value); }
        public string BattleDetailShipType { get => battleDetailShipType; private set => Set(ref battleDetailShipType, value); }
        public string BattleDetailMetrics { get; private set; } = "-";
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

        public async Task InitializeAsync()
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
            await ReloadAsync();
            await LoadSessionsAsync();
        }

        public async Task RefreshDependentFiltersAsync(bool serverChanged)
        {
            if (serverChanged)
            {
                await LoadOptionsAsync(Accounts, await repository.GetAccountsAsync(SelectedServer?.Value), Resource("HistoryAllAccounts", "All accounts"));
                SelectedAccount = Accounts.FirstOrDefault();
            }
            await LoadShipFiltersAsync(keepShip: false);
            await ReloadAsync();
            await LoadSessionsAsync();
        }

        public Task ReloadAsync(bool debounce = false) => ReloadCoreAsync(debounce, reuseAnalysis: false);

        private async Task ReloadCoreAsync(bool debounce, bool reuseAnalysis)
        {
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
                IReadOnlyDictionary<long, BattleAdvancedMetrics> advanced = snapshot?.Advanced ??
                    (HistoryAnalysisLoader.RequiresAdvancedMetrics(metricName)
                        ? await repository.GetAdvancedMetricsAsync(page.Select(x => x.Id), cancellationToken)
                        : new Dictionary<long, BattleAdvancedMetrics>());
                cancellationToken.ThrowIfCancellationRequested();
                if (version != reloadVersion) return;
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
                    Rows.Add(new HistoryRowViewModel(
                        battle,
                        analysis.CalculateBattlePr(battle),
                        analysis.CalculateBattleDamageRating(battle),
                        analysis.CalculateBattleFragsRating(battle),
                        advanced.TryGetValue(battle.Id, out BattleAdvancedMetrics? metric) ? metric : null,
                        ShowExperimentalMetrics));
                }
                foreach (HistoryRowViewModel row in Rows) row.ApplyReview(reviews.GetValueOrDefault(row.Battle.Id));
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
            checkCancellation?.Cancel();
            coordinator.ReplayMonitor.ImportProgressChanged -= ReplayMonitor_ImportProgressChanged;
            coordinator = current;
            coordinator.ReplayMonitor.ImportProgressChanged += ReplayMonitor_ImportProgressChanged;
        }

        public async Task RetryFailedReplaysAsync()
        {
            StatusText = Resource("HistoryRetryReplayStarted", "Replay rescan started.");
            await coordinator.ReplayMonitor.RetryFailedAsync();
        }

        public void CancelReplayImport()
        {
            coordinator.ReplayMonitor.CancelImport();
            StatusText = Resource("HistoryImportCancelled", "Replay import paused; it will resume next time ApeRadar starts.");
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

        public async Task SaveReviewAsync()
        {
            if (!CanEditBattleReview || SelectedBattle == null) return;
            HistoryRowViewModel row = SelectedBattle;
            BattleReview review = CurrentReview(row.Battle.Id);
            await FlushReviewDraftsAsync();
            await repository.SaveBattleReviewAsync(review);
            row.ApplyReview(review);
            if (ReferenceEquals(row, SelectedBattle) && ReviewsEqual(CurrentReview(review.BattleId),review))
            {
                reviewDrafts.Remove(review.BattleId);
                loadedBattleReview = review;
            }
            else if (reviewDrafts.TryGetValue(review.BattleId, out BattleReview? draft) && ReviewsEqual(draft, review))
                reviewDrafts.Remove(review.BattleId);
            else if (reviewDrafts.TryGetValue(review.BattleId, out BattleReview? newer))
            {
                if (ReferenceEquals(row,SelectedBattle)) loadedBattleReview = review;
                QueueCapturedDraft(newer);
            }
            StatusText = Resource("HistoryReviewSaved", "Review saved.");
        }

        private BattleReview CurrentReview(long battleId) => new()
        {
            BattleId = battleId, IsFavorite = IsFavorite, Note = ReviewNote,
            Tags = ReviewTags.Where(x => x.IsSelected).Select(x => x.Key).ToList()
        };

        private void KeepReviewDraft()
        {
            if (SelectedBattle == null || loadedBattleReview == null || IsBattleDetailLoading) return;
            BattleReview draft = CurrentReview(SelectedBattle.Battle.Id);
            if (ReviewsEqual(draft, loadedBattleReview))
            {
                reviewDrafts.Remove(draft.BattleId);
                return;
            }
            else reviewDrafts[draft.BattleId] = draft;
            QueueReviewDraft();
        }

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

        private async Task LoadSessionsAsync()
        {
            long? selectedId = SelectedSession?.Session.Id;
            IReadOnlyList<BattleSession> values = await repository.GetSessionsAsync(EmptyToNull(SelectedServer?.Value), EmptyToNull(SelectedAccount?.Value));
            Sessions.Clear();
            foreach (BattleSession session in values) Sessions.Add(new SessionRowViewModel(session));
            SelectedSession = Sessions.FirstOrDefault(x => x.Session.Id == selectedId) ?? Sessions.FirstOrDefault();
            if (SelectedSession == null) ClearSessionDisplay();
        }

        private async Task LoadSelectedSessionAsync(SessionRowViewModel? selected, int version)
        {
            if (selected == null)
            {
                if (version == sessionLoadVersion) ClearSessionDisplay();
                return;
            }
            try
            {
                BattleSession session = selected.Session;
                IReadOnlyList<BattleRecord> battles = await repository.GetSessionBattlesAsync(session.Id);
                IReadOnlyDictionary<long, BattleAdvancedMetrics> advanced = await repository.GetAdvancedMetricsAsync(battles.Select(x => x.Id));
                SessionSummary summary = sessionAnalysis.CalculateSession(session, battles, advanced, ShowExperimentalMetrics);
                IReadOnlyList<BattleRecord> baseline = await repository.GetBattlesAsync(new HistoryQuery
                {
                    Server = session.Server,
                    AccountId = session.AccountId,
                    To = session.StartedAt
                });
                IReadOnlyDictionary<long, BattleAdvancedMetrics> baselineAdvanced = await repository.GetAdvancedMetricsAsync(baseline.Select(x => x.Id));
                IReadOnlyList<ImprovementInsight> insights = insightService.CreateInsights(battles, advanced, baseline, baselineAdvanced, ShowExperimentalMetrics);
                if (version != sessionLoadVersion || !ReferenceEquals(selected, SelectedSession)) return;

                SelectedSessionBattle = null;
                ApplyCurrentSession(summary);
                SessionBattles.Clear();
                foreach (BattleRecord battle in battles)
                    SessionBattles.Add(new HistoryRowViewModel(battle, analysis.CalculateBattlePr(battle), analysis.CalculateBattleDamageRating(battle),
                        analysis.CalculateBattleFragsRating(battle), advanced.TryGetValue(battle.Id, out BattleAdvancedMetrics? metric) ? metric : null, ShowExperimentalMetrics));
                Insights.Clear();
                foreach (ImprovementInsight insight in insights)
                    Insights.Add(new InsightRowViewModel(insight));
            }
            catch (Exception ex)
            {
                StatusText = string.Format(Resource("HistoryLoadFailed", "Unable to load history: {0}"), ex.Message);
            }
        }

        private async Task LoadBattleDetailsAsync(HistoryRowViewModel? row, int version)
        {
            if (row == null)
            {
                if (version == battleDetailLoadVersion) ClearBattleDetails();
                return;
            }
            try
            {
                IReadOnlyDictionary<long, BattleAdvancedMetrics> advanced = await repository.GetAdvancedMetricsAsync(new[] { row.Battle.Id });
                advanced.TryGetValue(row.Battle.Id, out BattleAdvancedMetrics? metric);
                IReadOnlyList<BattleDamageBreakdown> breakdowns = await repository.GetDamageBreakdownsAsync(row.Battle.Id);
                IReadOnlyList<BattlePlayerRecord> players = await repository.GetBattlePlayersAsync(row.Battle.Id);
                BattleReview? review = await repository.GetBattleReviewAsync(row.Battle.Id);
                BattleReview? storedDraft = await repository.GetReviewDraftAsync(row.Battle.Id);
                var pending = row.Battle.Completeness == BattleCompleteness.Complete
                    ? null : await repository.GetPendingCheckAsync(row.Battle.Id);
                if (version != battleDetailLoadVersion || !ReferenceEquals(row, SelectedBattle)) return;

                ClearBattleDetails();
                BattleDetailTitle = string.IsNullOrWhiteSpace(row.MapName) ? row.StartedAt : $"{row.StartedAt} · {row.MapName}";
                BattleDetailShipName = row.ShipName;
                BattleDetailShipType = row.ShipType;
                BattleDetailMetrics = FormatBattleMetrics(row, metric);
                List<string> advancedParts = new();
                bool showSurvival = metric != null && (metric.SurvivalAvailability == MetricAvailability.Stable ||
                    ShowExperimentalMetrics && metric.SurvivalAvailability == MetricAvailability.Experimental);
                if (showSurvival && metric?.Survived.HasValue == true)
                    advancedParts.Add(metric.Survived.Value ? Resource("HistorySurvived", "Survived") : Resource("HistorySunk", "Sunk"));
                if (metric?.SpottingDamage.HasValue == true && (metric.SpottingDamageAvailability == MetricAvailability.Stable ||
                    ShowExperimentalMetrics && metric.SpottingDamageAvailability == MetricAvailability.Experimental))
                    advancedParts.Add($"{Resource("HistoryMetricSpottingDamage", "Spotting damage")}: {metric.SpottingDamage:N0}");
                int headlineCount = advancedParts.Count;
                double? survivalTime = metric == null ? null : SessionAnalysisService.MetricValue(row.Battle, metric, "SurvivalTime", ShowExperimentalMetrics);
                if (survivalTime.HasValue)
                    advancedParts.Add($"{Resource("HistorySurvivalTime", "Survival time")}: {FormatDuration(survivalTime)}");
                if (metric?.PotentialDamage.HasValue == true && (metric.PotentialDamageAvailability == MetricAvailability.Stable ||
                    ShowExperimentalMetrics && metric.PotentialDamageAvailability == MetricAvailability.Experimental))
                    advancedParts.Add($"{Resource("HistoryMetricPotentialDamage", "Potential damage")}: {metric.PotentialDamage:N0}");
                if (ShowExperimentalMetrics && metric?.DamageTaken.HasValue == true &&
                    metric.DamageTakenAvailability is MetricAvailability.Stable or MetricAvailability.Experimental)
                {
                    advancedParts.Add($"{Resource("HistoryMetricDamageTakenExperimental", "Damage taken (experimental)")}: {metric.DamageTaken:N0}");
                    double? ratio = SessionAnalysisService.MetricValue(row.Battle, metric, "TradeRatio", true);
                    advancedParts.Add($"{Resource("HistoryMetricTradeRatioExperimental", "Trade ratio (experimental)")}: {ratio?.ToString("0.00") ?? "-"}");
                }
                BattleDetailAdvancedSummary = string.Join(" · ", advancedParts);
                BattleDamageSummary = string.Join(" · ", advancedParts.Skip(headlineCount));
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
                    BattlePlayerRowViewModel playerRow = new(player);
                    BattlePlayers.Add(playerRow);
                    (player.Relation is "0" or "1" ? AllyPlayers : EnemyPlayers).Add(playerRow);
                }
                loadedBattleReview = review ?? new BattleReview { BattleId = row.Battle.Id };
                BattleReview displayedReview = reviewDrafts.TryGetValue(row.Battle.Id, out BattleReview? draft) ? draft : storedDraft ?? loadedBattleReview;
                IsFavorite = displayedReview.IsFavorite;
                ReviewNote = displayedReview.Note;
                foreach (ReviewTagOption tag in ReviewTags) tag.IsSelected = displayedReview.Tags.Contains(tag.Key, StringComparer.Ordinal);
                foreach (string tag in displayedReview.Tags.Where(x => ReviewTags.All(t => t.Key != x)))
                    AddReviewTagOption(tag, tag, true);
                ApplyDetailMetrics(row, metric);
                SetPendingCheck(pending);
                OnPropertyChanged(nameof(BattleDetailTitle));
                OnPropertyChanged(nameof(BattleDetailMetrics));
                OnPropertyChanged(nameof(BattleDetailAdvancedSummary)); OnPropertyChanged(nameof(BattleDamageSummary));
                OnPropertyChanged(nameof(BattleDamageEmptyText));
            }
            catch (Exception ex)
            {
                if (version == battleDetailLoadVersion)
                    StatusText = string.Format(Resource("HistoryLoadFailed", "Unable to load history: {0}"), ex.Message);
            }
            finally
            {
                if (version == battleDetailLoadVersion)
                {
                    IsBattleDetailLoading = false;
                    OnPropertyChanged(nameof(CanEditBattleReview));
                }
            }
        }

        private void ClearBattleDetails()
        {
            SetPendingCheck(null);
            loadedBattleReview = null;
            DamageBreakdowns.Clear();
            BattlePlayers.Clear();
            AllyPlayers.Clear(); EnemyPlayers.Clear();
            foreach (ReviewTagOption tag in ReviewTags.ToArray())
            {
                if (builtInReviewTags.Contains(tag.Key)) tag.IsSelected = false;
                else { tag.PropertyChanged -= ReviewTagChanged; ReviewTags.Remove(tag); }
            }
            ReviewNote = "";
            IsFavorite = false;
            BattleDetailTitle = "-";
            BattleDetailShipName = "";
            BattleDetailShipType = "";
            BattleDetailMetrics = "-";
            BattleDetailAdvancedSummary = "";
            BattleDamageSummary = "";
            DetailSpottingDamage = "—";
            BattleDamageEmptyText = "";
            OnPropertyChanged(nameof(BattleDetailTitle));
            OnPropertyChanged(nameof(BattleDetailMetrics));
            OnPropertyChanged(nameof(BattleDetailAdvancedSummary)); OnPropertyChanged(nameof(BattleDamageSummary));
            OnPropertyChanged(nameof(DetailSpottingDamage));
            OnPropertyChanged(nameof(BattleDamageEmptyText));
        }

        internal void ApplyCurrentSession(SessionSummary summary)
        {
            HistorySummary metrics = summary.Metrics;
            int total = metrics.RecordedBattles;
            int resolved = summary.Battles.Where(x => x.WinCount.HasValue).Sum(x => Math.Max(1, x.BattleCount));
            int wins = (int)Math.Round(summary.Battles.Where(x => x.WinCount.HasValue).Sum(x => x.WinCount ?? 0), MidpointRounding.AwayFromZero);
            int nonWins = Math.Max(0, resolved - wins);
            int pending = Math.Max(0, total - resolved);
            CurrentSessionTitle = $"{summary.Session.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm} · {summary.Session.AccountName}";
            CurrentSessionBattlesText = total.ToString(CultureInfo.CurrentCulture);
            CurrentSessionResultLabel = total is > 0 and < 5
                ? Resource("HistorySessionObservedResults", "Observed results")
                : Resource("HistoryWinrate", "Win rate");
            CurrentSessionWinrateText = total is > 0 and < 5
                ? string.Format(Resource("HistorySessionSmallResultFormat", "{0} wins · {1} non-wins · {2} pending"), wins, nonWins, pending)
                : metrics.Winrate?.ToString("P1") ?? "-";
            CurrentSessionDamageText = metrics.AverageDamage?.ToString("0") ?? "-";
            CurrentSessionPrText = metrics.AveragePr?.ToString("0") ?? "-";
            CurrentSessionSurvivalText = metrics.SurvivalRate.HasValue ? $"{metrics.SurvivalRate:P1} ({metrics.SurvivalSampleCount}/{total})" : "-";
            CurrentSessionPotentialText = metrics.AveragePotentialDamage.HasValue ? $"{metrics.AveragePotentialDamage:0} ({metrics.PotentialDamageSampleCount}/{total})" : "-";
            CurrentSessionPendingText = summary.PendingBattles.ToString(CultureInfo.CurrentCulture);
            (CurrentSessionSampleText, CurrentSessionSampleHint) = ClassifySample(total) switch
            {
                HistorySampleTier.None => (Resource("HistorySampleNone", "No session data"), Resource("HistorySampleNoneHint", "Play a Random Battle to start this session.")),
                HistorySampleTier.VerySmall => (string.Format(Resource("HistorySampleVerySmall", "Very small sample ({0} battles)"), total), Resource("HistorySampleVerySmallHint", "Only observed results are shown. Wait for at least 5 battles before judging short-term performance.")),
                HistorySampleTier.Short => (string.Format(Resource("HistorySampleShort", "Short sample ({0} battles)"), total), Resource("HistorySampleShortHint", "You can inspect fluctuations, but averages and win rate can still move sharply.")),
                _ => (string.Format(Resource("HistorySampleEstablished", "Established sample ({0} battles)"), total), Resource("HistorySampleEstablishedHint", "The session summary is more stable; compare it with the same-ship personal baseline."))
            };
            OnPropertyChanged(nameof(CurrentSessionTitle)); OnPropertyChanged(nameof(CurrentSessionBattlesText));
            OnPropertyChanged(nameof(CurrentSessionResultLabel));
            OnPropertyChanged(nameof(CurrentSessionWinrateText)); OnPropertyChanged(nameof(CurrentSessionDamageText));
            OnPropertyChanged(nameof(CurrentSessionPrText)); OnPropertyChanged(nameof(CurrentSessionSurvivalText));
            OnPropertyChanged(nameof(CurrentSessionPotentialText)); OnPropertyChanged(nameof(CurrentSessionPendingText));
            OnPropertyChanged(nameof(CurrentSessionSampleText)); OnPropertyChanged(nameof(CurrentSessionSampleHint));
        }

        private void ClearSessionDisplay()
        {
            SessionBattles.Clear(); Insights.Clear();
            CurrentSessionTitle = "-"; CurrentSessionBattlesText = "0"; CurrentSessionWinrateText = "-";
            CurrentSessionResultLabel = Resource("HistorySessionObservedResults", "Observed results");
            CurrentSessionDamageText = "-"; CurrentSessionPrText = "-"; CurrentSessionSurvivalText = "-";
            CurrentSessionPotentialText = "-"; CurrentSessionPendingText = "0";
            CurrentSessionSampleText = Resource("HistorySampleNone", "No session data");
            CurrentSessionSampleHint = Resource("HistorySampleNoneHint", "Play a Random Battle to start this session.");
            OnPropertyChanged(nameof(CurrentSessionTitle)); OnPropertyChanged(nameof(CurrentSessionBattlesText));
            OnPropertyChanged(nameof(CurrentSessionResultLabel));
            OnPropertyChanged(nameof(CurrentSessionWinrateText)); OnPropertyChanged(nameof(CurrentSessionDamageText));
            OnPropertyChanged(nameof(CurrentSessionPrText)); OnPropertyChanged(nameof(CurrentSessionSurvivalText));
            OnPropertyChanged(nameof(CurrentSessionPotentialText)); OnPropertyChanged(nameof(CurrentSessionPendingText));
            OnPropertyChanged(nameof(CurrentSessionSampleText)); OnPropertyChanged(nameof(CurrentSessionSampleHint));
        }

        private string FormatBattleMetrics(HistoryRowViewModel row, BattleAdvancedMetrics? metric)
        {
            List<string> parts = new()
            {
                $"{Resource("HistoryColumnResult", "Result")}: {row.Result}",
                $"{Resource("HistoryColumnDamage", "Damage")}: {row.Damage}",
                $"{Resource("HistoryColumnFrags", "Frags")}: {row.Frags}",
                $"PR: {row.Pr}",
                $"{Resource("HistoryColumnSource", "Source")}: {row.Source}",
                $"{Resource("HistoryColumnCompleteness", "Completeness")}: {row.Completeness}"
            };
            if (!string.IsNullOrWhiteSpace(row.Status))
                parts.Add($"{Resource("HistoryColumnStatus", "Status")}: {row.Status}");
            if (metric == null)
            {
                parts.Add(Resource("HistoryAdvancedUnavailable", "Advanced Replay metrics are unavailable."));
                return string.Join(Environment.NewLine, parts);
            }
            double? survival = SessionAnalysisService.MetricValue(row.Battle, metric, "Survival", ShowExperimentalMetrics);
            parts.AddRange(new[]
            {
                $"{Resource("HistoryMetricSurvival", "Survival")}: {(survival.HasValue ? survival.Value == 1 ? Resource("HistorySurvived", "Survived") : Resource("HistorySunk", "Sunk") : "-")}",
                $"{Resource("HistorySurvivalTime", "Survival time")}: {FormatDuration(SessionAnalysisService.MetricValue(row.Battle, metric, "SurvivalTime", ShowExperimentalMetrics))}",
                $"{Resource("HistoryMetricPotentialDamage", "Potential damage")}: {(SessionAnalysisService.MetricValue(row.Battle, metric, "PotentialDamage", ShowExperimentalMetrics)?.ToString("0") ?? "-")}",
                $"{Resource("HistoryMetricSpottingDamage", "Spotting damage")}: {(SessionAnalysisService.MetricValue(row.Battle, metric, "SpottingDamage", ShowExperimentalMetrics)?.ToString("0") ?? "-")}"
            });
            if (ShowExperimentalMetrics)
            {
                parts.Add($"{Resource("HistoryMetricDamageTakenExperimental", "Damage taken (experimental)")}: {(SessionAnalysisService.MetricValue(row.Battle, metric, "DamageTaken", true)?.ToString("0") ?? "-")}");
                parts.Add($"{Resource("HistoryMetricTradeRatioExperimental", "Trade ratio (experimental)")}: {(SessionAnalysisService.MetricValue(row.Battle, metric, "TradeRatio", true)?.ToString("0.00") ?? "-")}");
            }
            return string.Join(Environment.NewLine, parts);
        }

        private static string FormatDuration(double? seconds) => seconds.HasValue && double.IsFinite(seconds.Value) && seconds.Value >= 0 && seconds.Value <= 3600
            ? $"{(int)(seconds.Value / 60):00}:{(int)(seconds.Value % 60):00}" : "-";

        private async Task LoadServersAsync()
        {
            await LoadOptionsAsync(Servers, await repository.GetServersAsync(), Resource("HistoryAllServers", "All servers"));
            BattleRecord? recent = (await repository.GetBattlesAsync(new HistoryQuery { Descending = true, Limit = 1 })).FirstOrDefault();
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
            AverageDamageRatingValue = summary.AverageDamageRating;
            AverageFragsText = summary.AverageFrags?.ToString("0.00") ?? "-";
            AverageFragsRatingValue = summary.AverageFragsRating;
            AveragePrText = summary.AveragePr?.ToString("0") ?? "—";
            AveragePrValue = summary.AveragePr;
            CompletenessText = summary.CompletenessRate.ToString("P1");
            OnPropertyChanged(nameof(RecordedBattlesText)); OnPropertyChanged(nameof(WinrateText));
            OnPropertyChanged(nameof(AverageDamageText)); OnPropertyChanged(nameof(AverageDamageRatingValue));
            OnPropertyChanged(nameof(AverageFragsText)); OnPropertyChanged(nameof(AverageFragsRatingValue));
            OnPropertyChanged(nameof(AveragePrText)); OnPropertyChanged(nameof(AveragePrValue)); OnPropertyChanged(nameof(CompletenessText));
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

        private void ReplayMonitor_ImportProgressChanged(object? sender, ReplayImportProgress e)
        {
            Application.Current.Dispatcher.BeginInvoke(() => StatusText = e.Cancelled
                ? Resource("HistoryImportCancelled", "Replay import paused; it will resume next time ApeRadar starts.")
                : string.Format(Resource("HistoryImportProgress", "Replay import {0}/{1}; imported {2}, skipped {3}, failed {4}"),
                    e.Processed, e.Total, e.Imported, e.Skipped, e.Failed));
        }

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
            checkCancellation?.Cancel();
            KeepReviewDraft();
            Interlocked.Increment(ref battleDetailLoadVersion);
            Interlocked.Increment(ref reloadVersion);
            reloadCancellation?.Cancel();
            reloadCancellation?.Dispose();
            reloadCancellation = null;
            coordinator.ReplayMonitor.ImportProgressChanged -= ReplayMonitor_ImportProgressChanged;
        }
    }

    internal sealed partial class HistoryRowViewModel : INotifyPropertyChanged
    {
        public HistoryRowViewModel(BattleRecord battle, double? pr, double? damageRating, double? fragsRating, BattleAdvancedMetrics? advanced = null, bool showExperimental = false)
        {
            Battle = battle;
            StartedAt = battle.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            MapName = HistoryMapNameLocalizer.GetDisplayName(battle.MapName); ShipName = battle.ShipName; ShipType = battle.ShipType;
            Result = LocalizeResult(battle.Result); Damage = battle.Damage?.ToString("N0") ?? "—";
            Frags = battle.Frags?.ToString("0") ?? "—"; Pr = pr?.ToString("0") ?? "—";
            ResultValue = battle.Result; DamageRatingValue = damageRating; FragsRatingValue = fragsRating; PrValue = pr;
            Source = LocalizeSource(battle.Source); Completeness = LocalizeCompleteness(battle.Completeness);
            SourceSummary = battle.Source switch
            {
                BattleMetricSource.ApiExact when !string.IsNullOrWhiteSpace(battle.ReplayHash) => Resource("HistorySourceCombined", "API + Replay"),
                BattleMetricSource.ApiExact => "API",
                BattleMetricSource.ReplayExact or BattleMetricSource.ReplayDerived => Resource("HistorySourceReplayShort", "Replay"),
                BattleMetricSource.ApiMerged => Resource("HistorySourceIntervalShort", "Interval"),
                _ => Resource("HistorySourceMetadataShort", "Pending")
            };
            SourceDetail = Source + " · " + Completeness + (battle.BattleCount > 1 ?
                Environment.NewLine + string.Format(Resource("HistorySourceIntervalHint", "Combined totals from {0} battles, not individual battle results."), battle.BattleCount) : "");
            Status = battle.StatusMessage ?? "";
            double? survival = advanced == null ? null : SessionAnalysisService.MetricValue(battle, advanced, "Survival", showExperimental);
            Survival = survival.HasValue ? survival.Value == 1 ? Resource("HistorySurvived", "Survived") : Resource("HistorySunk", "Sunk") : "-";
            PotentialDamage = advanced == null ? "-" : SessionAnalysisService.MetricValue(battle, advanced, "PotentialDamage", showExperimental)?.ToString("0") ?? "-";
            SpottingDamage = advanced == null ? "-" : SessionAnalysisService.MetricValue(battle, advanced, "SpottingDamage", showExperimental)?.ToString("0") ?? "-";
            DamageTaken = showExperimental && advanced != null ? SessionAnalysisService.MetricValue(battle, advanced, "DamageTaken", true)?.ToString("0") ?? "-" : "-";
        }
        public BattleRecord Battle { get; }
        public string StartedAt { get; }
        public string MapName { get; }
        public string ShipName { get; }
        public string ShipType { get; }
        public string Result { get; }
        public BattleResult ResultValue { get; }
        public string Damage { get; }
        public double? DamageRatingValue { get; }
        public string Frags { get; }
        public double? FragsRatingValue { get; }
        public string Pr { get; }
        public double? PrValue { get; }
        public string Source { get; }
        public string SourceSummary { get; }
        public string SourceDetail { get; }
        public string Completeness { get; }
        public string Status { get; }
        public string Survival { get; }
        public string PotentialDamage { get; }
        public string SpottingDamage { get; }
        public string DamageTaken { get; }

        private static string LocalizeResult(BattleResult value) => Resource($"HistoryResult{value}", value.ToString());
        private static string LocalizeSource(BattleMetricSource value) => Resource($"HistorySource{value}", value.ToString());
        private static string LocalizeCompleteness(BattleCompleteness value) => Resource($"HistoryCompleteness{value}", value.ToString());
        private static string Resource(string key, string fallback) => Application.Current?.TryFindResource(key) as string ?? fallback;
    }

    internal sealed class SessionRowViewModel
    {
        public SessionRowViewModel(BattleSession session)
        {
            Session = session;
            StartedAt = session.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            EndedAt = session.EndedAt.ToLocalTime().ToString("HH:mm");
            Account = session.AccountName;
            Server = session.Server;
            Battles = session.BattleCount.ToString(CultureInfo.CurrentCulture);
            Type = session.IsManual ? Resource("HistorySessionManual", "Manual") : Resource("HistorySessionAutomatic", "Automatic");
        }
        public BattleSession Session { get; }
        public string StartedAt { get; }
        public string EndedAt { get; }
        public string Account { get; }
        public string Server { get; }
        public string Battles { get; }
        public string Type { get; }
        private static string Resource(string key, string fallback) => Application.Current?.TryFindResource(key) as string ?? fallback;
    }

    internal sealed class InsightRowViewModel
    {
        public InsightRowViewModel(ImprovementInsight insight)
        {
            Kind = insight.Kind;
            if (insight.Metric == "CollectingData")
            {
                Text = Resource("HistoryInsightCollecting", "At least 5 current and 20 earlier battles on the same ship are needed for comparisons.");
                return;
            }
            string[] parts = insight.Metric.Split('|', 2);
            string ship = parts[0];
            string metric = Resource($"HistoryInsightMetric{parts.ElementAtOrDefault(1)}", parts.ElementAtOrDefault(1) ?? "");
            double delta = (insight.CurrentValue - insight.BaselineValue) / Math.Abs(insight.BaselineValue);
            Text = string.Format(Resource("HistoryInsightComparison", "{0} · {1}: {2:0.0} vs {3:0.0} ({4:+0.0%;-0.0%;0%}), samples {5}/{6}."),
                ship, metric, insight.CurrentValue, insight.BaselineValue, delta, insight.CurrentSampleCount, insight.BaselineSampleCount);
        }
        public ImprovementInsightKind Kind { get; }
        public string Text { get; } = "";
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
