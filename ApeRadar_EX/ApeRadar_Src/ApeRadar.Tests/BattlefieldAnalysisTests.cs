using ApeRadar.Models;
using ApeRadar.Utils;
using Xunit;

namespace ApeRadar.Tests;

public sealed class BattlefieldAnalysisTests
{
    private static Player Row(string name, double account, double weighted, bool enemy = false) =>
        new(name, Server.EU, enemy ? "2" : "1", "-1")
        {
            ID = "101", AccountWinrate = account, WeightedWinrate = weighted, Battles = 10
        };

    private static Battlefield Battle(params Player[] players) => new("random", DateTimeOffset.UtcNow, players.ToList());

    [Fact]
    public void TeamMeansExcludeOnlyMissingValuesForEachMetric()
    {
        var first = Row("First", .6, -1);
        first.PR = 0;
        var second = Row("Second", .4, .5);
        second.Battles = 0;
        var hidden = Row("Hidden", 1, 1);
        hidden.IsHidden = true;
        hidden.PR = 1900;
        var battle = Battle(first, second, hidden);
        Assert.Equal(.5, battle.AllyAvgAccountWinrate);
        Assert.Equal(.5, battle.AllyAvgWeightedWinrate);
        Assert.Equal(5, battle.AllyAvgBattleCount);
        Assert.Equal(0, battle.AllyAvgPR);
        Assert.Equal(-1, battle.EnemyAvgPR);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public void ShorterSideStaysInsideTheChartInBothSortDirections(int chartType)
    {
        var battle = Battle(Row("Lower", .35, .7), Row("Higher", .70, .5),
            Row("A", .6, .3, true), Row("B", .2, .7, true), Row("C", .5, .4, true));
        var players = new WinratePlot(battle, chartType, weighted: false);
        Assert.Equal(new[] { 0d, 2d }, players.Allies.Select(p => p.Position));
        Assert.Equal(new[] { 0d, 1d, 2d }, players.Enemies.Select(p => p.Position));
        Assert.Equal(chartType == 4 ? "Higher" : "Lower", players.Allies.First().Player.Name);
    }

    [Fact]
    public void WeightedChartCountsOnlyPlottableWeightedRates()
    {
        var battle = Battle(Row("Missing", .51, -1), Row("Present", .55, .6), Row("Unknown", -1, -1));
        var plot = new WinratePlot(battle, 4, weighted: true);
        var single = Assert.Single(plot.Allies);
        Assert.Equal("Present", single.Player.Name);
        Assert.Equal(1d, single.Position);
        Assert.All(plot.Density().Allies, p => Assert.InRange(p.X!.Value, 0, 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(.57)]
    [InlineData(1)]
    public void AConstantWinrateProducesAVisibleDistribution(double rate)
    {
        var density = new WinratePlot(Battle(Row("Solo", rate, .65)), 0, weighted: false).Density();
        Assert.NotEmpty(density.Allies);
        Assert.Empty(density.Enemies);
        Assert.True(density.Allies.Last().X > density.Allies.First().X);
        Assert.All(density.Allies, point => Assert.InRange(point.X!.Value, 0, 1));
    }

    [Fact]
    public void ChartAndMeansUseVisibleFiniteValuesOnly()
    {
        var current = Row("Cached", .4, .7);
        current.IsDataStale = true;
        var failed = Row("Failed", .3, .7);
        failed.IsDataFetchFailed = true;
        var unknown = Row("Unknown", .2, .8);
        unknown.ID = "-1";
        var hidden = Row("Hidden", .9, .9);
        hidden.IsHidden = true;
        var battle = Battle(current, unknown, hidden, failed,
            Row("Invalid", 3, double.NaN), Row("Infinity", double.PositiveInfinity, -1));
        Assert.Equal(.4, battle.AllyAvgAccountWinrate);
        Assert.Equal(.7, battle.AllyAvgWeightedWinrate);
        Assert.Same(current, Assert.Single(new WinratePlot(battle, 0, false).Allies).Player);
        Assert.Same(current, Assert.Single(new WinratePlot(battle, 5, true).Allies).Player);
    }

    [Fact]
    public void ColumnsRespectGroupPositionsWhileLineAndMetricSwitchesLeaveExistingPointsIntact()
    {
        var missing = Row("Missing", .4, -1);
        var lower = Row("Lower", .4, .8);
        var higher = Row("Higher", .6, .7);
        var battle = Battle(lower, missing, higher);
        missing.ShipType = "Cruiser";
        higher.ShipType = lower.ShipType = "Destroyer";
        var columns = new WinratePlot(battle, 2, true);
        var line = new WinratePlot(battle, 4, false);
        Assert.Equal(new[] { (-.5, .5), (.5, 2.5) }, columns.Sections);
        Assert.Equal(new[] { 1d, 2d }, columns.Allies.Select(p => p.Position));
        Assert.Equal(new[] { .8, .7 }, columns.Allies.Select(p => p.Winrate));
        Assert.Equal(new[] { .6, .4, .4 }, line.Allies.Select(p => p.Winrate));
        Assert.Empty(line.Sections);
    }

    [Fact]
    public void NoDataProducesNoGroupsOrDistributions()
    {
        var battle = Battle();
        var plot = new WinratePlot(battle, 0, weighted: false);
        Assert.Empty(plot.Sections);
        var density = plot.Density();
        Assert.Empty(density.Allies);
        Assert.Empty(density.Enemies);
        Assert.Equal(-1, battle.AllyAvgPR);
    }
}
