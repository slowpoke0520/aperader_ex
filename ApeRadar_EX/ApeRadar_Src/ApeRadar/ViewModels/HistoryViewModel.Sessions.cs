using ApeRadar.History;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace ApeRadar.ViewModels
{
    internal sealed partial class HistoryViewModel
    {
        private bool sessionsActive;
        private bool recordsDeferred;
        private bool comparisonActive;
        private int sessionsVersion;
        private CancellationTokenSource? sessionLoad;
        private CancellationTokenSource? comparisonLoad;
        private SessionSummary? activeSummary;
        private IReadOnlyDictionary<long, BattleAdvancedMetrics>? activeMetrics;
        private bool compared;

        internal long? InitialSessionId { get; set; }
        public SessionOverview? SessionStats { get; private set; }
        public bool HasSessionDetails => SessionStats != null;
        public string SessionDetailMessage { get; private set; } = "";
        public bool CanRetrySessionDetails { get; private set; }
        public string ComparisonStatus { get; private set; } = "";
        public bool CanRetryComparison { get; private set; }
        public string SessionsMessage { get; private set; } = Resource("HistoryNoSessions", "No sessions for this account.");
        public bool CanRefreshSessions { get; private set; } = true;

        internal async Task ShowSessionsAsync(bool visible, bool compare)
        {
            comparisonActive = visible && compare;
            if (visible != sessionsActive)
            {
                sessionsActive = visible;
                statusText = null;
                OnPropertyChanged(nameof(StatusText));
                if (visible) await LoadSessionsAsync();
                else
                {
                    ++sessionsVersion;
                    sessionLoad?.Cancel();
                    comparisonLoad?.Cancel();
                }
            }
            else if (comparisonActive) await LoadComparisonAsync();
            else comparisonLoad?.Cancel();
            if (!visible && recordsDeferred) await ReloadAsync();
        }

        internal async Task LoadSessionsAsync()
        {
            if (!sessionsActive) return;
            int version = ++sessionsVersion;
            long? selectedId = SelectedSession?.Session.Id ?? InitialSessionId;
            var server = EmptyToNull(SelectedServer?.Value);
            var account = EmptyToNull(SelectedAccount?.Value);
            CanRefreshSessions = false;
            SessionsMessage = Resource("HistoryLoadingSessions", "Loading sessions…");
            OnPropertyChanged(nameof(CanRefreshSessions));
            OnPropertyChanged(nameof(SessionsMessage));
            SelectedSession = null;
            Sessions.Clear();
            try
            {
                var values = await Task.Run(() => repository.GetSessionsAsync(server, account));
                if (version != sessionsVersion) return;
                foreach (BattleSession session in values) Sessions.Add(new SessionRowViewModel(session));
                SelectedSession = Sessions.FirstOrDefault(x => x.Session.Id == selectedId) ?? Sessions.FirstOrDefault();
                InitialSessionId = null;
                SessionsMessage = Resource("HistoryNoSessions", "No sessions for this account.");
            }
            catch (Exception ex)
            {
                if (version == sessionsVersion) SessionsMessage = string.Format(Resource("HistoryLoadFailed", "Unable to load history: {0}"), ex.Message);
            }
            finally
            {
                if (version == sessionsVersion)
                {
                    CanRefreshSessions = true;
                    OnPropertyChanged(nameof(CanRefreshSessions));
                    OnPropertyChanged(nameof(SessionsMessage));
                }
            }
        }

        internal Task RetrySessionDataAsync()
        {
            if (!sessionsActive) return Task.CompletedTask;
            if (CanRetrySessionDetails) return LoadSelectedSessionAsync(SelectedSession);
            return CanRetryComparison ? LoadComparisonAsync() : Task.CompletedTask;
        }

        private void SetSessionDetails(SessionOverview? overview, string message, bool failed = false)
        {
            SessionStats = overview;
            SessionDetailMessage = message;
            CanRetrySessionDetails = failed;
            OnPropertyChanged(nameof(SessionStats));
            OnPropertyChanged(nameof(HasSessionDetails));
            OnPropertyChanged(nameof(SessionDetailMessage));
            OnPropertyChanged(nameof(CanRetrySessionDetails));
            OnPropertyChanged(nameof(StatusText));
        }

        private async Task LoadSelectedSessionAsync(SessionRowViewModel? selected)
        {
            sessionLoad?.Cancel();
            comparisonLoad?.Cancel();
            SelectedSessionBattle = null;
            SessionBattles.Clear();
            Insights.Clear();
            activeSummary = null;
            activeMetrics = null;
            compared = false;
            SetSessionDetails(null, selected == null ? Resource("HistorySelectSession", "Select a session above.")
                : Resource("HistoryLoading", "Loading battles…"));
            SetComparisonStatus("");
            if (!sessionsActive || selected == null) return;

            using var source = new CancellationTokenSource();
            sessionLoad = source;
            var token = source.Token;
            try
            {
                var session = selected.Session;
                var battles = await Task.Run(() => repository.GetSessionBattlesAsync(session.Id, token), token);
                token.ThrowIfCancellationRequested();
                var advanced = await Task.Run(() => repository.GetAdvancedMetricsAsync(battles.Select(x => x.Id), token), token);
                token.ThrowIfCancellationRequested();
                activeMetrics = advanced;
                activeSummary = sessionAnalysis.CalculateSession(session, battles, advanced, ShowExperimentalMetrics);
                foreach (var battle in battles)
                    SessionBattles.Add(new HistoryRowViewModel(battle, analysis.CalculateBattlePr(battle)));
                SetSessionDetails(new SessionOverview(activeSummary.Metrics), "");
                await LoadComparisonAsync();
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    SetSessionDetails(null, string.Format(Resource("HistoryLoadFailed", "Unable to load history: {0}"), ex.Message), failed: true);
            }
            finally { if (ReferenceEquals(source, sessionLoad)) sessionLoad = null; }
        }

        private void SetComparisonStatus(string message, bool failed = false)
        {
            ComparisonStatus = message;
            CanRetryComparison = failed;
            OnPropertyChanged(nameof(ComparisonStatus));
            OnPropertyChanged(nameof(CanRetryComparison));
        }

        private async Task LoadComparisonAsync()
        {
            if (!comparisonActive || !HasSessionDetails || compared || activeSummary == null || activeMetrics == null) return;
            var selected = activeSummary;
            var advanced = activeMetrics;
            var ships = ImprovementInsightService.ComparisonShips(selected.Battles);
            comparisonLoad?.Cancel();
            using var source = new CancellationTokenSource();
            comparisonLoad = source;
            var token = source.Token;
            try
            {
                if (ships.Length > 0)
                {
                    SetComparisonStatus(Resource("HistoryComparing", "Loading earlier battles…"));
                    var query = new HistoryQuery
                    {
                        Server = selected.Session.Server,
                        AccountId = selected.Session.AccountId,
                        MatchingShipIds = ships,
                        SingleBattlesOnly = true,
                        To = selected.Session.StartedAt
                    };
                    bool experimental = ShowExperimentalMetrics;
                    var results = await Task.Run(async () =>
                    {
                        var baseline = await repository.GetBattlesAsync(query, token);
                        token.ThrowIfCancellationRequested();
                        var prior = await repository.GetAdvancedMetricsAsync(baseline.Select(x => x.Id), token);
                        token.ThrowIfCancellationRequested();
                        return insightService.CreateInsights(selected.Battles, advanced, baseline, prior, experimental);
                    }, token);
                    token.ThrowIfCancellationRequested();
                    foreach (var result in results) Insights.Add(new InsightRowViewModel(result));
                }
                compared = true;
                SetComparisonStatus(Insights.Count == 0
                    ? Resource("HistoryInsightCollecting", "At least 5 current and 20 earlier battles on the same ship are required for each metric.")
                    : Resource("HistoryComparisonHint", "Sample counts show this session / earlier battles."));
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    SetComparisonStatus(string.Format(Resource("HistoryLoadFailed", "Unable to load history: {0}"), ex.Message), failed: true);
            }
            finally { if (ReferenceEquals(source, comparisonLoad)) comparisonLoad = null; }
        }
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

    internal sealed class SessionOverview
    {
        public SessionOverview(HistorySummary metrics)
        {
            int total = metrics.RecordedBattles;
            int resolved = metrics.ResultSampleCount;
            int wins = (int)Math.Round(metrics.Winrate.GetValueOrDefault() * resolved, MidpointRounding.AwayFromZero);
            bool sparse = total > 0 && resolved < 5;
            Battles = total.ToString(CultureInfo.CurrentCulture);
            ResultLabel = sparse ? Resource("HistorySessionObservedResults", "Observed results") : Resource("HistoryWinrate", "Win rate");
            Result = sparse
                ? string.Format(Resource("HistorySessionSmallResultFormat", "{0} wins · {1} non-wins · {2} pending"),
                    wins, Math.Max(0, resolved - wins), Math.Max(0, total - resolved))
                : metrics.Winrate?.ToString("P1") ?? "—";
            Damage = metrics.AverageDamage?.ToString("N0") ?? "—";
            Pr = metrics.AveragePr?.ToString("N0") ?? "—";
            Survival = metrics.SurvivalRate?.ToString("P1") ?? "—";
            Potential = metrics.AveragePotentialDamage?.ToString("N0") ?? "—";
            SurvivalCount = $"({metrics.SurvivalSampleCount}/{total})";
            PotentialCount = $"({metrics.PotentialDamageSampleCount}/{total})";
            (Sample, Hint) = HistoryViewModel.ClassifySample(sparse ? Math.Max(1, resolved) : resolved) switch
            {
                HistorySampleTier.None => (Resource("HistorySampleNone", "No session data"), Resource("HistorySampleNoneHint", "Play a Random Battle to start this session.")),
                HistorySampleTier.VerySmall => (string.Format(Resource("HistorySampleVerySmall", "Very small sample ({0} battles)"), total), Resource("HistorySampleVerySmallHint", "Only observed results are shown.")),
                HistorySampleTier.Short => (string.Format(Resource("HistorySampleShort", "Short sample ({0} battles)"), total), Resource("HistorySampleShortHint", "Results may still vary considerably.")),
                _ => (string.Format(Resource("HistorySampleEstablished", "Established sample ({0} battles)"), total), Resource("HistorySampleEstablishedHint", "Compare with earlier battles on the same ship."))
            };
            if (resolved < total)
                Sample = string.Format(Resource("HistoryKnownResults", "Known results: {0} / {1}"), resolved, total);
        }

        public string Battles { get; }
        public string ResultLabel { get; }
        public string Result { get; }
        public string Damage { get; }
        public string Pr { get; }
        public string Survival { get; }
        public string SurvivalCount { get; }
        public string Potential { get; }
        public string PotentialCount { get; }
        public string Sample { get; }
        public string Hint { get; }
        private static string Resource(string key, string fallback) => Application.Current?.TryFindResource(key) as string ?? fallback;
    }

    internal sealed class InsightRowViewModel
    {
        public InsightRowViewModel(ImprovementInsight insight)
        {
            Ship = insight.ShipName;
            Metric = Application.Current?.TryFindResource($"HistoryInsightMetric{insight.Metric}") as string ?? insight.Metric;
            string format = insight.Metric switch { "Survival" => "P1", "TradeRatio" => "N2", _ => "N0" };
            Current = insight.CurrentValue.ToString(format);
            Previous = insight.BaselineValue.ToString(format);
            Change = insight.Change?.ToString("+0.0%;-0.0%;0%") ?? "—";
            Samples = $"{insight.CurrentSampleCount} / {insight.BaselineSampleCount}";
            Kind = insight.Kind;
        }
        public string Ship { get; }
        public string Metric { get; }
        public string Current { get; }
        public string Previous { get; }
        public string Change { get; }
        public string Samples { get; }
        public ImprovementInsightKind Kind { get; }
    }
}
