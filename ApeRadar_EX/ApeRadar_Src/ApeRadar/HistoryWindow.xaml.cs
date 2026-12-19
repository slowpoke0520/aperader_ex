using ApeRadar.ViewModels;
using ApeRadar.History;
using ApeRadar.Utils;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Data;
using System.Windows.Threading;
using System.ComponentModel;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ApeRadar
{
    public partial class HistoryWindow : Window
    {
        private readonly History.HistoryServices historyServices;
        private readonly bool ownsHistoryServices;
        private readonly HistoryViewModel viewModel;
        private bool ready;
        private bool filterRefreshInProgress;
        private HistoryFilterOption? recordsShip;
        private bool trendOwnsShip;
        private readonly Dictionary<DataGridColumn,double> flexibleColumns = new();

        public HistoryWindow() : this(new History.HistoryServices(), initializeOnLoaded: true, ownsHistoryServices: true) { }

        internal HistoryWindow(bool initializeOnLoaded) : this(new History.HistoryServices(), initializeOnLoaded, ownsHistoryServices: true) { }

        internal HistoryWindow(History.HistoryServices historyServices, bool initializeOnLoaded) : this(historyServices, initializeOnLoaded, ownsHistoryServices: false) { }

        private HistoryWindow(History.HistoryServices historyServices, bool initializeOnLoaded, bool ownsHistoryServices)
        {
            this.historyServices = historyServices ?? throw new ArgumentNullException(nameof(historyServices));
            this.ownsHistoryServices = ownsHistoryServices;
            InitializeComponent();
            KeyDown += HistoryWindow_KeyDown;
            Loaded += (_, _) =>
            {
                if (SettingsRequested == null)
                {
                    HistoryGamePathButton.Visibility = Visibility.Collapsed;
                    CheckSourceButton.Visibility = Visibility.Collapsed;
                    ReplayPathButton.Visibility = Visibility.Collapsed;
                }
            };
            HistoryChart.Tooltip = new ShipAwareChartTooltip();
            string chartFontFamily = ChartFontUtils.Resolve(HistoryChart.FontFamily);
            HistoryChart.TooltipTextPaint = new SolidColorPaint
            {
                Color = SKColors.Black,
                FontFamily = chartFontFamily
            };
            viewModel = new HistoryViewModel(
                historyServices.Repository,
                historyServices.Analysis,
                historyServices.SessionAnalysis,
                historyServices.Insights,
                historyServices.Coordinator,
                chartFontFamily);
            DataContext = viewModel;
            CommandBindings.Add(new CommandBinding(ApplicationCommands.Save, SaveReview_Click, (_, e) =>
                e.CanExecute = HistoryContent.IsEnabled && ReviewTab.IsSelected && BattleDetailTabs.IsVisible && viewModel.CanSaveReview));
            viewModel.PropertyChanged += BattleSelectionChanged;
            HistoryChart.DataPointerDown += async (_, points) =>
            {
                if (points.FirstOrDefault()?.Context.DataSource is History.HistoryTrendPoint point)
                    await RunSafeAsync(() => viewModel.OpenBattleAsync(point.BattleId));
            };
            if (initializeOnLoaded) Loaded += HistoryWindow_Loaded;
            Closed += (_, _) => CloseCompletion = FinishClosingAsync();
        }

        internal History.HistoryServices HistoryServices => historyServices;
        internal long? InitialBattleId { get; init; }
        internal Action<SettingsDestination>? SettingsRequested { get; init; }
        internal void UseCurrentCoordinator() => viewModel.UseCoordinator(historyServices.Coordinator);
        internal void SetAccountContext(string server,string account) => viewModel.SetAccountContext(server,account);
        internal void SelectSession(BattleSession? session)
        {
            if (session != null)
            {
                SetAccountContext(session.Server, session.AccountId);
                viewModel.InitialSessionId = session.Id;
            }
            SessionsTab.IsSelected = true;
        }

        private void OpenEncounters(object sender, RoutedEventArgs e)
        {
            new EncounterWindow(historyServices, viewModel.SelectedServer?.Value, viewModel.SelectedAccount?.Value)
                { Owner = this }.Show();
        }

        private async void OpenPlayerEncounter(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { DataContext: BattlePlayerRowViewModel { CanOpenEncounter: true } player } ||
                viewModel.SelectedBattle?.Battle is not BattleRecord battle) return;
            await RunSafeAsync(async () =>
            {
                string? id = battle.AccountId;
                if (!HistoryBattleIdentity.KnownAccount(id) && !string.IsNullOrWhiteSpace(battle.AccountName))
                {
                    // Reuse the history filter's owner mapping even for details opened outside the current page.
                    var accounts = await historyServices.Repository.GetAccountsAsync(battle.Server);
                    if (!IsLoaded || viewModel.SelectedBattle?.Battle.Id != battle.Id) return;
                    var matching = accounts.Where(x => x.Display.Equals(battle.AccountName, StringComparison.OrdinalIgnoreCase))
                        .Select(x => x.Value).Distinct().ToArray();
                    id = matching.Length == 1 ? matching[0] : null;
                }
                if (id == null || !PlayerEncounter.ValidPlayer($"{battle.Server}:{id}", id))
                {
                    MessageBox.Show(this, (string)FindResource("EncounterNoId"), (string)FindResource("EncounterTitle"));
                    return;
                }
                new EncounterWindow(historyServices, battle.Server, id, player.PlayerKey) { Owner = this }.Show();
            });
        }

        internal Task CloseCompletion { get; private set; } = Task.CompletedTask;
        private bool discardReviewChanges;

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel || !IsLoaded || discardReviewChanges) return;
            if (!HistoryContent.IsEnabled)
            {
                e.Cancel = true;
                return;
            }
            var writes = viewModel.FlushReviewDraftsAsync();
            if (writes.IsCompletedSuccessfully) return;
            e.Cancel = true;
            HistoryContent.IsEnabled = false;
            CloseCompletion = CloseAfterWritesAsync(writes);
        }

        private async Task CloseAfterWritesAsync(Task writes)
        {
            // Let WPF finish the cancelled close before attempting it again.
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            try { await writes; }
            catch (Exception ex)
            {
                LogUtils.WriteError("Could not save review changes before closing.", ex);
                if (!IsLoaded) return;
                DraftCloseReason.Text = ex.Message;
                DraftCloseWarning.Visibility = Visibility.Visible;
                RetryDraftCloseButton.Focus();
                return;
            }
            if (!IsLoaded) return;
            HistoryContent.IsEnabled = true;
            Close();
        }

        private void KeepEditing_Click(object sender, RoutedEventArgs e)
        {
            DraftCloseWarning.Visibility = Visibility.Collapsed;
            HistoryContent.IsEnabled = true;
            if (ReviewNoteBox.IsVisible) ReviewNoteBox.Focus();
            else if (viewModel.IsBattleDetailOpen) BackToRecordsButton.Focus();
            else DetailGrid.Focus();
        }

        private void RetryDraftClose_Click(object sender, RoutedEventArgs e)
        {
            DraftCloseWarning.Visibility = Visibility.Collapsed;
            HistoryContent.IsEnabled = true;
            Close();
        }

        private void DiscardReview_Click(object sender, RoutedEventArgs e)
        {
            discardReviewChanges = true;
            Close();
        }

        private async Task FinishClosingAsync()
        {
            viewModel.PropertyChanged -= BattleSelectionChanged;
            viewModel.Dispose();
            if (!discardReviewChanges) await RunSafeAsync(viewModel.FlushReviewDraftsAsync);
            if (ownsHistoryServices) await RunSafeAsync(() => historyServices.DisposeAsync().AsTask());
        }

        private async void HistoryWindow_Loaded(object sender, RoutedEventArgs e)
        {
            await InitializeHistoryAsync();
        }

        private async Task InitializeHistoryAsync()
        {
            if (viewModel.IsBusy) return;
            await RefreshOptionsAsync(async () =>
            {
                await viewModel.InitializeAsync(deferRecords: SessionsTab.IsSelected);
                if (!IsLoaded) return;
                ready = true;
                await viewModel.ShowSessionsAsync(SessionsTab.IsSelected, SessionComparisonTab.IsSelected);
                if (InitialBattleId is long id)
                {
                    await viewModel.OpenBattleAsync(id);
                    if (viewModel.SelectedBattle?.Battle.Id != id)
                        MessageBox.Show(this, (string)FindResource("EncounterMissing"), (string)FindResource("EncounterTitle"));
                }
            });
        }

        private async Task RefreshOptionsAsync(Func<Task> refresh)
        {
            if (filterRefreshInProgress) return;
            filterRefreshInProgress = true;
            HistoryFilters.IsEnabled = false;
            try { await RunSafeAsync(refresh); }
            finally
            {
                filterRefreshInProgress = false;
                HistoryFilters.IsEnabled = ready;
            }
        }

        private async void Server_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
            await ChangeAccountScopeAsync(serverChanged: true);

        private async void Account_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
            await ChangeAccountScopeAsync(serverChanged: false);

        private async Task ChangeAccountScopeAsync(bool serverChanged)
        {
            if (!ready || filterRefreshInProgress) return;
            recordsShip = null;
            viewModel.ResetPage();
            await RefreshOptionsAsync(() => viewModel.RefreshDependentFiltersAsync(serverChanged));
        }

        private async void Filter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ready && !filterRefreshInProgress)
            {
                viewModel.ResetPage();
                await RunSafeAsync(() => viewModel.ReloadAsync(debounce: true));
            }
        }

        private async void EmptyRecords_Click(object sender, RoutedEventArgs e)
        {
            if (!ready) { await InitializeHistoryAsync(); return; }
            if (filterRefreshInProgress || viewModel.IsBusy) return;
            if (viewModel.RecordsLoadFailed) await RunSafeAsync(() => viewModel.ReloadAsync());
            else await ChangeFiltersAsync(viewModel.RelaxEmptyFilter);
        }

        private void GamePath_Click(object sender, RoutedEventArgs e) =>
            SettingsRequested?.Invoke(SettingsDestination.GamePath);

        private async Task ChangeFiltersAsync(Action change)
        {
            if (!ready || filterRefreshInProgress) return;
            // Suppress only the synchronous selection events from updating related controls.
            // A later user action can supersede a pending query through ReloadAsync.
            filterRefreshInProgress = true;
            try
            {
                change();
                viewModel.ResetPage();
            }
            finally { filterRefreshInProgress = false; }
            await RunSafeAsync(() => viewModel.ReloadAsync());
        }

        private async void ResetFilters_Click(object sender, RoutedEventArgs e) =>
            await ChangeFiltersAsync(() =>
            {
                viewModel.ApplyDateRange("all");
                viewModel.FavoritesOnly = false;
                recordsShip = null;
                viewModel.ResetShipFilters();
            });

        private async void SwapDates_Click(object sender, RoutedEventArgs e)
        {
            if (viewModel.DateRangeValid) return;
            HistoryFrom.Focus();
            await ChangeFiltersAsync(() => (viewModel.FromDate, viewModel.ToDate) = (viewModel.ToDate, viewModel.FromDate));
        }

        private async void AllDates_Click(object sender, RoutedEventArgs e)
        {
            HistoryDateRange.Focus();
            await ChangeFiltersAsync(() => viewModel.ApplyDateRange("all"));
        }

        private void More_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.ContextMenu is ContextMenu menu)
            {
                menu.PlacementTarget = button;
                menu.IsOpen = true;
            }
        }

        private async void Range_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
            await ChangeFiltersAsync(() => viewModel.ApplyDateRange(viewModel.SelectedDateRange?.Value ?? "week"));

        private async void FavoritesFilter_Click(object sender, RoutedEventArgs e)
        {
            if (!ready || filterRefreshInProgress) return;
            viewModel.ResetPage();
            await RunSafeAsync(() => viewModel.ReloadAsync());
        }

        private void ShowManagement_Click(object sender, RoutedEventArgs e)
        {
            viewModel.IsBattleDetailOpen = false;
            ManagementTab.Visibility = Visibility.Visible;
            HistoryTabs.SelectedItem = ManagementTab;
        }

        private async void HistoryTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ready || !ReferenceEquals(e.Source,HistoryTabs)) return;
            if (HistoryTabs.SelectedIndex == 1 && !trendOwnsShip)
            {
                recordsShip = viewModel.SelectedShip;
                trendOwnsShip = true;
                if (string.IsNullOrWhiteSpace(viewModel.SelectedShip?.Value))
                {
                    string? shipId = viewModel.Rows.FirstOrDefault()?.Battle.ShipId;
                    viewModel.SelectedShip = viewModel.Ships.FirstOrDefault(x => x.Value == shipId) ?? viewModel.Ships.Skip(1).FirstOrDefault();
                }
            }
            else if (HistoryTabs.SelectedIndex != 1 && trendOwnsShip)
            {
                trendOwnsShip = false;
                viewModel.SelectedShip = viewModel.Ships.FirstOrDefault(x => x.Value == recordsShip?.Value) ?? viewModel.Ships.FirstOrDefault();
            }
            await RunSafeAsync(() => viewModel.ShowSessionsAsync(SessionsTab.IsSelected, SessionComparisonTab.IsSelected));
        }

        private async void SessionViews_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ready && SessionsTab.IsSelected && ReferenceEquals(e.Source, SessionViews))
                await RunSafeAsync(() => viewModel.ShowSessionsAsync(true, SessionComparisonTab.IsSelected));
        }

        private void HistoryWindow_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None) return;
            if (DraftCloseWarning.IsVisible)
            {
                KeepEditing_Click(sender, e);
                e.Handled = true;
                return;
            }
            if (!viewModel.IsBattleDetailOpen || !HistoryContent.IsEnabled) return;
            BackToRecords_Click(sender, e);
            e.Handled = true;
        }

        private void BackToRecords_Click(object sender, RoutedEventArgs e)
        {
            viewModel.IsBattleDetailOpen = false;
            if (HistoryTabs.SelectedIndex == 1)
            {
                HistoryChart.Focus();
                return;
            }
            Dispatcher.InvokeAsync(() =>
            {
                DataGrid grid = DetailGrid;
                if (!IsLoaded || !grid.IsVisible || viewModel.IsBattleDetailOpen) return;
                FocusBattleRow(grid, BattleIndex);
            }, DispatcherPriority.Loaded);
        }

        private void FocusBattleRow(DataGrid grid, int index)
        {
            if (index < 0 || index >= grid.Items.Count)
            {
                grid.Focus();
                return;
            }
            object row = grid.Items[index];
            var column = grid == SessionBattleGrid ? SessionTimeColumn : RecordTimeColumn;
            grid.SetCurrentValue(Selector.SelectedItemProperty, row);
            grid.ScrollIntoView(row, column);
            grid.CurrentCell = new DataGridCellInfo(row, column);
            grid.UpdateLayout();
            if (column.GetCellContent(row)?.Parent is DataGridCell cell) cell.Focus();
            else grid.Focus();
        }

        // Items follows WPF sorting and date groups. Rows retains the database order.
        private DataGrid DetailGrid => SessionsTab.IsSelected ? SessionBattleGrid : RecordsGrid;
        private int BattleIndex
        {
            get
            {
                if (viewModel.SelectedBattle is not { } row) return -1;
                var items = DetailGrid.Items;
                // A refresh may have replaced the row while its detail was open.
                for (int i = 0; i < items.Count; i++)
                    if (items[i] is HistoryRowViewModel item && item.Battle.Id == row.Battle.Id) return i;
                return -1;
            }
        }

        private void BattleSelectionChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!viewModel.IsBattleDetailOpen) return;
            if (e.PropertyName == nameof(HistoryViewModel.HasBattleDetailError) && viewModel.HasBattleDetailError)
            {
                Dispatcher.InvokeAsync(() =>
                {
                    if (IsLoaded && viewModel.IsBattleDetailOpen && ReloadBattleButton.IsVisible)
                        ReloadBattleButton.Focus();
                }, DispatcherPriority.Loaded);
                return;
            }
            if (e.PropertyName is not (nameof(HistoryViewModel.SelectedBattle) or nameof(HistoryViewModel.IsBattleDetailOpen))) return;
            int index = BattleIndex;
            int count = DetailGrid.Items.Count;
            PreviousBattleButton.IsEnabled = index > 0;
            NextBattleButton.IsEnabled = index >= 0 && index + 1 < count;
            string position = SessionsTab.IsSelected ? "HistorySessionPosition" : "HistoryBattlePosition";
            BattlePosition.Text = index < 0 ? "" : string.Format((string)FindResource(position), index + 1, count);
            if (e.PropertyName == nameof(HistoryViewModel.IsBattleDetailOpen))
                Dispatcher.InvokeAsync(() =>
                {
                    if (IsLoaded && BattleDetailBody.IsVisible && !BattleDetailBody.IsKeyboardFocusWithin)
                        BackToRecordsButton.Focus();
                }, DispatcherPriority.Loaded);
        }

        private void PreviousBattle_Click(object sender, RoutedEventArgs e) => NavigateBattle(-1);
        private void NextBattle_Click(object sender, RoutedEventArgs e) => NavigateBattle(1);
        private void NavigateBattle(int step)
        {
            int index = BattleIndex;
            if (index >= 0 && index + step >= 0 && index + step < DetailGrid.Items.Count)
                viewModel.SelectedBattle = (HistoryRowViewModel)DetailGrid.Items[index + step];
        }
        private void SessionDetail_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { DataContext: HistoryRowViewModel row }) viewModel.SelectedBattle = row;
        }
        private async void DetailFavorite_Click(object sender, RoutedEventArgs e) => await RunSafeAsync(() => viewModel.ToggleFavoriteAsync());
        private async void RowFavorite_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is Button { DataContext: HistoryRowViewModel row })
                await RunSafeAsync(() => viewModel.ToggleFavoriteAsync(row));
        }
        private void ReviewTag_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            if (!e.IsRepeat && viewModel.CanAddReviewTag) viewModel.AddCustomReviewTag();
        }

        private void AddReviewTag_Click(object sender, RoutedEventArgs e)
        {
            viewModel.AddCustomReviewTag();
            ReviewTagBox.Focus();
        }

        private void HistoryTable_Loaded(object sender,RoutedEventArgs e) => FitHistoryColumns((DataGrid)sender);
        private void HistoryTable_SizeChanged(object sender,SizeChangedEventArgs e) => FitHistoryColumns((DataGrid)sender);

        private void FitHistoryColumns(DataGrid grid)
        {
            foreach (DataGridColumn column in grid.Columns.Where(c=>c.Width.IsStar))
                flexibleColumns.TryAdd(column,column.Width.Value);
            DataGridColumn[] flexible=grid.Columns.Where(flexibleColumns.ContainsKey).ToArray();
            if (flexible.Length==0 || grid.ActualWidth<=0) return;
            double fixedWidth=grid.Columns.Where(c=>!flexibleColumns.ContainsKey(c)).Sum(c=>Math.Max(c.MinWidth,c.Width.Value));
            double remaining=Math.Max(0,grid.ActualWidth-SystemParameters.VerticalScrollBarWidth-8-fixedWidth);
            List<DataGridColumn> pending=flexible.ToList();
            while (pending.Count>0)
            {
                double weight=pending.Sum(c=>flexibleColumns[c]);
                DataGridColumn[] constrained=pending.Where(c=>remaining*flexibleColumns[c]/weight<c.MinWidth).ToArray();
                if (constrained.Length==0)
                {
                    foreach (DataGridColumn column in pending)
                        column.Width=new DataGridLength(remaining*flexibleColumns[column]/weight);
                    break;
                }
                foreach (DataGridColumn column in constrained)
                {
                    column.Width=new DataGridLength(column.MinWidth);
                    remaining=Math.Max(0,remaining-column.MinWidth); pending.Remove(column);
                }
            }
        }

        private void RecordsGrid_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is ButtonBase) return;
            if (sender is not DataGrid grid || (grid.CurrentItem ?? grid.SelectedItem) is not HistoryRowViewModel row) return;
            e.Handled = true;
            if (!e.IsRepeat) viewModel.SelectedBattle = row;
        }

        private void RecordsGrid_MouseDown(object sender, MouseButtonEventArgs e)
        {
            DependencyObject? item = e.OriginalSource as DependencyObject;
            while (item != null && item is not DataGridRow)
            {
                if (item is Button) return;
                item = item is Visual ? VisualTreeHelper.GetParent(item) : null;
            }
            if (item is DataGridRow { Item: HistoryRowViewModel row })
            {
                viewModel.SelectedBattle = row;
                e.Handled = true;
            }
        }

        private async void RetrySessionData_Click(object sender, RoutedEventArgs e)
        {
            var selected = viewModel.SelectedSession;
            bool compare = SessionComparisonTab.IsSelected;
            await RunSafeAsync(viewModel.RetrySessionDataAsync);
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            if (!IsLoaded || !SessionsTab.IsSelected || !ReferenceEquals(selected, viewModel.SelectedSession) ||
                viewModel.IsBattleDetailOpen || compare != SessionComparisonTab.IsSelected) return;
            if (RetrySessionDetailsButton.IsVisible) RetrySessionDetailsButton.Focus();
            else if (RetryComparisonButton.IsVisible) RetryComparisonButton.Focus();
            else if (compare) SessionComparisonTab.Focus();
            else if (SessionBattleGrid.IsVisible) FocusBattleRow(SessionBattleGrid, 0);
        }

        private async void ReloadBattle_Click(object sender, RoutedEventArgs e)
        {
            var selected = viewModel.SelectedBattle;
            await RunSafeAsync(viewModel.RetryBattleDetailAsync);
            if (IsLoaded && viewModel.IsBattleDetailOpen && ReferenceEquals(selected, viewModel.SelectedBattle))
                (viewModel.HasBattleDetailError ? ReloadBattleButton : BackToRecordsButton).Focus();
        }

        private async void PreviousPage_Click(object sender, RoutedEventArgs e) => await RunSafeAsync(viewModel.PreviousPageAsync);
        private async void NextPage_Click(object sender, RoutedEventArgs e) => await RunSafeAsync(viewModel.NextPageAsync);

        private async void Refresh_Click(object sender, RoutedEventArgs e)
        {
            if (!ready) { await InitializeHistoryAsync(); return; }
            if (filterRefreshInProgress || viewModel.IsBusy) return;
            if (SessionsTab.IsSelected && !viewModel.IsBattleDetailOpen)
            {
                if (viewModel.CanRefreshSessions) await RunSafeAsync(viewModel.LoadSessionsAsync);
                return;
            }
            await RefreshOptionsAsync(viewModel.RefreshAllAsync);
        }
        private async void RetryReplay_Click(object sender, RoutedEventArgs e) => await RunSafeAsync(viewModel.RetryFailedReplaysAsync);
        private void PauseImport_Click(object sender, RoutedEventArgs e) => viewModel.PauseReplayImport();
        private async void RetryApi_Click(object sender, RoutedEventArgs e) => await RunSafeAsync(viewModel.RetryPendingAsync);
        private async void CheckBattle_Click(object sender, RoutedEventArgs e) => await RunSafeAsync(viewModel.RetrySelectedBattleAsync);
        private void CheckSource_Click(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke(SettingsDestination.DataSource);
        private async void OpenData_Click(object sender, RoutedEventArgs e) => await RunSafeAsync(() => { viewModel.OpenDataDirectory(); return System.Threading.Tasks.Task.CompletedTask; });
        private async void SaveReview_Click(object sender, RoutedEventArgs e) => await RunSafeAsync(viewModel.SaveReviewAsync);

        private void SessionSelection_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (MergeSessionsButton == null || SplitSessionButton == null) return;
            var sessions = SessionGrid.SelectedItems.Cast<SessionRowViewModel>().ToArray();
            MergeSessionsButton.IsEnabled = CanMerge(sessions);
            SplitSessionButton.IsEnabled = sessions.Length == 1 &&
                SessionBattleGrid.SelectedItem is HistoryRowViewModel battle && CanSplit(sessions[0], battle);
        }

        internal static bool CanMerge(SessionRowViewModel[] rows) =>
            rows.Length >= 2 && rows.All(row => row.Session.Server == rows[0].Session.Server && row.Session.AccountId == rows[0].Session.AccountId);

        internal static bool CanSplit(SessionRowViewModel session, HistoryRowViewModel battle) =>
            battle.Battle.SessionId == session.Session.Id && battle.Battle.StartedAt > session.Session.StartedAt;

        private async void MergeSessions_Click(object sender, RoutedEventArgs e)
        {
            SessionRowViewModel[] selected = SessionGrid.SelectedItems.Cast<SessionRowViewModel>().ToArray();
            if (!CanMerge(selected))
            {
                MessageBox.Show(FindResource("HistorySelectTwoSessions") as string, FindResource("HistoryMergeSessions") as string,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (MessageBox.Show(FindResource("HistoryMergeConfirmation") as string, FindResource("HistoryMergeSessions") as string,
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                await RunSafeAsync(() => viewModel.MergeSessionsAsync(selected));
        }

        private async void SplitSession_Click(object sender, RoutedEventArgs e)
        {
            if (viewModel.SelectedSession == null || viewModel.SelectedSessionBattle == null ||
                !CanSplit(viewModel.SelectedSession, viewModel.SelectedSessionBattle))
            {
                MessageBox.Show(FindResource("HistorySelectSplitBattle") as string, FindResource("HistorySplitBeforeBattle") as string,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (MessageBox.Show(FindResource("HistorySplitConfirmation") as string, FindResource("HistorySplitBeforeBattle") as string,
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                await RunSafeAsync(viewModel.SplitSelectedSessionAsync);
        }

        private async void Clear_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(FindResource("HistoryClearConfirmation") as string, FindResource("HistoryClear") as string,
                MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                await RunSafeAsync(viewModel.ClearAsync);
        }

        private async System.Threading.Tasks.Task RunSafeAsync(Func<System.Threading.Tasks.Task> action)
        {
            try { await action(); }
            catch (Exception ex)
            {
                LogUtils.WriteError("Battle history window operation failed.", ex);
                viewModel.ReportError(ex);
            }
        }
    }
}
