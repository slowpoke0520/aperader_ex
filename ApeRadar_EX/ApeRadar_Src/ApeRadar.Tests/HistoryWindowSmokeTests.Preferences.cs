using ApeRadar.History;
using ApeRadar.Models;
using ApeRadar.Services;
using ApeRadar.ViewModels;
using ApeRadar.Utils;
using System.IO;
using Newtonsoft.Json.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xunit;

namespace ApeRadar.Tests;

public sealed partial class HistoryWindowSmokeTests
{
    private static void ValidateCacheClearing(string language)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("ApeRadarClear-");
        string statsFile = Path.Combine(directory.FullName, "stats.json");
        string idsFile = Path.Combine(directory.FullName, "ids.json");
        PlayerDataCache stats = new(statsFile);
        PlayerIDCache ids = new(idsFile);
        var messages = NotificationMessageUtils.NotificationMessageCollection;
        int before = messages.Count;
        ConfigWindow window = new(initializeRuntime: false, statsCache: stats, idCache: ids)
        {
            Width = 600, Height = 360, ShowInTaskbar = false
        };
        void Click(string expected, bool failed)
        {
            window.BtnClearCache.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal(window.FindResource(expected), window.CacheStatus.Text);
            Assert.Equal(window.FindResource(failed ? "CacheRetry" : "BtnClearCache"), window.BtnClearCache.Content);
            Assert.Equal(failed ? MessageType.ERROR : MessageType.INFO, messages.Last().Type);
            Assert.Equal(window.CacheStatus.Text, messages.Last().Message);
            Assert.True(window.BtnClearCache.IsEnabled);
            Assert.InRange(window.BtnClearCache.ActualHeight, 32, 40);
            foreach (FrameworkElement element in new FrameworkElement[] { window.CacheStatus, window.BtnClearCache })
            {
                Assert.True(element.IsVisible);
                Rect bounds = element.TransformToAncestor(window).TransformBounds(new Rect(element.RenderSize));
                Assert.InRange(bounds.Top, 0, window.ActualHeight);
                Assert.InRange(bounds.Bottom, 0, window.ActualHeight);
            }
        }

        try
        {
            Player player = new("Fixture", Server.ASIA, "0", "8001") { ID = "9001" };
            stats.Set(player.Server, player.ID, player.ShipID, PlayerDataSnapshot.FromPlayer(player));
            stats.Save();
            ids.Remember(player.Server, [player]);
            window.NavigateTo(SettingsDestination.DataSource);
            window.Show();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.BtnClearCache.Focus();
            using (var locked = File.Open(idsFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                using (File.Open(statsFile, FileMode.Open, FileAccess.Read, FileShare.None))
                    Click("CacheClearFailed", true);
                Assert.True(stats.TryGet(player.Server, player.ID, player.ShipID, out _));
                Click("CacheClearIdsFailed", true);
                Assert.False(stats.TryGet(player.Server, player.ID, player.ShipID, out _));
                Assert.True(ids.TryGetID(player.Server, player.Name, out _));
                SaveWindowSnapshot(window, $"config-{language}-cache-retry.png");
            }
            // A newly fetched entry must survive retrying just the ID cache.
            stats.Set(player.Server, player.ID, player.ShipID, PlayerDataSnapshot.FromPlayer(player));
            stats.Save();
            Click("CacheRetryComplete", false);
            Assert.False(new PlayerIDCache(idsFile).TryGetID(player.Server, player.Name, out _));
            Assert.True(new PlayerDataCache(statsFile).TryGet(player.Server, player.ID, player.ShipID, out _));
            using (File.Open(statsFile, FileMode.Open, FileAccess.Read, FileShare.None))
                Click("CacheClearStatsFailed", true);
            Click("CacheRetryComplete", false);
            Assert.False(new PlayerDataCache(statsFile).TryGet(player.Server, player.ID, player.ShipID, out _));
            Click("NotificationMessageCacheCleared", false);
            SaveWindowSnapshot(window, $"config-{language}-cache-cleared.png");
        }
        finally
        {
            window.Close();
            while (messages.Count > before) messages.RemoveAt(messages.Count - 1);
            directory.Delete(recursive: true);
        }
    }

    private static void ValidateRosterPreferences(string language, HistoryServices services, bool dashboard)
    {
        var settings = Properties.Settings.Default;
        SettingsSnapshot previous = new(settings);
        ResourceDictionary resources = Application.Current.Resources.MergedDictionaries[0];
        string selected = language == "zh-cn" ? "ZH_CN" : "EN_US";
        string other = selected == "ZH_CN" ? "EN_US" : "ZH_CN";
        string style = dashboard ? "Dashboard" : "Legacy";
        int saves = 0;
        void CancelSave(object? sender, System.ComponentModel.CancelEventArgs args)
        {
            saves++;
            args.Cancel = true;
        }
        settings.SettingsSaving += CancelSave;
        try
        {
            settings.MainInterfaceStyle = style;
            settings.Language = selected;
            settings.PlayerListSortBy = 7;
            settings.WinrateChartType = 5;
            settings.PlayerNamesVisibility = true;
            settings.EnemiesDisplayMirrored = false;
            settings.OutputTextAutoCopy = false;
            CheckWindow(reopen: false);
            CheckWindow(reopen: true);
            Assert.Equal(0, saves);
        }
        finally
        {
            settings.SettingsSaving -= CancelSave;
            previous.Restore(settings, ["MainInterfaceStyle", "Language", "PlayerListSortBy", "WinrateChartType",
                "PlayerNamesVisibility", "EnemiesDisplayMirrored", "OutputTextAutoCopy"]);
            Application.Current.Resources.MergedDictionaries[0] = resources;
        }

        void CheckWindow(bool reopen)
        {
            var self = new Player("Self", Server.ASIA, "0", "101") { ID = "10", AccountWinrate = .69, WeightedWinrate = .69, Battles = 812 };
            var ally = new Player("Ally", Server.ASIA, "1", "101") { ID = "11", AccountWinrate = .43, WeightedWinrate = .43, Battles = 21 };
            var enemy = new Player("Other", Server.ASIA, "2", "101") { ID = "12", AccountWinrate = .52, WeightedWinrate = .52, Battles = 121 };
            var result = new BattleRosterLoadResult([self, ally, enemy], APIType.VORTEX, 1, []);
            var requests = new RosterLoadUseCaseTests.StubRosterCoordinator([Task.FromResult(result)]);
            var loader = new RosterLoadUseCase(requests, _ => JObject.Parse("""
                {"dateTime":"19.12.2026 13:45:00","matchGroup":"pvp","mapName":"00_CO_ocean","arenaUniqueId":"1234",
                 "vehicles":[{"id":1,"relation":0,"name":"Self","shipId":"101"},{"id":2,"relation":1,"name":"Ally","shipId":"101"},
                             {"id":3,"relation":2,"name":"Other","shipId":"101"}]}
                """), _ => JObject.Parse("""{"ASIA":{"11":{"name":"Ally","customMarker":true}}}"""),
                (_, _) => Task.CompletedTask, (_, _, _) => true);
            var window = new MainWindow(services, initializeRuntime: false, ownsHistoryServices: false, loader)
            {
                WindowState = WindowState.Normal, Width = 1366, Height = 740, ShowInTaskbar = false
            };
            var view = window.DashboardView;
            ComboBox sort = dashboard ? view.SortCombo : window.ComboBoxSortBy;
            ComboBox languages = dashboard ? view.LanguageCombo : window.ComboBoxLanguage;
            DataGrid grid = dashboard ? view.AlliesGrid : window.DataGridAlliesList;
            void Layout()
            {
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }
            void Order(int mode, Player first)
            {
                Layout();
                Assert.Equal(mode, settings.PlayerListSortBy);
                Assert.Equal(2, grid.Items.Count);
                Player actual = dashboard ? ((DashboardPlayerRowViewModel)grid.Items[0]).Player
                    : ((PlayerRosterRowViewModel)grid.Items[0]).Player;
                Assert.True(ReferenceEquals(first, actual), $"{style} mode {mode}: expected {first.Name}, got {actual.Name}");
                Assert.Equal(mode.ToString(), sort.SelectedValue);
                if (dashboard) Assert.Equal(mode, window.Dashboard.SortMode);
            }

            try
            {
                window.Show();
                Layout();
                var load = window.ReadPlayersListAndGetDataFromServer("preferences");
                WaitForUiCondition(() => load.IsCompleted, TimeSpan.FromSeconds(5), "preferences", () => window.RosterStatus.Text);
                load.GetAwaiter().GetResult();
                Assert.True(window.RosterStatus.State == RosterLoadState.Complete, window.RosterStatus.Reason);
                if (!dashboard)
                {
                    window.BtnToggleAnalysis.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Layout();
                    AssertSmallRosterChart(window);
                }
                Layout();
                SaveWindowSnapshot(window, $"preferences-{style}-{language}-{(reopen ? "reopened" : "start")}.png");
                Order(reopen ? 4 : 7, reopen ? self : ally);
                Assert.Equal(8, sort.Items.Count);
                Assert.Equal(3, languages.Items.Count);
                Assert.Equal(selected, languages.SelectedValue);
                if (!dashboard)
                {
                    Assert.Equal(settings.EnemiesDisplayMirrored.ToString(), window.ComboBoxMirrored.SelectedValue);
                    Assert.Equal(settings.PlayerNamesVisibility.ToString(), window.ComboBoxPlayerNamesVisibility.SelectedValue);
                }
                if (reopen) return;

            grid.SelectedIndex = 0;
            var chosen = grid.SelectedItem;
            grid.CurrentCell = new DataGridCellInfo(chosen, grid.Columns[0]);
            sort.SelectedValue = "4";
                Order(4, self);
            Assert.Same(chosen, grid.Items[1]);
            Assert.Same(chosen, grid.SelectedItem);
            Assert.Same(chosen, grid.CurrentCell.Item);
            var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(grid.CurrentCell.Item));
            var popup = dashboard ? view.PlayerDetailPopup : window.PlayerDetailPopup;
            var card = dashboard ? view.PlayerDetailCardContent : window.PlayerDetailCardContent;
            PressKey(row, System.Windows.Input.Key.Enter);
            Assert.True(popup.IsOpen);
            Assert.Same(ally, Assert.IsType<PlayerDetailCardViewModel>(card.DataContext).Player);
            PressKey(row, System.Windows.Input.Key.Escape);
            Assert.False(popup.IsOpen);
            int loads = 0;
            void Loaded(object? sender, DataGridRowEventArgs args) => loads++;
            grid.LoadingRow += Loaded;
            try
            {
                sort.SelectedValue = "6";
                Order(6, self);
                sort.SelectedValue = "4";
                Order(4, self);
                Assert.Equal(0, loads);
                Assert.Same(chosen, grid.SelectedItem);
            }
            finally { grid.LoadingRow -= Loaded; }
            if (dashboard)
            {
                foreach (var button in new[] { view.AllyMarked, view.TierContext, view.AccountContext, view.AllyAll })
                {
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Layout();
                    Assert.Equal(button == view.AllyAll ? 2 : 1, grid.Items.Count);
                    Assert.Same(ally, Assert.IsType<DashboardPlayerRowViewModel>(grid.SelectedItem).Player);
                    Assert.Same(grid.SelectedItem, grid.CurrentCell.Item);
                }
            }
                if (!dashboard)
                {
                    window.ComboBoxMirrored.SelectedValue = "True";
                    window.ComboBoxPlayerNamesVisibility.SelectedValue = "False";
                    Assert.True(settings.EnemiesDisplayMirrored);
                    Assert.False(settings.PlayerNamesVisibility);
                }

                var originalLabel = Assert.IsType<ListItem>(sort.SelectedItem).Content;
                foreach (string locale in new[] { other, selected })
                {
                    languages.SelectedValue = locale;
                    Order(4, self);
                Assert.Same(grid.Items[1], grid.SelectedItem);
                Assert.Same(grid.SelectedItem, grid.CurrentCell.Item);
                    Assert.Equal(locale, settings.Language);
                    Assert.Equal(locale, languages.SelectedValue);
                    var label = Assert.IsType<ListItem>(sort.SelectedItem).Content;
                    Assert.Equal(window.FindResource("ComboBoxItemSortByWinrateDescending"), label);
                    Assert.Equal(locale == selected, Equals(label, originalLabel));
                    Assert.Equal(window.FindResource("RosterStatusComplete"), window.RosterStatus.Text);
                    if (dashboard)
                    {
                        foreach (var team in new[] { view.AlliesGrid, view.EnemiesGrid })
                        {
                            Assert.Equal(window.FindResource("DashboardColumnPlayer"), team.Columns[0].Header);
                            Assert.Equal(window.FindResource("DashboardColumnCurrentShip"), team.Columns[2].Header);
                        }
                        Assert.Equal(window.FindResource("DashboardModeRandom"), window.Dashboard.Metadata.Mode);
                        string expected = locale == "ZH_CN" ? "无尽之海" : "Ocean";
                        Assert.Equal(expected, window.Dashboard.Metadata.MapName);
                        Assert.Contains(expected, view.BattleMetadataText.Text);
                        Assert.Contains((string)window.FindResource("DashboardModeRandom"), view.BattleMetadataText.Text);
                    }
                    Assert.Single(requests.Requests);
                }
                window.RosterStatus.Set(RosterLoadState.Partial, "RosterPlayersMissing", "RosterTimedOut",
                    actionKey: "RosterRetryMissing", missing: 2);
                languages.SelectedValue = other;
                Layout();
                Assert.Equal(string.Format((string)window.FindResource("RosterPlayersMissing"), 2), window.RosterStatus.Text);
                Assert.Equal(window.FindResource("RosterTimedOut"), window.RosterStatus.Reason);
                Assert.Equal(window.FindResource("RosterRetryMissing"), window.RosterStatus.ActionLabel);
                if (dashboard) Assert.Equal(window.RosterStatus.ActionLabel, view.RecoveryButton.Content);
                languages.SelectedValue = selected;
                Order(4, self);
                Assert.Single(requests.Requests);
                Assert.Equal(dashboard, settings.PlayerNamesVisibility);
                Assert.Equal(!dashboard, settings.EnemiesDisplayMirrored);
            }
            finally { window.Close(); }
        }
    }

    private static void AssertSmallRosterChart(MainWindow window)
    {
        var plot = window.Analysis.Winrate;
        bool PointsMatchRoster()
        {
            if (!plot.IsLoaded || !plot.IsVisible || window.AnalysisPanel.Opacity < .999 ||
                plot.CoreCanvas?.IsValid != true || plot.ActualWidth < 1 || plot.ActualHeight < 1) return false;
            // An empty canvas is also valid before the chart's first measurement.
            // ScaleDataToPixels indexes the core axes, not the view's axis collections.
            if (plot.CoreChart is not LiveChartsCore.CartesianChart<LiveChartsCore.SkiaSharpView.Drawing.SkiaSharpDrawingContext> core ||
                !core.IsLoaded || core.XAxes?.Any() != true || core.YAxes?.Any() != true) return false;
            var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            bool At(double position, double value, string color)
            {
                var local = plot.ScaleDataToPixels(new LiveChartsCore.Drawing.LvcPointD(position, value), 0, 0);
                var point = plot.TranslatePoint(new Point(local.X, local.Y), window);
                var box = new Int32Rect((int)point.X - 1, (int)point.Y - 1, 3, 3);
                if (box.X < 0 || box.Y < 0 || box.X + 3 > bitmap.PixelWidth || box.Y + 3 > bitmap.PixelHeight)
                    return false;
                var expected = ((SolidColorBrush)window.FindResource(color)).Color;
                byte[] pixels = new byte[36];
                bitmap.CopyPixels(box, pixels, 12, 0);
                return Enumerable.Range(0, 9).Any(i =>
                    MatchesChartColor(expected, pixels[i * 4 + 2], pixels[i * 4 + 1], pixels[i * 4]));
            }
            return At(0, .43, "DashboardBlue") && At(1, .69, "DashboardBlue") && At(.5, .52, "DashboardRed");
        }

        WaitForUiCondition(PointsMatchRoster, TimeSpan.FromSeconds(5), "2 vs 1 chart at 43%, 69% and 52%",
            () => $"{window.Analysis.Coverage.Text}, canvas ready {plot.CoreCanvas?.IsValid}", TimeSpan.FromMilliseconds(60));
    }
}
