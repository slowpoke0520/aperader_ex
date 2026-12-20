using ApeRadar.Models;
using ApeRadar.Services;
using ApeRadar.Utils;
using ApeRadar.ViewModels;
using System;
using System.Linq;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ApeRadar.Controls
{
    public partial class DashboardMainView : UserControl
    {
        private readonly PlayerDetailPopupController<DashboardPlayerRowViewModel> detailPopup;
        private bool analysisOpen;
        private (bool Symbols, bool Tight) filterLayout;

        public static readonly DependencyProperty StatusProperty = DependencyProperty.Register(
            nameof(Status), typeof(RosterStatusViewModel), typeof(DashboardMainView), new PropertyMetadata(null));

        public RosterStatusViewModel? Status
        {
            get => (RosterStatusViewModel?)GetValue(StatusProperty);
            set => SetValue(StatusProperty, value);
        }

        internal event EventHandler? RefreshRequested;
        internal event Action? RecoveryRequested;
        internal event EventHandler? OpenReplayRequested;
        internal event Action<bool>? HistoryRequested;
        internal event EventHandler? EncountersRequested;
        internal event Action<SettingsDestination>? SettingsRequested;
        internal event EventHandler? UpdateRequested;
        internal event EventHandler? ScreenshotRequested;

        public DashboardMainView()
        {
            InitializeComponent();
            detailPopup = new PlayerDetailPopupController<DashboardPlayerRowViewModel>(
                PlayerDetailPopup, PlayerDetailBorder, PlayerDetailCardContent, this, AlliesGrid, EnemiesGrid,
                row => new PlayerDetailCardViewModel(row.Player, row.StatusBadges), openIfTargetHovered: true);
            DataContextChanged += DashboardMainView_DataContextChanged;
            Loaded += (_, _) => UpdateResponsiveLayout();
        }

        internal void RefreshSettings()
        {
            Visibility account = Properties.Settings.Default.ShowAccountRosterColumn ? Visibility.Visible : Visibility.Collapsed;
            Visibility ship = Properties.Settings.Default.ShowShipRosterColumn ? Visibility.Visible : Visibility.Collapsed;
            Visibility performance = Properties.Settings.Default.ShowPerformanceRosterColumn ? Visibility.Visible : Visibility.Collapsed;

            AllyContextColumn.Visibility = EnemyContextColumn.Visibility = account;
            AllyShipColumn.Visibility = EnemyShipColumn.Visibility = ship;
            AllyPrColumn.Visibility = EnemyPrColumn.Visibility =
                Properties.Settings.Default.PRVisibility == 2 ? Visibility.Collapsed : Visibility.Visible;
            AllyPerformanceColumn.Visibility = EnemyPerformanceColumn.Visibility = performance;
            RosterPerformanceMetric metric = RosterPerformanceMetricExtensions.Parse(Properties.Settings.Default.RosterPerformanceMetric);
            bool weighted = metric == RosterPerformanceMetric.Winrate && Properties.Settings.Default.WinrateTypeUsed != 0;
            string basis = metric == RosterPerformanceMetric.PR ? "PR" : weighted ? "WWR" : "WR";
            string fullBasis = metric == RosterPerformanceMetric.PR ? Find("RosterPerformancePR", "Account PR") :
                weighted ? Find("RosterPerformanceWeightedWinrate", "Weighted win rate") :
                Find("RosterPerformanceAccountWinrate", "Account win rate");
            AllyPerformanceColumn.Header = EnemyPerformanceColumn.Header = $"{Find("DashboardColumnPerformance", "Skill")} · {basis}";
            Style skillHeader = new(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader), (Style)FindResource("DashboardMetricHeader"));
            skillHeader.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, fullBasis));
            AllyPerformanceColumn.HeaderStyle = EnemyPerformanceColumn.HeaderStyle = skillHeader;
            if (IsLoaded) UpdateResponsiveLayout();
        }

        internal void UpdateSessionSummary(string text, string tooltip)
        {
            SessionText.Text = text;
            SessionCard.ToolTip = tooltip;
            CompactSessionButton.ToolTip = tooltip;
        }

        internal void SetCheckingUpdate(bool checking)
        {
            UpdateNavButton.IsEnabled = !checking;
            if (IsLoaded) UpdateResponsiveLayout();
        }

        internal void SetRosterInputEnabled(bool enabled)
        {
            RefreshButton.IsEnabled = enabled;
            OpenReplayButton.IsEnabled = enabled;
        }

        internal void RefreshLanguage()
        {
            GamePathStatusText.GetBindingExpression(TextBlock.TextProperty)?.UpdateTarget();
            // DataGridColumn does not inherit resource changes from the visual tree.
            AllyPlayerColumn.Header = EnemyPlayerColumn.Header = FindResource("DashboardColumnPlayer");
            AllyShipColumn.Header = EnemyShipColumn.Header = FindResource("DashboardColumnCurrentShip");
            UpdateCompactMetricWidths();
            UpdateFilterLabels();
            UpdateContextHeader();
            RefreshSettings();
        }

        internal void CloseTransientUi()
        {
            ClosePlayerDetail();
            NotificationPopup.IsOpen = false;
        }

        private void DashboardMainView_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is BattleDashboardViewModel oldDashboard)
                oldDashboard.PropertyChanged -= Dashboard_PropertyChanged;
            if (e.NewValue is BattleDashboardViewModel dashboard)
                dashboard.PropertyChanged += Dashboard_PropertyChanged;
            UpdateContextHeader();
            UpdateFilterLabels();
        }

        private void Dashboard_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(BattleDashboardViewModel.Context))
                UpdateContextHeader();
            if (e.PropertyName is nameof(BattleDashboardViewModel.Allies) or nameof(BattleDashboardViewModel.Enemies))
            {
                ClosePlayerDetail();
                UpdateFilterLabels(e.PropertyName == nameof(BattleDashboardViewModel.Allies));
            }
            if (e.PropertyName == nameof(BattleDashboardViewModel.WatchListAvailable))
                UpdateFilterLabels();
        }

        private void UpdateCompactMetricWidths()
        {
            double Measure(string value, string fontResource)
            {
                TextBlock text = new() { Text = value, FontFamily = (System.Windows.Media.FontFamily)FindResource(fontResource), FontSize = 13 };
                System.Windows.Media.TextOptions.SetTextFormattingMode(text, System.Windows.Media.TextFormattingMode.Display);
                text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                return Math.Ceiling(text.DesiredSize.Width) + 13; // Cell border and two 6 DIP margins.
            }

            string Label(string key, string fallback) => Application.Current?.TryFindResource(key) as string ?? Find(key, fallback);
            double contextWidth = Math.Max(80, Measure($"999999 {Label("RosterMetricBattlesShort", "Games")}", "NumericFontFamily"));
            double prWidth = Math.Max(84, new[] { "DashboardContextAccount", "DashboardContextTier", "RosterPrShipShort" }
                .Max(key => Measure($"{Label(key, "Account")} 99999", "AppFontFamily")));
            AllyContextColumn.MinWidth = EnemyContextColumn.MinWidth = contextWidth;
            AllyPrColumn.MinWidth = EnemyPrColumn.MinWidth = prWidth;
            AllyContextColumn.Width = EnemyContextColumn.Width = new DataGridLength(contextWidth);
            AllyPrColumn.Width = EnemyPrColumn.Width = new DataGridLength(prWidth);
        }

        private void UpdateContextHeader()
        {
            if (DataContext is not BattleDashboardViewModel dashboard) return;
            AllyContextColumn.Header = dashboard.ContextHeader;
            EnemyContextColumn.Header = dashboard.ContextHeader;
            AccountContext.Style = (Style)FindResource(dashboard.Context == DashboardRosterContext.Account ? "SegmentActive" : "SegmentButton");
            TierContext.Style = (Style)FindResource(dashboard.Context == DashboardRosterContext.Tier ? "SegmentActive" : "SegmentButton");
        }

        private void UpdateFilterLabels(bool? allyOnly = null)
        {
            if (DataContext is not BattleDashboardViewModel dashboard) return;

            void Pair(Button ally, Button enemy, DashboardRosterFilter filter, string labelKey, string glyph)
            {
                string label = (string)FindResource(labelKey);
                if (allyOnly != false) Configure(ally, true, filter, label, glyph);
                if (allyOnly != true) Configure(enemy, false, filter, label, glyph);
            }

            void Configure(Button button, bool ally, DashboardRosterFilter filter, string label, string glyph)
            {
                bool active = (ally ? dashboard.AllyFilter : dashboard.EnemyFilter) == filter;
                int? count = dashboard.FilterCount(ally, filter);
                bool unavailable = filter == DashboardRosterFilter.Marked && !count.HasValue;
                string value = count?.ToString() ?? (unavailable ? "—" : "…");
                string title = $"{label} {value}";
                button.Tag = filter;
                button.IsEnabled = !unavailable;
                button.Style = (Style)FindResource(active ? "FilterButtonActive" : "FilterButton");
                ToolTipService.SetShowOnDisabled(button, true);
                string help = unavailable ? (string)FindResource("WatchRetryBeforeEditing") : filter switch
                {
                    DashboardRosterFilter.Marked => (string)FindResource("DashboardFilterMarkedTip"),
                    DashboardRosterFilter.LowSample => (string)FindResource("DashboardBadgeLowSampleTip"),
                    DashboardRosterFilter.Anomaly => (string)FindResource("DashboardFilterAnomalyTip"),
                    _ => ""
                };
                if (!unavailable && !count.HasValue) help = $"{FindResource("RosterStateLoading")}\n{help}";
                if (active && filter != DashboardRosterFilter.All) help += $"\n{FindResource("DashboardResetHint")}";
                button.ToolTip = help.Length == 0 ? title : $"{title}\n{help}";
                System.Windows.Automation.AutomationProperties.SetName(button, title);
                System.Windows.Automation.AutomationProperties.SetHelpText(button, help);
                button.MinWidth = filterLayout.Tight ? 32 : 48;
                double padding = filterLayout.Tight ? 3 : 5;
                button.Padding = new Thickness(padding, 0, padding, 0);
                button.Content = filterLayout.Symbols ? $"{glyph}{value}" : title;
            }

            Pair(AllyAll, EnemyAll, DashboardRosterFilter.All, "DashboardFilterAll", "•");
            Pair(AllyMarked, EnemyMarked, DashboardRosterFilter.Marked, "DashboardFilterMarked", "★");
            Pair(AllyLow, EnemyLow, DashboardRosterFilter.LowSample, "DashboardFilterLowSample", "↓");
            Pair(AllyAnomaly, EnemyAnomaly, DashboardRosterFilter.Anomaly, "DashboardFilterAnomaly", "!");
        }

        private void UpdateResponsiveLayout()
        {
            double metrics = AlliesGrid.Columns.Skip(1).Where(c => c.Visibility == Visibility.Visible).Sum(c => c.MinWidth);
            double height = ActualHeight - (RecoveryBar.IsVisible && Grid.GetRow(RecoveryBar) == 1 ? RecoveryBar.ActualHeight : 0);
            DashboardLayout layout = DashboardLayoutCalculator.Calculate(ActualWidth, height, metrics);
            double teamWidth = (ActualWidth - layout.SidebarWidth - layout.PageMargin.Left - layout.PageMargin.Right - 12) / 2;
            // Keep player columns aligned when only one team needs a scrollbar.
            AlliesGrid.VerticalScrollBarVisibility = EnemiesGrid.VerticalScrollBarVisibility =
                layout.FitsFullRoster ? ScrollBarVisibility.Auto : ScrollBarVisibility.Visible;
            bool compactSidebar = layout.CompactSidebar;
            SidebarColumn.Width = new GridLength(layout.SidebarWidth);
            NavBattleGroupText.Visibility = NavToolsGroupText.Visibility = compactSidebar || layout.CompactHeight ? Visibility.Collapsed : Visibility.Visible;
            BrandText.Visibility = compactSidebar ? Visibility.Collapsed : Visibility.Visible;
            NavBattleText.Visibility = compactSidebar ? Visibility.Collapsed : Visibility.Visible;
            NavHistoryText.Visibility = compactSidebar ? Visibility.Collapsed : Visibility.Visible;
            NavEncounterText.Visibility = NavHistoryText.Visibility;
            NavAnalysisText.Visibility = compactSidebar ? Visibility.Collapsed : Visibility.Visible;
            NavReplayText.Visibility = compactSidebar ? Visibility.Collapsed : Visibility.Visible;
            NavSettingsText.Visibility = compactSidebar ? Visibility.Collapsed : Visibility.Visible;
            SessionCard.Visibility = compactSidebar ? Visibility.Collapsed : Visibility.Visible;
            CompactSessionButton.Visibility = compactSidebar ? Visibility.Visible : Visibility.Collapsed;
            SidebarVersion.Visibility = compactSidebar ? Visibility.Collapsed : Visibility.Visible;
            SidebarLinks.Visibility = Visibility.Visible;
            SidebarLinks.ColumnDefinitions[1].Width = compactSidebar ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            Grid.SetColumn(HelpNavButton, compactSidebar ? 0 : 1);
            Grid.SetRow(HelpNavButton, compactSidebar ? 1 : 0);
            if (compactSidebar)
            {
                UpdateNavButton.Content = UpdateNavButton.IsEnabled ? "↑" : "…";
                HelpNavButton.Content = "?";
            }
            else
            {
                UpdateNavButton.SetResourceReference(ContentControl.ContentProperty, UpdateNavButton.IsEnabled ? "BtnSoftwareUpdate" : "CheckInProgress");
                HelpNavButton.SetResourceReference(ContentControl.ContentProperty, "DashboardHelp");
            }
            MainContentGrid.Margin = layout.PageMargin;
            BrandRow.Height = new GridLength(layout.CompactHeight ? 52 : 72);
            BrandHeaderGrid.Margin = new Thickness(14, layout.CompactHeight ? 8 : 12, 14, layout.CompactHeight ? 8 : 12);
            // At 200% scale the sidebar can be under 360 DIPs tall. Keep its footer reachable.
            bool shortSidebar = compactSidebar && ActualHeight < 400;
            double navMargin = shortSidebar ? 0 : layout.CompactHeight ? 1 : 2;
            foreach (Button button in NavigationButtons.Children.OfType<Button>())
            {
                button.MinHeight = shortSidebar ? 24 : 32;
                button.Height = shortSidebar ? 24 : layout.CompactHeight ? 32 : 44;
                button.Margin = new Thickness(8, navMargin, 8, navMargin);
                button.Padding = new Thickness(compactSidebar ? 0 : 12, 0, 0, 0);
                button.HorizontalContentAlignment = compactSidebar ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            }
            BattleHeading.Margin = new Thickness(0, 0, 0, layout.CompactHeight ? 0 : 4);
            ((Grid)MainContentGrid.Parent).RowDefinitions[0].Height = new GridLength(layout.CompactHeight ? 36 : DashboardLayout.TopBarHeight);
            MainContentGrid.RowDefinitions[0].Height = new GridLength(layout.CompactHeight ? 32 : DashboardLayout.HeadingHeight);
            MainContentGrid.RowDefinitions[1].Height = new GridLength(DashboardLayout.SummaryHeight);
            MainContentGrid.RowDefinitions[2].Height = new GridLength(DashboardLayout.ToolbarHeight);
            BattleMetadataText.Visibility = ActualWidth < 1240 ? Visibility.Collapsed : Visibility.Visible;
            LastUpdatedPanel.Visibility = ActualWidth < 1120 ? Visibility.Collapsed : Visibility.Visible;
            StatusLabel.Visibility = ActualWidth < 900 ? Visibility.Collapsed : Visibility.Visible;
            DetailHint.Visibility = ActualWidth < 840 ? Visibility.Collapsed : Visibility.Visible;
            SortCaption.Visibility = ActualWidth < 720 ? Visibility.Collapsed : Visibility.Visible;

            // Use the viewport budget, independent of filters or the overlay drawer.
            // Keep the readable two-line minimum on genuinely smaller windows.
            AlliesGrid.RowHeight = EnemiesGrid.RowHeight = layout.RowHeight;
            bool showFixedRosterCapacity = layout.FitsFullRoster;
            RosterAreaRow.Height = showFixedRosterCapacity
                ? GridLength.Auto
                : new GridLength(1, GridUnitType.Star);
            RosterTeamsGrid.Height = showFixedRosterCapacity
                ? layout.RosterHeight
                : double.NaN;
            RosterTeamsGrid.VerticalAlignment = showFixedRosterCapacity
                ? VerticalAlignment.Top
                : VerticalAlignment.Stretch;
            var nextFilterLayout = (teamWidth < 440, teamWidth < 340);
            if (filterLayout != nextFilterLayout)
            {
                filterLayout = nextFilterLayout;
                UpdateFilterLabels();
            }
            AnalysisDrawer.Width = Math.Min(420, Math.Max(320, ActualWidth - 64));
        }

        private void Filter_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not BattleDashboardViewModel dashboard ||
                sender is not Button { Tag: DashboardRosterFilter filter } button) return;
            ClosePlayerDetail();
            bool ally = AllyTeam.IsAncestorOf(button);
            RosterSelection.Preserve(() => dashboard.SetFilter(ally, filter), ally ? AlliesGrid : EnemiesGrid);
        }

        private void ShowTeam_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is BattleDashboardViewModel dashboard && sender is Button button)
                ShowAll(dashboard, AllyTeam.IsAncestorOf(button));
        }

        private void ShowAll(BattleDashboardViewModel dashboard, bool ally)
        {
            ClosePlayerDetail();
            RosterSelection.Preserve(() => dashboard.SetFilter(ally, DashboardRosterFilter.All), ally ? AlliesGrid : EnemiesGrid);
            (ally ? AllyAll : EnemyAll).Focus();
        }

        private void Context_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not BattleDashboardViewModel dashboard || sender is not Button { Tag: string tag } || !Enum.TryParse(tag, out DashboardRosterContext context)) return;
            RosterSelection.Preserve(() => dashboard.SetContext(context), AlliesGrid, EnemiesGrid);
            ClosePlayerDetail();
        }

        private void ToggleAnalysis_Click(object sender, RoutedEventArgs e)
        {
            SetAnalysisOpen(!analysisOpen);
            if (!analysisOpen && ReferenceEquals(sender, CloseAnalysisButton)) AnalysisNavButton.Focus();
        }

        private void SetAnalysisOpen(bool open)
        {
            analysisOpen = open;
            AnalysisDrawer.Visibility = analysisOpen ? Visibility.Visible : Visibility.Collapsed;
            AnalysisNavButton.Style = (Style)FindResource(analysisOpen ? "NavButtonSelected" : "NavButton");
            BattleNavButton.Style = (Style)FindResource(analysisOpen ? "NavButton" : "NavButtonSelected");
            ClosePlayerDetail();
        }

        private void Battle_Click(object sender, RoutedEventArgs e)
        {
            SetAnalysisOpen(false);
            CloseTransientUi();
        }

        private void SettingsShortcut_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string tag } && Enum.TryParse(tag, out SettingsDestination destination))
                RequestSettings(destination);
        }

        private void RequestSettings(SettingsDestination destination)
        {
            CloseTransientUi();
            SettingsRequested?.Invoke(destination);
        }

        private void RecoveryBar_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (IsLoaded && IsVisible && e.HeightChanged) UpdateResponsiveLayout();
        }

        private void RecoveryBar_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (IsLoaded && IsVisible) UpdateResponsiveLayout();
        }

        private void RecoverySettings_Click(object sender, RoutedEventArgs e)
        {
            if (Status is { NeedsRecovery: true }) RequestSettings(Status.Destination);
        }

        private void Recovery_Click(object sender, RoutedEventArgs e) => RecoveryRequested?.Invoke();

        private void Status_Click(object sender, RoutedEventArgs e)
        {
            NotificationPopup.IsOpen = !NotificationPopup.IsOpen;
            if (NotificationPopup.IsOpen && NotificationList.Items.Count > 0)
                NotificationList.ScrollIntoView(NotificationList.Items[NotificationList.Items.Count - 1]);
        }
        private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke(this, EventArgs.Empty);
        private void OpenReplay_Click(object sender, RoutedEventArgs e) => OpenReplayRequested?.Invoke(this, EventArgs.Empty);
        private void History_Click(object sender, RoutedEventArgs e) => HistoryRequested?.Invoke(sender == SessionCard || sender == CompactSessionButton);
        private void Encounters_Click(object sender, RoutedEventArgs e) => EncountersRequested?.Invoke(this, EventArgs.Empty);
        private void Settings_Click(object sender, RoutedEventArgs e) => RequestSettings(SettingsDestination.General);
        private void Update_Click(object sender, RoutedEventArgs e) => UpdateRequested?.Invoke(this, EventArgs.Empty);
        private void Screenshot_Click(object sender, RoutedEventArgs e) => ScreenshotRequested?.Invoke(this, EventArgs.Empty);
        private void Help_Click(object sender, RoutedEventArgs e) => Process.Start("explorer.exe", "https://lxdev.org/aperadar/");

        private void ClosePlayerDetail() => detailPopup.Close();

        private void Root_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            if (NotificationPopup.IsOpen)
            {
                NotificationPopup.IsOpen = false;
                StatusButton.Focus();
                e.Handled = true;
            }
            else if (PlayerDetailPopup.IsOpen)
            {
                detailPopup.Dismiss();
                e.Handled = true;
            }
            else if (analysisOpen)
            {
                SetAnalysisOpen(false);
                AnalysisNavButton.Focus();
                e.Handled = true;
            }
            else if (DataContext is BattleDashboardViewModel dashboard &&
                ((AllyTeam.IsKeyboardFocusWithin && dashboard.AllyFilter != DashboardRosterFilter.All) ||
                 (EnemyTeam.IsKeyboardFocusWithin && dashboard.EnemyFilter != DashboardRosterFilter.All)))
            {
                ShowAll(dashboard, AllyTeam.IsKeyboardFocusWithin);
                e.Handled = true;
            }
        }

        private void Root_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            ClosePlayerDetail();
            UpdateResponsiveLayout();
        }

        private string Find(string resourceKey, string fallback) => TryFindResource(resourceKey) as string ?? fallback;
    }
}
