using ApeRadar.History;
using ApeRadar.Models;
using ApeRadar.Services;
using ApeRadar.Utils;
using ApeRadar.ViewModels;
using Newtonsoft.Json.Linq;
using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace ApeRadar.Tests;

public sealed partial class HistoryWindowSmokeTests
{
    private static void ValidateRosterRecovery(string language, HistoryServices historyServices)
    {
        var settings = Properties.Settings.Default;
        string previousStyle = settings.MainInterfaceStyle, previousServer = settings.Server;
        bool previousSecondary = settings.SecondaryServerEnabled;
        var previousOutput = new SettingsSnapshot(settings);
        var ships = ShipInfoUtils.ShipInfo;
        var notifications = NotificationMessageUtils.NotificationMessageCollection;
        int previousCount = notifications.Count;
        try
        {
            settings.Server = "ASIA";
            settings.SecondaryServerEnabled = false;
            settings.OutputTextAutoCopy = settings.OutputTextUnlock = true;
            settings.OutputTextTemplateGeneralStatistics = "Team {AllyAvgAccountWinrate} / {EnemyAvgAccountWinrate}";
            ShipInfoUtils.ShipInfo = JObject.Parse("""
                {"ships":{"101":{"name_zh-cn":"威尼斯","name_en-us":"Venezia","tier":10,"type":"Cruiser"}}}
                """);
            foreach (string style in new[] { "Dashboard", "Legacy" })
            {
                settings.MainInterfaceStyle = style;
                ValidateRosterPreferences(language, historyServices, style == "Dashboard");
                RunRecoveryWindow(language, historyServices, style);
                ValidateSummaryCopy(language, historyServices, style == "Dashboard");
            }
        }
        finally
        {
            settings.MainInterfaceStyle = previousStyle;
            settings.Server = previousServer;
            settings.SecondaryServerEnabled = previousSecondary;
            previousOutput.Restore(settings, new[] { "OutputTextAutoCopy", "OutputTextUnlock", "OutputTextTemplateGeneralStatistics" });
            ShipInfoUtils.ShipInfo = ships;
            while (notifications.Count > previousCount) notifications.RemoveAt(notifications.Count - 1);
        }
    }

    private static void RunRecoveryWindow(string language, HistoryServices services, string style)
    {
        bool dashboard = style == "Dashboard";
        const string file = "selected.wowsreplay";
        Player self = new("Self", Server.ASIA, "0", "101") { ID = "100", AccountWinrate = 0.53, Battles = 125 };
        Player target = new("Visitor", Server.ASIA, "2", "101") { ID = "200", IsDataFetchFailed = true };
        Player updated = target.Identity.CreatePlayer();
        updated.AccountWinrate = 0.61;
        updated.Battles = 587;
        var paused = new TaskCompletionSource<BattleRosterLoadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<BattleRosterLoadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cacheRefresh = new TaskCompletionSource<BattleRosterLoadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Player cached = target.Identity.CreatePlayer();
        cached.Battles = 279;
        cached.IsDataStale = true;
        Player unknown = new("Visitor", Server.ASIA, "2", "101") { IsDataFetchFailed = true };
        var requests = new RosterLoadUseCaseTests.StubRosterCoordinator(
            Task.FromResult(new BattleRosterLoadResult([self, target], APIType.VORTEX, 1, [ApiFailureKind.Timeout])),
            paused.Task,
            Task.FromResult(new BattleRosterLoadResult([updated], APIType.VORTEX, 1, [])),
            Task.FromResult(new BattleRosterLoadResult([target], APIType.VORTEX, 0, [ApiFailureKind.Network])),
            Task.FromResult(new BattleRosterLoadResult([self, target], APIType.VORTEX, 1, [])),
            late.Task,
            Task.FromResult(new BattleRosterLoadResult([self, updated], APIType.VORTEX, 1, [])),
            Task.FromResult(new BattleRosterLoadResult([self, cached], APIType.VORTEX, 1, [])),
            cacheRefresh.Task,
            Task.FromResult(new BattleRosterLoadResult([target], APIType.VORTEX, 0, [ApiFailureKind.Timeout])),
            Task.FromResult(new BattleRosterLoadResult([updated], APIType.VORTEX, 1, [])),
            Task.FromResult(new BattleRosterLoadResult([self, unknown], APIType.VORTEX, 1, [])),
            Task.FromResult(new BattleRosterLoadResult([updated], APIType.VORTEX, 1, [])));
        List<string> files = [];
        var loader = RosterLoadUseCaseTests.CreateUseCase(requests, path =>
        {
            files.Add(path);
            if (path == "bad") throw new FileFormatException("FileFormatIncorrect");
            if (path == "server") throw new Exception("ServerAutoDetectionFailed");
            return JObject.Parse("""
                {"dateTime":"19.12.2026 13:45:00","matchGroup":"pvp","mapName":"ocean","arenaUniqueId":"demo",
                 "vehicles":[{"id":101,"relation":0,"name":"Self","shipId":"101"},{"id":201,"relation":2,"name":"Visitor","shipId":"101"}]}
                """);
        });
        int scans = 0;
        var search = new ArenaFileSearch(() => "game", _ =>
        {
            scans++;
            return Task.FromResult(("", DateTimeOffset.MinValue));
        });
        var writes = new List<string>();
        MainWindow window = new(services, initializeRuntime: false, ownsHistoryServices: false, loader, search, writes.Add)
        { WindowState = WindowState.Normal, Width = 800, Height = 500, ShowInTaskbar = false };
        var view = window.DashboardView;
        var status = window.RosterStatus;
        var messages = NotificationMessageUtils.NotificationMessageCollection;
        Button action = dashboard ? view.RecoveryButton : window.LegacyRecoveryButton;
        Button settings = dashboard ? view.RecoverySettings : window.LegacyRecoverySettings;
        void Layout()
        {
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        void Wait(Func<bool> done)
        {
            WaitForUiCondition(done, TimeSpan.FromSeconds(5), $"Roster recovery {style}", () =>
                $"{status.State} / {status.Reason}, requests {requests.Requests.Count}");
            Layout();
        }
        void Load(string path)
        {
            Task loading = window.ReadPlayersListAndGetDataFromServer(path);
            Wait(() => loading.IsCompleted);
            loading.GetAwaiter().GetResult();
        }
        void Click(Button button)
        {
            Assert.True(button.IsEnabled && button.IsVisible, $"Unavailable {button.Name}, {status.Reason}");
            var invoke = Assert.IsAssignableFrom<System.Windows.Automation.Provider.IInvokeProvider>(
                new System.Windows.Automation.Peers.ButtonAutomationPeer(button));
            invoke.Invoke();
            Layout();
        }
        try
        {
            window.RefreshDataGridColumns(mirrored: false);
            window.Show();
            Layout();
            Assert.Equal(800, window.ActualWidth, 1);
            Click(dashboard ? view.RefreshButton : window.BtnRefresh);
            Assert.Equal(1, scans);
            Assert.Equal(SettingsDestination.GamePath, status.Destination);
            Assert.Equal(window.FindResource("BtnOpen"), action.Content);
            Load("bad");
            Assert.Equal(window.FindResource("NotificationMessageFileError"), status.Reason);
            Assert.Equal(window.FindResource("LabelGamePath"), settings.Content);
            if (dashboard)
            {
                Assert.False(view.WaitingForBattle.IsVisible);
                Assert.True(view.RecoveryHeading.IsVisible);
                AssertElementsDoNotOverlap(window, view.RecoveryReason, view.RecoveryLogs, 800, 500);
            }
            SaveWindowSnapshot(window, $"roster-{style}-{language}-file.png");
            Load("server");
            Assert.Equal(SettingsDestination.General, status.Destination);
            Assert.Equal(window.FindResource("LabelServer"), settings.Content);
            Assert.Empty(requests.Requests);
            Assert.Empty(writes);
            Load(file);
            Assert.Equal($"Team {0.53:p2} / —", Assert.Single(writes));
            Assert.Equal(RosterLoadState.Partial, status.State);
            Assert.Equal(SettingsDestination.DataSource, status.Destination);
            Assert.Equal(window.FindResource("HistoryCheckSource"), settings.Content);
            Assert.Equal(window.FindResource("RosterTimedOut"), status.Reason);
            Assert.Equal(MessageType.ERROR, messages[^1].Type);
            Assert.Contains(status.Reason, messages[^1].Message);
            Assert.True(action.IsVisible && settings.IsVisible);
            AssertElementsDoNotOverlap(window, settings, action, 800, 500);
            if (dashboard)
            {
                Assert.False(view.RecoveryHeading.IsVisible);
                AssertElementsDoNotOverlap(window, view.RecoveryBar, view.ComparisonCard, 800, 500);
                AssertElementsDoNotOverlap(window, view.RecoveryReason, view.RecoveryLogs, 800, 500);
                Click(view.RecoveryLogs);
                Assert.True(view.NotificationPopup.IsOpen);
                Assert.Same(view.RecoveryLogs, view.NotificationPopup.PlacementTarget);
                PressKey(view.NotificationPopup.Messages, System.Windows.Input.Key.Escape);
                Assert.False(view.NotificationPopup.IsOpen);
                Assert.True(view.RecoveryLogs.IsKeyboardFocused);
            }
            SaveWindowSnapshot(window, $"roster-{style}-{language}-timeout.png");

            var grid = dashboard ? view.EnemiesGrid : window.DataGridEnemiesList;
            grid.SelectedIndex = 0;
            var card = dashboard ? view.PlayerDetailCardContent : window.PlayerDetailCardContent;
            var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(0));
            Click(Assert.Single(FindVisualChildren<Button>(row), b => b.Name == "OpenPlayerDetail"));
            var detail = Assert.IsType<PlayerDetailCardViewModel>(card.DataContext);
            Assert.Same(target, detail.Player);
            Assert.Single(detail.StatusBadges, badge => badge.Kind == RosterBadgeKind.FetchFailed);
            Assert.DoesNotContain(detail.StatusBadges, badge => badge.Kind == RosterBadgeKind.Loading);
            SaveControlSnapshot(card, $"roster-{style}-{language}-retry-card.png");
            Click(card.RetryPlayerButton);
            Assert.Equal(RosterLoadState.Refreshing, status.State);
            Assert.False(window.BtnRefresh.IsEnabled);
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, requests.Requests.Count);
            Assert.Equal(target.Identity, Assert.Single(requests.Requests[1].Entries));
            Assert.True(requests.Requests[1].ForceRefresh);
            paused.SetResult(new BattleRosterLoadResult([], APIType.VORTEX, 0, [ApiFailureKind.RateLimited]));
            Wait(() => status.State == RosterLoadState.Partial);
            Assert.Equal(window.FindResource("RosterRateLimited"), status.Reason);
            Assert.Equal(window.FindResource("RosterRetryPlayer"), action.Content);
            Assert.True(target.IsDataFetchFailed);
            target.Note = "keep me";
            Click(action);
            Wait(() => status.State == RosterLoadState.Complete);
            Assert.Equal(587, target.Battles);
            Assert.Same(grid.Items[0], grid.SelectedItem);
            Assert.Same(grid.SelectedItem, grid.CurrentCell.Item);
            Assert.Equal("keep me", target.Note);
            Assert.Equal("tracked", self.Note);
            Assert.False(action.IsVisible);
            Assert.Contains(messages, message => message.Message.Contains((string)window.FindResource("RosterRateLimited")));
            Assert.Equal(3, files.Count);
            Assert.Equal(1, scans);
            SaveWindowSnapshot(window, $"roster-{style}-{language}-recovered.png");

            target.IsDataFetchFailed = true;
            Load(file);
            Assert.Equal(RosterLoadState.Failed, status.State);
            Assert.Equal(window.FindResource("RosterNetworkFailure"), status.Reason);
            Click(action);
            Assert.Equal(file, files[^1]);
            Assert.Equal(5, files.Count);
            Assert.True(requests.Requests[^1].ForceRefresh);
            Assert.Equal(1, scans);
            row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(0));
            Click(Assert.Single(FindVisualChildren<Button>(row), b => b.Name == "OpenPlayerDetail"));
            Click(card.RetryPlayerButton);
            var beforeSwitch = Assert.IsType<Battlefield>(window.DataContext);
            var preferences = Properties.Settings.Default;
            bool wasEnabled = preferences.YuyukoAPIPushEnabled;
            try
            {
                int sent = 0;
                var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Task Send(string url, string body, string type, CancellationToken token)
                {
                    sent++;
                    return pending.Task;
                }
                preferences.YuyukoAPIPushEnabled = false;
                Assert.True(window.PushRosterAsync(beforeSwitch, Send).IsCompletedSuccessfully);
                preferences.YuyukoAPIPushEnabled = true;
                Assert.True(window.PushRosterAsync(new Battlefield([], []), Send).IsCompletedSuccessfully);
                Assert.Equal(0, sent);

                Task upload = window.PushRosterAsync(beforeSwitch, Send);
                Assert.Equal(1, sent);
                Assert.False(upload.IsCompleted);
                Load("next.wowsreplay");
                int count = messages.Count;
                pending.SetException(new TimeoutException("private server response"));
                Wait(() => upload.IsCompleted);
                Assert.True(upload.IsCompletedSuccessfully);
                Assert.Equal(count, messages.Count);

                var current = Assert.IsType<Battlefield>(window.DataContext);
                Task failed = window.PushRosterAsync(current, Send);
                Wait(() => failed.IsCompleted);
                Assert.True(failed.IsCompletedSuccessfully);
                Assert.Equal(count + 1, messages.Count);
                Assert.Equal(window.FindResource("YuyukoPushFailed"), messages[^1].Message);
                Assert.Same(current, window.DataContext);
            }
            finally { preferences.YuyukoAPIPushEnabled = wasEnabled; }
            late.SetResult(new BattleRosterLoadResult([], APIType.VORTEX, 0, [ApiFailureKind.Network]));
            Layout();
            Assert.Equal(RosterLoadState.Complete, status.State);
            Assert.True(window.BtnRefresh.IsEnabled);
            Assert.Equal(7, requests.Requests.Count);
            Assert.Same(updated, Assert.Single(Assert.IsType<Battlefield>(window.DataContext).Enemies));

            Load("expired.wowsreplay");
            Wait(() => requests.Requests.Count == 9);
            Assert.True(status.IsBusy);
            Assert.False(card.RetryPlayerButton.IsEnabled);
            cacheRefresh.SetResult(new BattleRosterLoadResult([], APIType.VORTEX, 0, [ApiFailureKind.Network]));
            Wait(() => !status.IsBusy);
            Assert.True(card.RetryPlayerButton.IsEnabled);
            Assert.Equal(RosterLoadState.Partial, status.State);
            Assert.Contains((string)window.FindResource("RosterKeptCache"), status.Reason);
            Assert.Equal(window.FindResource("RosterRetryMissing"), action.Content);
            Assert.Equal(279, cached.Battles);
            if (!dashboard) AssertLegacyMetricWidths(grid);
            SaveWindowSnapshot(window, $"roster-{style}-{language}-cache.png");
            Click(action);
            Assert.Equal(279, cached.Battles);
            Assert.Same(cached, Assert.Single(Assert.IsType<Battlefield>(window.DataContext).Enemies));
            Assert.Equal(RosterLoadState.Partial, status.State);
            Click(action);
            Wait(() => status.State == RosterLoadState.Complete);
            Assert.Equal(587, cached.Battles);
            Assert.False(cached.IsDataStale);
            Assert.Equal(7, files.Count);
            Assert.All(requests.Requests.Skip(8), request => Assert.Equal(cached.Identity, Assert.Single(request.Entries)));

            Load("unknown.wowsreplay");
            Assert.Null(grid.SelectedItem);
            grid.SelectedIndex = 0;
            row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(0));
            Click(Assert.Single(FindVisualChildren<Button>(row), b => b.Name == "OpenPlayerDetail"));
            Click(card.RetryPlayerButton);
            Wait(() => status.State == RosterLoadState.Complete);
            Assert.Equal(unknown.Identity, Assert.Single(requests.Requests[^1].Entries));
            Assert.Same(grid.Items[0], grid.SelectedItem);
            Assert.Same(grid.SelectedItem, grid.CurrentCell.Item);
            Assert.Same(updated, Assert.Single(Assert.IsType<Battlefield>(window.DataContext).Enemies));
            Assert.Equal(8, files.Count);
            Assert.Single(writes);
            Assert.Equal(1, scans);
        }
        finally { window.Close(); }
    }
}
