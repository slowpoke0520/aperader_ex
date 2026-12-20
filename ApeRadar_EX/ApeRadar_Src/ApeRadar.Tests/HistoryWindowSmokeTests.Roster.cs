using System.Windows;
using System.Windows.Controls;
using ApeRadar.Controls;
using ApeRadar.Models;
using ApeRadar.Services;
using ApeRadar.Utils;
using ApeRadar.ViewModels;
using Xunit;

namespace ApeRadar.Tests;

public sealed partial class HistoryWindowSmokeTests
{
    private static void AssertDashboardColumnsFit(MainWindow window)
    {
        var view = window.DashboardView;
        DataGrid[] teams = [view.AlliesGrid, view.EnemiesGrid];
        for (int i = 0; i < teams[0].Columns.Count; i++)
            Assert.Equal(teams[0].Columns[i].ActualWidth, teams[1].Columns[i].ActualWidth, 1);

        // A scrollbar on just one team must not shift the columns on the other team.
        double viewport = teams.Min(grid => FindVisualChild<ScrollViewer>(grid)!.ViewportWidth);
        double metrics = teams[0].Columns.Skip(1).Where(c => c.Visibility == Visibility.Visible).Sum(c => c.ActualWidth);
        double playerWidth = teams[0].Columns[0].ActualWidth;
        Assert.True(playerWidth >= 136);
        Assert.InRange(Math.Abs(Math.Max(136, viewport - metrics) - playerWidth), 0, 1);
    }

    private static void ValidateDashboardMetricDisplay(MainWindow window, string language)
    {
        var view = window.DashboardView;
        var settings = Properties.Settings.Default;
        int originalPr = settings.PRVisibility, originalDamage = settings.ShipAvgDmgVisibility;
        try
        {
            foreach (var (pr, damage) in new[] { (1, 0), (2, 1), (0, 2), (0, 0) })
            {
                settings.PRVisibility = pr;
                settings.ShipAvgDmgVisibility = damage;
                view.RefreshSettings();
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                AssertDashboardColumnsFit(window);
                foreach (var grid in new[] { view.AlliesGrid, view.EnemiesGrid })
                {
                    var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(0));
                    var ship = grid.Columns[2].GetCellContent(row);
                    var damageText = Assert.Single(FindVisualChildren<TextBlock>(ship), t =>
                        t.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path.Path == "ShipDamageText");
                    Assert.Equal(damage != 2, damageText.IsVisible);
                    if (damage != 2) Assert.Equal(damage == 1 ? 0.55 : 1, damageText.Opacity);
                    var rating = grid.Columns[3];
                    Assert.Equal(pr == 2 ? Visibility.Collapsed : Visibility.Visible, rating.Visibility);
                    if (pr == 2) continue;
                    var values = Assert.Single(FindVisualChildren<StackPanel>(rating.GetCellContent(row)));
                    Assert.Equal(pr == 1 ? 0.55 : 1, values.Opacity);
                }
                if (pr == 2) SaveWindowSnapshot(window, $"dashboard-{language}-metrics.png");
            }
        }
        finally
        {
            settings.PRVisibility = originalPr;
            settings.ShipAvgDmgVisibility = originalDamage;
            view.RefreshSettings();
        }
    }

    private static void ValidateTeamFilters(MainWindow window, Battlefield battle, string language)
    {
        var view = window.DashboardView;
        var dashboard = window.Dashboard;
        void Click(Button button)
        {
            Assert.True(button.IsVisible && button.IsEnabled, button.Name);
            Assert.IsAssignableFrom<System.Windows.Automation.Provider.IInvokeProvider>(
                new System.Windows.Automation.Peers.ButtonAutomationPeer(button)).Invoke();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
        }
        void CheckHint(Button button, string key)
        {
            var rule = (string)window.FindResource(key);
            Assert.Contains(rule, Assert.IsType<string>(button.ToolTip));
            Assert.Contains(rule, System.Windows.Automation.AutomationProperties.GetHelpText(button));
        }

        var order = dashboard.Enemies.Select(row => row.Player).ToArray();
        CheckHint(view.AllyMarked, "DashboardFilterMarkedTip");
        CheckHint(view.EnemyAnomaly, "DashboardFilterAnomalyTip");
        SetDashboardViewport(window, 1366, 768);
        AssertDashboardColumnsFit(window);
        double playerWidth = view.AlliesGrid.Columns[0].ActualWidth;
        Click(view.AllyMarked);
        AssertDashboardColumnsFit(window);
        Assert.Equal(playerWidth, view.AlliesGrid.Columns[0].ActualWidth, 1);
        CheckHint(view.AllyMarked, "DashboardResetHint");
        static System.Windows.Controls.Primitives.ScrollBar VerticalBar(DataGrid grid) =>
            Assert.Single(FindVisualChildren<System.Windows.Controls.Primitives.ScrollBar>(grid),
                bar => bar.Orientation == Orientation.Vertical && bar.IsVisible);
        Assert.Equal(0, VerticalBar(view.AlliesGrid).Opacity);
        Assert.Equal(1, VerticalBar(view.EnemiesGrid).Opacity);
        SaveWindowSnapshot(window, $"dashboard-{language}-filter-aligned.png");
        SetDashboardViewport(window, 1040, 680);
        var selected = Assert.Single(dashboard.Allies);
        view.AlliesGrid.SelectedItem = selected;
        Click(view.EnemyLow);
        Assert.Empty(dashboard.Enemies);
        Assert.False(view.EmptyRoster.IsVisible);
        SaveWindowSnapshot(window, $"dashboard-{language}-filter-empty.png");
        var clear = Assert.Single(FindVisualChildren<Button>(view), b => b.Name == "ShowTeam" && b.IsVisible);
        Assert.Equal(window.FindResource("DashboardShowTeam"), clear.Content);
        Assert.Contains(FindVisualChildren<TextBlock>(view), t => t.IsVisible &&
            t.Text == (string)window.FindResource("DashboardNoLowSample"));
        Click(clear);
        Assert.True(view.EnemyAll.IsKeyboardFocused);
        Assert.Same(selected, view.AlliesGrid.SelectedItem);
        Assert.Equal(DashboardRosterFilter.Marked, dashboard.AllyFilter);
        Assert.Equal(order, dashboard.Enemies.Select(row => row.Player));

        Click(view.EnemyMarked);
        Assert.Empty(dashboard.Enemies);
        Click(view.AllyLow);
        Assert.Empty(dashboard.Allies);
        Assert.Equal(2, FindVisualChildren<Button>(view).Count(b => b.Name == "ShowTeam" && b.IsVisible));
        var root = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        var previous = root.LayoutTransform;
        try
        {
            SetDashboardViewport(window, 1280, 720);
            root.LayoutTransform = new System.Windows.Media.ScaleTransform(2, 2);
            window.UpdateLayout();
            Assert.Equal("↓0", view.AllyLow.Content);
            Assert.StartsWith((string)window.FindResource("DashboardFilterLowSample"),
                System.Windows.Automation.AutomationProperties.GetName(view.AllyLow));
            CheckHint(view.AllyLow, "DashboardBadgeLowSampleTip");
            CheckHint(view.EnemyAnomaly, "DashboardFilterAnomalyTip");
            SaveWindowSnapshot(window, $"dashboard-{language}-filter-2x.png");
            foreach (var team in new[] { view.AllyTeam, view.EnemyTeam })
            {
                var action = Assert.Single(FindVisualChildren<Button>(team), b => b.Name == "ShowTeam" && b.IsVisible);
                var panel = Assert.IsType<StackPanel>(action.Parent);
                Rect bounds = panel.TransformToAncestor(team).TransformBounds(new Rect(panel.RenderSize));
                Assert.InRange(bounds.Top, 36, team.ActualHeight);
                Assert.InRange(bounds.Bottom, 36, team.ActualHeight);
                Assert.InRange(bounds.Left, 0, team.ActualWidth);
                Assert.InRange(bounds.Right, 0, team.ActualWidth);
                Assert.Equal(28, action.ActualHeight);
            }
        }
        finally
        {
            root.LayoutTransform = previous;
            SetDashboardViewport(window, 1040, 680);
        }

        Assert.True(view.AllyLow.Focus());
        PressKey(view.AllyLow, System.Windows.Input.Key.Escape);
        Assert.True(view.AllyAll.IsKeyboardFocused);
        Assert.Equal(12, dashboard.Allies.Count);
        Assert.Equal(DashboardRosterFilter.Marked, dashboard.EnemyFilter);
        Assert.Empty(dashboard.Enemies);
        Click(view.EnemyAll);
        Assert.Equal(order, dashboard.Enemies.Select(row => row.Player));

        Click(view.AllyLow);
        dashboard.Update(battle, false, dashboard.Metadata);
        window.UpdateLayout();
        Assert.Contains("…", view.AllyLow.Content.ToString());
        CheckHint(view.AllyLow, "RosterStateLoading");
        CheckHint(view.AllyLow, "DashboardResetHint");
        Assert.Contains(FindVisualChildren<TextBlock>(view), t => t.IsVisible &&
            t.Text == (string)window.FindResource("RosterStateLoading"));
        var player = battle.Allies[0];
        double previousBattles = player.ShipBattles;
        player.ShipBattles = 19;
        dashboard.Update(battle, true, dashboard.Metadata);
        window.UpdateLayout();
        Assert.Same(player, Assert.Single(dashboard.Allies).Player);
        Assert.DoesNotContain((string)window.FindResource("RosterStateLoading"), Assert.IsType<string>(view.AllyLow.ToolTip));
        Assert.Equal($"{window.FindResource("DashboardFilterLowSample")} 1", view.AllyLow.Content);
        Assert.DoesNotContain(FindVisualChildren<Button>(view), b => b.Name == "ShowTeam" && b.IsVisible);
        player.ShipBattles = previousBattles;
        var enemies = battle.Enemies;
        battle.Enemies = new();
        Click(view.AllyAll);
        dashboard.Update(battle, true, dashboard.Metadata);
        window.UpdateLayout();
        Assert.Contains(FindVisualChildren<TextBlock>(view), t => t.IsVisible &&
            t.Text == (string)window.FindResource("DashboardNoTeam"));
        Assert.DoesNotContain(FindVisualChildren<Button>(view), b => b.Name == "ShowTeam" && b.IsVisible);
        battle.Enemies = enemies;
        dashboard.Update(battle, true, dashboard.Metadata);
        window.UpdateLayout();
        Assert.Equal(order, dashboard.Enemies.Select(row => row.Player));
    }

    private static void ValidatePinnedDetails(DataGrid grid, System.Windows.Controls.Primitives.Popup popup,
        PlayerDetailCard card, string language)
    {
        var first = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(0));
        var next = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(1));
        var button = Assert.Single(FindVisualChildren<Button>(first), b => b.Name == "OpenPlayerDetail");
        var name = Assert.IsType<TextBlock>(button.Content);
        var invoke = Assert.IsAssignableFrom<System.Windows.Automation.Provider.IInvokeProvider>(
            new System.Windows.Automation.Peers.ButtonAutomationPeer(button));
        Assert.True(button.IsEnabled && button.IsVisible);
        Assert.Equal(grid.FindResource("DetailOpen"), System.Windows.Automation.AutomationProperties.GetName(button));
        invoke.Invoke();
        grid.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Assert.True(popup.IsOpen);
        Assert.Same(first, popup.PlacementTarget);
        Assert.Same(first.Item, grid.CurrentItem);
        Assert.True(first.IsKeyboardFocusWithin, $"No roster focus after opening from {grid.Name}: {System.Windows.Input.Keyboard.FocusedElement}");
        Assert.Equal(grid.FindResource("DetailPinnedMode"), card.ModeLabel.Text);
        Player player = Assert.IsType<PlayerDetailCardViewModel>(card.DataContext).Player;
        next.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount)
            { RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent, Source = next });
        PumpDispatcher(TimeSpan.FromMilliseconds(400));
        Assert.True(popup.IsOpen);
        Assert.Same(first, popup.PlacementTarget);
        Assert.Same(player, Assert.IsType<PlayerDetailCardViewModel>(card.DataContext).Player);
        SaveControlSnapshot(card, $"pinned-{grid.Name}-{language}.png");
        bool showNames = Properties.Settings.Default.PlayerNamesVisibility;
        string template = Properties.Settings.Default.OutputTextTemplateParticularPlayerStatistics;
        try
        {
            Properties.Settings.Default.OutputTextTemplateParticularPlayerStatistics = "{PlayerName}|{ClanTag}|{ShipName}";
            var dashboard = FindVisualParent<DashboardMainView>(grid);
            if (dashboard != null)
                dashboard.ShowPlayerNames.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, false);
            else
                Properties.Settings.Default.PlayerNamesVisibility = false;
            grid.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.False(Properties.Settings.Default.PlayerNamesVisibility);
            Assert.Equal($"******|{(string.IsNullOrEmpty(player.ClanTag) ? "" : "******")}|{player.ShipName}",
                TextUtils.GenerateParticularPlayerStatisticsOutputText(player));
            foreach (TextBlock identity in new[] { name, card.PlayerIdentity })
            {
                Assert.DoesNotContain(player.Name, identity.Text);
                Assert.Equal("******", identity.ToolTip);
                Assert.Contains("******", identity.Text);
            }
            Properties.Settings.Default.PlayerNamesVisibility = true;
            grid.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Contains(player.Name, card.PlayerIdentity.Text);
            Assert.Contains(player.Name, name.Text);
            Assert.Equal($"{player.Name}|{player.ClanTag}|{player.ShipName}", TextUtils.GenerateParticularPlayerStatisticsOutputText(player));
            if (dashboard != null) Assert.True(dashboard.ShowPlayerNames.IsChecked);
        }
        finally
        {
            Properties.Settings.Default.PlayerNamesVisibility = showNames;
            Properties.Settings.Default.OutputTextTemplateParticularPlayerStatistics = template;
        }

        double height = card.MaxHeight;
        try
        {
            card.MaxHeight = 200;
            card.UpdateLayout();
            Assert.True(card.DetailScroller.ScrollableHeight > 0);
            PressKey(first, System.Windows.Input.Key.PageDown);
            Assert.True(card.DetailScroller.VerticalOffset > 0);
            PressKey(first, System.Windows.Input.Key.PageUp);
            Assert.Equal(0, card.DetailScroller.VerticalOffset);
        }
        finally { card.MaxHeight = height; }
        PressKey(first, System.Windows.Input.Key.Tab);
        Assert.True(card.CloseButton.IsKeyboardFocused);
        Assert.True(popup.IsOpen, $"Popup closed on Tab in {grid.Name}, active={Window.GetWindow(grid)?.IsActive}");
        PressKey(card.CloseButton, System.Windows.Input.Key.Escape);
        Assert.False(popup.IsOpen);
        Assert.Null(card.DataContext);
        Assert.True(first.IsKeyboardFocusWithin, $"No roster focus after Esc in {grid.Name}: {System.Windows.Input.Keyboard.FocusedElement}, active={Window.GetWindow(grid)?.IsActive}");
        PressKey(first, System.Windows.Input.Key.Enter);
        Assert.True(popup.IsOpen);
        Assert.Same(first, popup.PlacementTarget);
        PressKey(first, System.Windows.Input.Key.Space);
        Assert.False(popup.IsOpen);
        grid.CurrentCell = new DataGridCellInfo(next.Item, grid.CurrentColumn);
        PressKey(next, System.Windows.Input.Key.Enter);
        Assert.True(popup.IsOpen);
        Assert.Same(next, popup.PlacementTarget);
        card.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(popup.IsOpen);
        grid.SelectedItem = null;
    }

    private static void ValidateRosterOutput(MainWindow window, TextBox output)
    {
        var settings = Properties.Settings.Default;
        SettingsSnapshot before = new(settings);
        var context = window.DataContext;
        string previousText = output.Text;
        try
        {
            settings.PlayerNamesVisibility = true;
            settings.OutputTextDelimiter = " / ";
            settings.OutputTextShortMode = true;
            settings.OutputTextExcludeSelf = true;
            settings.ApeWinrateThreshold = 45;
            settings.ApeBattleCountThreshold = 10;
            settings.UnicumWinrateThreshold = 60;
            settings.UnicumBattleCountThreshold = 10;
            settings.WinrateTypeUsed = 0;
            Player Sample(string name, string ship, double rate, WatchStatus watch = WatchStatus.NONE) =>
                new(name, "1", Server.ASIA, watch)
                {
                    Relation = "1", ShipName = ship, ClanTag = "[Test]", Battles = 10,
                    AccountWinrate = rate, WeightedWinrate = 0.7
                };
            var self = Sample("Self", "Kiev", 0.81);
            self.Relation = "0";
            var ally = Sample("Echo", "Kiev", 0.45, WatchStatus.POSITIVE);
            var hidden = Sample("Wave", "Iowa", 0.35, WatchStatus.NEGTIVE);
            hidden.IsHidden = true;
            var limited = Sample("Reef", "Zao", 0.75);
            limited.Battles = 9;
            Battlefield battle = new(
                [self, ally, hidden, limited, Sample("Lake", "York", -1)],
                [Sample("Sun", "A", 0.61, WatchStatus.CHEATER), Sample("Rain", "A", 0.65), Sample("Sky", "B", 0.60)]);
            window.DataContext = battle;
            settings.OutputTextTemplateGeneralStatistics = "{AllyApeList}|{AllyPositiveWatchList}|{AllyNegtiveWatchList}|{AllyHiddenCount}|{AllyUnicumCount}|{EnemyUnicumList}|{EnemyCheaterWatchCount}";
            Assert.Equal("Kiev(Echo)|Kiev(Echo)|Iowa|1|0|A(Sun) / A(Rain)|1", TextUtils.GenerateGeneralStatisticsOutputText(battle));
            Assert.Equal("[Test] Echo", TextUtils.PlayerHeading(ally));
            settings.PlayerNamesVisibility = false;
            Assert.Equal("Kiev|Kiev|Iowa|1|0|A / A|1", output.Text);
            Assert.Equal("******", TextUtils.PlayerHeading(ally));
            settings.OutputTextShortMode = false;
            settings.OutputTextDelimiter = "";
            settings.PlayerNamesVisibility = true;
            Assert.Equal("Kiev(Echo)|Kiev(Echo)|Iowa(Wave)|1|0|A(Sun) A(Rain)|1", output.Text);
            settings.OutputTextExcludeSelf = false;
            settings.WinrateTypeUsed = 1;
            settings.OutputTextTemplateGeneralStatistics = "{AllyUnicumCount}|{AllyApeList}|{AllyHiddenList}|{EnemyUnicumCount}";
            Assert.Equal($"3|{window.FindResource("StringNone")}|Iowa(Wave)|3", TextUtils.GenerateGeneralStatisticsOutputText(battle));
            battle.AllyAvgAccountWinrate = battle.EnemyAvgPR = 0;
            battle.AllyAvgWeightedWinrate = battle.EnemyAvgBattleCount = battle.AllyAvgPR = -1;
            settings.OutputTextTemplateGeneralStatistics = "{AllyAvgAccountWinrate}|{AllyAvgWeightedWinrate}|{EnemyAvgBattles}|{AllyAvgPR}|{EnemyAvgPR}";
            Assert.Equal($"{0d:p2}|—|—|—|0", TextUtils.GenerateGeneralStatisticsOutputText(battle));
            settings.OutputTextTemplateParticularPlayerStatistics = "{AccountWinrate}|{WeightedWinrate}|{AccountBattles}|{ShipWinrate}|{PR}";
            Assert.Equal("—|—|—|—|—", TextUtils.GenerateParticularPlayerStatisticsOutputText(hidden));
            Assert.Equal($"{0.45:p2}|{0.7:p2}|10|—|—", TextUtils.GenerateParticularPlayerStatisticsOutputText(ally));
            string line = new('中', 140);
            Assert.Equal(line, TextUtils.SplitOutputText(line));
            Assert.Equal(line + "\n\n" + line, TextUtils.SplitOutputText(line + line));
            Assert.Equal(line[..139] + "\n\n🚢", TextUtils.SplitOutputText(line[..139] + "🚢"));
        }
        finally
        {
            window.DataContext = context;
            before.Restore(settings, new[] { "OutputTextTemplateGeneralStatistics", "OutputTextDelimiter", "OutputTextShortMode",
                "OutputTextExcludeSelf", "ApeWinrateThreshold", "ApeBattleCountThreshold", "UnicumWinrateThreshold",
                "UnicumBattleCountThreshold", "WinrateTypeUsed", "PlayerNamesVisibility", "OutputTextTemplateParticularPlayerStatistics" });
            output.Text = previousText;
        }
    }
}
