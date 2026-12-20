using System.Collections.Specialized;
using ApeRadar.Models;
using ApeRadar.Services;
using ApeRadar.ViewModels;
using Xunit;

namespace ApeRadar.Tests;

[Trait("Category", "Smoke")]
public sealed class DashboardPresentationTests
{
    [Theory]
    [InlineData("[VKS]", "[VKS] huaj_block")]
    [InlineData("VKS", "[VKS] huaj_block")]
    [InlineData("", "huaj_block")]
    [InlineData("  ", "huaj_block")]
    public void PlayerName_UsesOnePairOfClanBrackets(string clanTag, string expected)
    {
        Player player = CreatePlayer("huaj_block", "1", 3231, 0.544, 1456, 348, 0.532, 1487);
        player.ClanTag = clanTag;

        Assert.Equal(expected, CreateRow(player, true).PlayerDisplayName);
    }

    [Fact]
    public void ContextSwitch_ChangesOnlyContextStatisticsAndKeepsBothPrValues()
    {
        Player ally = CreatePlayer("Ally", "1", 5_000, 0.56, 1_500, 120, 0.54, 1_620);
        Player enemy = CreatePlayer("Enemy", "2", 4_000, 0.51, 1_100, 80, 0.49, 980);
        BattleDashboardViewModel dashboard = CreateDashboard(ally, enemy);

        DashboardPlayerRowViewModel account = Assert.Single(dashboard.Allies);
        Assert.Equal("5000", account.ContextBattlesText);
        Assert.Equal("1500", account.ContextPrMetric.DisplayValue);
        Assert.Equal("1620", account.ShipPrMetric.DisplayValue);

        dashboard.SetContext(DashboardRosterContext.Tier);

        DashboardPlayerRowViewModel tier = Assert.Single(dashboard.Allies);
        Assert.Same(account, tier);
        Assert.Equal("80", tier.ContextBattlesText);
        Assert.Equal("1400", tier.ContextPrMetric.DisplayValue);
        Assert.Equal("1620", tier.ShipPrMetric.DisplayValue);

        dashboard.SetContext(DashboardRosterContext.Account);
        DashboardPlayerRowViewModel restored = Assert.Single(dashboard.Allies);
        Assert.Same(account, restored);
        Assert.Equal("1500", restored.ContextPrMetric.DisplayValue);
        Assert.Equal("1620", restored.ShipPrMetric.DisplayValue);
    }

    [Theory]
    [InlineData(19, true)]
    [InlineData(20, false)]
    public void ShipLowSample_UsesTwentyBattleBoundary(double battles, bool expected)
    {
        DashboardPlayerRowViewModel row = CreateRow(CreatePlayer("Sample", "1", 2_000, 0.52, 1_200, battles, 0.51, 1_100), true);

        Assert.Equal(expected, row.IsShipLowSample);
        Assert.Equal(expected, row.StatusBadges.Any(badge => badge.Kind == RosterBadgeKind.LowSample));
    }

    [Theory]
    [InlineData(WatchStatus.POSITIVE)]
    [InlineData(WatchStatus.NEGTIVE)]
    [InlineData(WatchStatus.CHEATER)]
    public void WatchStatus_RemainsInMarkedFilterAndDetailsWithoutIdentityBadgeOrOverflow(WatchStatus watch)
    {
        Player player = CreatePlayer("Watched", "1", 2000, 0.52, 1200, 80, 0.51, 1100);
        player.WatchStatus = watch;
        BattleDashboardViewModel dashboard = CreateDashboard(player);
        dashboard.SetFilter(true, DashboardRosterFilter.Marked);
        DashboardPlayerRowViewModel row = Assert.Single(dashboard.Allies);

        Assert.Same(player, row.Player);
        Assert.Equal(1, dashboard.FilterCount(true, DashboardRosterFilter.Marked));
        Assert.Empty(row.VisibleIdentityStatusBadges);
        Assert.Equal(0, row.IdentityStatusBadgeCount);
        RosterStatusBadgeViewModel watchBadge = Assert.Single(row.StatusBadges, badge => badge.Kind == RosterBadgeKind.Watch);
        Assert.Contains(watchBadge.ToolTip, row.PlayerIdentityToolTip);
        Assert.Contains(new PlayerDetailCardViewModel(player, row.StatusBadges).StatusBadges,
            badge => badge.Kind == RosterBadgeKind.Watch);
    }

    [Theory]
    [InlineData("")]
    [InlineData("可靠队友 输出稳定")]
    public void LowSample_DoesNotOccupyIdentityBadgesOrOverflow(string note)
    {
        Player player = CreatePlayer("Low", "1", 2000, 0.52, 1200, 5, 0.51, 1100);
        player.Note = note;
        DashboardPlayerRowViewModel row = CreateRow(player, true);

        Assert.Contains(row.StatusBadges, badge => badge.Kind == RosterBadgeKind.LowSample);
        Assert.Empty(row.VisibleIdentityStatusBadges);
        Assert.Equal(0, row.IdentityStatusBadgeCount);
        Assert.Equal(note.Length > 0, row.HasNotes);
        Assert.Contains(new PlayerDetailCardViewModel(player, row.StatusBadges).StatusBadges,
            badge => badge.Kind == RosterBadgeKind.LowSample);

        BattleDashboardViewModel dashboard = CreateDashboard(player);
        dashboard.SetFilter(true, DashboardRosterFilter.LowSample);
        Assert.Same(player, Assert.Single(dashboard.Allies).Player);
        Assert.Equal(1, dashboard.FilterCount(true, DashboardRosterFilter.LowSample));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(4, 0)]
    [InlineData(0, 4)]
    [InlineData(4, 4)]
    [InlineData(12, 12)]
    public void HiddenStatsWarning_RequiresMoreThanThreeHiddenPlayersOnThatTeam(int allyHidden, int enemyHidden)
    {
        Player[] players = Enumerable.Range(0, 24).Select(index =>
        {
            Player player = CreatePlayer($"Player{index}", index < 12 ? "1" : "2", 2000, 0.52, 1200, 80, 0.51, 1100);
            player.IsHidden = index < 12 ? index < allyHidden : index - 12 < enemyHidden;
            return player;
        }).ToArray();
        BattleDashboardViewModel dashboard = CreateDashboard(players);

        Assert.Equal(allyHidden, dashboard.Summary.Ally.HiddenPlayerCount);
        Assert.Equal(enemyHidden, dashboard.Summary.Enemy.HiddenPlayerCount);
        Assert.Equal(allyHidden > 3, dashboard.Summary.Ally.HasHiddenStatsWarning);
        Assert.Equal(enemyHidden > 3, dashboard.Summary.Enemy.HasHiddenStatsWarning);
        dashboard.SetFilter(true, DashboardRosterFilter.Marked);
        Assert.Empty(dashboard.Allies);
        Assert.Equal(allyHidden > 3, dashboard.Summary.Ally.HasHiddenStatsWarning);
        Assert.Equal(enemyHidden > 3, dashboard.Summary.Enemy.HasHiddenStatsWarning);
    }

    [Fact]
    public void MissingStatistics_AreNotCountedAsHiddenPlayers()
    {
        Player[] players = Enumerable.Range(0, 4).Select(index =>
        {
            Player player = CreatePlayer($"Failed{index}", "1", -1, -1, -1, -1, -1, -1);
            player.IsDataFetchFailed = true;
            return player;
        }).ToArray();
        BattleDashboardViewModel dashboard = CreateDashboard(players);

        Assert.Equal(0, dashboard.Summary.Ally.HiddenPlayerCount);
        Assert.False(dashboard.Summary.Ally.HasHiddenStatsWarning);
        Assert.True(dashboard.Summary.CoverageInsufficient);
    }

    [Theory]
    [InlineData(49, true)]
    [InlineData(50, false)]
    public void TierLowSample_UsesFiftyBattleBoundary(double battles, bool expected)
    {
        Player player = CreatePlayer("Tier", "1", 2_000, 0.52, 1_200, 80, 0.51, 1_100);
        player.TierBattles = battles;
        DashboardPlayerRowViewModel row = CreateRow(player, true, DashboardRosterContext.Tier);

        Assert.Equal(expected, row.IsTierLowSample);
        Assert.Equal(expected ? "⚠" : "", row.ContextWarning);
    }

    [Fact]
    public void LoadingAndFinalFailure_AreDistinguished()
    {
        Player unresolved = new("Unresolved", Server.ASIA, "1", "3760142160");

        DashboardPlayerRowViewModel loading = CreateRow(unresolved, false);
        DashboardPlayerRowViewModel failed = CreateRow(unresolved, true);

        Assert.True(loading.IsLoading);
        Assert.False(loading.IsAnomaly);
        Assert.Contains(loading.StatusBadges, badge => badge.Kind == RosterBadgeKind.Loading);
        Assert.True(failed.IsFetchFailed);
        Assert.True(failed.IsAnomaly);
        Assert.Contains(failed.StatusBadges, badge => badge.Kind == RosterBadgeKind.FetchFailed);
    }

    [Fact]
    public void KnownPlayerWithFailedAccountEndpoint_IsMarkedAsFetchFailure()
    {
        Player failedPlayer = new("Known", Server.ASIA, "1", "3760142160")
        {
            ID = "123456",
            IsDataFetchFailed = true
        };

        DashboardPlayerRowViewModel failed = CreateRow(failedPlayer, true);

        Assert.True(failed.IsFetchFailed);
        Assert.True(failed.IsAnomaly);
        Assert.Contains(failed.StatusBadges, badge => badge.Kind == RosterBadgeKind.FetchFailed);
    }

    [Fact]
    public void Summary_IncludesLowSamplesButExcludesHiddenPlayers()
    {
        Player low = CreatePlayer("Low", "1", 100, 0.50, 900, 5, 0.40, 600);
        Player regular = CreatePlayer("Regular", "1", 4_000, 0.60, 1_800, 300, 0.60, 1_800);
        Player hidden = CreatePlayer("Hidden", "1", 9_000, 0.90, 3_000, 500, 0.90, 3_000);
        hidden.IsHidden = true;
        Player enemy = CreatePlayer("Enemy", "2", 2_000, 0.50, 1_000, 100, 0.50, 1_000);
        BattleDashboardViewModel dashboard = CreateDashboard(low, regular, hidden, enemy);

        Assert.Equal(2, dashboard.Summary.Ally.ContextValidCount);
        Assert.Equal(2, dashboard.Summary.Ally.ShipValidCount);
        Assert.Equal(1, dashboard.Summary.Ally.ShipLowSampleCount);
        Assert.Equal(0.55, dashboard.Summary.Ally.ContextWinrate!.Value, 5);
        Assert.Equal(0.50, dashboard.Summary.Ally.ShipWinrate!.Value, 5);
        Assert.False(dashboard.Summary.CoverageInsufficient);
    }

    [Fact]
    public void ComparisonDifference_UsesDisplayedPrecision()
    {
        DashboardComparisonMetric equal = DashboardComparisonMetric.Percentage(0.50041, 0.50044, "WR");
        DashboardComparisonMetric winrate = DashboardComparisonMetric.Percentage(0.586, 0.567, "WR");
        DashboardComparisonMetric ally = DashboardComparisonMetric.Integer(1_200.6, 1_200.4, "PR");
        DashboardComparisonMetric enemy = DashboardComparisonMetric.Integer(1_200.4, 1_200.6, "PR");
        DashboardComparisonMetric midpoint = DashboardComparisonMetric.Integer(1_200.5, 1_200.4, "PR");
        DashboardComparisonMetric missing = DashboardComparisonMetric.Integer(null, 1_200, "PR");

        Assert.Equal(("0", 0), (equal.DifferenceText, equal.DifferenceSign));
        Assert.Equal(("+" + 1.9.ToString("0.0"), 1), (winrate.DifferenceText, winrate.DifferenceSign));
        Assert.Equal(("+1", 1), (ally.DifferenceText, ally.DifferenceSign));
        Assert.Equal(("−1", -1), (enemy.DifferenceText, enemy.DifferenceSign));
        Assert.Equal(midpoint.AllyText, midpoint.EnemyText);
        Assert.Equal(("0", 0), (midpoint.DifferenceText, midpoint.DifferenceSign));
        Assert.Equal(("—", 0), (missing.DifferenceText, missing.DifferenceSign));
    }

    [Fact]
    public void ShipGroupLines_FollowAdjacentVisibleRowsOnEachTeamOnlyForShipTypeSorts()
    {
        Player Ship(string name, string type, double winrate, bool marked, string team = "1")
        {
            Player ship = CreatePlayer(name, team, 1000, winrate, 1200, 40, 0.5, 1200);
            ship.ShipType = type;
            ship.IsCustomMarked = marked;
            return ship;
        }

        Player firstCruiser = Ship("CA1", "Cruiser", 0.56, false);
        firstCruiser.ShipBattles = 8;
        var dashboard = CreateDashboard(
            Ship("BB", "Battleship", 0.60, true), firstCruiser,
            Ship("CA2", "Cruiser", 0.53, true), Ship("CA3", "Cruiser", 0.51, true),
            Ship("DD", "Destroyer", 0.52, true), Ship("BB2", "Battleship", 0.58, true, "2"),
            Ship("DD2", "Destroyer", 0.48, false, "2"));
        string[] Boundaries(IReadOnlyList<DashboardPlayerRowViewModel> rows) =>
            rows.Where(row => row.StartsShipGroup).Select(row => row.Player.Name).ToArray();

        foreach (int mode in new[] { 0, 1, 2 })
        {
            dashboard.SetSortMode(mode);
            Assert.Equal(new[] { "CA1", "DD" }, Boundaries(dashboard.Allies));
            Assert.Equal(new[] { "DD2" }, Boundaries(dashboard.Enemies));
        }
        dashboard.SetFilter(true, DashboardRosterFilter.Marked);
        Assert.Equal(new[] { "CA2", "DD" }, Boundaries(dashboard.Allies));
        Assert.Equal(new[] { "DD2" }, Boundaries(dashboard.Enemies));
        dashboard.SetFilter(true, DashboardRosterFilter.LowSample);
        Assert.Same(firstCruiser, Assert.Single(dashboard.Allies).Player);
        Assert.Empty(Boundaries(dashboard.Allies));
        dashboard.SetFilter(false, DashboardRosterFilter.Marked);
        Assert.Empty(Boundaries(dashboard.Enemies));
        dashboard.SetFilter(true, DashboardRosterFilter.All);
        Assert.Equal(new[] { "CA1", "DD" }, Boundaries(dashboard.Allies));
        dashboard.SetSortMode(4);
        Assert.Empty(Boundaries(dashboard.Allies));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ChangingAFilterOnlyRefreshesTheChosenTeam(bool ally)
    {
        var dashboard = CreateDashboard(
            CreatePlayer("Ally", "1", 2000, 0.52, 1200, 20, 0.51, 1100),
            CreatePlayer("Enemy", "2", 2000, 0.52, 1200, 60, 0.51, 1100));
        List<string?> changes = new();
        dashboard.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        dashboard.SetFilter(ally, DashboardRosterFilter.LowSample);

        Assert.Empty(ally ? dashboard.Allies : dashboard.Enemies);
        Assert.False(dashboard.IsRosterEmpty);
        Assert.DoesNotContain(ally ? nameof(dashboard.Enemies) : nameof(dashboard.Allies), changes);
        changes.Clear();
        dashboard.SetFilter(ally, DashboardRosterFilter.LowSample);
        Assert.Empty(changes);

        dashboard.SetFilter(ally, DashboardRosterFilter.All);
        Assert.Single(dashboard.Allies);
        Assert.Single(dashboard.Enemies);
        Assert.DoesNotContain(ally ? nameof(dashboard.Enemies) : nameof(dashboard.Allies), changes);
    }

    [Fact]
    public void FilterHintsFollowChangesInTheRosterWithoutASecondClick()
    {
        var first = CreatePlayer("First", "1", 2000, 0.52, 1200, 20, 0.51, 1100);
        var dashboard = CreateDashboard(first);
        dashboard.SetFilter(true, DashboardRosterFilter.Anomaly);
        Assert.True(dashboard.AllyHint?.CanShowAll);
        Assert.False(dashboard.EnemyHint?.CanShowAll);
        first.IsDataFetchFailed = true;
        dashboard.RefreshPresentation();
        Assert.Null(dashboard.AllyHint);
        Assert.Equal(1, dashboard.FilterCount(true, DashboardRosterFilter.Anomaly));
        dashboard.SetFilter(true, DashboardRosterFilter.Marked);
        first.IsCustomMarked = true;
        dashboard.RefreshPresentation();
        Assert.Null(dashboard.AllyHint);
        first.IsCustomMarked = false;
        dashboard.RefreshPresentation();
        Assert.True(dashboard.AllyHint?.CanShowAll);
        Assert.Empty(dashboard.Allies);

        var empty = CreateDashboard();
        empty.SetFilter(false, DashboardRosterFilter.Marked);
        Assert.Null(empty.AllyHint);
        Assert.Null(empty.EnemyHint);
    }

    [Fact]
    public void WatchReadFailureOnlyResetsTheFilterThatDependsOnWatchStatus()
    {
        var ally = CreatePlayer("Ally", "1", 2000, 0.52, 1200, 2, 0.51, 1100);
        var enemy = CreatePlayer("Enemy", "2", 2000, 0.52, 1200, 80, 0.51, 1100);
        var dashboard = CreateDashboard(ally, enemy);
        dashboard.SetFilter(true, DashboardRosterFilter.LowSample);
        dashboard.SetFilter(false, DashboardRosterFilter.Marked);
        Assert.Empty(dashboard.Enemies);
        dashboard.SetWatchAvailability(false);
        Assert.Null(dashboard.FilterCount(true, DashboardRosterFilter.Marked));
        Assert.Null(dashboard.FilterCount(false, DashboardRosterFilter.Marked));
        Assert.Equal(DashboardRosterFilter.LowSample, dashboard.AllyFilter);
        Assert.Equal(DashboardRosterFilter.All, dashboard.EnemyFilter);
        dashboard.SetFilter(false, DashboardRosterFilter.Marked);
        Assert.Same(enemy, Assert.Single(dashboard.Enemies).Player);
        enemy.IsCustomMarked = true;
        dashboard.SetWatchAvailability(true);
        dashboard.RefreshPresentation();
        Assert.Equal(1, dashboard.FilterCount(false, DashboardRosterFilter.Marked));
        Assert.Equal(0, dashboard.FilterCount(true, DashboardRosterFilter.Marked));
    }

    [Fact]
    public void SortingAndFilteringReuseRowsAndKeepTheFullTeamSummary()
    {
        Player marked = CreatePlayer("Marked", "1", 1_000, 0.45, 800, 10, 0.42, 700);
        marked.IsCustomMarked = true;
        Player strong = CreatePlayer("Strong", "1", 9_000, 0.61, 1_900, 300, 0.60, 1_850);
        Player enemy = CreatePlayer("Enemy", "2", 2_000, 0.50, 1_000, 100, 0.50, 1_000);
        BattleDashboardViewModel dashboard = CreateDashboard(marked, strong, enemy);
        dashboard.SetSortMode(6);
        var summary = dashboard.Summary;
        var markedRow = dashboard.Allies.Single(row => row.Player == marked);
        var strongRow = dashboard.Allies.Single(row => row.Player == strong);
        Assert.Same(strongRow, dashboard.Allies[0]);

        dashboard.SetFilter(true, DashboardRosterFilter.Marked);

        DashboardPlayerRowViewModel filtered = Assert.Single(dashboard.Allies);
        Assert.Same(marked, filtered.Player);
        Assert.Same(markedRow, filtered);
        dashboard.SetSortMode(7);
        dashboard.SetFilter(true, DashboardRosterFilter.All);
        Assert.Same(markedRow, dashboard.Allies[0]);
        Assert.Same(strongRow, dashboard.Allies[1]);
        Assert.Same(summary, dashboard.Summary);
    }

    [Fact]
    public void SwitchingContextUpdatesPartialBadgesAndAnomaliesForHiddenAndVisibleRows()
    {
        var first = CreatePlayer("First", "1", 100, .5, 1000, 30, .5, 1000);
        first.TierPR = -1;
        first.TierBattles = 12;
        var enemy = CreatePlayer("Enemy", "2", 500, .7, 1800, 60, .6, 1800);
        var dashboard = CreateDashboard(first, enemy);
        var row = Assert.Single(dashboard.Allies);
        var opposite = Assert.Single(dashboard.Enemies);
        var original = opposite.StatusBadges;
        dashboard.SetFilter(true, DashboardRosterFilter.Anomaly);
        Assert.Empty(dashboard.Allies);

        dashboard.SetContext(DashboardRosterContext.Tier);
        Assert.Same(row, Assert.Single(dashboard.Allies));
        Assert.Equal(1, row.IdentityStatusBadgeCount);
        Assert.Equal(RosterBadgeKind.PartialData, Assert.Single(row.VisibleIdentityStatusBadges).Kind);
        Assert.Contains(row.VisibleIdentityStatusBadges[0].ToolTip, row.AllStatusToolTip);
        Assert.Equal("⚠", row.ContextWarning);
        Assert.Null(dashboard.Summary.Ally.ContextPr);
        Assert.Equal(1, dashboard.FilterCount(true, DashboardRosterFilter.Anomaly));
        Assert.Same(original, Assert.Single(dashboard.Enemies).StatusBadges);

        dashboard.SetContext(DashboardRosterContext.Account);
        Assert.Empty(dashboard.Allies);
        Assert.Empty(row.VisibleIdentityStatusBadges);
        Assert.Empty(row.ContextWarning);
        Assert.Empty(row.AllStatusToolTip);
        Assert.Equal(1000, dashboard.Summary.Ally.ContextPr);
        Assert.Equal(0, dashboard.FilterCount(true, DashboardRosterFilter.Anomaly));
    }

    [Fact]
    public void ANewMarkerUpdatesOneRowAndCanBringAFilteredPlayerBack()
    {
        var first = CreatePlayer("First", "1", 100, .5, 1000, 30, .5, 1000);
        var second = CreatePlayer("Second", "1", 300, .6, 1400, 50, .5, 1400);
        var enemy = CreatePlayer("Enemy", "2", 500, .7, 1800, 60, .6, 1800);
        var dashboard = CreateDashboard(first, second, enemy);
        dashboard.SetSortMode(6);
        var stable = dashboard.Allies[0];
        var opposite = Assert.Single(dashboard.Enemies);
        var totals = dashboard.Summary;
        first.Note = "A private note";
        dashboard.RefreshMarkers(first);
        Assert.Same(stable, dashboard.Allies[0]);
        Assert.True(dashboard.Allies[1].HasNotes);
        Assert.Contains(dashboard.Allies[1].StatusBadges, badge => badge.NoteText == first.Note);

        dashboard.SetFilter(true, DashboardRosterFilter.Marked);
        Assert.Empty(dashboard.Allies);
        first.IsCustomMarked = true;
        dashboard.RefreshMarkers(first);
        Assert.Same(first, Assert.Single(dashboard.Allies).Player);
        Assert.Null(dashboard.AllyHint);
        Assert.Equal(1, dashboard.FilterCount(true, DashboardRosterFilter.Marked));
        Assert.Same(opposite, Assert.Single(dashboard.Enemies));
        Assert.Same(totals, dashboard.Summary);
    }

    [Fact]
    public void RebuildingAndFilteringKeepBoundListsAndReplaceStaleRows()
    {
        Player first = CreatePlayer("First", "1", 100, .5, 1000, 30, .5, 1000);
        Player second = CreatePlayer("Second", "1", 300, .6, 1400, 50, .5, 1400);
        Player enemy = CreatePlayer("Enemy", "2", 500, .7, 1800, 60, .6, 1800);
        var dashboard = CreateDashboard(first, second, enemy);
        var allies = dashboard.Allies;
        var enemies = dashboard.Enemies;
        var changes = new List<NotifyCollectionChangedAction>();
        Assert.IsAssignableFrom<INotifyCollectionChanged>(allies)
            .CollectionChanged += (_, e) => changes.Add(e.Action);

        dashboard.SetSortMode(6);
        Assert.Same(second, allies[0].Player);
        dashboard.SetFilter(true, DashboardRosterFilter.Marked);
        Assert.Empty(allies);
        first.IsCustomMarked = true;
        dashboard.RefreshPresentation();
        Assert.Same(first, Assert.Single(allies).Player);
        dashboard.SetFilter(true, DashboardRosterFilter.All);
        dashboard.SetContext(DashboardRosterContext.Tier);
        Assert.Same(allies, dashboard.Allies);
        Assert.Same(enemies, dashboard.Enemies);
        Assert.Same(enemy, Assert.Single(enemies).Player);
        Assert.Equal(new[] { second, first }, allies.Select(row => row.Player));
        Assert.Contains(NotifyCollectionChangedAction.Replace, changes);
        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, changes);
    }

    [Fact]
    public void ShipClassSummary_IsOnlyVisibleWhenClassExists()
    {
        Player carrier = CreatePlayer("Carrier", "1", 3_000, 0.55, 1_400, 100, 0.54, 1_350);
        carrier.ShipType = "AirCarrier";
        Player destroyer = CreatePlayer("Destroyer", "2", 3_000, 0.51, 1_100, 90, 0.50, 1_050);
        destroyer.ShipType = "Destroyer";
        BattleDashboardViewModel dashboard = CreateDashboard(carrier, destroyer);

        Assert.True(dashboard.Summary.Carrier.IsVisible);
        Assert.Equal(1, dashboard.Summary.Carrier.AllyCount);
        Assert.Equal(0, dashboard.Summary.Carrier.EnemyCount);
        Assert.True(dashboard.Summary.Destroyer.IsVisible);
        Assert.Equal(0, dashboard.Summary.Destroyer.AllyCount);
        Assert.Equal(1, dashboard.Summary.Destroyer.EnemyCount);
        Assert.Contains(dashboard.Summary.Carrier.Name, dashboard.Summary.Carrier.AllySummaryText);
        Assert.Contains(dashboard.Summary.Carrier.Name, dashboard.Summary.Carrier.EnemySummaryText);
        Assert.Contains(dashboard.Summary.Destroyer.Name, dashboard.Summary.Destroyer.AllySummaryText);
        Assert.Contains(dashboard.Summary.Destroyer.Name, dashboard.Summary.Destroyer.EnemySummaryText);
    }

    [Fact]
    public void Karma_UsesOriginalSuperscriptValueIncludingZero()
    {
        Player zero = CreatePlayer("Zero", "1", 1_000, 0.50, 1_000, 50, 0.50, 1_000);
        zero.Karma = 0;
        Player positive = CreatePlayer("Positive", "1", 1_000, 0.50, 1_000, 50, 0.50, 1_000);
        positive.Karma = 2;

        DashboardPlayerRowViewModel zeroRow = CreateRow(zero, true);
        DashboardPlayerRowViewModel positiveRow = CreateRow(positive, true);

        Assert.True(zeroRow.HasKarma);
        Assert.Equal("0", zeroRow.KarmaText);
        Assert.True(positiveRow.HasKarma);
        Assert.Equal("2", positiveRow.KarmaText);
    }

    [Theory]
    [InlineData(null, "Dashboard")]
    [InlineData("unknown", "Dashboard")]
    [InlineData("Dashboard", "Dashboard")]
    [InlineData("Legacy", "Legacy")]
    public void InterfaceStyle_NormalizesUnknownValues(string? value, string expected) =>
        Assert.Equal(expected, ConfigWindow.NormalizeMainInterfaceStyle(value));

    [Fact]
    public void MissingPr_KeepsWinratesDamageBattlesAndIndependentCoverage()
    {
        Player partial = CreatePlayer("Partial", "1", 780, 0.483, -1, 12, 0.492, -1);
        partial.TierPR = -1;
        Player complete = CreatePlayer("Complete", "1", 2000, 0.60, 1800, 300, 0.60, 1800);
        BattleDashboardViewModel dashboard = CreateDashboard(partial, complete);
        DashboardPlayerRowViewModel row = dashboard.Allies.Single(row => row.Player == partial);
        Assert.Equal("780", row.ContextBattlesText);
        Assert.True(row.ContextWinrateMetric.IsAvailable);
        Assert.False(row.ContextPrMetric.IsAvailable);
        Assert.Equal("12", row.ShipBattlesText);
        Assert.Equal("90000", row.ShipDamageText);
        Assert.True(row.IsShipLowSample);
        Assert.Contains(row.StatusBadges, badge => badge.Kind == RosterBadgeKind.PartialData);
        Assert.Equal(2, dashboard.Summary.ContextWinrate.AllyValidCount);
        Assert.Equal(1, dashboard.Summary.ContextPr.AllyValidCount);
        Assert.Equal(2, dashboard.Summary.ShipWinrate.AllyValidCount);
        Assert.Equal(1, dashboard.Summary.ShipPr.AllyValidCount);
        Assert.Equal(0.5415, dashboard.Summary.Ally.ContextWinrate!.Value, 5);
        Assert.Equal(1800, dashboard.Summary.Ally.ContextPr);
        dashboard.SetContext(DashboardRosterContext.Tier);
        Assert.True(dashboard.Allies.Single(row => row.Player == partial).ContextWinrateMetric.IsAvailable);
        Assert.Equal(1, dashboard.Summary.ContextPr.AllyValidCount);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(1.01)]
    [InlineData(-1)]
    public void InvalidWinrate_IsExcludedWithoutHidingOtherMetrics(double winrate)
    {
        Player player = CreatePlayer("Invalid", "1", 100, winrate, 1200, 50, 0.5, 1000);
        BattleDashboardViewModel dashboard = CreateDashboard(player);
        DashboardPlayerRowViewModel row = Assert.Single(dashboard.Allies);
        Assert.Equal("—", row.ContextWinrateMetric.DisplayValue);
        Assert.Equal("100", row.ContextBattlesText);
        Assert.Equal("1200", row.ContextPrMetric.DisplayValue);
        Assert.Null(dashboard.Summary.Ally.ContextWinrate);
        Assert.Equal(1, dashboard.Summary.Ally.ContextPrValidCount);
    }

    [Fact]
    public void HiddenStatistics_AreExcludedFromBothInterfacesEvenWhenCachedValuesRemain()
    {
        Player player = CreatePlayer("HiddenCached", "1", 2000, 0.6, 1800, 50, 0.5, 1200);
        player.IsHidden = true;
        DashboardPlayerRowViewModel row = CreateRow(player, true);
        Assert.Equal("—", row.ContextBattlesText);
        Assert.Equal("—", row.ShipDamageText);
        var classic = RosterPresentationService.CreateRow(player, RosterPresentationOptions.FromCurrentSettings());
        Assert.All(classic.AccountMetrics.Items, metric => Assert.False(metric.IsAvailable));
        Assert.All(classic.ShipMetrics.Items, metric => Assert.False(metric.IsAvailable));
    }

    [Fact]
    public void MissingIdentityAndFailedRowsCannotContributeOldValuesToTheRoster()
    {
        var failed = CreatePlayer("Failed", "1", 400, .7, 1700, 51, .8, 1300);
        failed.IsDataFetchFailed = true;
        var unknown = CreatePlayer("Unknown", "1", 300, .6, 900, 50, .5, 950);
        unknown.ID = "-1";
        var dashboard = CreateDashboard(failed, unknown);
        Assert.Null(dashboard.Summary.Ally.ContextWinrate);
        Assert.Null(dashboard.Summary.Ally.ShipPr);
        Assert.All(dashboard.Allies, row =>
        {
            Assert.Null(row.Performance.RawValue);
            Assert.Equal("—", row.ContextBattlesText);
            var classic = RosterPresentationService.CreateRow(row.Player, RosterPresentationOptions.FromCurrentSettings());
            Assert.All(classic.AccountMetrics.Items, item => Assert.False(item.IsAvailable));
        });
    }

    [Fact]
    public void KnownZeroCountsAndWinrates_AreNotTreatedAsMissing()
    {
        DashboardPlayerRowViewModel row = CreateRow(CreatePlayer("Zero", "1", 0, 0, -1, 0, 0, -1), true);
        Assert.Equal("0", row.ContextBattlesText);
        Assert.True(row.ContextWinrateMetric.IsAvailable);
        Assert.Equal("0", row.ShipBattlesText);
        Assert.True(row.IsShipLowSample);
        Assert.False(row.ShipPrMetric.IsAvailable);
    }

    private static BattleDashboardViewModel CreateDashboard(params Player[] players)
    {
        Battlefield battlefield = new(
            players.Where(player => player.Relation is "0" or "1").ToList(),
            players.Where(player => player.Relation is not ("0" or "1")).ToList())
        { BattleType = "RandomBattle", BattleStartTime = DateTimeOffset.Now };
        BattleDashboardViewModel dashboard = new();
        dashboard.Update(battlefield, true, DashboardBattleMetadata.Empty);
        return dashboard;
    }

    private static DashboardPlayerRowViewModel CreateRow(Player player, bool completed, DashboardRosterContext context = DashboardRosterContext.Account)
    {
        return new DashboardPlayerRowViewModel(player, RosterPresentationOptions.FromCurrentSettings(), context, completed);
    }

    private static Player CreatePlayer(
        string name,
        string relation,
        double battles,
        double accountWinrate,
        double accountPr,
        double shipBattles,
        double shipWinrate,
        double shipPr) => new(name, name.GetHashCode().ToString(), Server.ASIA, WatchStatus.NONE)
        {
            Relation = relation,
            ShipID = "3760142160",
            ShipName = "Yamato",
            ShipType = "Battleship",
            ShipTier = 10,
            Battles = battles,
            AccountWinrate = accountWinrate,
            PR = accountPr,
            ShipBattles = shipBattles,
            ShipWinrate = shipWinrate,
            ShipAvgDmgPerBattle = 90_000,
            ShipPR = shipPr,
            TierBattles = 80,
            TierWinrate = accountWinrate - 0.01,
            TierPR = accountPr - 100,
            WeightedWinrate = accountWinrate
        };
}
