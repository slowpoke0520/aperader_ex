using ApeRadar.History;
using ApeRadar.Controls;
using ApeRadar.Models;
using ApeRadar.Utils;
using ApeRadar.ViewModels;
using Newtonsoft.Json.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xunit;

namespace ApeRadar.Tests;

public sealed partial class HistoryWindowSmokeTests
{
    private static void ValidateFixedTeammateMenu(MainWindow window, DataGrid grid, string path, Player guest, string style, string language)
    {
        ContextMenu Open()
        {
            var row = grid.Items.Cast<object>().Single(item => item switch
            {
                DashboardPlayerRowViewModel dashboard => dashboard.Player == guest,
                PlayerRosterRowViewModel legacy => legacy.Player == guest,
                _ => false
            });
            return OpenPlayerMenu(grid, grid.Items.IndexOf(row));
        }

        Assert.True(window.RecentWarning.IsVisible && window.RetryRecent.IsEnabled);
        Assert.False(window.WatchWarning.IsVisible);
        Assert.Equal("{broken", File.ReadAllText(path));
        window.RetryRecent.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
        Assert.Equal(window.FindResource("RecentFileRetryFailed"), window.RecentWarningText.Text);
        Assert.Equal("{broken", File.ReadAllText(path));
        SaveWindowSnapshot(window, $"recent-{style}-{language}-retry.png");

        const string earlier = """
            {"FixedTeammates":[{"PlayerKey":"ASIA:99","Name":"Prior"}],
             "Battles":[{"BattleID":"prior","BattleStartTime":"2026-10-01T09:00:00Z","PlayerKeys":["ASIA:20"]}]}
            """;
        File.WriteAllText(path, earlier);
        window.RetryRecent.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.False(window.RecentWarning.IsVisible);
        Assert.Equal(window.FindResource("RecentSaved"), window.CopyFeedback.Text);
        Assert.Equal(1, guest.RecentEncounterCount);
        Assert.Contains((string)window.FindResource("EncounterLegacyDetails"), guest.RecentEncounterDetails);
        var file = JObject.Parse(File.ReadAllText(path));
        Assert.Equal(2, ((JArray)file["Battles"]!).Count);
        Assert.Equal("arena:recent", (string?)file["Battles"]![0]!["BattleID"]);

        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            InvokeCommand(Open(), PlayerAction.FixedTeammate);
        Assert.False(guest.IsFixedTeammate);
        Assert.Equal(1, guest.RecentEncounterCount);
        Assert.True(window.CopyFeedback.IsVisible);
        Assert.Equal(window.FindResource("FixedTeammateSaveFailed"), window.CopyFeedback.Text);
        InvokeCommand(Open(), PlayerAction.FixedTeammate);
        Assert.True(guest.IsFixedTeammate);
        Assert.False(window.CopyFeedback.IsVisible);
        Assert.Equal(0, guest.RecentEncounterCount);
        var store = new EncounterHistoryStore(path);
        Assert.Equal(2, store.GetFixedTeammateKeys()!.Count);
        var menu = Open();
        Assert.True(Command(menu, PlayerAction.FixedTeammate).IsChecked);
        Assert.Equal(window.FindResource("ContextMenuUnsetFixedTeammate"), Command(menu, PlayerAction.FixedTeammate).Header);
        InvokeCommand(menu, PlayerAction.FixedTeammate);
        Assert.False(guest.IsFixedTeammate);
        Assert.Equal(1, guest.RecentEncounterCount);
        Assert.Equal("ASIA:99", Assert.Single(store.GetFixedTeammateKeys()!));
    }

    private static void ValidateEncounterMarkerReload(MainWindow main, HistoryServices services, string language)
    {
        string path = Path.Combine(Path.GetTempPath(), $"ApeRadar.markers.{Guid.NewGuid():N}.json");
        string watch = path + ".watch";
        var window = new EncounterWindow(services, "ASIA", "100001", encounters: new EncounterHistoryStore(path), watchPath: watch)
            { Owner = main };
        try
        {
            File.WriteAllText(path, "{broken");
            File.WriteAllText(watch, "[not a list]");
            window.Show();
            WaitForUiCondition(() => window.RefreshButton.IsEnabled && window.Battles.Items.Count > 0,
                TimeSpan.FromSeconds(8), "Encounter history with missing markers", () => window.Empty.Text);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.Search.Text = "Driftwood";
            window.UpdateLayout();
            Assert.True(window.MarkerWarning.IsVisible && window.RetryMarkers.IsVisible);
            Assert.Contains("EncounterHistory.json", window.MarkerError.Text);
            Assert.Contains("WatchList.json", window.MarkerError.Text);
            var player = Assert.IsType<EncounterProfile>(window.Players.SelectedItem);
            Assert.Equal("ASIA:200002", player.PlayerKey);
            Assert.Equal(6, window.Battles.Items.Count);
            var rows = window.Battles.ItemsSource;
            void CheckColumns()
            {
                window.UpdateLayout();
                PumpDispatcher(TimeSpan.FromMilliseconds(120));
                foreach (var table in new[] { window.Players, window.Battles })
                {
                    var scroll = Assert.IsType<ScrollViewer>(FindVisualChild<ScrollViewer>(table));
                    WaitForUiCondition(() => scroll.ViewportWidth > 0 && scroll.ScrollableWidth < 1,
                        TimeSpan.FromSeconds(2), "Encounter marker layout",
                        () => $"{table.Name}: viewport={scroll.ViewportWidth}, overflow={scroll.ScrollableWidth}");
                    var widths = table.Columns.Sum(column => column.ActualWidth);
                    Assert.InRange(widths, table.ActualWidth - 22, table.ActualWidth + 1);
                }
                var row = Assert.IsType<DataGridRow>(window.Battles.ItemContainerGenerator.ContainerFromIndex(0));
                var open = Assert.Single(FindVisualChildren<Button>(row), b => b.Tag is long);
                Assert.InRange(open.ActualWidth, 55, 64);
                var labels = FindVisualChildren<TextBlock>(open).Where(t => t.IsVisible).ToArray();
                Assert.Contains(labels, t => t.Text == (string)window.FindResource("EncounterDetail") && t.ActualWidth >= t.DesiredSize.Width - 1);
            }
            CheckColumns();
            SaveWindowSnapshot(window, $"encounters-{language}-markers.png");

            File.WriteAllText(watch, """{"ASIA":{"200002":{"note":"Restored note"}}}""");
            window.RetryMarkers.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.MarkerWarning.IsVisible);
            Assert.Contains("EncounterHistory.json", window.MarkerError.Text);
            Assert.DoesNotContain("WatchList.json", window.MarkerError.Text);
            Assert.Contains("Restored note", window.Note.Text);

            File.WriteAllText(path, """{"FixedTeammates":[{"PlayerKey":"ASIA:200002"}]}""");
            window.RetryMarkers.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(window.MarkerWarning.IsVisible);
            Assert.True(window.HideFixed.IsVisible);
            Assert.Contains((string)window.FindResource("RosterBadgeTeammateTip"), window.Identity.Text);
            Assert.Equal("Driftwood", window.Search.Text);
            Assert.Same(player, window.Players.SelectedItem);
            Assert.Same(rows, window.Battles.ItemsSource);
            CheckColumns();
            SaveWindowSnapshot(window, $"encounters-{language}-restored.png");
        }
        finally
        {
            window.Close();
            File.Delete(path);
            File.Delete(watch);
        }
    }
}
