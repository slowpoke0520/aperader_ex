using ApeRadar.History;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApeRadar.ViewModels
{
    internal sealed partial class HistoryViewModel
    {
        private bool favoritesOnly;
        private HistoryFilterOption? selectedDateRange;
        private string customReviewTag = "";
        private readonly Dictionary<long, BattleReview> pendingDrafts = new();
        private readonly Dictionary<long, (BattleReview Draft, Exception Error)> failedDrafts = new();
        private TaskCompletionSource? flushBatch;
        private Task draftWrites = Task.CompletedTask;
        private string reviewFeedback = "";
        private bool savingReview;
        private Task activeReviewSave = Task.CompletedTask;
        private readonly HashSet<string> builtInReviewTags = new(StringComparer.Ordinal);
        private string? preferredServer;
        private string? preferredAccount;
        public void SetAccountContext(string server,string account) { preferredServer=server; preferredAccount=account; }
        public ObservableCollection<HistoryFilterOption> DateRanges { get; } = new();
        public ObservableCollection<ApiIntervalRowViewModel> ApiIntervals { get; } = new();
        public ObservableCollection<BattlePlayerRowViewModel> AllyPlayers { get; } = new();
        public ObservableCollection<BattlePlayerRowViewModel> EnemyPlayers { get; } = new();
        public bool FavoritesOnly { get => favoritesOnly; set => Set(ref favoritesOnly, value); }
        public HistoryFilterOption? SelectedDateRange { get => selectedDateRange; set => Set(ref selectedDateRange, value); }
        public string CustomReviewTag
        {
            get => customReviewTag;
            set { if (Set(ref customReviewTag, value)) OnPropertyChanged(nameof(CanAddReviewTag)); }
        }
        public bool CanAddReviewTag => CustomReviewTag.Trim().Length is > 0 and <= 24;
        public string ReviewFeedback
        {
            get => reviewFeedback.Length > 0 ? reviewFeedback : Resource("HistoryDraftSavedHint", "Edits are kept as a draft.");
            private set => Set(ref reviewFeedback, value);
        }
        public bool CanSaveReview => !savingReview && CanEditBattleReview;
        public string ResultSampleText { get; private set; } = "";
        public string DamageSampleText { get; private set; } = "";
        public string PrSampleText { get; private set; } = "";
        public string DataNotice { get; private set; } = "";
        public string IntervalNotice { get; private set; } = "";
        public string DetailSurvival { get; private set; } = "—";
        public string DetailSpottingDamage { get; private set; } = "—";
        public string DetailSource { get; private set; } = "";
        public string DetailAvailability { get; private set; } = "";

        public async Task OpenBattleAsync(long id)
        {
            var row = Rows.FirstOrDefault(x => x.Battle.Id == id) ?? await ReadSingleBattleAsync(id, default);
            if (row != null) SelectedBattle = row;
        }

        private async Task<HistoryRowViewModel?> ReadSingleBattleAsync(long id, CancellationToken token)
        {
            var battle = await repository.GetBattleAsync(id, token);
            return battle?.BattleCount == 1
                ? new HistoryRowViewModel(battle, analysis.CalculateBattlePr(battle))
                : null;
        }

        private void InitializeHistoryCenterOptions()
        {
            foreach (string key in new[] { "week", "month", "all", "custom" })
                DateRanges.Add(new HistoryFilterOption { Value=key, Display=Resource($"HistoryRange{key}", key) });
            SelectedDateRange=DateRanges[0];
            RollingWindowOptions.Add(perBattle);
            foreach (string size in new[] { "5", "10", "20", "50" })
                RollingWindowOptions.Add(Option(size, string.Format(Resource("HistoryRollingCount", "Last {0} battles"), size)));
            RollingWindowOptions.Add(Option("0", Resource("HistoryRollingAll", "All")));
            SelectedRollingWindow = perBattle;
            SelectedMetric=MetricOptions.First(x=>x.Value=="PR");
            foreach (ReviewTagOption tag in ReviewTags) builtInReviewTags.Add(tag.Key);
        }

        private readonly HistoryFilterOption perBattle = Option("1", Resource("HistoryPerBattle", "Each battle"));
        private bool IsRateMetric => SelectedMetric?.Value is "Winrate" or "Survival";
        private int TrendWindow => int.TryParse(SelectedRollingWindow?.Value, out int size) ? size : IsRateMetric ? 5 : 1;
        public string TrendCalculationHint => TrendWindow switch
        {
            0 => Resource("HistoryTrendAll", "Each point includes all valid battles up to that point."),
            1 => Resource("HistoryTrendPerBattle", "Each point shows one battle."),
            _ => string.Format(Resource("HistoryTrendRolling", "Each point uses up to {0} battles ending at that point."), TrendWindow)
        };

        private bool ShipFilterActive => matchingShipIds != null || !string.IsNullOrWhiteSpace(SelectedShip?.Value);
        private bool DateFilterActive => FromDate.HasValue || ToDate.HasValue;
        public bool RecordsLoadFailed { get; private set; }
        public bool ShowGamePathAction => !RecordsLoadFailed && !FavoritesOnly && !ShipFilterActive;
        public string EmptyRecordsText => RecordsLoadFailed ? Resource("HistoryReadError", "Could not load battles. Try again without changing your filters.") :
            FavoritesOnly ? Resource("HistoryNoFavorites", "No favorite battles match these filters.") :
            ShipFilterActive ? Resource("HistoryNoShipMatches", "No battles match the selected ships and filters.") :
            DateFilterActive ? Resource("HistoryNoRecordsInRange", "No battles in this date range.") :
            Resource("HistoryNoBattles", "No battles recorded for the selected accounts.");
        public string EmptyRecordsAction => RecordsLoadFailed ? Resource("HistoryRetryLoad", "Retry") :
            FavoritesOnly ? Resource("HistoryShowAllBattles", "Include non-favorites") :
            ShipFilterActive ? Resource("HistoryShowAllShips", "Clear ship filters") :
            DateFilterActive ? Resource("HistoryShowAllDates", "Show all dates") :
            Resource("HistoryRefresh", "Refresh");

        private void UpdateRecordsState(bool failed)
        {
            RecordsLoadFailed = failed;
            OnPropertyChanged(nameof(RecordsLoadFailed));
            OnPropertyChanged(nameof(EmptyRecordsText));
            OnPropertyChanged(nameof(EmptyRecordsAction));
            OnPropertyChanged(nameof(ShowGamePathAction));
        }

        public void RelaxEmptyFilter()
        {
            if (RecordsLoadFailed) return;
            if (FavoritesOnly) FavoritesOnly = false;
            else if (ShipFilterActive) ResetShipFilters();
            else if (DateFilterActive) ApplyDateRange("all");
            ResetPage();
        }

        public void ApplyDateRange(string key, DateTime? today = null)
        {
            SelectedDateRange=DateRanges.FirstOrDefault(x=>x.Value==key) ?? DateRanges[0];
            if (key=="custom") return;
            DateTime day=(today ?? DateTime.Today).Date;
            FromDate=key=="all" ? null : day.AddDays(key=="month"?-29:-6);
            ToDate=key=="all" ? null : day;
        }

        private void ApplyMetricSamples(HistorySummary summary)
        {
            string Format(int count)=>string.Format(Resource("HistoryMetricSample", "{0} valid battles"),count);
            ResultSampleText=Format(summary.ResultSampleCount);
            DamageSampleText=Format(summary.DamageSampleCount);
            PrSampleText=Format(summary.PrSampleCount);
            int missing=summary.RecordedBattles-Math.Min(summary.ResultSampleCount,summary.DamageSampleCount);
            DataNotice=missing>0 ? string.Format(Resource("HistoryMissingMetricsNotice", "{0} battles have missing metrics; each metric excludes its missing values."),missing):"";
            foreach (string name in new[] { nameof(ResultSampleText),nameof(DamageSampleText),nameof(PrSampleText),nameof(DataNotice) }) OnPropertyChanged(name);
        }

        private async Task LoadApiIntervalsAsync(HistoryQuery query, CancellationToken token, int version)
        {
            IReadOnlyList<ApiBattleInterval> intervals=await repository.GetApiIntervalsAsync(query,token);
            if (version!=reloadVersion) return;
            ApiIntervals.Clear();
            foreach (ApiBattleInterval interval in intervals) ApiIntervals.Add(new ApiIntervalRowViewModel(interval));
            IntervalNotice=intervals.Count>0 ? string.Format(Resource("HistoryIntervalNotice", "{0} API intervals saved separately; excluded from battle totals and trends."),intervals.Count):"";
            OnPropertyChanged(nameof(IntervalNotice));
        }

        private void ApplyDetailMetrics(HistoryRowViewModel? row, BattleAdvancedMetrics? advanced)
        {
            double? Value(string key) => row == null || advanced == null ? null :
                SessionAnalysisService.MetricValue(row.Battle, advanced, key, ShowExperimentalMetrics);
            double? survival = Value("Survival");
            double? spotting = Value("SpottingDamage");
            DetailSurvival = survival.HasValue
                ? survival == 1 ? Resource("HistorySurvived", "Survived") : Resource("HistorySunk", "Sunk")
                : "—";
            DetailSpottingDamage = spotting?.ToString("N0") ?? "—";
            var details = new List<string>();
            if (survival.HasValue) details.Add(DetailSurvival);
            if (spotting.HasValue) details.Add($"{Resource("HistoryMetricSpottingDamage", "Spotting damage")}: {DetailSpottingDamage}");
            int headlineCount = details.Count;
            if (Value("SurvivalTime") is double seconds)
                details.Add($"{Resource("HistorySurvivalTime", "Survival time")}: {FormatDuration(seconds)}");
            if (Value("PotentialDamage") is double potential)
                details.Add($"{Resource("HistoryMetricPotentialDamage", "Potential damage")}: {potential:N0}");
            if (ShowExperimentalMetrics && Value("DamageTaken") is double taken)
            {
                details.Add($"{Resource("HistoryMetricDamageTakenExperimental", "Damage taken (experimental)")}: {taken:N0}");
                details.Add($"{Resource("HistoryMetricTradeRatioExperimental", "Trade ratio (experimental)")}: {Value("TradeRatio")?.ToString("0.00") ?? "-"}");
            }
            BattleDetailAdvancedSummary = string.Join(" · ", details);
            BattleDamageSummary = string.Join(" · ", details.Skip(headlineCount));
            DetailSource = row?.SourceDetail ?? "";
            DetailAvailability = "";
            if (row != null)
            {
                if (!string.IsNullOrWhiteSpace(row.Battle.StatusMessage)) DetailSource += Environment.NewLine + row.Battle.StatusMessage;
                DetailAvailability = string.IsNullOrWhiteSpace(row.Battle.ReplayHash)
                    ? Resource("HistoryNoReplayNotice", "No parsed replay is available. Replay details cannot be shown.") : "";
                if (row.Battle.Completeness != BattleCompleteness.Complete)
                    DetailAvailability = Resource("HistoryPartialBattleNotice", "Some metrics are unavailable. Missing values are excluded from their statistics.") + " " + DetailAvailability;
            }
            OnPropertyChanged(nameof(DetailSurvival));
            OnPropertyChanged(nameof(DetailSpottingDamage));
            OnPropertyChanged(nameof(DetailSource));
            OnPropertyChanged(nameof(DetailAvailability));
            OnPropertyChanged(nameof(BattleDetailAdvancedSummary));
            OnPropertyChanged(nameof(BattleDamageSummary));
        }

        public async Task ToggleFavoriteAsync(HistoryRowViewModel? row = null)
        {
            row ??=SelectedBattle;
            if (row==null) return;
            if (ReferenceEquals(row,SelectedBattle) && !CanEditBattleReview) return;
            bool favorite=ReferenceEquals(row,SelectedBattle) ? !IsFavorite : !row.IsFavorite;
            await FlushReviewDraftsAsync();
            await repository.SetBattleFavoriteAsync(row.Battle.Id,favorite);
            row.SetFavorite(favorite);
            OtherRecordRow(row)?.SetFavorite(favorite);
            if (loadedBattleReview?.BattleId==row.Battle.Id)
            {
                IsFavorite=favorite;
                loadedBattleReview.IsFavorite=favorite;
            }
            if (reviewDrafts.TryGetValue(row.Battle.Id,out BattleReview? draft)) draft.IsFavorite=favorite;
        }

        // A session row and the paged list can display the same battle.
        private HistoryRowViewModel? OtherRecordRow(HistoryRowViewModel row) =>
            Rows.FirstOrDefault(x => x.Battle.Id == row.Battle.Id && !ReferenceEquals(x, row));

        public void AddCustomReviewTag()
        {
            string label=CustomReviewTag.Trim();
            if (!CanEditBattleReview || !CanAddReviewTag) return;
            var existing = ReviewTags.FirstOrDefault(x => x.Key == label || x.Display == label);
            if (existing?.IsSelected != true && ReviewTags.Count(x => x.IsSelected) >= 8)
            {
                ReviewFeedback = Resource("HistoryTagLimit", "Up to 8 tags per battle.");
                return;
            }
            if (existing != null) existing.IsSelected = true;
            else
            {
                AddReviewTagOption(label, label, true);
                QueueReviewDraft();
            }
            CustomReviewTag = "";
        }

        private void AddReviewTagOption(string key,string display,bool selected)
        {
            ReviewTagOption option=new(key,display) { IsSelected=selected };
            option.PropertyChanged+=ReviewTagChanged;
            ReviewTags.Add(option);
        }

        private void ReviewTagChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!CanEditBattleReview) return;
            if (sender is ReviewTagOption { IsSelected:true } tag && ReviewTags.Count(x=>x.IsSelected)>8)
            {
                tag.IsSelected = false;
                ReviewFeedback = Resource("HistoryTagLimit", "Up to 8 tags per battle.");
                return;
            }
            QueueReviewDraft();
        }

        private void QueueReviewDraft()
        {
            if (!CanEditBattleReview || SelectedBattle==null) return;
            ReviewFeedback = "";
            BattleReview draft=CurrentReview(SelectedBattle.Battle.Id);
            reviewDrafts[draft.BattleId]=draft;
            QueueCapturedDraft(draft);
        }

        private void QueueCapturedDraft(BattleReview draft)
        {
            lock (pendingDrafts)
            {
                failedDrafts.Remove(draft.BattleId);
                pendingDrafts[draft.BattleId] = draft;
                if (flushBatch != null) return;
                flushBatch = new(TaskCreationOptions.RunContinuationsAsynchronously);
                draftWrites = WriteDraftBatchAsync(draftWrites, flushBatch.Task);
            }
        }

        private async Task WriteDraftBatchAsync(Task previous, Task flush)
        {
            // One latest value per battle. Save, favorite and close can bypass the typing delay.
            await Task.WhenAny(Task.Delay(200), flush).ConfigureAwait(false);
            await previous.ConfigureAwait(false);
            BattleReview[] batch;
            lock (pendingDrafts)
            {
                batch = pendingDrafts.Values.ToArray();
                pendingDrafts.Clear();
                flushBatch = null;
            }
            foreach (var draft in batch)
            {
                try
                {
                    await repository.SaveReviewDraftAsync(draft).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    lock (pendingDrafts)
                    {
                        if (pendingDrafts.ContainsKey(draft.BattleId)) continue;
                        failedDrafts[draft.BattleId] = (draft, ex);
                    }
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                    {
                        lock (pendingDrafts)
                            if (!failedDrafts.TryGetValue(draft.BattleId, out var failure) || failure.Draft != draft) return;
                        if (SelectedBattle?.Battle.Id == draft.BattleId &&
                            reviewDrafts.GetValueOrDefault(draft.BattleId) == draft)
                            ReviewFeedback = Resource("HistoryDraftFailed", "Draft not saved. Try saving the review.");
                    });
                }
            }
        }

        internal async Task FlushReviewDraftsAsync()
        {
            // A successful review save deletes its draft. Wait for it to requeue any later edit.
            await activeReviewSave;
            await FlushDraftBatchAsync();
        }

        private async Task FlushDraftBatchAsync()
        {
            Task writes;
            lock (pendingDrafts)
            {
                foreach (var failure in failedDrafts.Values.ToArray()) QueueCapturedDraft(failure.Draft);
                flushBatch?.TrySetResult();
                writes = draftWrites;
            }
            await writes;
            lock (pendingDrafts)
                if (failedDrafts.Count > 0) throw failedDrafts.Values.First().Error;
        }
    }

    internal sealed partial class HistoryRowViewModel
    {
        private bool favorite;
        private bool hasNote;
        public event PropertyChangedEventHandler? PropertyChanged;
        public bool IsFavorite=>favorite;
        public string FavoriteSymbol=>favorite?"★":"☆";
        public string NoteSymbol=>hasNote?"●":"";
        public string DateGroup=>Battle.StartedAt.ToLocalTime().ToString("yyyy-MM-dd");
        public string Time=>Battle.StartedAt.ToLocalTime().ToString("HH:mm");
        public void ApplyReview(BattleReview? review)
        {
            SetFavorite(review?.IsFavorite==true);
            hasNote=!string.IsNullOrWhiteSpace(review?.Note) || review?.Tags.Count>0;
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(NoteSymbol)));
        }
        public void SetFavorite(bool value)
        {
            favorite=value;
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(IsFavorite)));
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(FavoriteSymbol)));
        }
    }

    internal sealed class ApiIntervalRowViewModel
    {
        public ApiIntervalRowViewModel(ApiBattleInterval interval)
        {
            Period=$"{interval.From.ToLocalTime():MM-dd HH:mm} – {interval.To.ToLocalTime():MM-dd HH:mm}";
            Ship=interval.ShipName; Account=interval.AccountName; Count=interval.BattleCount.ToString();
            Wins=interval.Wins?.ToString("0") ?? "—"; Damage=interval.Damage?.ToString("N0") ?? "—";
            Frags=interval.Frags?.ToString("0") ?? "—";
        }
        public string Period { get; }
        public string Ship { get; }
        public string Account { get; }
        public string Count { get; }
        public string Wins { get; }
        public string Damage { get; }
        public string Frags { get; }
    }
}
