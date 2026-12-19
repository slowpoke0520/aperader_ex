using ApeRadar.History;
using ApeRadar.ViewModels;
using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace ApeRadar.Tests;

public sealed partial class HistoryWindowSmokeTests
{
    private static void ValidateResultChecks(string language)
    {
        using EncounterTestHistory fixture = new();
        var repository = fixture.Repository;
        bool chinese = language == "zh-cn";
        var before = new ShipStatSnapshot
        {
            CapturedAt = DateTimeOffset.UtcNow.AddDays(-20), AccountId = "1", ShipId = "101",
            Provider = "test", Battles = 100, Wins = 50, Losses = 50, Damage = 900_000, Frags = 65
        };
        // Outside the default seven-day filter, like a battle opened from an encounter.
        long id = repository.UpsertDraftAsync(new BattleRecord
        {
            BattleKey = "out-of-page", StartedAt = before.CapturedAt,
            Server = "ASIA", AccountId = "1", AccountName = "Tester", ShipId = "101",
            ShipName = chinese ? "威尼斯" : "Venezia", ShipType = "Cruiser", Mode = "random"
        }, [], before).GetAwaiter().GetResult();
        repository.AddOrUpdatePendingCheckAsync(new PendingResultCheck
        {
            BattleId = id, LastError = "NetworkError", NextAttemptAt = DateTimeOffset.UtcNow.AddMinutes(20)
        }).GetAwaiter().GetResult();

        var response = new TaskCompletionSource<ShipStatSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new HistoryRepositoryTests.ResultProvider { Fetch = token => response.Task.WaitAsync(token) };
        HistoryAnalysisService analysis = new();
        var monitor = new ReplayMonitor(repository, new NodsoftReplayParserAdapter());
        var services = new HistoryServices(repository, analysis, new SessionAnalysisService(analysis),
            new ImprovementInsightService(analysis), () => new BattleTrackingCoordinator(repository, monitor, provider));
        SettingsDestination? requested = null;
        HistoryWindow window = new(services, initializeOnLoaded: true)
        {
            Width = 860, Height = 620, InitialBattleId = id, SettingsRequested = value => requested = value
        };
        var vm = Assert.IsType<HistoryViewModel>(window.DataContext);
        void Wait(Func<bool> condition)
        {
            WaitForUiCondition(condition, TimeSpan.FromSeconds(5), "Result checks", () => vm.StatusText + " " + vm.PendingCheckText);
            window.UpdateLayout();
        }
        try
        {
            window.Show();
            Wait(() => vm.CanRetryPending && vm.HasPendingCheck && !vm.IsBattleDetailLoading);
            Assert.Empty(vm.Rows);
            Assert.Equal(window.FindResource("HistoryOutsidePage"), window.HistoryStatusText.Text);
            Assert.True(window.CheckBattleButton.IsVisible);
            Assert.True(window.CheckSourceButton.IsVisible);
            Assert.Contains(chinese ? "无法连接" : "Could not reach", window.PendingCheckMessage.Text);
            Assert.Equal("NetworkError", window.PendingCheckMessage.ToolTip);
            AssertChildrenDoNotOverlap(window, window.PendingCheckBar);
            window.CheckSourceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(SettingsDestination.DataSource, requested);
            SaveWindowSnapshot(window, $"history-{language}-pending-check.png");

            vm.ReviewNote = "keep this draft";
            window.CheckBattleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => !window.CheckBattleButton.IsEnabled && provider.Checked.Count > 0);
            window.RetryAllPending.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(id, Assert.Single(provider.Checked));
            response.SetResult(before);
            Wait(() => vm.CanRetryPending && vm.PendingCheckCode == "StatisticsNotUpdated");
            Assert.False(window.CheckSourceButton.IsVisible);
            Assert.Contains(chinese ? "尚未更新" : "not updated", window.PendingCheckMessage.Text);
            Assert.Equal("keep this draft", vm.ReviewNote);

            provider.Fetch = _ => Task.FromResult<ShipStatSnapshot?>(new ShipStatSnapshot
            {
                Battles = 101, Wins = 51, Losses = 50, Damage = 945_000, Frags = 67
            });
            window.CheckBattleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => vm.CanRetryPending && !vm.HasPendingCheck && !vm.IsBattleDetailLoading);
            Assert.True(vm.IsBattleDetailOpen);
            Assert.Equal(id, vm.SelectedBattle?.Battle.Id);
            Assert.Equal(45_000, vm.SelectedBattle?.Battle.Damage);
            Assert.Equal("keep this draft", vm.ReviewNote);
            Assert.False(window.PendingCheckBar.IsVisible);
            Assert.Contains(chinese ? "已更新" : "Updated", vm.StatusText);
            window.RetryAllPending.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Wait(() => vm.StatusText == (string)window.FindResource("HistoryCheckEmpty"));
            Assert.Equal(2, provider.Checked.Count);

            string game = Path.GetDirectoryName(repository.DatabasePath)!;
            monitor.StartAsync(game).GetAwaiter().GetResult();
            window.RescanReplaysItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Wait(() => vm.CanScanReplays && vm.ReplayPathProblem && window.ReplayRetryButton.IsVisible);
            Assert.Equal(window.FindResource("HistoryReplayPathMissing"), window.ReplayStatusMessage.Text);
            Assert.Equal(window.FindResource("HistoryCheckEmpty"), window.HistoryStatusText.Text);
            AssertChildrenDoNotOverlap(window, window.ReplayStatusBar);
            window.ReplayPathButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(SettingsDestination.GamePath, requested);
            SaveWindowSnapshot(window, $"history-{language}-missing-replays.png");

            string folder = Directory.CreateDirectory(Path.Combine(game, "replays")).FullName;
            window.ReplayRetryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => vm.CanScanReplays && !vm.ReplayPathProblem);
            Assert.Equal(window.FindResource("HistoryReplayNothingPending"), window.ReplayStatusMessage.Text);
            Assert.False(window.ReplayRetryButton.IsVisible);
            Assert.False(window.ReplayPauseButton.IsVisible);
            File.WriteAllText(Path.Combine(folder, "sample.wowsreplay"), "pending");
            window.RescanReplaysItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Wait(() => vm.CanPauseReplay && window.ReplayPauseButton.IsVisible);
            window.ReplayPauseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => window.ReplayRetryButton.IsVisible && !vm.CanPauseReplay);
            Assert.Equal(window.FindResource("HistoryResumeImport"), window.ReplayRetryButton.Content);
            SaveWindowSnapshot(window, $"history-{language}-replay-paused.png");
            window.ReplayRetryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => vm.CanPauseReplay && !window.ReplayRetryButton.IsVisible);
            vm.ReviewNote = "last edit before closing";
        }
        finally
        {
            response.TrySetCanceled();
            window.Close();
            WaitForUiCondition(() => window.CloseCompletion.IsCompleted, TimeSpan.FromSeconds(5),
                "Closing history with a draft", () => vm.StatusText);
            window.CloseCompletion.GetAwaiter().GetResult();
            services.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        var stored = new SqliteHistoryRepository(repository.DatabasePath).GetReviewDraftAsync(id).GetAwaiter().GetResult();
        Assert.Equal("last edit before closing", stored?.Note);
    }
}
