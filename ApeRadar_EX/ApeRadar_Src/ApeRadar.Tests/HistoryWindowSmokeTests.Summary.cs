using ApeRadar.Controls;
using ApeRadar.History;
using ApeRadar.Models;
using ApeRadar.Services;
using ApeRadar.Utils;
using ApeRadar.ViewModels;
using Newtonsoft.Json.Linq;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xunit;

namespace ApeRadar.Tests;

public sealed partial class HistoryWindowSmokeTests
{
    private static void ValidateSummaryCopy(string language, HistoryServices services, bool dashboard)
    {
        var settings = Properties.Settings.Default;
        var previous = new SettingsSnapshot(settings);
        var self = new Player("Self", Server.ASIA, "0", "101") { ID = "10", AccountWinrate = .53, Battles = 51 };
        var guest = new Player("Guest", Server.ASIA, "2", "101") { ID = "20", AccountWinrate = .67, Battles = 81 };
        var success = Task.FromResult(new BattleRosterLoadResult([self, guest], APIType.VORTEX, 1, []));
        var requests = new RosterLoadUseCaseTests.StubRosterCoordinator(Enumerable.Repeat(success, 8).ToArray());
        string recentPath = Path.Combine(Path.GetTempPath(), $"ApeRadar.recent.{Guid.NewGuid():N}.json");
        var recent = new EncounterHistoryStore(recentPath);
        var loader = new RosterLoadUseCase(requests, id => JObject.Parse($$$"""
            {"dateTime":"19.12.2026 13:45:00","matchGroup":"pvp","mapName":"ocean","arenaUniqueId":"{{{id}}}",
             "vehicles":[{"id":1,"relation":0,"name":"Self","shipId":"101"},{"id":2,"relation":{{{guest.Relation}}},"name":"Guest","shipId":"101"}]}
            """), WatchListUtils.ReadWatchList, (_, _) => Task.CompletedTask, recent.ApplyRecentEncounterMarkers);
        List<string> writes = new();
        bool busy = false;
        int attempts = 0;
        void Write(string text)
        {
            attempts++;
            if (busy) throw new COMException("Clipboard busy");
            writes.Add(text);
        }

        var window = new MainWindow(services, initializeRuntime: false, ownsHistoryServices: false, loader, clipboard: Write, encounters: recent)
        {
            WindowState = WindowState.Normal, Width = 960, Height = 680, ShowInTaskbar = false,
            WatchListPath = Path.Combine(Path.GetTempPath(), $"ApeRadar.PlayerMenu.{Guid.NewGuid():N}.json")
        };
        var charts = window.Analysis;
        var view = window.DashboardView;
        var toggle = dashboard ? view.AnalysisNavButton : window.BtnToggleAnalysis;
        var card = dashboard ? view.PlayerDetailCardContent : window.PlayerDetailCardContent;
        var grid = dashboard ? view.EnemiesGrid : window.DataGridEnemiesList;
        string style = dashboard ? "Dashboard" : "Legacy";
        void Layout()
        {
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }
        void Click(Button button)
        {
            Assert.True(button.IsEnabled && button.IsVisible, $"Unavailable {button.Name}");
            var invoke = Assert.IsAssignableFrom<System.Windows.Automation.Provider.IInvokeProvider>(
                new System.Windows.Automation.Peers.ButtonAutomationPeer(button));
            invoke.Invoke();
            Layout();
        }
        void Load(string id)
        {
            var load = window.ReadPlayersListAndGetDataFromServer(id);
            WaitForUiCondition(() => load.IsCompleted, TimeSpan.FromSeconds(5), id, () => window.RosterStatus.Text);
            load.GetAwaiter().GetResult();
            Layout();
            Assert.Equal(RosterLoadState.Complete, window.RosterStatus.State);
        }

        try
        {
            settings.OutputTextAutoCopy = true;
            settings.OutputTextUnlock = false;
            settings.PlayerNamesVisibility = false;
            settings.OutputTextTemplateParticularPlayerStatistics = "{PlayerName} | {AccountWinrate}";
            window.RefreshDataGridColumns(mirrored: false);
            window.Show();
            Layout();
            Click(toggle);
            Assert.False(charts.SummaryPanel.IsVisible);
            Load("locked");
            Assert.Equal(0, attempts);
            Assert.Equal(window.FindResource("SummaryUnlock"), charts.SummaryAction.Content);
            Assert.Equal(dashboard, charts.Summary.IsEnabled);
            bool focused = false;
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var dialog = Application.Current.Windows.OfType<ConfigWindow>().Single();
                focused = dialog.TeamSummarySettingsTab.IsSelected && dialog.ChkBoxTextOutputUnlocked.IsKeyboardFocusWithin;
                dialog.BtnCancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            Click(charts.SummaryAction);
            Assert.True(focused);
            Assert.False(settings.OutputTextUnlock);
            Assert.Equal(0, attempts);

            settings.OutputTextUnlock = true;
            settings.OutputTextAutoCopy = false;
            Load("manual");
            Assert.Equal(0, attempts);
            Assert.Equal(window.FindResource("SummaryCopy"), charts.SummaryAction.Content);
            Assert.True(charts.Summary.IsEnabled);
            Assert.Equal(dashboard, charts.Summary.IsReadOnly);
            if (!dashboard) charts.Summary.Text = "Edited preview";
            Click(charts.SummaryAction);
            Assert.Equal(charts.Summary.Text, Assert.Single(writes));
            Assert.True(charts.SummaryFeedback.IsVisible);
            Assert.Equal(window.FindResource("SummaryCopied"), charts.SummaryFeedback.Text);

            settings.OutputTextAutoCopy = true;
            busy = true;
            Load("busy");
            Assert.Equal(2, attempts);
            Assert.Single(writes);
            Assert.Equal(window.FindResource("SummaryCopyFailed"), charts.SummaryFeedback.Text);
            Assert.False(window.CopyFeedback.IsVisible);
            Assert.True(window.BtnRefresh.IsEnabled);
            Assert.Equal(3, requests.Requests.Count);
            PumpDispatcher(TimeSpan.FromMilliseconds(260));
            SaveWindowSnapshot(window, $"summary-{style}-{language}-busy.png");
            busy = false;
            Click(charts.SummaryAction);
            Assert.Equal($"Team {0.53:p2} / {0.67:p2}", writes[1]);
            Load("new");
            Assert.Equal(3, writes.Count);
            Assert.Equal(writes[1], writes[2]);
            Assert.False(charts.SummaryFeedback.IsVisible);
            Click(toggle);
            busy = true;
            Load("closed");
            Assert.True(window.CopyFeedback.IsVisible);
            Assert.Equal(window.FindResource("SummaryAutoCopyFailed"), window.CopyFeedback.Text);
            Assert.Equal(3, writes.Count);
            busy = false;
            Click(toggle);
            settings.OutputTextTemplateGeneralStatistics = "  ";
            Load("empty");
            Assert.Equal(3, writes.Count);
            Assert.Equal(5, attempts);
            Assert.Equal(window.FindResource("SummaryEmpty"), charts.SummaryFeedback.Text);
            Click(toggle);

            var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(0));
            Click(Assert.Single(FindVisualChildren<Button>(row), b => b.Name == "OpenPlayerDetail"));
            busy = true;
            Click(card.CopySummaryButton);
            Assert.Equal(3, writes.Count);
            Assert.True(card.CopyFeedback.IsVisible);
            Assert.Equal(window.FindResource("SummaryCopyFailed"), card.CopyFeedback.Text);
            Assert.False(window.CopyFeedback.IsVisible);
            SaveControlSnapshot(card, $"summary-card-{style}-{language}-busy.png");
            busy = false;
            Click(card.CopySummaryButton);
            Assert.Equal($"****** | {0.67:p2}", writes[3]);
            Assert.Equal(window.FindResource("NotificationMessagePlayerDetailCopied"), card.CopyFeedback.Text);
            Click(card.CloseButton);
            Click(Assert.Single(FindVisualChildren<Button>(row), b => b.Name == "OpenPlayerDetail"));
            Assert.False(card.CopyFeedback.IsVisible);
            Click(card.CloseButton);
            ValidateRosterCommands(window, grid, writes, style, language);
            Assert.Equal(6, requests.Requests.Count);
            settings.OutputTextAutoCopy = false;
            if (dashboard)
            {
                Click(view.EnemyMarked);
                Assert.Single(grid.Items.Cast<object>());
                grid.SelectedIndex = 0;
                InvokeCommand(OpenPlayerMenu(grid), PlayerAction.CustomMarker);
                Assert.Empty(grid.Items);
                Assert.Null(grid.SelectedItem);
                Assert.False(grid.CurrentCell.IsValid);
                Assert.Contains("0", view.EnemyMarked.Content.ToString());
                Assert.True(window.Dashboard.EnemyHint?.CanShowAll);
                Assert.Single(window.Dashboard.Allies);
            }
            else guest.IsCustomMarked = false;
            guest.Note = "";
            File.WriteAllText(window.WatchListPath, "{broken");
            Load("watch");
            ValidateWatchRecovery(window, grid, style, language);
            Assert.Equal(7, requests.Requests.Count);
            guest.Relation = "1";
            File.WriteAllText(recentPath, "{broken");
            Load("recent");
            ValidateFixedTeammateMenu(window, dashboard ? view.AlliesGrid : window.DataGridAlliesList, recentPath, guest, style, language);
            Assert.Equal(8, requests.Requests.Count);
            Assert.Equal(5, writes.Count);
            Assert.Equal(RosterLoadState.Complete, window.RosterStatus.State);
        }
        finally
        {
            window.Close();
            File.Delete(window.WatchListPath);
            File.Delete(recentPath);
            previous.Restore(settings, new[] { "OutputTextAutoCopy", "OutputTextUnlock", "PlayerNamesVisibility",
                "OutputTextTemplateGeneralStatistics", "OutputTextTemplateParticularPlayerStatistics" });
        }
    }
}
