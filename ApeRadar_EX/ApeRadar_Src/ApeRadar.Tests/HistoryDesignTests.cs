using ApeRadar.History;
using ApeRadar.ViewModels;
using Xunit;

namespace ApeRadar.Tests;

public sealed class HistoryDesignTests
{
    private static HistoryViewModel History()
    {
        HistoryAnalysisService analysis = new();
        return new(new HistoryPagingTests.ReadRepository(), analysis, new SessionAnalysisService(analysis),
            new ImprovementInsightService(analysis), new HistoryPagingTests.IdleTrackingCoordinator(), "Microsoft YaHei");
    }

    [Theory]
    [InlineData("Winrate")]
    [InlineData("Survival")]
    public void RateTrends_OfferOnlyValidWindows_ThenRestorePerBattle(string rate)
    {
        using var history = History();
        var single = history.SelectedRollingWindow;
        Assert.Equal("1", single?.Value);
        history.SelectedMetric = history.MetricOptions.Single(item => item.Value == rate);
        Assert.Equal("5", history.SelectedRollingWindow?.Value);
        Assert.DoesNotContain(history.RollingWindowOptions, item => item.Value == "1");
        Assert.Contains("5", history.TrendCalculationHint);
        history.SelectedRollingWindow = single;
        Assert.Equal("5", history.SelectedRollingWindow?.Value);
        history.SelectedRollingWindow = history.RollingWindowOptions.Single(item => item.Value == "20");
        Assert.Contains("20", history.TrendCalculationHint);
        history.SelectedMetric = history.MetricOptions.Single(item => item.Value == "Damage");
        Assert.Same(single, history.SelectedRollingWindow);
        Assert.Single(history.RollingWindowOptions, item => item.Value == "1");
    }

    [Fact]
    public void EmptyRecords_RelaxesOneFilterAtATime_KeepingAccountAndDates()
    {
        using var history = History();
        history.ApplyDateRange("month", new DateTime(2026, 10, 31));
        history.SelectedServer = new HistoryFilterOption { Value = "ASIA", Display = "ASIA" };
        history.SelectedAccount = new HistoryFilterOption { Value = "1", Display = "Tester" };
        history.SelectedShip = new HistoryFilterOption { Value = "101", Display = "Sample" };
        history.FavoritesOnly = true;
        history.RelaxEmptyFilter();
        Assert.False(history.FavoritesOnly);
        Assert.Equal("101", history.SelectedShip?.Value);
        history.RelaxEmptyFilter();
        Assert.True(string.IsNullOrEmpty(history.SelectedShip?.Value));
        Assert.Equal(new DateTime(2026, 10, 2), history.FromDate);
        Assert.Equal(new DateTime(2026, 10, 31), history.ToDate);
        history.RelaxEmptyFilter();
        Assert.Null(history.FromDate);
        Assert.Null(history.ToDate);
        Assert.Equal("ASIA", history.SelectedServer?.Value);
        Assert.Equal("1", history.SelectedAccount?.Value);
    }

    [Fact]
    public void SessionActions_RejectDifferentOwnersAndInvalidSplitPoints()
    {
        var start = DateTimeOffset.UnixEpoch;
        SessionRowViewModel first = new(new BattleSession { Id = 1, Server = "ASIA", AccountId = "1", StartedAt = start });
        SessionRowViewModel second = new(new BattleSession { Id = 2, Server = "ASIA", AccountId = "1" });
        Assert.False(HistoryWindow.CanMerge([first]));
        Assert.True(HistoryWindow.CanMerge([first, second]));
        second.Session.AccountId = "2";
        Assert.False(HistoryWindow.CanMerge([first, second]));
        second.Session.AccountId = "1";
        second.Session.Server = "EU";
        Assert.False(HistoryWindow.CanMerge([first, second]));
        var record = new BattleRecord { SessionId = first.Session.Id, StartedAt = start };
        HistoryRowViewModel battle = new(record, null, null, null);
        Assert.False(HistoryWindow.CanSplit(first, battle));
        record.StartedAt = start.AddMinutes(10);
        Assert.True(HistoryWindow.CanSplit(first, battle));
        Assert.False(HistoryWindow.CanSplit(second, battle));
    }
}
