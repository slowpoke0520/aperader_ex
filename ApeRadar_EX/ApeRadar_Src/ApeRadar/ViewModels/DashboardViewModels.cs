using ApeRadar.Models;
using ApeRadar.Services;
using ApeRadar.Utils;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;

namespace ApeRadar.ViewModels
{
    internal enum DashboardRosterContext
    {
        Account,
        Tier
    }

    internal enum DashboardRosterFilter
    {
        All,
        Marked,
        LowSample,
        Anomaly
    }

    internal sealed record DashboardTeamHint(string Message, bool CanShowAll);

    internal sealed record DashboardBattleMetadata(
        string RawMapName,
        string BattleType,
        Server Region,
        DateTimeOffset StartedAt,
        APIType? Source,
        DateTimeOffset? UpdatedAt)
    {
        public static DashboardBattleMetadata Empty { get; } = new("—", "—", Server.AUTO, DateTimeOffset.MinValue, null, null);
        public string MapName => History.HistoryMapNameLocalizer.GetDisplayName(RawMapName);
        public string Mode => BattleType.ToLowerInvariant() switch
        {
            "pvp" or "random" or "randombattle" => Label("DashboardModeRandom", "Random battle"),
            "ranked" or "rank" => Label("DashboardModeRanked", "Ranked battle"),
            "clan" or "clanbattle" => Label("DashboardModeClan", "Clan battle"),
            "pve" or "coop" or "cooperative" => Label("DashboardModeCoop", "Co-op battle"),
            _ => BattleType
        };
        public string ServerText => Region switch
        {
            Server.ASIA => Label("DashboardServerAsia", "Asia"),
            Server.EU => Label("DashboardServerEurope", "Europe"),
            Server.NA => Label("DashboardServerNorthAmerica", "North America"),
            Server.CN => Label("DashboardServerChina", "China"),
            Server.RU => Label("DashboardServerRussia", "Russia"),
            _ => StartedAt == DateTimeOffset.MinValue ? "—" : ServerExt.GetNameByServer(Region)
        };
        public string Provider => Source is APIType source ? APITypeExt.GetNameByAPIType(source) :
            StartedAt == DateTimeOffset.MinValue ? "—" : Label("RosterMixedSources", "Mixed");
        private static string Label(string key, string fallback) =>
            System.Windows.Application.Current?.TryFindResource(key) as string ?? fallback;
        public string StartedAtText => StartedAt == DateTimeOffset.MinValue ? "—" : StartedAt.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture);
        public string UpdatedAtText => UpdatedAt?.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture) ?? "—";
    }

    internal sealed record DashboardComparisonMetric(
        string Label,
        string AllyText,
        string EnemyText,
        string DifferenceText,
        int DifferenceSign,
        bool IsWinrate)
    {
        public int AllyValidCount { get; init; }
        public int EnemyValidCount { get; init; }
        public int AllyTotalCount { get; init; }
        public int EnemyTotalCount { get; init; }
        public string CoverageText => $"{AllyValidCount}/{AllyTotalCount} · {EnemyValidCount}/{EnemyTotalCount}";
        public bool HasIncompleteCoverage => AllyValidCount < AllyTotalCount || EnemyValidCount < EnemyTotalCount;
        public string SideCoverageText => $"{CoverageForSide(true)}  {CoverageForSide(false)}";
        public string IncompleteCoverageText => (AllyValidCount < AllyTotalCount, EnemyValidCount < EnemyTotalCount) switch
        {
            (true, true) => SideCoverageText,
            (true, false) => CoverageForSide(true),
            (false, true) => CoverageForSide(false),
            _ => ""
        };
        public DashboardComparisonMetric WithCoverage(int allyValid, int allyTotal, int enemyValid, int enemyTotal) =>
            this with { AllyValidCount = allyValid, AllyTotalCount = allyTotal, EnemyValidCount = enemyValid, EnemyTotalCount = enemyTotal };

        public static DashboardComparisonMetric Percentage(double? ally, double? enemy, string label) =>
            Create(label, ally, enemy, isWinrate: true);

        public static DashboardComparisonMetric Integer(double? ally, double? enemy, string label) =>
            Create(label, ally, enemy, isWinrate: false);

        private string CoverageForSide(bool ally)
        {
            string side = System.Windows.Application.Current?.TryFindResource(ally ? "DashboardMetricAllyShort" : "DashboardMetricEnemyShort") as string
                ?? (ally ? "A" : "E");
            return ally ? $"{side} {AllyValidCount}/{AllyTotalCount}" : $"{side} {EnemyValidCount}/{EnemyTotalCount}";
        }

        private static DashboardComparisonMetric Create(string label, double? ally, double? enemy, bool isWinrate)
        {
            // Use the same precision for the averages and the difference shown below them.
            double scale = isWinrate ? 1000 : 1;
            double? left = ally.HasValue ? Math.Round(ally.Value * scale) : null;
            double? right = enemy.HasValue ? Math.Round(enemy.Value * scale) : null;
            string FormatAverage(double? value) =>
                (value / scale)?.ToString(isWinrate ? "P1" : "0", CultureInfo.CurrentCulture) ?? "—";

            double? difference = (left - right) / (isWinrate ? 10 : 1);
            string differenceText = difference?.ToString(isWinrate ? "+0.0;−0.0;0" : "+0;−0;0", CultureInfo.CurrentCulture) ?? "—";
            return new(label, FormatAverage(left), FormatAverage(right), differenceText, Math.Sign(difference ?? 0), isWinrate);
        }
    }

    internal sealed class DashboardPlayerRowViewModel : INotifyPropertyChanged
    {
        private const int VisibleBadgeLimit = 1;
        private bool startsShipGroup;

        public event PropertyChangedEventHandler? PropertyChanged;

        public bool StartsShipGroup
        {
            get => startsShipGroup;
            internal set
            {
                if (startsShipGroup == value) return;
                startsShipGroup = value;
                Notify(nameof(StartsShipGroup));
            }
        }

        private readonly RosterPresentationOptions options;
        private DashboardRosterContext context;

        public Player Player { get; }
        public string PlayerDisplayName => RosterPresentationService.DisplayName(Player);
        public bool LoadCompleted { get; }
        public IReadOnlyList<RosterStatusBadgeViewModel> StatusBadges { get; private set; } = [];
        public IReadOnlyList<RosterStatusBadgeViewModel> VisibleIdentityStatusBadges { get; private set; } = [];
        public bool HasNotes => !string.IsNullOrWhiteSpace(Player.Note);
        public int IdentityStatusBadgeCount { get; private set; }
        public string AllStatusToolTip { get; private set; } = "";
        public string PlayerIdentityToolTip => string.Join(Environment.NewLine, new[] { PlayerDisplayName }
            .Concat(StatusBadges.Where(badge => badge.Kind is RosterBadgeKind.Watch or RosterBadgeKind.CustomMark)
                .Select(badge => badge.ToolTip)));
        public bool HasKarma => Player.Karma >= 0;
        public string KarmaText => HasKarma ? Player.Karma.ToString("0", CultureInfo.CurrentCulture) : "";

        public bool HasValidShip => Available(Player.ShipWinrate, RosterMetricKind.Winrate);
        public bool HasContextWinrate => ContextWinrate >= 0;
        public bool HasContextPr => ContextPr >= 0;
        public bool HasShipPr => Available(Player.ShipPR);
        public bool IsMarked => Player.WatchStatus != WatchStatus.NONE || Player.IsCustomMarked;
        public bool IsShipLowSample => Available(Player.ShipBattles) && Player.ShipBattles < 20;
        public bool IsTierLowSample => Available(Player.TierBattles) && Player.TierBattles < 50;
        public bool IsFetchFailed => LoadCompleted && Player.Availability.IsUnavailable;
        public bool IsLoading => !LoadCompleted && !Player.IsHidden && !Player.Identity.HasAccountId;
        private bool IsPartial => LoadCompleted && !Player.IsHidden && !IsFetchFailed &&
            (!HasContextWinrate || !HasContextPr || !HasValidShip || !HasShipPr);
        public bool IsAnomaly => Player.IsHidden || IsFetchFailed || Player.IsLowTierBiased || IsPartial;

        internal double ContextWinrate => Value(context == DashboardRosterContext.Account
            ? Player.AccountWinrate : Player.TierWinrate, RosterMetricKind.Winrate);
        internal double ContextPr => Value(context == DashboardRosterContext.Account ? Player.PR : Player.TierPR);
        public string ContextBattlesText => Format(Value(context == DashboardRosterContext.Account ? Player.Battles : Player.TierBattles), "0");
        public MetricItemViewModel ContextWinrateMetric => Metric(ContextWinrate, "P1", RosterMetricKind.Winrate);
        public MetricItemViewModel ContextPrMetric => Metric(ContextPr, "0", RosterMetricKind.PersonalRating);
        public string ContextWarning => context == DashboardRosterContext.Tier && IsTierLowSample ? "⚠" : "";
        public string ContextToolTip => context == DashboardRosterContext.Tier && IsTierLowSample
            ? Text("TierStatsSmallSample", "Small same-tier sample")
            : "";
        public string ContextPrLabel => context == DashboardRosterContext.Account ? Text("DashboardContextAccount", "Account") : Text("DashboardContextTier", "Tier");

        public string ShipBattlesText => Format(Value(Player.ShipBattles), "0");
        public MetricItemViewModel ShipWinrateMetric => Metric(Value(Player.ShipWinrate, RosterMetricKind.Winrate), "P1", RosterMetricKind.Winrate);
        public string ShipDamageText => Format(Value(Player.ShipAvgDmgPerBattle), "0");
        public MetricItemViewModel ShipPrMetric => Metric(Value(Player.ShipPR), "0", RosterMetricKind.PersonalRating);
        public PerformanceCellViewModel Performance { get; }
        public MetricItemViewModel PerformanceLabelMetric => Metric(Performance.RawValue ?? -1, "0",
            Performance.Metric == RosterPerformanceMetric.PR ? RosterMetricKind.PersonalRating : RosterMetricKind.Winrate);

        public DashboardPlayerRowViewModel(Player player, RosterPresentationOptions options,
            DashboardRosterContext context, bool loadCompleted)
        {
            Player = player;
            this.options = options;
            this.context = context;
            LoadCompleted = loadCompleted;
            Performance = RosterPresentationService.BuildPerformanceCell(player, options);
            UpdateBadges();
        }

        private void UpdateBadges()
        {
            var badges = RosterPresentationService.BuildStatusBadges(Player, options, failed: IsFetchFailed, loading: IsLoading);
            if (IsShipLowSample)
                badges.Add(new(RosterBadgeKind.LowSample, RosterBadgeSeverity.Warning, "低", Text("DashboardBadgeLowSample", "Low sample"), Text("DashboardBadgeLowSampleTip", "Current ship has fewer than 20 battles")));
            if (IsPartial)
                badges.Add(new(RosterBadgeKind.PartialData, RosterBadgeSeverity.Info, "…", Text("DashboardBadgePartial", "Partial"), Text("DashboardBadgePartialTip", "Available statistics are shown; missing metrics use a dash")));

            StatusBadges = badges;
            IdentityStatusBadgeCount = badges.Count(IsIdentityBadge);
            VisibleIdentityStatusBadges = badges.Where(IsIdentityBadge).Take(VisibleBadgeLimit).ToArray();
            AllStatusToolTip = string.Join(Environment.NewLine, badges.Select(badge => badge.ToolTip));
        }

        internal void SetContext(DashboardRosterContext value)
        {
            if (context == value) return;
            bool wasPartial = IsPartial;
            context = value;
            if (wasPartial != IsPartial)
            {
                UpdateBadges();
                Notify(nameof(StatusBadges));
                Notify(nameof(VisibleIdentityStatusBadges));
                Notify(nameof(IdentityStatusBadgeCount));
                Notify(nameof(AllStatusToolTip));
            }
            Notify(nameof(ContextBattlesText));
            Notify(nameof(ContextWinrateMetric));
            Notify(nameof(ContextPrMetric));
            Notify(nameof(ContextPrLabel));
            if (IsTierLowSample)
            {
                Notify(nameof(ContextWarning));
                Notify(nameof(ContextToolTip));
            }
        }

        private void Notify(string property) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));

        private static bool IsIdentityBadge(RosterStatusBadgeViewModel badge) =>
            badge.Kind is not (RosterBadgeKind.Watch or RosterBadgeKind.CustomMark or RosterBadgeKind.Note or RosterBadgeKind.LowSample);

        private static MetricItemViewModel Metric(double value, string format, RosterMetricKind kind) =>
            new("", RosterStatistic.Format(value, format, kind), value, kind, RosterStatistic.IsAvailable(value, kind), 1, RosterMetricEmphasis.Primary);

        private static string Format(double value, string format) =>
            RosterStatistic.Format(value, format);

        private bool Available(double value, RosterMetricKind kind = RosterMetricKind.Neutral) => Player.VisibleValue(value, kind == RosterMetricKind.Winrate).HasValue;
        private double Value(double value, RosterMetricKind kind = RosterMetricKind.Neutral) => Player.VisibleValue(value, kind == RosterMetricKind.Winrate) ?? -1;

        private static string Text(string resourceKey, string fallback) =>
            System.Windows.Application.Current?.TryFindResource(resourceKey) as string ?? fallback;
    }

    internal sealed class DashboardTeamSummary
    {
        public int TeamSize { get; init; }
        public int HiddenPlayerCount { get; init; }
        public bool HasHiddenStatsWarning => HiddenPlayerCount > 3;
        public string HiddenStatsWarning => string.Format(CultureInfo.CurrentCulture,
            System.Windows.Application.Current?.TryFindResource("DashboardHiddenStatsCount") as string ?? "{0} hidden", HiddenPlayerCount);
        public int ContextValidCount { get; init; }
        public int ShipValidCount { get; init; }
        public int ContextPrValidCount { get; init; }
        public int ShipPrValidCount { get; init; }
        public int ShipLowSampleCount { get; init; }
        public double? ContextWinrate { get; init; }
        public double? ContextPr { get; init; }
        public double? ShipWinrate { get; init; }
        public double? ShipPr { get; init; }
    }

    internal sealed class DashboardShipClassMatchup
    {
        public string Name { get; init; } = "";
        public int AllyCount { get; init; }
        public int EnemyCount { get; init; }
        public bool IsVisible => AllyCount + EnemyCount > 0;
        public DashboardComparisonMetric Winrate { get; init; } = DashboardComparisonMetric.Percentage(null, null, "");
        public DashboardComparisonMetric Pr { get; init; } = DashboardComparisonMetric.Integer(null, null, "");
        public string AllySummaryText => FormatSide(Name, AllyCount, Winrate.AllyText, Pr.AllyText);
        public string EnemySummaryText => FormatSide(Name, EnemyCount, Winrate.EnemyText, Pr.EnemyText);

        private static string FormatSide(string name, int count, string winrate, string pr) =>
            count == 0
                ? $"{name}  {Text("DashboardNoShipClass", "None")}"
                : $"{name}  {count} · {winrate} · PR {pr}";

        private static string Text(string resourceKey, string fallback) =>
            System.Windows.Application.Current?.TryFindResource(resourceKey) as string ?? fallback;
    }

    internal sealed class DashboardSummary
    {
        public DashboardTeamSummary Ally { get; }
        public DashboardTeamSummary Enemy { get; }
        public DashboardComparisonMetric ContextWinrate { get; }
        public DashboardComparisonMetric ContextPr { get; }
        public DashboardComparisonMetric ShipWinrate { get; }
        public DashboardComparisonMetric ShipPr { get; }
        public DashboardShipClassMatchup Carrier { get; init; } = new();
        public DashboardShipClassMatchup Destroyer { get; init; } = new();
        public bool CoverageInsufficient => new[] { Ally, Enemy }.Any(team =>
            Insufficient(team.ContextValidCount, team.TeamSize) || Insufficient(team.ShipValidCount, team.TeamSize) ||
            Insufficient(team.ContextPrValidCount, team.TeamSize) || Insufficient(team.ShipPrValidCount, team.TeamSize));
        public string SharedCoverageText =>
            ContextWinrate.HasIncompleteCoverage && !CoverageInsufficient &&
            ContextWinrate.CoverageText == ContextPr.CoverageText &&
            ContextWinrate.CoverageText == ShipWinrate.CoverageText &&
            ContextWinrate.CoverageText == ShipPr.CoverageText
                ? $"{Text("DashboardComparisonValidPlayers", "Valid players")}  {ContextWinrate.SideCoverageText}" : "";

        public DashboardSummary(DashboardRosterContext context = DashboardRosterContext.Account,
            DashboardTeamSummary? ally = null, DashboardTeamSummary? enemy = null)
        {
            Ally = ally ?? new();
            Enemy = enemy ?? new();
            bool account = context == DashboardRosterContext.Account;
            ContextWinrate = DashboardComparisonMetric.Percentage(Ally.ContextWinrate, Enemy.ContextWinrate,
                account ? Text("DashboardMetricAccountWinrate", "Account win rate") : Text("DashboardMetricTierWinrate", "Tier win rate"))
                .WithCoverage(Ally.ContextValidCount, Ally.TeamSize, Enemy.ContextValidCount, Enemy.TeamSize);
            ContextPr = DashboardComparisonMetric.Integer(Ally.ContextPr, Enemy.ContextPr,
                account ? Text("DashboardMetricAccountPr", "Account PR") : Text("DashboardMetricTierPr", "Tier PR"))
                .WithCoverage(Ally.ContextPrValidCount, Ally.TeamSize, Enemy.ContextPrValidCount, Enemy.TeamSize);
            ShipWinrate = DashboardComparisonMetric.Percentage(Ally.ShipWinrate, Enemy.ShipWinrate, Text("DashboardMetricShipWinrate", "Ship win rate"))
                .WithCoverage(Ally.ShipValidCount, Ally.TeamSize, Enemy.ShipValidCount, Enemy.TeamSize);
            ShipPr = DashboardComparisonMetric.Integer(Ally.ShipPr, Enemy.ShipPr, Text("DashboardMetricShipPr", "Ship PR"))
                .WithCoverage(Ally.ShipPrValidCount, Ally.TeamSize, Enemy.ShipPrValidCount, Enemy.TeamSize);
        }

        private static bool Insufficient(int valid, int total) => total > 0 && valid * 3 < total * 2;
        private static string Text(string resourceKey, string fallback) =>
            System.Windows.Application.Current?.TryFindResource(resourceKey) as string ?? fallback;
    }

    internal sealed class BattleDashboardViewModel : INotifyPropertyChanged
    {
        private Battlefield? battlefield;
        private bool loadCompleted;
        private DashboardRosterContext context = DashboardRosterContext.Account;
        private DashboardRosterFilter allyFilter;
        private DashboardRosterFilter enemyFilter;
        private int sortMode;
        private List<DashboardPlayerRowViewModel> allAllies = [];
        private List<DashboardPlayerRowViewModel> allEnemies = [];
        private readonly RosterItems<DashboardPlayerRowViewModel> allies = new();
        private readonly RosterItems<DashboardPlayerRowViewModel> enemies = new();
        private DashboardSummary summary = new();
        private DashboardBattleMetadata metadata = DashboardBattleMetadata.Empty;

        public event PropertyChangedEventHandler? PropertyChanged;
        public IReadOnlyList<DashboardPlayerRowViewModel> Allies => allies;
        public IReadOnlyList<DashboardPlayerRowViewModel> Enemies => enemies;
        public DashboardSummary Summary { get => summary; private set => Set(ref summary, value); }
        public DashboardBattleMetadata Metadata { get => metadata; private set => Set(ref metadata, value); }
        public DashboardRosterContext Context => context;
        public DashboardRosterFilter AllyFilter => allyFilter;
        public DashboardRosterFilter EnemyFilter => enemyFilter;
        public int SortMode => sortMode;
        public string ContextHeader => context == DashboardRosterContext.Account ? Text("DashboardContextAccount", "Account") : Text("DashboardContextTier", "Tier");
        public bool IsRosterEmpty => allAllies.Count == 0 && allEnemies.Count == 0;
        public int AllyTotalCount => allAllies.Count;
        public int EnemyTotalCount => allEnemies.Count;
        public bool WatchListAvailable { get; private set; } = true;
        public DashboardTeamHint? AllyHint => TeamHint(allAllies.Count, allies.Count, allyFilter);
        public DashboardTeamHint? EnemyHint => TeamHint(allEnemies.Count, enemies.Count, enemyFilter);

        public int? FilterCount(bool ally, DashboardRosterFilter filter)
        {
            var rows = ally ? allAllies : allEnemies;
            if (filter == DashboardRosterFilter.Marked && !WatchListAvailable) return null;
            if (rows.Count > 0 && WaitingForStats(filter)) return null;
            return filter == DashboardRosterFilter.All ? rows.Count : rows.Count(row => Matches(row, filter));
        }

        private bool WaitingForStats(DashboardRosterFilter filter) =>
            !loadCompleted && filter is DashboardRosterFilter.LowSample or DashboardRosterFilter.Anomaly;

        private DashboardTeamHint? TeamHint(int total, int visible, DashboardRosterFilter filter)
        {
            if (visible > 0 || IsRosterEmpty) return null;
            if (total == 0) return new(Text("DashboardNoTeam", "No players listed for this team."), false);
            if (WaitingForStats(filter))
                return new(Text("RosterStateLoading", "Waiting for statistics"), true);

            return filter switch
            {
                DashboardRosterFilter.Marked => new(Text("DashboardNoMarked", "No marked players on this team."), true),
                DashboardRosterFilter.LowSample => new(Text("DashboardNoLowSample", "No players found with fewer than 20 battles in their ship."), true),
                DashboardRosterFilter.Anomaly => new(Text("DashboardNoAnomaly", "No players match the issues filter."), true),
                _ => null
            };
        }

        public void Update(Battlefield newBattlefield, bool completed, DashboardBattleMetadata newMetadata)
        {
            battlefield = newBattlefield;
            loadCompleted = completed;
            Metadata = newMetadata;
            Rebuild();
        }

        public void SetContext(DashboardRosterContext value)
        {
            if (context == value) return;
            context = value;
            foreach (var row in allAllies) row.SetContext(value);
            foreach (var row in allEnemies) row.SetContext(value);
            NotifyPropertyChanged(nameof(Context));
            UpdateSummaryAndFilters();
        }

        public void SetWatchAvailability(bool available)
        {
            if (WatchListAvailable == available) return;
            WatchListAvailable = available;
            if (!available)
            {
                if (allyFilter == DashboardRosterFilter.Marked) SetFilter(true, DashboardRosterFilter.All);
                if (enemyFilter == DashboardRosterFilter.Marked) SetFilter(false, DashboardRosterFilter.All);
            }
            NotifyPropertyChanged(nameof(WatchListAvailable));
        }

        public void SetFilter(bool ally, DashboardRosterFilter value)
        {
            if (!WatchListAvailable && value == DashboardRosterFilter.Marked) return;
            if (value == (ally ? allyFilter : enemyFilter)) return;
            if (ally) allyFilter = value;
            else enemyFilter = value;
            ApplyFilter(ally);
            NotifyPropertyChanged(ally ? nameof(AllyFilter) : nameof(EnemyFilter));
        }

        public void SetSortMode(int value)
        {
            if (sortMode == value) return;
            sortMode = value;
            NotifyPropertyChanged(nameof(SortMode));
            ApplyFilters();
        }

        // Badges and notes affect marked filters, never the team statistics.
        internal void RefreshMarkers(Player player)
        {
            bool ally = player.Relation is "0" or "1";
            var rows = ally ? allAllies : allEnemies;
            int index = rows.FindIndex(row => ReferenceEquals(row.Player, player));
            if (index < 0) return;
            rows[index] = new DashboardPlayerRowViewModel(player, RosterPresentationOptions.FromCurrentSettings(), context, loadCompleted);
            ApplyFilter(ally);
        }

        public void RefreshPresentation()
        {
            NotifyPropertyChanged(nameof(Metadata));
            Rebuild();
        }

        private void Rebuild()
        {
            if (battlefield == null)
            {
                allAllies.Clear();
                allEnemies.Clear();
                Summary = new(context);
                ApplyFilters();
                return;
            }

            var options = RosterPresentationOptions.FromCurrentSettings();
            allAllies = DashboardPresentationService.CreateRows(battlefield.Allies, options, context, loadCompleted);
            allEnemies = DashboardPresentationService.CreateRows(battlefield.Enemies, options, context, loadCompleted);
            NotifyCounts();
            UpdateSummaryAndFilters();
        }

        private void UpdateSummaryAndFilters()
        {
            Summary = DashboardPresentationService.BuildSummary(allAllies, allEnemies, context);
            ApplyFilters();
        }

        private void ApplyFilters()
        {
            ApplyFilter(true);
            ApplyFilter(false);
        }

        private void ApplyFilter(bool ally)
        {
            var rows = ally ? allAllies : allEnemies;
            DashboardRosterFilter filter = ally ? allyFilter : enemyFilter;
            var matches = filter == DashboardRosterFilter.All ? rows : rows.Where(row => Matches(row, filter));
            var visible = PlayerOrder.Sort(matches, row => row.Player, sortMode, Properties.Settings.Default.WinrateTypeUsed != 0).ToArray();
            for (int i = 0; i < visible.Length; i++)
            {
                visible[i].StartsShipGroup = SortMode is 0 or 1 or 2 && i > 0 &&
                    !string.Equals(visible[i - 1].Player.ShipType, visible[i].Player.ShipType, StringComparison.OrdinalIgnoreCase);
            }
            (ally ? allies : enemies).ReplaceWith(visible);
            NotifyPropertyChanged(ally ? nameof(Allies) : nameof(Enemies));
            NotifyPropertyChanged(ally ? nameof(AllyHint) : nameof(EnemyHint));
        }

        private static bool Matches(DashboardPlayerRowViewModel row, DashboardRosterFilter filter) => filter switch
        {
            DashboardRosterFilter.Marked => row.IsMarked,
            DashboardRosterFilter.LowSample => row.IsShipLowSample,
            DashboardRosterFilter.Anomaly => row.IsAnomaly,
            _ => true
        };

        private void NotifyCounts()
        {
            NotifyPropertyChanged(nameof(IsRosterEmpty));
            NotifyPropertyChanged(nameof(AllyTotalCount));
            NotifyPropertyChanged(nameof(EnemyTotalCount));
        }

        private void Set<T>(ref T field, T value, [CallerMemberName] string propertyName = "")
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            NotifyPropertyChanged(propertyName);
        }

        private void NotifyPropertyChanged([CallerMemberName] string propertyName = "") =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        private static string Text(string resourceKey, string fallback) =>
            System.Windows.Application.Current?.TryFindResource(resourceKey) as string ?? fallback;
    }
}
