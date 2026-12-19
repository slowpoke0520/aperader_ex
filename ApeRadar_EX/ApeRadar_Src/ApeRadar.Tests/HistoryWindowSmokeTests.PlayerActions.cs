using ApeRadar.Controls;
using ApeRadar.Models;
using ApeRadar.Utils;
using ApeRadar.ViewModels;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using Xunit;

namespace ApeRadar.Tests;

public sealed partial class HistoryWindowSmokeTests
{
    private static ContextMenu OpenPlayerMenu(DataGrid grid, int index = 0)
    {
        grid.UpdateLayout();
        var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(index));
        var menu = Assert.IsType<ContextMenu>(row.ContextMenu);
        menu.PlacementTarget = row;
        menu.IsOpen = true;
        menu.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.True(menu.IsOpen);
        menu.UpdateLayout();
        return menu;
    }

    private static MenuItem Command(ContextMenu menu, PlayerAction action) =>
        menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, action));

    private static void InvokeCommand(ContextMenu menu, PlayerAction action)
    {
        var item = Command(menu, action);
        Assert.True(item.IsVisible && item.IsEnabled, $"Unavailable menu action: {action}");
        var invoke = Assert.IsAssignableFrom<IInvokeProvider>(
            new MenuItemAutomationPeer(item).GetPattern(PatternInterface.Invoke));
        invoke.Invoke();
        menu.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.False(menu.IsOpen);
    }

    private static void ValidateWatchRecovery(MainWindow window, DataGrid grid, string style, string language)
    {
        string path = window.WatchListPath;
        var player = Assert.Single(Assert.IsType<Battlefield>(window.DataContext).Enemies);
        var settings = new ConfigWindow(initializeRuntime: false, watchListPath: path) { Owner = window, ShowInTaskbar = false };
        settings.ConfigTabs.SelectedItem = settings.WatchListTab;
        settings.Show();
        void Layout()
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            settings.UpdateLayout();
        }

        try
        {
            Layout();
            Assert.True(settings.RetryWatchLoad.IsVisible);
            Assert.False(settings.WatchEmptyMessage.IsVisible);
            Assert.True(settings.BtnSave.IsEnabled);
            Assert.False(settings.WatchSearchPanel.IsVisible);
            Assert.Equal(window.FindResource("WatchSettingsFile"), settings.WatchReadMessage.Text);
            if (window.DashboardView.IsVisible)
            {
                Assert.False(window.DashboardView.EnemyMarked.IsEnabled);
                Assert.Contains("—", window.DashboardView.EnemyMarked.Content.ToString());
                Assert.Single(grid.Items.Cast<object>());
            }
            Assert.True(window.WatchWarning.IsVisible && window.RetryWatchList.IsEnabled);
            Assert.Equal(81, player.Battles);
            Assert.Equal("Marked —", window.Analysis.Summary.Text);
            Assert.Equal(window.FindResource("WatchReadFailed"), window.WatchWarningText.Text);
            SaveWindowSnapshot(settings, $"watch-settings-{language}-retry.png");
            settings.RetryWatchLoad.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.RetryWatchList.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
            Assert.True(settings.RetryWatchLoad.IsVisible);
            Assert.Equal(window.FindResource("WatchReadRetryFailed"), window.WatchWarningText.Text);
            Assert.Equal(window.FindResource("WatchReadRetryFailed"), settings.WatchReadMessage.Text);
            Assert.Equal("{broken", File.ReadAllText(path));
            Assert.Empty(player.Note);

            File.WriteAllText(path, """{"ASIA":{"20":{"name":"Guest","note":"Restored","status":"Positive","customMarker":true}}}""");
            settings.RetryWatchLoad.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
            Assert.False(settings.RetryWatchLoad.IsVisible);
            Assert.True(settings.WatchSearchBox.IsVisible && settings.WatchSearchBox.IsEnabled);
            Assert.Equal("Restored", Assert.IsType<Player>(Assert.Single(settings.WatchListGrid.Items.Cast<object>())).Note);
            Assert.False(settings.WatchUndoButton.IsVisible);
        }
        finally { settings.Close(); }

        window.UpdateLayout();
        var unavailableMenu = OpenPlayerMenu(grid);
        Assert.False(Command(unavailableMenu, PlayerAction.CustomMarker).IsEnabled);
        Assert.Equal(window.FindResource("WatchRetryBeforeEditing"), Command(unavailableMenu, PlayerAction.WatchRemove).ToolTip);
        Assert.True(Command(unavailableMenu, PlayerAction.Refresh).IsEnabled);
        unavailableMenu.IsOpen = false;
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        SaveWindowSnapshot(window, $"watch-{style}-{language}-retry.png");
        window.RetryWatchList.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.False(window.WatchWarning.IsVisible);
        Assert.Equal(window.FindResource("WatchReloaded"), window.CopyFeedback.Text);
        if (window.DashboardView.IsVisible)
        {
            Assert.True(window.DashboardView.EnemyMarked.IsEnabled);
            Assert.Contains("1", window.DashboardView.EnemyMarked.Content.ToString());
        }
        Assert.Equal(81, player.Battles);
        Assert.Equal(WatchStatus.POSITIVE, player.WatchStatus);
        Assert.Equal("Restored", player.Note);
        Assert.Equal("Marked 1", window.Analysis.Summary.Text);
        Assert.True(player.IsCustomMarked);
        var menu = OpenPlayerMenu(grid);
        Assert.True(Command(menu, PlayerAction.WatchPositive).IsChecked);
        Assert.True(Command(menu, PlayerAction.CustomMarker).IsChecked);
        menu.IsOpen = false;
    }

    private static void ValidateWatchMenu(ConfigWindow settings)
    {
        var grid = settings.WatchListGrid;
        var menu = OpenPlayerMenu(grid);
        Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => item.Tag is PlayerAction.Copy or PlayerAction.Refresh);
        Assert.True(Command(menu, PlayerAction.WatchPositive).IsChecked);
        Assert.False(Command(menu, PlayerAction.WatchPositive).IsEnabled);
        InvokeCommand(menu, PlayerAction.WatchNegative);
        var draft = Assert.IsType<Player>(grid.Items[0]);
        Assert.Equal(WatchStatus.NEGTIVE, draft.WatchStatus);
        Assert.True(settings.WatchUndoButton.IsVisible);
        InvokeCommand(OpenPlayerMenu(grid), PlayerAction.CustomMarker);
        Assert.True(draft.IsCustomMarked);
        Assert.Equal("Blue", draft.Note);
        settings.WatchUndoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(WatchStatus.POSITIVE, draft.WatchStatus);
        Assert.False(draft.IsCustomMarked);
        Assert.False(settings.WatchUndoButton.IsVisible);

        // A recycled container cannot redirect an outstanding command to the next account.
        menu = OpenPlayerMenu(grid);
        var stale = Command(menu, PlayerAction.WatchCheater);
        var next = new Player("Next", "20", Server.EU, WatchStatus.POSITIVE);
        settings.SetWatchListPlayers([next]);
        grid.UpdateLayout();
        grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.False(menu.IsOpen);
        stale.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(WatchStatus.POSITIVE, next.WatchStatus);
        Assert.Equal(WatchStatus.POSITIVE, draft.WatchStatus);
        Assert.False(settings.WatchUndoButton.IsVisible);
        settings.SetWatchListPlayers([draft]);
        grid.UpdateLayout();
    }

    private static void ValidateRosterCommands(MainWindow window, DataGrid grid, List<string> writes, string style, string language)
    {
        var guest = Assert.Single(Assert.IsType<Battlefield>(window.DataContext).Enemies);
        string path = window.WatchListPath;
        Assert.NotEqual(Path.GetFullPath(WatchListUtils.DefaultPath), Path.GetFullPath(path));
        var menu = OpenPlayerMenu(grid);
        Assert.True(Command(menu, PlayerAction.Encounter).IsEnabled);
        Assert.True(Command(menu, PlayerAction.Refresh).IsEnabled);
        var clear = Command(menu, PlayerAction.ClearNote);
        Assert.False(clear.IsEnabled);
        Assert.Equal(window.FindResource("PlayerNoteEmpty"), AutomationProperties.GetHelpText(clear));
        Assert.True(ToolTipService.GetShowOnDisabled(clear));
        Assert.False(Command(menu, PlayerAction.FixedTeammate).IsEnabled);
        InvokeCommand(menu, PlayerAction.Copy);
        Assert.Equal($"****** | {0.67:p2}", writes[4]);

        Properties.Settings.Default.OutputTextTemplateGeneralStatistics = "Marked {EnemyPositiveWatchCount}";
        var team = window.DashboardView.IsVisible ? window.DashboardView.AlliesGrid : window.DataGridAlliesList;
        var ally = team.Items[0];
        grid.SelectedIndex = 0;
        grid.CurrentCell = new DataGridCellInfo(grid.SelectedItem, grid.Columns[0]);
        InvokeCommand(OpenPlayerMenu(grid), PlayerAction.WatchPositive);
        Assert.Equal(WatchStatus.POSITIVE, guest.WatchStatus);
        Assert.Same(ally, team.Items[0]);
        Assert.Same(grid.Items[0], grid.SelectedItem);
        Assert.Same(grid.Items[0], grid.CurrentCell.Item);
        if (window.DashboardView.IsVisible)
            Assert.Contains("1", window.DashboardView.EnemyMarked.Content.ToString());
        Assert.Equal("Positive", (string?)WatchListUtils.ReadWatchList(path)["ASIA"]!["20"]!["status"]);
        Assert.Equal("Marked 1", window.Analysis.Summary.Text);
        var badges = grid.Items[0] is DashboardPlayerRowViewModel dashboard
            ? dashboard.StatusBadges : Assert.IsType<PlayerRosterRowViewModel>(grid.Items[0]).StatusBadges;
        Assert.Contains(badges, badge => badge.Kind == RosterBadgeKind.Watch);

        window.BtnRefresh.IsEnabled = false;
        menu = OpenPlayerMenu(grid);
        Assert.False(Command(menu, PlayerAction.Refresh).IsEnabled);
        Assert.True(Command(menu, PlayerAction.WatchPositive).IsChecked);
        Assert.False(Command(menu, PlayerAction.WatchPositive).IsEnabled);
        Assert.True(Command(menu, PlayerAction.WatchRemove).IsEnabled);
        SaveControlSnapshot(menu, $"commands-{style}-{language}.png");
        window.BtnRefresh.IsEnabled = true;
        string before = File.ReadAllText(path);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            InvokeCommand(menu, PlayerAction.CustomMarker);
            Assert.False(guest.IsCustomMarked);
            Assert.True(window.CopyFeedback.IsVisible);
            Assert.Equal(window.FindResource("PlayerActionSaveFailed"), window.CopyFeedback.Text);
        }
        Assert.Equal(before, File.ReadAllText(path));
        InvokeCommand(OpenPlayerMenu(grid), PlayerAction.CustomMarker);
        Assert.True(guest.IsCustomMarked);
        Assert.True(WatchListUtils.ReadWatchList(path)["ASIA"]!["20"]!.Value<bool>("customMarker"));
        Assert.False(window.CopyFeedback.IsVisible);
        VerifyNoteRetry(window, grid, path, style, language);
        Assert.Equal("Note draft", guest.Note);
        Assert.Equal("Note draft", WatchListUtils.ReadWatchList(path)["ASIA"]!["20"]!.Value<string>("note"));
        menu = OpenPlayerMenu(grid);
        Assert.True(Command(menu, PlayerAction.CustomMarker).IsChecked);
        Assert.Equal(window.FindResource("ContextMenuUnsetCustomMarker"), Command(menu, PlayerAction.CustomMarker).Header);
        Assert.Equal(window.FindResource("PlayerClearStatusHint"), Command(menu, PlayerAction.WatchRemove).ToolTip);
        Assert.True(Command(menu, PlayerAction.ClearNote).IsEnabled);
        if (!window.Analysis.Summary.IsReadOnly) window.Analysis.Summary.Text = "My changes";
        InvokeCommand(menu, PlayerAction.WatchRemove);
        Assert.Equal(WatchStatus.NONE, guest.WatchStatus);
        Assert.True(guest.IsCustomMarked);
        Assert.Equal("Note draft", guest.Note);
        Assert.Equal(window.Analysis.Summary.IsReadOnly ? "Marked 0" : "My changes", window.Analysis.Summary.Text);
        Assert.Equal(5, writes.Count);
    }

    private static void VerifyNoteRetry(MainWindow window, DataGrid grid, string path, string style, string language)
    {
        var menu = OpenPlayerMenu(grid);
        Exception? error = null;
        bool saved = false;
        window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            NoteEditWindow? editor = Application.Current.Windows.OfType<NoteEditWindow>().SingleOrDefault();
            try
            {
                Assert.NotNull(editor);
                Assert.DoesNotContain("Guest", editor.TxtNotePlayerName.Text);
                editor.TxtNote.Text = "Note draft";
                var save = editor.SaveNoteButton;
                Assert.True(save.IsDefault);
                Assert.Equal(window.FindResource("BtnSave"), save.Content);
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                    save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                editor.UpdateLayout();
                Assert.True(editor.IsVisible && editor.EditHint.IsVisible);
                Assert.Equal("Note draft", editor.TxtNote.Text);
                Assert.Equal(window.FindResource("PlayerActionRetrySave"), save.Content);
                Assert.Equal(window.FindResource("PlayerActionSaveFailed"), editor.EditHint.Text);
                SaveWindowSnapshot(editor, $"commands-{style}-{language}-retry.png");
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                saved = !editor.IsVisible;
            }
            catch (Exception ex) { error = ex; }
            finally { if (editor?.IsVisible == true) editor.Close(); }
        }));
        InvokeCommand(menu, PlayerAction.EditNote);
        Assert.Null(error);
        Assert.True(saved);
    }
}
