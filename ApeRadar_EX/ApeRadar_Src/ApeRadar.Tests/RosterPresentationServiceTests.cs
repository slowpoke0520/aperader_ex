using System.Collections.Specialized;
using ApeRadar.Models;
using ApeRadar.Services;
using ApeRadar.ViewModels;
using Xunit;

namespace ApeRadar.Tests;

public sealed class RosterPresentationServiceTests
{
    [Fact]
    public void CreateRows_GroupsStatisticsInStableReadableOrder()
    {
        Player player = CreatePlayer("Complete", 8_000);
        RosterPresentationOptions options = new(0, 0, 0, 0, 0, 0, 0, true);

        PlayerRosterRowViewModel row = CreateRow(player, options);

        Assert.Equal(RosterColumnKind.Account, row.AccountMetrics.Kind);
        Assert.Equal(RosterColumnKind.Weighted, row.WeightedMetrics.Kind);
        Assert.Equal(RosterColumnKind.Ship, row.ShipMetrics.Kind);
        Assert.Equal(RosterColumnKind.PersonalRating, row.PersonalRatingMetrics.Kind);
        Assert.Equal(RosterColumnKind.Tier, row.TierMetrics.Kind);
        Assert.Equal(new[] { RosterMetricKind.Neutral, RosterMetricKind.Winrate, RosterMetricKind.Neutral }, row.AccountMetrics.Items.Select(item => item.Kind));
        Assert.Single(row.WeightedMetrics.Items);
        Assert.Equal(RosterMetricKind.DamageRating, row.ShipMetrics.Items[2].Kind);
        Assert.Equal(new[] { RosterMetricKind.PersonalRating, RosterMetricKind.PersonalRating }, row.PersonalRatingMetrics.Items.Select(item => item.Kind));
        Assert.Empty(row.StatusBadges);
        Assert.Equal(string.Empty, row.ContextPreview);
        Assert.Equal(PlayerSkillBand.VeryGood, row.SkillBand);
    }

    [Theory]
    [InlineData(0, 1, 0, 1, 1, 0, 1, true)]
    [InlineData(2, 0, 2, 1, 2, 0, 2, false)]
    [InlineData(1, 2, 1, 2, 0, 2, 0, false)]
    [InlineData(2, 2, 2, 2, 2, 2, 2, true)]
    public void ClassicLayoutCountsOnlyVisibleMetricLines(int account, int weighted, int ship,
        int accountXp, int shipXp, int damage, int rating, bool tier)
    {
        var options = new RosterPresentationOptions(account, weighted, ship, accountXp, shipXp, damage, rating, tier);
        var row = CreateRow(CreatePlayer("Lines", 800), options);
        Assert.Equal(row.AccountMetrics.Items.Count, options.AccountLines);
        Assert.Equal(row.WeightedMetrics.Items.Count, options.WeightedLines);
        Assert.Equal(row.ShipMetrics.Items.Count, options.ShipLines);
        Assert.Equal(row.PersonalRatingMetrics.Items.Count, options.RatingLines);
        Assert.Equal(row.TierMetrics.Items.Count, options.TierLines);
        Assert.Equal(0, (options with { ShowAccountColumn = false }).AccountLines);
        Assert.Equal(0, (options with { ShowShipColumn = false }).ShipLines);
    }

    [Fact]
    public void CompactDensity_KeepsTheSameSemanticColumnOrder()
    {
        PlayerRosterRowViewModel row = CreateRow(CreatePlayer("Compact", 8_000),
            new RosterPresentationOptions(0, 0, 0, 0, 0, 0, 0, true, RosterDisplayDensity.Compact));

        Assert.Equal("Games", row.AccountMetrics.Items[0].Label);
        Assert.Equal("Games", row.ShipMetrics.Items[0].Label);
        Assert.Equal("WR", row.WeightedMetrics.Items[0].Label);
    }

    [Fact]
    public void SmallTierSample_WarnsOnceBesideTierBattleCount()
    {
        Player player = CreatePlayer("Small sample", 8_000);
        player.IsTierSampleSmall = true;

        PlayerRosterRowViewModel row = CreateRow(player, new(0, 0, 0, 0, 0, 0, 0, true));
        MetricItemViewModel tierBattles = row.TierMetrics.Items[0];

        Assert.Equal("⚠", tierBattles.WarningGlyph);
        Assert.NotEmpty(tierBattles.ToolTip);
        Assert.DoesNotContain(row.StatusBadges, badge => badge.Kind == RosterBadgeKind.LowTierBias);
        Assert.DoesNotContain("sample", row.ContextPreview, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ClassicRosterKeepsOneSlotForNotesAndCountsOnlyOtherHiddenBadges()
    {
        Player player = CreatePlayer("Badges", 8_000);
        player.WatchStatus = WatchStatus.POSITIVE;
        player.IsCustomMarked = player.IsFixedTeammate = true;
        player.Note = "One Two Three Four";
        var row = CreateRow(player, new(0, 0, 0, 0, 0, 0, 0, true));

        Assert.True(row.HasNotes);
        Assert.Equal(new[] { RosterBadgeKind.Watch, RosterBadgeKind.CustomMark },
            row.VisibleStatusBadges.Select(badge => badge.Kind));
        Assert.Equal("+1", row.OverflowBadgeText);
        Assert.Equal(player.Note, row.StatusBadges.Single(badge => badge.Kind == RosterBadgeKind.Note).NoteText);
        Assert.Contains(row.StatusBadges, badge => badge.Kind == RosterBadgeKind.FixedTeammate);
    }

    [Fact]
    public void StatusBadges_UsePriorityAndCollapseAfterThree()
    {
        Player player = CreatePlayer("Badges", 8_000);
        player.WatchStatus = WatchStatus.CHEATER;
        player.IsCustomMarked = true;
        player.RecentEncounterCount = 2;
        player.IsHidden = true;
        player.IsDataStale = true;
        player.IsLowTierBiased = true;

        PlayerRosterRowViewModel row = CreateRow(player, new(0, 0, 0, 0, 0, 0, 0, true));

        Assert.Equal(new[] { RosterBadgeKind.Watch, RosterBadgeKind.CustomMark, RosterBadgeKind.RecentEncounter }, row.VisibleStatusBadges.Select(badge => badge.Kind));
        Assert.DoesNotContain(row.StatusBadges, badge => badge.Kind == RosterBadgeKind.LowTierBias);
        Assert.Equal(2, row.OverflowBadgeCount);
        Assert.Equal("+2", row.OverflowBadgeText);
        Assert.Contains(Environment.NewLine, row.AllStatusToolTip);
    }

    [Fact]
    public void CachedTierWarningNeverFormatsMissingStatsAsNegativePercentages()
    {
        Player player = CreatePlayer("Cache", 8_000);
        player.IsLowTierBiased = true;
        string Tooltip() => Assert.Single(CreateRow(player, new(0, 0, 0, 0, 0, 0, 0, true)).StatusBadges,
            badge => badge.Kind == RosterBadgeKind.LowTierBias).ToolTip;
        string cached = Tooltip();
        Assert.DoesNotContain("-1", cached);
        Assert.DoesNotContain("%", cached);
        player.LowTierBattles = player.HighTierBattles = 200;
        player.LowTierPR = 2000;
        player.HighTierPR = 0;
        player.LowTierWinrate = .73;
        player.HighTierWinrate = 0;
        Assert.Contains(0d.ToString("P1"), Tooltip());
    }

    [Fact]
    public void ContextPreview_PrefersNoteAndFixedTeammateReplacesRecentBadge()
    {
        Player player = CreatePlayer("Context", 8_000);
        player.Note = "Reliable caller";
        player.RecentEncounterCount = 4;
        player.IsFixedTeammate = true;

        PlayerRosterRowViewModel row = CreateRow(player, new(0, 0, 0, 0, 0, 0, 0, true));

        Assert.Contains("Reliable caller", row.ContextPreview);
        RosterStatusBadgeViewModel note = Assert.Single(row.StatusBadges, badge => badge.Kind == RosterBadgeKind.Note);
        Assert.Contains("Reliable", note.DisplayText);
        Assert.Contains("Reliable caller", note.ToolTip);
        Assert.Contains(row.StatusBadges, badge => badge.Kind == RosterBadgeKind.FixedTeammate);
        Assert.DoesNotContain(row.StatusBadges, badge => badge.Kind == RosterBadgeKind.RecentEncounter);
    }

    [Theory]
    [InlineData(false, 0, 2)]
    [InlineData(false, 1, 2)]
    [InlineData(false, 2, 2)]
    [InlineData(true, 0, 0)]
    [InlineData(true, 1, 1)]
    [InlineData(true, 2, 2)]
    public void OneBadgeChoiceKeepsTheExistingAppearance(bool enabled, int style, int expected) =>
        Assert.Equal(expected, RosterPresentationOptions.BadgeMode(enabled, style));

    [Fact]
    public void LegacyPerformanceIcon_IsOffByDefaultAndOptionalInsideColorCell()
    {
        Player player = CreatePlayer("Legacy", 8_000);
        double oldThreshold = ApeRadar.Properties.Settings.Default.ApeWinrateThreshold;
        int oldBattles = ApeRadar.Properties.Settings.Default.ApeBattleCountThreshold;
        try
        {
            ApeRadar.Properties.Settings.Default.ApeWinrateThreshold = 45;
            ApeRadar.Properties.Settings.Default.ApeBattleCountThreshold = 100;
            player.AccountWinrate = 0.35;

            PlayerRosterRowViewModel disabled = CreateRow(player, new(0, 0, 0, 0, 0, 0, 0, true));
            PlayerRosterRowViewModel enabled = CreateRow(player, new(0, 0, 0, 0, 0, 0, 0, true, WinrateBadgeVisibility: 0));

            var dimmed = CreateRow(player, new(0, 0, 0, 0, 0, 0, 0, true, WinrateBadgeVisibility: 1));
            Assert.Equal(enabled.Performance.Icon, dimmed.Performance.Icon);
            Assert.Equal(0.55, dimmed.Performance.IconOpacity);
            Assert.Empty(disabled.Performance.Icon);
            Assert.Equal(ApeRadar.Properties.Settings.Default.ApeIcon, enabled.Performance.Icon);
            Assert.Equal("#000000", enabled.Performance.ForegroundColor);
        }
        finally
        {
            ApeRadar.Properties.Settings.Default.ApeWinrateThreshold = oldThreshold;
            ApeRadar.Properties.Settings.Default.ApeBattleCountThreshold = oldBattles;
        }
    }

    [Fact]
    public void PerformanceCell_CanUseAccountPrOrSelectedWinrate()
    {
        Player player = CreatePlayer("Performance", 8_000);
        int oldWinrateType = ApeRadar.Properties.Settings.Default.WinrateTypeUsed;
        int oldColorStyle = ApeRadar.Properties.Settings.Default.ColorStyle;
        try
        {
            ApeRadar.Properties.Settings.Default.ColorStyle = 2;
            ApeRadar.Properties.Settings.Default.WinrateTypeUsed = 0;
            PlayerRosterRowViewModel pr = CreateRow(player,
                new(0, 0, 0, 0, 0, 0, 0, true, PerformanceMetric: RosterPerformanceMetric.PR));
            PlayerRosterRowViewModel winrate = CreateRow(player,
                new(0, 0, 0, 0, 0, 0, 0, true, PerformanceMetric: RosterPerformanceMetric.Winrate));

            Assert.Equal(1_650, pr.Performance.RawValue);
            Assert.Equal(player.AccountWinrate, winrate.Performance.RawValue);
            Assert.Equal(RosterPerformanceMetric.PR, pr.Performance.Metric);
            Assert.Equal(RosterPerformanceMetric.Winrate, winrate.Performance.Metric);
            Assert.Equal("#000000", pr.Performance.ForegroundColor);
            Assert.Equal("#000000", winrate.Performance.ForegroundColor);
            Assert.NotEqual(pr.Performance.ToolTip, winrate.Performance.ToolTip);
        }
        finally
        {
            ApeRadar.Properties.Settings.Default.WinrateTypeUsed = oldWinrateType;
            ApeRadar.Properties.Settings.Default.ColorStyle = oldColorStyle;
        }
    }

    [Fact]
    public void PerformanceCell_UsesWeightedWinrateWhenConfigured()
    {
        Player player = CreatePlayer("Weighted", 8_000);
        int oldWinrateType = ApeRadar.Properties.Settings.Default.WinrateTypeUsed;
        try
        {
            ApeRadar.Properties.Settings.Default.WinrateTypeUsed = 1;
            PlayerRosterRowViewModel row = CreateRow(player,
                new(0, 0, 0, 0, 0, 0, 0, true, PerformanceMetric: RosterPerformanceMetric.Winrate));

            Assert.Equal(player.WeightedWinrate, row.Performance.RawValue);
        }
        finally
        {
            ApeRadar.Properties.Settings.Default.WinrateTypeUsed = oldWinrateType;
        }
    }

    [Fact]
    public void CreateRows_RemovesHiddenGroupsWithoutLeavingEmptyLines()
    {
        PlayerRosterRowViewModel row = CreateRow(CreatePlayer("Hidden columns", 8_000), new(2, 2, 2, 2, 2, 2, 2, false));

        Assert.False(row.AccountMetrics.IsVisible);
        Assert.False(row.WeightedMetrics.IsVisible);
        Assert.False(row.ShipMetrics.IsVisible);
        Assert.False(row.PersonalRatingMetrics.IsVisible);
        Assert.False(row.TierMetrics.IsVisible);
    }

    [Fact]
    public void MetricSlotsKeepEqualValuesButRefreshTooltipAndRemoveOldTail()
    {
        var original = new MetricItemViewModel("Rate", "51%", 0.51, RosterMetricKind.Winrate);
        var other = new MetricItemViewModel("Battles", "15", null, RosterMetricKind.Neutral);
        var items = new RosterItems<MetricItemViewModel> { original, other };
        var events = new List<NotifyCollectionChangedAction>();
        items.CollectionChanged += (_, e) => events.Add(e.Action);
        items.ReplaceWith(new[] { original with { }, other with { } });
        Assert.Empty(events);
        Assert.Same(original, items[0]);
        items.ReplaceWith(new[] { original with { ToolTip = "Low sample" } });
        Assert.Equal("Low sample", Assert.Single(items).ToolTip);
        Assert.Equal(new[] { NotifyCollectionChangedAction.Remove, NotifyCollectionChangedAction.Replace }, events);
        items.ReplaceWith(Array.Empty<MetricItemViewModel>());
        Assert.Empty(items);
    }

    [Theory]
    [InlineData(0, "BADC")]
    [InlineData(1, "BDAC")]
    [InlineData(2, "ABDC")]
    [InlineData(3, "DBAC")]
    [InlineData(4, "ADCB")]
    [InlineData(5, "BCDA")]
    [InlineData(6, "ACDB")]
    [InlineData(7, "BDCA")]
    public void SortedSnapshot_UsesSelectedModeAndLeavesSourceIntact(int mode, string expected)
    {
        Player Make(string name, string type, int tier, double winrate, int battles)
        {
            var player = CreatePlayer(name, battles);
            player.ShipType = type;
            player.ShipTier = tier;
            player.AccountWinrate = player.WeightedWinrate = winrate;
            return player;
        }

        var players = new[]
        {
            Make("A", "Cruiser", 8, .65, 500),
            Make("B", "Cruiser", 9, .45, 100),
            Make("C", "Destroyer", 8, .55, 400),
            Make("D", "Destroyer", 9, .60, 200)
        };
        var rows = RosterPresentationService.CreateRows(players, new(0, 0, 0, 0, 0, 0, 0, true));
        var sorted = RosterPresentationService.SortedRows(rows, mode);
        Assert.Equal(expected, string.Concat(sorted.Select(row => row.Player.Name)));
        Assert.Equal("ABCD", string.Concat(rows.Select(row => row.Player.Name)));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void SortedRows_PreservesTiesAndKeepsMissingLast(int mode)
    {
        var players = Enumerable.Range(0, 24).Select(i => CreatePlayer(i.ToString(), 100)).ToArray();
        players[0].AccountWinrate = players[0].WeightedWinrate = players[0].Battles = -1;
        players[2].IsHidden = true;
        var rows = RosterPresentationService.CreateRows(players, new(0, 0, 0, 0, 0, 0, 0, true));
        var sorted = RosterPresentationService.SortedRows(rows, mode);
        Assert.Equal(rows.Where((_, i) => i is not (0 or 2)).Concat(new[] { rows[0], rows[2] }), sorted);
    }

    private static PlayerRosterRowViewModel CreateRow(Player player, RosterPresentationOptions options) =>
        Assert.Single(RosterPresentationService.CreateRows(new[] { player }, options));

    private static Player CreatePlayer(string name, double battles) => new(name, "1", Server.ASIA, WatchStatus.NONE)
    {
        Relation = "1",
        ShipID = "3760142160",
        ShipName = "Yamato",
        ShipType = "Battleship",
        ShipTier = 10,
        Battles = battles,
        AccountWinrate = 0.58,
        AvgExpPerBattle = 2_100,
        WeightedWinrate = 0.55,
        PR = 1_650,
        ShipBattles = 420,
        ShipWinrate = 0.56,
        ShipAvgDmgPerBattle = 106_000,
        ShipAvgExpPerBattle = 2_200,
        ShipPR = 1_520,
        TierBattles = 34,
        TierWinrate = 0.59,
        TierPR = 1_710
    };
}
