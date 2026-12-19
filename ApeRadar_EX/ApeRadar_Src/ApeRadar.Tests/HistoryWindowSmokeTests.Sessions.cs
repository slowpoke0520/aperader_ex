using ApeRadar.History;
using ApeRadar.ViewModels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Xunit;

namespace ApeRadar.Tests;

public sealed partial class HistoryWindowSmokeTests
{
    private sealed class SessionBrowserRepository : HistoryPagingTests.ReadRepository
    {
        public int SessionsRead, ComparisonsRead;
        public bool FailSessionList, FailSessionDetails, FailComparison;
        public bool FailDraft, FailSave;
        public BattleReview? LatestDraft;
        public override Task SaveReviewDraftAsync(BattleReview draft, CancellationToken cancellationToken = default)
        {
            if (FailDraft) throw new IOException("Draft write failure");
            LatestDraft = draft;
            return Task.CompletedTask;
        }
        public override Task SaveBattleReviewAsync(BattleReview review, CancellationToken cancellationToken = default)
        {
            if (FailSave) throw new IOException("Review write failure");
            LatestDraft = null;
            return base.SaveBattleReviewAsync(review, cancellationToken);
        }
        public HistoryQuery? ComparisonQuery;
        public TaskCompletionSource FirstComparison { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseEarlier { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public SessionBrowserRepository(string language) : base(26)
        {
            foreach (var battle in Records)
            {
                battle.SessionId = battle.Id > 21 ? 3 : battle.Id == 21 ? 2 : 1;
                battle.ShipName = language == "zh-cn" ? "威尼斯" : "Venezia";
                battle.StartedAt = battle.StartedAt.AddHours(battle.SessionId.Value * 3);
                battle.WinCount = battle.Id % 2;
                battle.Result = battle.WinCount > 0 ? BattleResult.Win : BattleResult.Loss;
                battle.Damage = battle.SessionId == 3 ? 90_000 : 70_000;
                AdvancedMetrics[battle.Id] = new()
                {
                    BattleId = battle.Id, SurvivalAvailability = MetricAvailability.Stable,
                    Survived = battle.Id % 2 == 0, PotentialDamage = 1_234_567,
                    PotentialDamageAvailability = MetricAvailability.Stable
                };
            }
        }

        public override Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public override Task<IReadOnlyList<HistoryFilterOption>> GetServersAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<HistoryFilterOption>>([new() { Value = "ASIA", Display = "ASIA" }]);
        public override Task<IReadOnlyList<HistoryFilterOption>> GetAccountsAsync(string? server, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<HistoryFilterOption>>([new() { Value = "1", Display = "Tester" }]);
        public override Task<IReadOnlyList<HistoryFilterOption>> GetShipsAsync(string? server, string? accountId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<HistoryFilterOption>>([new() { Value = "101", Display = Records[0].ShipName }]);

        public override Task<IReadOnlyList<BattleSession>> GetSessionsAsync(string? server = null, string? accountId = null, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref SessionsRead);
            if (FailSessionList) throw new IOException("Session list unavailable");
            return Task.FromResult<IReadOnlyList<BattleSession>>(Records.GroupBy(x => x.SessionId!.Value)
                .OrderByDescending(x => x.Key).Select(group => new BattleSession
                {
                    Id = group.Key, AccountId = "1", AccountName = "Tester", Server = "ASIA",
                    StartedAt = group.First().StartedAt, EndedAt = group.Last().StartedAt, BattleCount = group.Count()
                }).ToArray());
        }

        // A later import adds another session after the summary card has been rendered.
        public override Task<BattleSession?> GetLatestSessionAsync(string? server = null, string? accountId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<BattleSession?>(new BattleSession { Id = 2, Server = "ASIA", AccountId = "1" });

        public override Task<IReadOnlyList<BattleRecord>> GetSessionBattlesAsync(long sessionId, CancellationToken cancellationToken = default) =>
            FailSessionDetails ? throw new IOException("Session details unavailable") :
                Task.FromResult<IReadOnlyList<BattleRecord>>(Records.Where(x => x.SessionId == sessionId).ToArray());

        public override async Task<IReadOnlyList<BattleRecord>> GetBattlesAsync(HistoryQuery query, CancellationToken cancellationToken = default)
        {
            if (query.MatchingShipIds == null || query.To == null || query.From != null)
                return await base.GetBattlesAsync(query, cancellationToken);
            ComparisonQuery = query;
            if (Interlocked.Increment(ref ComparisonsRead) == 1)
            {
                FirstComparison.TrySetResult();
                await ReleaseEarlier.Task;
            }
            if (FailComparison) throw new IOException("Comparison unavailable");
            return Records.Where(x => x.StartedAt < query.To && query.MatchingShipIds.Contains(x.ShipId)).ToArray();
        }
    }

    private static void ValidateSessionBrowser(string language)
    {
        ValidateSessionShortcut(language);
        SessionBrowserRepository repository = new(language);
        HistoryAnalysisService analysis = new();
        var services = new HistoryServices(repository, analysis, new SessionAnalysisService(analysis),
            new ImprovementInsightService(analysis), () => new HistoryPagingTests.IdleTrackingCoordinator());
        var window = new HistoryWindow(services, initializeOnLoaded: true) { Width = 860, Height = 620 };
        var vm = Assert.IsType<HistoryViewModel>(window.DataContext);
        void Wait(Func<bool> condition)
        {
            WaitForUiCondition(condition, TimeSpan.FromSeconds(6), "Session history", () =>
                $"{vm.StatusText} {vm.ComparisonStatus} sessions {vm.Sessions.Count}, records {vm.SessionBattles.Count}, " +
                $"focus {Keyboard.FocusedElement}, session grid visible {window.SessionBattleGrid.IsVisible}");
            window.UpdateLayout();
        }
        try
        {
            window.Show();
            Wait(() => !vm.IsBusy && window.HistoryFilters.IsEnabled && vm.Rows.Count == 26);
            var from = vm.FromDate;
            Assert.Equal(0, repository.SessionsRead);
            Assert.Equal(0, repository.ComparisonsRead);
            repository.FailSessionDetails = true;
            window.SessionsTab.IsSelected = true;
            Wait(() => window.RetrySessionDetailsButton.IsVisible && vm.SessionDetailMessage.Contains("Session details unavailable"));
            var selected = vm.SelectedSession;
            Assert.False(window.SessionViews.IsVisible);
            SaveWindowSnapshot(window, $"history-{language}-session-retry.png");
            repository.FailSessionDetails = false;
            window.RetrySessionDetailsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => vm.SessionStats != null && vm.SessionBattles.Count == 5 && window.SessionBattleGrid.IsKeyboardFocusWithin);
            Assert.Same(selected, vm.SelectedSession);
            Assert.False(window.RetrySessionDetailsButton.IsVisible);
            Assert.Equal(1, repository.SessionsRead);
            Assert.Equal(0, repository.ComparisonsRead);
            Assert.False(window.HistoryFilters.IsVisible);
            Assert.False(window.ClearHistoryFilters.IsVisible);
            Assert.True(window.SessionMetricCells.IsVisible);
            AssertChildrenDoNotOverlap(window, window.SessionMetricCells);
            window.SessionBattleGrid.SelectedIndex = 1;
            Wait(() => window.SplitSessionButton.IsEnabled);
            Assert.False(vm.IsBattleDetailOpen);
            SaveWindowSnapshot(window, $"history-{language}-sessions.png");

            DataGrid grid = window.SessionBattleGrid;
            grid.Items.SortDescriptions.Add(new System.ComponentModel.SortDescription(
                "Battle.StartedAt", System.ComponentModel.ListSortDirection.Descending));
            var order = grid.Items.Cast<HistoryRowViewModel>().ToArray();
            Assert.Same(vm.SessionBattles[^1], order[0]);
            grid.ScrollIntoView(order[1]);
            Wait(() => grid.ItemContainerGenerator.ContainerFromItem(order[1]) != null);
            var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(order[1]));
            var details = Assert.Single(FindVisualChildren<Button>(row));
            details.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => vm.CanEditBattleReview && window.BackToRecordsButton.IsVisible);
            Assert.Equal(window.FindResource("HistoryBackToSessions"), window.BackToRecordsButton.Content);
            Assert.Same(order[1], vm.SelectedBattle);
            Assert.Equal(string.Format((string)window.FindResource("HistorySessionPosition"), 2, 5), window.BattlePosition.Text);
            Assert.Empty(vm.StatusText);
            repository.FailReviewRead = true;
            window.NextBattleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Same(order[2], vm.SelectedBattle);
            Wait(() => window.ReloadBattleButton.IsVisible && window.ReloadBattleButton.IsKeyboardFocusWithin);
            Assert.False(window.BattleDetailTabs.IsVisible);
            Assert.False(window.SaveReviewButton.IsEnabled);
            Assert.True(window.BackToRecordsButton.IsEnabled && window.PreviousBattleButton.IsEnabled);
            Assert.Empty(vm.BattleDetailAdvancedSummary);
            Assert.Equal("—", vm.DetailSurvival);
            Assert.Contains("Review read failed", vm.BattleDetailError);
            Assert.Empty(window.HistoryStatusText.Text);
            SaveWindowSnapshot(window, $"history-{language}-detail-retry.png");
            repository.FailReviewRead = false;
            window.ReloadBattleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => vm.CanEditBattleReview && window.BackToRecordsButton.IsKeyboardFocusWithin);
            Assert.Same(order[2], vm.SelectedBattle);
            Assert.Equal($"Review {order[2].Battle.Id}", vm.ReviewNote);
            Assert.False(window.ReloadBattleButton.IsVisible);
            var listRow = vm.Rows.Single(x => x.Battle.Id == order[2].Battle.Id);
            window.DetailFavoriteButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => listRow.IsFavorite);
            window.ReviewTab.IsSelected = true;
            Wait(() => window.ReviewTagBox.IsVisible);
            Assert.False(window.AddReviewTagButton.IsEnabled);
            window.ReviewTagBox.Text = "Turn 4";
            Assert.True(window.AddReviewTagButton.IsEnabled);
            PressKey(window.ReviewTagBox, Key.Enter);
            Assert.Empty(window.ReviewTagBox.Text);
            Assert.Single(vm.ReviewTags, tag => tag.Key == "Turn 4" && tag.IsSelected);
            window.ReviewNoteBox.Text = "From the session";
            Assert.Contains(ApplicationCommands.Save.InputGestures.OfType<KeyGesture>(),
                gesture => gesture.Key == Key.S && gesture.Modifiers == ModifierKeys.Control);
            Assert.True(ApplicationCommands.Save.CanExecute(null, window.ReviewNoteBox));
            ApplicationCommands.Save.Execute(null, window.ReviewNoteBox);
            Wait(() => listRow.NoteSymbol.Length > 0 && window.ReviewHint.Text == (string)window.FindResource("HistoryReviewSaved"));
            SaveWindowSnapshot(window, $"history-{language}-review-saved.png");
            window.ReviewNoteBox.Text = "Keep editing";
            Assert.NotEqual(window.FindResource("HistoryReviewSaved"), window.ReviewHint.Text);
            repository.FailSave = true;
            window.SaveReviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => window.ReviewHint.Text.Contains("Review write failure") && window.SaveReviewButton.IsEnabled);
            Assert.Equal("Keep editing", window.ReviewNoteBox.Text);
            Assert.Empty(vm.StatusText);
            repository.FailSave = false;
            window.SaveReviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => window.ReviewHint.Text == (string)window.FindResource("HistoryReviewSaved"));
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window),
                Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent };
            window.BackToRecordsButton.RaiseEvent(escape);
            Assert.True(escape.Handled);
            Wait(() => grid.IsKeyboardFocusWithin);
            Assert.Equal(vm.SessionStats!.Hint, vm.StatusText);
            Assert.False(ApplicationCommands.Save.CanExecute(null, grid));
            Assert.Same(order[2], grid.SelectedItem);
            Assert.Same(order[2], grid.CurrentItem);
            Assert.True(window.SplitSessionButton.IsEnabled);
            PressKey(Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(order[2])), Key.Enter);
            Assert.True(vm.IsBattleDetailOpen);
            Assert.Same(order[2], vm.SelectedBattle);
            window.BackToRecordsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => grid.IsKeyboardFocusWithin);
            Assert.Equal(1, repository.SessionsRead);
            Assert.Equal(0, repository.ComparisonsRead);
            window.SessionComparisonTab.IsSelected = true;
            Wait(() => repository.FirstComparison.Task.IsCompleted);
            window.SessionGrid.SelectedIndex = 1;
            Wait(() => vm.SessionBattles.Count == 1 && vm.ComparisonStatus == (string)window.FindResource("HistoryInsightCollecting"));
            repository.ReleaseEarlier.TrySetResult();
            PumpDispatcher(TimeSpan.FromMilliseconds(50));
            Assert.Empty(vm.Insights);
            Assert.Equal(1, repository.ComparisonsRead);
            Assert.DoesNotContain("100%", vm.SessionStats!.Result);
            SaveWindowSnapshot(window, $"history-{language}-comparison-small.png");

            repository.FailComparison = true;
            window.SessionGrid.SelectedIndex = 0;
            Wait(() => window.RetryComparisonButton.IsVisible && vm.ComparisonStatus.Contains("Comparison unavailable"));
            Assert.Equal(5, vm.SessionBattles.Count);
            var summary = vm.SessionStats;
            SaveWindowSnapshot(window, $"history-{language}-comparison-retry.png");
            repository.FailComparison = false;
            window.RetryComparisonButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => vm.Insights.Count > 0);
            Assert.Same(summary, vm.SessionStats);
            Assert.Equal(vm.SessionStats!.Hint, window.HistoryStatusText.Text);
            Assert.False(window.RetryComparisonButton.IsVisible);
            Wait(() => window.SessionComparisonTab.IsKeyboardFocusWithin);
            Assert.Equal(3, repository.ComparisonsRead);
            Assert.Equal(vm.SelectedSession!.Session.StartedAt, repository.ComparisonQuery!.To);
            Assert.Equal("101", Assert.Single(repository.ComparisonQuery.MatchingShipIds!));
            Assert.Equal("1", repository.ComparisonQuery.AccountId);
            Assert.Equal("ASIA", repository.ComparisonQuery.Server);
            Assert.True(repository.ComparisonQuery.SingleBattlesOnly);
            Assert.Equal("5 / 21", vm.Insights.First().Samples);
            Assert.Contains(vm.Insights, x => x.Current == 0.6.ToString("P1"));
            SaveWindowSnapshot(window, $"history-{language}-comparison.png");
            window.SessionViews.SelectedIndex = 0;
            window.SessionComparisonTab.IsSelected = true;
            Assert.Equal(3, repository.ComparisonsRead);
            window.HistoryTabs.SelectedIndex = 0;
            Wait(() => window.HistoryFilters.IsVisible);
            Assert.Equal(from, vm.FromDate);
            Assert.Equal("1", vm.SelectedAccount?.Value);
            repository.FailSessionList = true;
            window.SessionsTab.IsSelected = true;
            Wait(() => window.SessionEmpty.IsVisible && vm.CanRefreshSessions && vm.SessionsMessage.Contains("Session list unavailable"));
            Assert.Empty(vm.SessionBattles);
            Assert.Empty(vm.Insights);
            Assert.False(window.SplitSessionButton.IsVisible);
            repository.FailSessionList = false;
            window.ReloadSessionsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => window.SessionGrid.IsVisible && vm.SessionBattles.Count == 5 && vm.Insights.Count > 0);
            Assert.Equal(3, repository.SessionsRead);
            Assert.Equal("1", vm.SelectedAccount?.Value);
            Assert.Equal(from, vm.FromDate);

            window.SessionViews.SelectedIndex = 0;
            vm.SelectedBattle = vm.SessionBattles[0];
            window.ReviewTab.IsSelected = true;
            Wait(() => window.ReviewNoteBox.IsVisible && vm.CanSaveReview);
            repository.FailDraft = true;
            window.ReviewNoteBox.Text = "Save before closing";
            window.Close();
            Wait(() => window.DraftCloseWarning.IsVisible && window.RetryDraftCloseButton.IsKeyboardFocusWithin);
            Assert.False(window.HistoryContent.IsEnabled);
            Assert.Contains("Draft write failure", window.DraftCloseReason.Text);
            Assert.False(ApplicationCommands.Save.CanExecute(null, window.ReviewNoteBox));
            SaveWindowSnapshot(window, $"history-{language}-draft-close.png");
            window.KeepEditingButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => window.ReviewNoteBox.IsKeyboardFocusWithin);
            Assert.Equal("Save before closing", window.ReviewNoteBox.Text);
            window.ReviewNoteBox.Text = "Latest edit";
            window.Close();
            Wait(() => window.DraftCloseWarning.IsVisible);
            repository.FailDraft = false;
            window.RetryDraftCloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => !window.IsLoaded && window.CloseCompletion.IsCompletedSuccessfully);
            Assert.Equal("Latest edit", repository.LatestDraft?.Note);
        }
        finally
        {
            repository.ReleaseEarlier.TrySetResult();
            repository.FailDraft = false;
            if (window.DraftCloseWarning.IsVisible) window.RetryDraftCloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else if (window.IsLoaded) window.Close();
            services.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static void ValidateSessionShortcut(string language)
    {
        SessionBrowserRepository repository = new(language);
        HistoryAnalysisService analysis = new();
        var services = new HistoryServices(repository, analysis, new SessionAnalysisService(analysis),
            new ImprovementInsightService(analysis), () => new HistoryPagingTests.IdleTrackingCoordinator());
        MainWindow main = new(services, initializeRuntime: false) { Width = 1280, Height = 720 };
        try
        {
            main.Show();
            Task refresh = main.RefreshSessionSummaryAsync();
            WaitForUiCondition(() => refresh.IsCompleted, TimeSpan.FromSeconds(5), "Main session", () => main.TxtMainSessionBattles.Text);
            Assert.Equal("1", main.TxtMainSessionBattles.Text);
            Assert.True(main.CurrentSessionSummaryCard.Focusable);
            var card = language == "zh-cn" ? main.CurrentSessionSummaryCard : main.DashboardView.SessionCard;
            card.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var history = Assert.Single(main.OwnedWindows.OfType<HistoryWindow>());
            var vm = Assert.IsType<HistoryViewModel>(history.DataContext);
            WaitForUiCondition(() => vm.SessionStats != null, TimeSpan.FromSeconds(5), "Open session", () => vm.StatusText);
            Assert.True(history.SessionsTab.IsSelected);
            Assert.Equal(2, vm.SelectedSession!.Session.Id);
            Assert.Equal("1", vm.SelectedAccount!.Value);
            Assert.Equal("ASIA", vm.SelectedServer!.Value);
            Assert.Single(vm.SessionBattles);
            Assert.Equal(0, repository.AllReads + repository.PageReads + repository.CountReads + repository.ComparisonsRead);
            history.HistoryTabs.SelectedIndex = 0;
            WaitForUiCondition(() => !vm.IsBusy && vm.Rows.Count == 26, TimeSpan.FromSeconds(5), "Switch to records", () => vm.StatusText);
            Assert.Equal(1, repository.PageReads);
            Assert.Equal(1, repository.SessionsRead);
            history.Close();
        }
        finally
        {
            main.Close();
            services.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
