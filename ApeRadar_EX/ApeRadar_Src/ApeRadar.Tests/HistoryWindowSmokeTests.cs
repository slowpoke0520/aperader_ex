using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Globalization;
using ApeRadar.Controls;
using ApeRadar.History;
using ApeRadar.Models;
using ApeRadar.Services;
using ApeRadar.Utils;
using ApeRadar.ViewModels;
using Xunit;

namespace ApeRadar.Tests;

public sealed partial class HistoryWindowSmokeTests
{
    [Fact, Trait("Category", "Extended")]
    public void HistoryWindow_ConstructsWithApplicationResources()
    {
        string scope = Environment.GetEnvironmentVariable("APERADAR_UI_SCOPE")?.Trim().ToLowerInvariant()
            ?? (Environment.GetEnvironmentVariable("APERADAR_HISTORY_LAYOUT_ONLY") == "1" ? "history" : "all");
        Exception? error = null;
        string progress = "starting";
        Thread thread = new(() =>
        {
            SynchronizationContext? previousContext = SynchronizationContext.Current;
            Application? app = null;
            try
            {
                // The test drives this STA dispatcher with nested frames rather than Application.Run.
                // Keep async chart continuations on the owning UI thread even between those frames.
                SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(
                    System.Windows.Threading.Dispatcher.CurrentDispatcher));
                app = new() { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                HistoryServices historyServices = new();
                try
                {
                    foreach (string language in new[] { "en-us", "zh-cn" })
                    {
                        progress = $"{language}: resources";
                        app.Resources.MergedDictionaries.Clear();
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary
                        {
                            Source = new Uri($"/ApeRadar;component/Resources/Localization/{language}.xaml", UriKind.Relative)
                        });
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary
                        {
                            Source = new Uri("/ApeRadar;component/Resources/Styles/ModernLight.xaml", UriKind.Relative)
                        });
                        // A single WPF Application owns all windows in this test process.
                        bool matched = false;
                        void Check(string area, Action run)
                        {
                            if (scope != "all" && scope != area) return;
                            matched = true;
                            progress = $"{language}: {area}";
                            run();
                        }

                        Check("roster", () => ValidateRosterRecovery(language, historyServices));
                        Check("encounters", () =>
                        {
                            ValidateEncounterWindow(language);
                            if (Environment.GetEnvironmentVariable("APERADAR_ENCOUNTER_PREVIEW_DB") is { Length: > 0 } db)
                                ValidateEncounterWindow(language, db);
                        });
                        Check("details", () =>
                        {
                            ValidateShipTypePresentation(language);
                            PlayerDetailCardLayoutAssertions.Verify(language);
                        });
                        Check("history", () => ValidateHistoryWindowLayout(language));
                        if (scope == "all") ValidateRealHistoryCopyIfRequested(language);
                        Check("notes", () => NoteTagsLayoutAssertions.Verify(language, historyServices));
                        Check("legacy", () => ValidateMainWindowLayout(language, historyServices));
                        Check("dashboard", () => ValidateDashboardWindowLayout(language, historyServices));
                        Check("settings", () => ValidateConfigWindowLayout(language));
                        Check("notes", () => ValidateNoteEditor(language));
                        if (!matched) throw new ArgumentException($"Unknown APERADAR_UI_SCOPE '{scope}'.");
                    }
                }
                finally { historyServices.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            }
            catch (Exception ex) { error = ex; }
            finally
            {
                try
                {
                    app?.Shutdown();
                    // Shutdown is queued on the dispatcher; finish it before this STA exits.
                    // Otherwise Application.Current retains the last language resources.
                    if (app != null && !app.Dispatcher.HasShutdownStarted)
                        app.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                }
                catch (Exception ex) { error ??= ex; }
                finally { SynchronizationContext.SetSynchronizationContext(previousContext); }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(3)), $"The UI smoke test did not complete in time; last stage: {progress}.");
        Assert.Null(error);
        Assert.Null(Application.Current);
    }

    private static void ValidateHistoryWindowLayout(string language)
    {
        ValidateHistoryRecovery(language);
        ValidateResultChecks(language);
        ValidateSessionBrowser(language);
        bool previousShipTypeIconSetting = ApeRadar.Properties.Settings.Default.ShowShipTypeIcon;
        ApeRadar.Properties.Settings.Default.ShowShipTypeIcon = true;
        HistoryAnalysisService historyAnalysis = new();
        HistoryPagingTests.ReadRepository historyRepository = new();
        historyRepository.AdvancedMetrics.Add(3, new BattleAdvancedMetrics
        {
            BattleId = 3, SpottingDamage = 1_234_567, SpottingDamageAvailability = MetricAvailability.Stable,
            DamageTakenAvailability = MetricAvailability.Unavailable, ParserSchemaVersion = "4"
        });
        HistoryServices historyWindowServices = new(historyRepository, historyAnalysis,
            new SessionAnalysisService(historyAnalysis), new ImprovementInsightService(historyAnalysis),
            () => new HistoryPagingTests.IdleTrackingCoordinator());
        HistoryWindow? window = null;
        try
        {
            window = new(historyWindowServices, initializeOnLoaded: false);
            Assert.Same(historyWindowServices, window.HistoryServices);
            Assert.Equal(0, window.HistoryTabs.SelectedIndex);
            HistoryViewModel viewModel = Assert.IsType<HistoryViewModel>(window.DataContext);
            Assert.Equal(language == "zh-cn" ? "侦察伤害" : "Spotting damage",
                viewModel.MetricOptions.Single(x => x.Value == "SpottingDamage").Display);
            // Actual table rows cover complete, partial, metadata-only and failed imports.
            BattleRecord[] examples = Enumerable.Range(1, 12).Select(HistoryPagingTests.Record).ToArray();
            examples[0].Completeness = BattleCompleteness.Partial;
            examples[0].Source = BattleMetricSource.ApiMerged;
            examples[0].StatusMessage = "API merged results; partial metrics";
            examples[1].Completeness = BattleCompleteness.Pending;
            examples[1].Source = BattleMetricSource.MetadataOnly;
            examples[1].Damage = null;
            examples[1].Frags = null;
            examples[1].WinCount = null;
            foreach (BattleRecord example in examples)
                viewModel.Rows.Add(new HistoryRowViewModel(example, null));
            var overview = new SessionOverview(new HistorySummary { RecordedBattles = 1, Winrate = 1, ResultSampleCount = 1 });
            Assert.Equal(HistorySampleTier.VerySmall, HistoryViewModel.ClassifySample(1));
            Assert.Equal(window.FindResource("HistorySessionObservedResults"), overview.ResultLabel);
            Assert.DoesNotContain("100", overview.Result, StringComparison.OrdinalIgnoreCase);
            var pending = new SessionOverview(new HistorySummary { RecordedBattles = 8, Winrate = 1, ResultSampleCount = 1 });
            Assert.Equal(string.Format((string)window.FindResource("HistoryKnownResults"), 1, 8), pending.Sample);
            Assert.Equal(window.FindResource("HistorySessionObservedResults"), pending.ResultLabel);
            Assert.Equal(string.Format((string)window.FindResource("HistorySessionSmallResultFormat"), 1, 0, 7), pending.Result);
            window.Show();
            Assert.IsType<TabItem>(window.FindName("ManagementTab")).Visibility = Visibility.Visible;
            foreach ((double width, double height) in new[] { (860d, 620d), (1000d, 700d), (1180d, 760d) })
            {
                window.Width = width;
                window.Height = height;
                for (int tab = 0; tab < window.HistoryTabs.Items.Count; tab++)
                {
                    window.HistoryTabs.SelectedIndex = tab;
                    window.UpdateLayout();
                    window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    AssertChildrenDoNotOverlap(window, Assert.IsAssignableFrom<Panel>(window.FindName("HistoryFilters")));
                    AssertChildrenDoNotOverlap(window, Assert.IsAssignableFrom<Panel>(window.FindName("HistoryFooterButtons")));
                    AssertChildrenDoNotOverlap(window, Assert.IsAssignableFrom<Panel>(window.FindName("TrendSummaryCards")));
                    Assert.Equal(!window.SessionsTab.IsSelected, window.HistoryFilters.IsVisible);
                    Assert.Equal(!window.SessionsTab.IsSelected, window.ClearHistoryFilters.IsVisible);
                    Assert.Equal(!window.SessionsTab.IsSelected, window.TrendSummaryCards.IsVisible);
                    if (window.HistoryChart.IsVisible)
                        Assert.IsType<ShipAwareChartTooltip>(window.HistoryChart.Tooltip);
                    foreach (ComboBox combo in FindVisualChildren<ComboBox>(window).Where(c => c.IsVisible && c.SelectedItem != null))
                        AssertSelectorText(combo);
                    SaveSnapshotIfRequested(window, language, width, height, tab);
                    if (tab == 0) ValidateRecordDetails(window, viewModel, language);
                }
            }
        }
        finally
        {
            window?.Close();
            historyWindowServices.DisposeAsync().AsTask().GetAwaiter().GetResult();
            ApeRadar.Properties.Settings.Default.ShowShipTypeIcon = previousShipTypeIconSetting;
        }
    }

    private sealed class RecoveringRepository() : HistoryPagingTests.ReadRepository(0)
    {
        internal int Initializations;
        internal bool FailQuery;
        internal TaskCompletionSource<int>? HoldNextCount;
        internal HistoryQuery? LastQuery;
        public override Task InitializeAsync(CancellationToken cancellationToken = default) =>
            ++Initializations == 1 ? Task.FromException(new IOException("History temporarily unavailable")) : Task.CompletedTask;
        public override Task<IReadOnlyList<HistoryFilterOption>> GetServersAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<HistoryFilterOption>>([new() { Value = "ASIA", Display = "ASIA" }]);
        public override Task<IReadOnlyList<HistoryFilterOption>> GetAccountsAsync(string? server, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<HistoryFilterOption>>([new() { Value = "1", Display = "Tester" }]);
        public override Task<IReadOnlyList<HistoryFilterOption>> GetShipsAsync(string? server, string? accountId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<HistoryFilterOption>>([new() { Value = "101", Display = "Sample ship", ShipType = "Cruiser" }]);
        public override Task<IReadOnlyList<BattleSession>> GetSessionsAsync(string? server = null, string? accountId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BattleSession>>([]);
        public override Task<int> CountBattlesAsync(HistoryQuery query, CancellationToken cancellationToken = default)
        {
            LastQuery = query;
            if (Interlocked.Exchange(ref HoldNextCount, null) is { } hold) return hold.Task;
            return FailQuery ? Task.FromException<int>(new IOException("Database busy")) : base.CountBattlesAsync(query, cancellationToken);
        }
    }

    private static void ValidateHistoryRecovery(string language)
    {
        RecoveringRepository repository = new();
        HistoryAnalysisService analysis = new();
        HistoryServices services = new(repository, analysis, new SessionAnalysisService(analysis),
            new ImprovementInsightService(analysis), () => new HistoryPagingTests.IdleTrackingCoordinator());
        SettingsDestination? requested = null;
        HistoryWindow window = new(services, initializeOnLoaded: true)
            { Width = 860, Height = 620, SettingsRequested = destination => requested = destination };
        window.SetAccountContext("ASIA", "1");
        var vm = Assert.IsType<HistoryViewModel>(window.DataContext);
        void Wait(Func<bool> condition)
        {
            WaitForUiCondition(condition, TimeSpan.FromSeconds(5), "History recovery", () => vm.StatusText);
            window.UpdateLayout();
        }
        try
        {
            window.Show();
            Wait(() => vm.RecordsLoadFailed && !vm.IsBusy);
            Assert.False(window.ClearHistoryFilters.IsEnabled);
            Assert.Equal(language == "zh-cn" ? "重新加载" : "Retry", window.EmptyRecordsButton.Content);
            Assert.False(window.HistoryGamePathButton.IsVisible);
            Assert.Contains("temporarily unavailable", vm.StatusText);
            SaveWindowSnapshot(window, $"history-{language}-retry.png");
            window.EmptyRecordsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => !vm.RecordsLoadFailed && !vm.IsBusy && window.HistoryGamePathButton.IsVisible);
            Assert.Equal(2, repository.Initializations);
            Assert.Equal("1", vm.SelectedAccount?.Value);
            window.HistoryGamePathButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(SettingsDestination.GamePath, requested);
            AssertChildrenDoNotOverlap(window, Assert.IsType<StackPanel>(window.HistoryGamePathButton.Parent));
            SaveWindowSnapshot(window, $"history-{language}-no-records.png");

            vm.FavoritesOnly = true;
            var from = vm.FromDate;
            repository.FailQuery = true;
            Task reload = vm.ReloadAsync();
            Wait(() => reload.IsCompleted);
            Assert.True(vm.RecordsLoadFailed);
            Assert.Contains("Database busy", vm.StatusText);
            repository.FailQuery = false;
            window.EmptyRecordsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => !vm.RecordsLoadFailed && !vm.IsBusy);
            Assert.True(vm.FavoritesOnly);
            Assert.Equal(from, vm.FromDate);
            Assert.Equal("1", vm.SelectedAccount?.Value);
            Assert.False(window.HistoryGamePathButton.IsVisible);
            window.EmptyRecordsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => !vm.FavoritesOnly && !vm.IsBusy);
            Assert.True(window.HistoryGamePathButton.IsVisible);
            Assert.True(window.ClearHistoryFilters.IsEnabled);
            window.HistoryDateRange.SelectedItem = vm.DateRanges.Single(x => x.Value == "custom");
            Wait(() => window.HistoryFrom.IsVisible && !vm.IsBusy);
            var first = new DateTime(2026, 2, 3);
            var last = new DateTime(2026, 3, 4);
            window.HistoryTo.SelectedDate = first;
            window.HistoryFrom.SelectedDate = last;
            Wait(() => window.InvalidDates.IsVisible && !vm.IsBusy);
            Assert.False(window.HistoryTabs.IsVisible);
            Assert.False(window.TrendSummaryCards.IsVisible);
            Assert.Equal(last, vm.FromDate);
            Assert.Equal(first, vm.ToDate);
            SaveWindowSnapshot(window, $"history-{language}-date-order.png");
            window.SwapHistoryDates.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => window.HistoryTabs.IsVisible && !vm.IsBusy);
            Assert.Equal(first, vm.FromDate);
            Assert.Equal(last, vm.ToDate);
            Assert.Equal("custom", vm.SelectedDateRange?.Value);
            vm.FavoritesOnly = true;
            vm.SelectedShip = vm.Ships.Single(s => s.Value == "101");
            window.HistoryFrom.SelectedDate = last.AddDays(1);
            Wait(() => window.InvalidDates.IsVisible && !vm.IsBusy);
            window.AllHistoryDates.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => window.HistoryTabs.IsVisible && !vm.IsBusy && vm.SelectedDateRange?.Value == "all");
            Assert.True(vm.FavoritesOnly);
            Assert.Equal("101", vm.SelectedShip?.Value);
            window.ClearHistoryFilters.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => !vm.IsBusy && vm.SelectedDateRange?.Value == "all");
            Assert.Null(vm.FromDate);
            Assert.Null(vm.ToDate);
            Assert.False(vm.FavoritesOnly);
            Assert.True(string.IsNullOrWhiteSpace(vm.SelectedShip?.Value));
            Assert.Equal("ASIA", vm.SelectedServer?.Value);
            Assert.Equal("1", vm.SelectedAccount?.Value);
            Assert.False(window.HistoryFrom.IsVisible);
            AssertChildrenDoNotOverlap(window, window.HistoryFooterButtons);
            var delayed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            repository.HoldNextCount = delayed;
            try
            {
                window.HistoryDateRange.SelectedItem = vm.DateRanges.Single(x => x.Value == "month");
                Wait(() => Volatile.Read(ref repository.HoldNextCount) == null);
                Assert.NotNull(repository.LastQuery?.From);
                window.HistoryDateRange.SelectedItem = vm.DateRanges.Single(x => x.Value == "all");
                Wait(() => !vm.IsBusy && repository.LastQuery?.From == null);
                Assert.Null(repository.LastQuery?.To);
            }
            finally { delayed.TrySetResult(999); }
            PumpDispatcher(TimeSpan.FromMilliseconds(50));
            Assert.Equal(1, vm.TotalPages);
            Assert.False(vm.RecordsLoadFailed);
        }
        finally
        {
            window.Close();
            services.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    [Fact]
    public void HistoryCenter_RealDataPreview_WhenRequested()
    {
        if (Environment.GetEnvironmentVariable("APERADAR_HISTORY_PREVIEW_ONLY")!="1") return;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("APERADAR_HISTORY_PREVIEW_DB"))) return;
        Exception? error=null;
        Thread thread=new(()=>
        {
            Application? app=null;
            try
            {
                SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(
                    System.Windows.Threading.Dispatcher.CurrentDispatcher));
                app=new() { ShutdownMode=ShutdownMode.OnExplicitShutdown };
                foreach (string language in new[] { "zh-cn","en-us" })
                {
                    app.Resources.MergedDictionaries.Clear();
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri($"/ApeRadar;component/Resources/Localization/{language}.xaml",UriKind.Relative) });
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri("/ApeRadar;component/Resources/Styles/ModernLight.xaml",UriKind.Relative) });
                    ValidateRealHistoryCopyIfRequested(language);
                }
            }
            catch (Exception ex) { error=ex; }
            finally
            {
                app?.Shutdown();
                if (app!=null && !app.Dispatcher.HasShutdownStarted)
                    app.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ContextIdle);
            }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)));
        Assert.Null(error);
    }

    [Fact]
    public void SmallSamplePolicy_DoesNotPresentSparseDataAsATrend()
    {
        Assert.Equal(HistorySampleTier.None, HistoryViewModel.ClassifySample(0));
        Assert.Equal(HistorySampleTier.VerySmall, HistoryViewModel.ClassifySample(1));
        Assert.Equal(HistorySampleTier.VerySmall, HistoryViewModel.ClassifySample(4));
        Assert.Equal(HistorySampleTier.Short, HistoryViewModel.ClassifySample(5));
        Assert.Equal(HistorySampleTier.Established, HistoryViewModel.ClassifySample(20));
        Assert.False(HistoryViewModel.ShouldRenderTrend(2));
        Assert.True(HistoryViewModel.ShouldRenderTrend(3));
    }

    private static void ValidateRealHistoryCopyIfRequested(string language)
    {
        string? sourcePath=Environment.GetEnvironmentVariable("APERADAR_HISTORY_PREVIEW_DB");
        string? output=Environment.GetEnvironmentVariable("APERADAR_UI_SNAPSHOT_DIR");
        if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        string copy=Path.Combine(output,$"history-real-{language}.db");
        using (Microsoft.Data.Sqlite.SqliteConnection source=new($"Data Source={sourcePath};Mode=ReadOnly;Pooling=False"))
        using (Microsoft.Data.Sqlite.SqliteConnection destination=new($"Data Source={copy};Pooling=False"))
        {
            source.Open(); destination.Open(); source.BackupDatabase(destination);
        }
        PRUtils.LoadExpectedValues(Path.Combine(AppContext.BaseDirectory,"Resources","Json","expected_values.json"));
        SqliteHistoryRepository repository=new(copy);
        HistoryAnalysisService analysis=new();
        HistoryServices services=new(repository,analysis,new SessionAnalysisService(analysis),new ImprovementInsightService(analysis),
            ()=>new HistoryPagingTests.IdleTrackingCoordinator());
        HistoryWindow window=new(services,initializeOnLoaded:false) { Width=1180,Height=800 };
        HistoryViewModel vm=(HistoryViewModel)window.DataContext;
        void Finish(Task task)
        {
            WaitForUiCondition(()=>task.IsCompleted,TimeSpan.FromSeconds(20),"History preview load",()=>vm.StatusText);
            task.GetAwaiter().GetResult();
        }
        try
        {
            window.Show(); window.UpdateLayout();
            Finish(vm.InitializeAsync());
            window.UpdateLayout(); PumpDispatcher(TimeSpan.FromMilliseconds(100));
            SaveWindowSnapshot(window,$"history-real-{language}-records.png");
            foreach (DataGridColumn column in window.RecordsGrid.Columns.Where(c=>c.Width.IsAbsolute))
                Assert.True(column.ActualWidth>=column.Width.Value-1,$"Column {column.Header} shrank to {column.ActualWidth} instead of {column.Width.Value}.");
            Assert.All(vm.Rows,row=>Assert.Equal(1,row.Battle.BattleCount));
            Assert.True(repository.CountBattlesAsync(new HistoryQuery()).GetAwaiter().GetResult()<=108);
            IReadOnlyList<BattleRecord> records=repository.GetBattlesAsync(new HistoryQuery
            {
                Server=vm.SelectedServer?.Value,AccountId=vm.SelectedAccount?.Value,SingleBattlesOnly=true,
                From=vm.FromDate.HasValue?new DateTimeOffset(vm.FromDate.Value):null,
                To=vm.ToDate.HasValue?new DateTimeOffset(vm.ToDate.Value.AddDays(1)):null
            }).GetAwaiter().GetResult();
            HistorySummary summary=analysis.CalculateSummary(records);
            Assert.Equal(summary.RecordedBattles.ToString(),vm.RecordedBattlesText);
            var report=new { count=summary.RecordedBattles,summary.ResultSampleCount,summary.DamageSampleCount,summary.PrSampleCount,
                summary.Winrate,summary.AverageDamage,summary.AveragePr,intervals=vm.ApiIntervals.Count,from=vm.FromDate,to=vm.ToDate,
                server=vm.SelectedServer?.Value,account=vm.SelectedAccount?.Value,
                columnWidths=window.RecordsGrid.Columns.Select(c=>new { c.Header,c.ActualWidth }).ToArray() };
            File.WriteAllText(Path.Combine(output,$"history-real-{language}-summary.json"),System.Text.Json.JsonSerializer.Serialize(report));
            HistoryRowViewModel? row=vm.Rows.FirstOrDefault(x=>!string.IsNullOrWhiteSpace(x.Battle.ReplayHash));
            if (row!=null)
            {
                vm.SelectedBattle=row; Finish(vm.BattleDetailLoadTask);
                Button sourceInfo=Assert.IsType<Button>(window.FindName("SourceInfoButton"));
                sourceInfo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                Assert.True(sourceInfo.ContextMenu.IsOpen);
                sourceInfo.ContextMenu.IsOpen=false;
                for (int section=0;section<3;section++)
                {
                    window.BattleDetailTabs.SelectedIndex=section; window.UpdateLayout();
                    SaveWindowSnapshot(window,$"history-real-{language}-detail-{section}.png");
                }
                vm.IsBattleDetailOpen=false;
            }
            window.Width=860; window.Height=620; window.UpdateLayout();
            SaveWindowSnapshot(window,$"history-real-{language}-minimum.png");
        }
        finally { window.Close(); Finish(vm.FlushReviewDraftsAsync()); services.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    private static void AssertChildrenDoNotOverlap(Window window, Panel panel)
    {
        FrameworkElement[] children = panel.Children.OfType<FrameworkElement>().Where(x => x.IsVisible).ToArray();
        for (int i = 0; i < children.Length; i++)
        {
            Rect first = children[i].TransformToAncestor(window).TransformBounds(new Rect(children[i].RenderSize));
            for (int j = i + 1; j < children.Length; j++)
            {
                Rect second = children[j].TransformToAncestor(window).TransformBounds(new Rect(children[j].RenderSize));
                Rect overlap = Rect.Intersect(first, second);
                Assert.False(overlap.Width > 0.5 && overlap.Height > 0.5,
                    $"{children[i].GetType().Name} overlaps {children[j].GetType().Name} at {window.Width}x{window.Height}.");
            }
        }
    }

    private static void ValidateRecordDetails(HistoryWindow window, HistoryViewModel vm, string language)
    {
        DataGrid records = Assert.IsType<DataGrid>(window.FindName("RecordsGrid"));
        Grid body = Assert.IsType<Grid>(window.FindName("BattleDetailBody"));
        Assert.False(body.IsVisible);
        double collapsedListHeight = records.ActualHeight;
        vm.SelectedBattle = vm.Rows[2];
        Assert.True(vm.BattleDetailLoadTask.IsCompletedSuccessfully);
        window.UpdateLayout();
        Assert.True(body.IsVisible);
        Assert.False(records.IsVisible);
        Assert.True(body.ActualHeight > 400, "Single-battle details use the full page instead of squeezing the list.");
        TextBlock spottingLabel = Assert.IsType<TextBlock>(window.FindName("DetailSpottingDamageLabel"));
        TextBlock spottingValue = Assert.IsType<TextBlock>(window.FindName("DetailSpottingDamageValue"));
        Assert.Equal(language == "zh-cn" ? "侦察伤害" : "Spotting damage", spottingLabel.Text);
        Assert.Equal(1_234_567L.ToString("N0"), spottingValue.Text);
        foreach (TextBlock metric in FindVisualChildren<TextBlock>(Assert.IsAssignableFrom<Panel>(window.FindName("BattleDetailMetricCells"))))
        {
            FormattedText measured = new(metric.Text, CultureInfo.CurrentCulture, metric.FlowDirection,
                new Typeface(metric.FontFamily, metric.FontStyle, metric.FontWeight, metric.FontStretch),
                metric.FontSize, metric.Foreground, VisualTreeHelper.GetDpi(metric).PixelsPerDip);
            Assert.True(measured.WidthIncludingTrailingWhitespace <= metric.ActualWidth + 1,
                $"Detail metric '{metric.Text}' must fit at {window.Width}x{window.Height}: {measured.WidthIncludingTrailingWhitespace} > {metric.ActualWidth}.");
        }
        Button save = Assert.IsType<Button>(window.FindName("SaveReviewButton"));
        TextBox note = Assert.IsType<TextBox>(window.FindName("ReviewNoteBox"));
        TabControl sections = Assert.IsType<TabControl>(window.FindName("BattleDetailTabs"));
        sections.SelectedIndex = 2;
        window.UpdateLayout();
        Assert.True(save.IsVisible && save.IsEnabled);
        SaveWindowSnapshot(window, $"history-{language}-{window.Width:0}x{window.Height:0}-review-check.png");
        Assert.True(note.ActualHeight >= 80, $"Review notes must remain usable: {note.ActualHeight} at {window.Width}x{window.Height}.");
        Rect saveBounds = save.TransformToAncestor(body).TransformBounds(new Rect(save.RenderSize));
        Assert.InRange(saveBounds.Bottom, 0, body.ActualHeight + 1);
        ReviewTagOption[] additionalTags = Enumerable.Range(1, 8)
            .Select(i => new ReviewTagOption($"LayoutTag{i}", $"Custom review label {i}")).ToArray();
        try
        {
            foreach (ReviewTagOption tag in additionalTags) vm.ReviewTags.Add(tag);
            window.UpdateLayout();
            Assert.True(note.ActualHeight >= 80, "Additional review tags must not squeeze the note editor.");
            saveBounds = save.TransformToAncestor(body).TransformBounds(new Rect(save.RenderSize));
            Assert.InRange(saveBounds.Bottom, 0, body.ActualHeight + 1);
        }
        finally
        {
            foreach (ReviewTagOption tag in additionalTags) vm.ReviewTags.Remove(tag);
            window.UpdateLayout();
        }
        foreach (int section in new[] { 1, 2, 0 })
        {
            sections.SelectedIndex = section;
            window.UpdateLayout();
            Assert.InRange(body.TransformToAncestor(window).TransformBounds(new Rect(body.RenderSize)).Bottom,
                0, window.ActualHeight + 1);
            SaveWindowSnapshot(window, $"history-{language}-{window.Width:0}x{window.Height:0}-detail-{section}.png");
        }
        var escape = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(window), Environment.TickCount, System.Windows.Input.Key.Escape)
            { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent };
        body.RaiseEvent(escape);
        Assert.True(escape.Handled);
        window.UpdateLayout();
        Assert.False(body.IsVisible);
        Assert.Same(vm.Rows[2], vm.SelectedBattle);
        Assert.InRange(records.ActualHeight, collapsedListHeight - 1, collapsedListHeight + 1);
        Assert.True(records.Columns.Sum(x => x.ActualWidth) <= records.ActualWidth + 1,
            "Record columns must fit the minimum window width.");
        vm.SelectedBattle = null;
        if (window.Width == 860) ValidateRecordNavigation(window, vm, language);
    }

    private static void ValidateRecordNavigation(HistoryWindow window, HistoryViewModel vm, string language)
    {
        DataGrid records = window.RecordsGrid;
        void Layout()
        {
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        Layout();
        records.Items.SortDescriptions.Add(new System.ComponentModel.SortDescription(
            "Battle.Damage", System.ComponentModel.ListSortDirection.Descending));
        Layout();
        var order = records.Items.Cast<HistoryRowViewModel>().ToArray();
        Assert.Same(vm.Rows[^1], order[0]);
        records.ScrollIntoView(order[0]);
        records.CurrentCell = new DataGridCellInfo(order[0], window.RecordTimeColumn);
        records.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, order[0]);
        Layout();
        Assert.False(vm.IsBattleDetailOpen);
        Assert.Null(vm.SelectedBattle);
        DataGridRow row = Assert.IsType<DataGridRow>(records.ItemContainerGenerator.ContainerFromItem(order[0]));
        Button star = Assert.Single(FindVisualChildren<Button>(row));
        bool favorite = order[0].IsFavorite;
        star.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(!favorite, order[0].IsFavorite);
        Assert.False(vm.IsBattleDetailOpen);
        star.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        PressKey(row, System.Windows.Input.Key.Enter);
        Assert.True(vm.IsBattleDetailOpen);
        Assert.Same(order[0], vm.SelectedBattle);
        Assert.False(window.PreviousBattleButton.IsEnabled);
        Assert.True(window.NextBattleButton.IsEnabled);
        Assert.True(window.BackToRecordsButton.IsKeyboardFocused);
        window.NextBattleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Same(order[1], vm.SelectedBattle);
        Assert.True(window.PreviousBattleButton.IsEnabled);
        Assert.Contains($"2 / {order.Length}", window.BattlePosition.Text);
        window.PreviousBattleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Same(order[0], vm.SelectedBattle);
        for (int i = 1; i < order.Length; i++)
        {
            window.NextBattleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Same(order[i], vm.SelectedBattle);
        }
        Assert.False(window.NextBattleButton.IsEnabled);
        window.BackToRecordsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout();
        Assert.True(records.IsVisible);
        Assert.Same(order[^1], records.CurrentItem);
        Assert.Same(order[^1], records.SelectedItem);
        var lastRow = Assert.IsType<DataGridRow>(records.ItemContainerGenerator.ContainerFromItem(order[^1]));
        Assert.True(lastRow.IsKeyboardFocusWithin);
        var time = Assert.IsType<TextBlock>(window.RecordTimeColumn.GetCellContent(order[^1]));
        Assert.Same(window.FindResource("TextPrimaryBrush"), time.Foreground);
        SaveWindowSnapshot(window, $"history-{language}-sorted-return.png");
        void Arrow(System.Windows.Input.Key key)
        {
            SendFocusedKey(key);
            Layout();
            Assert.False(vm.IsBattleDetailOpen);
        }
        Arrow(System.Windows.Input.Key.Up);
        Assert.Same(order[^2], records.CurrentItem);
        Arrow(System.Windows.Input.Key.Down);
        Assert.Same(order[^1], records.CurrentItem);
        var click = new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
            Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseDownEvent };
        time.RaiseEvent(click);
        Layout();
        Assert.True(click.Handled);
        Assert.True(vm.IsBattleDetailOpen);
        Assert.Same(order[^1], vm.SelectedBattle);
        vm.SelectedBattle = new HistoryRowViewModel(HistoryPagingTests.Record(500), null);
        Assert.False(window.NextBattleButton.IsEnabled || window.PreviousBattleButton.IsEnabled);
        Assert.Empty(window.BattlePosition.Text);
        window.NextBattleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(500, vm.SelectedBattle!.Battle.Id);
        vm.SelectedBattle = null;
        records.Items.SortDescriptions.Clear();
        records.ScrollIntoView(vm.Rows[0]);
        Layout();
    }

    private static void ValidateMainWindowLayout(string language, HistoryServices historyServices)
    {
        string previousInterface = ApeRadar.Properties.Settings.Default.MainInterfaceStyle;
        bool previousTierPerformanceSetting = ApeRadar.Properties.Settings.Default.ShowTierPerformanceStats;
        bool previousShipTypeIconSetting = ApeRadar.Properties.Settings.Default.ShowShipTypeIcon;
        string previousDensity = ApeRadar.Properties.Settings.Default.RosterDisplayDensity;
        bool previousLegacyTag = ApeRadar.Properties.Settings.Default.ShowLegacyPerformanceTag;
        bool previousAccountColumn = ApeRadar.Properties.Settings.Default.ShowAccountRosterColumn;
        bool previousShipColumn = ApeRadar.Properties.Settings.Default.ShowShipRosterColumn;
        bool previousPerformanceColumn = ApeRadar.Properties.Settings.Default.ShowPerformanceRosterColumn;
        string previousPerformanceMetric = ApeRadar.Properties.Settings.Default.RosterPerformanceMetric;
        int previousAccountWinrate = ApeRadar.Properties.Settings.Default.AccountWinrateVisibility;
        int previousAccountAvgExp = ApeRadar.Properties.Settings.Default.AccountAvgExpVisibility;
        int previousWeightedWinrate = ApeRadar.Properties.Settings.Default.WeightedWinrateVisibility;
        int previousShipWinrate = ApeRadar.Properties.Settings.Default.ShipWinrateVisibility;
        int previousShipAvgDamage = ApeRadar.Properties.Settings.Default.ShipAvgDmgVisibility;
        int previousShipAvgExp = ApeRadar.Properties.Settings.Default.ShipAvgExpVisibility;
        int previousPr = ApeRadar.Properties.Settings.Default.PRVisibility;
        MainWindow? window = null;
        try
        {
            ApeRadar.Properties.Settings.Default.ShowTierPerformanceStats = false;
            ApeRadar.Properties.Settings.Default.ShowShipTypeIcon = true;
            ApeRadar.Properties.Settings.Default.RosterDisplayDensity = "Standard";
            ApeRadar.Properties.Settings.Default.ShowLegacyPerformanceTag = false;
            ApeRadar.Properties.Settings.Default.ShowAccountRosterColumn = true;
            ApeRadar.Properties.Settings.Default.ShowShipRosterColumn = true;
            ApeRadar.Properties.Settings.Default.ShowPerformanceRosterColumn = true;
            ApeRadar.Properties.Settings.Default.RosterPerformanceMetric = "PR";
            ApeRadar.Properties.Settings.Default.AccountWinrateVisibility = 0;
            ApeRadar.Properties.Settings.Default.AccountAvgExpVisibility = 2;
            ApeRadar.Properties.Settings.Default.WeightedWinrateVisibility = 0;
            ApeRadar.Properties.Settings.Default.ShipWinrateVisibility = 0;
            ApeRadar.Properties.Settings.Default.ShipAvgDmgVisibility = 0;
            ApeRadar.Properties.Settings.Default.ShipAvgExpVisibility = 2;
            ApeRadar.Properties.Settings.Default.PRVisibility = 0;
            ApeRadar.Properties.Settings.Default.MainInterfaceStyle = "Legacy";
            window = new(historyServices, initializeRuntime: false)
            {
                WindowState = WindowState.Normal,
                ShowInTaskbar = false
            };
            window.RefreshDataGridColumns(mirrored: false);
            RosterPresentationOptions options = RosterPresentationOptions.FromCurrentSettings();
            window.DataGridAlliesList.ItemsSource = RosterPresentationService.CreateRows(Enumerable.Range(1, 12).Select(i => CreateTierPerformancePlayer($"Allied sample {i}", i == 1 ? "0" : "1", 100 + i)), options);
            window.DataGridEnemiesList.ItemsSource = RosterPresentationService.CreateRows(Enumerable.Range(1, 12).Select(i => CreateTierPerformancePlayer($"Enemy sample {i}", "2", 200 + i)), options);
            window.Show();
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            ValidateBattleChartRendering(window, language, dashboard: false);
            ValidateLegacySummaryAvailability(window);
            ValidateNotificationHistory(window, language, dashboard: false);
            AssertShipTypeIconsRefreshWithoutReload(window, language);
            foreach ((double width, double height) in new[] { (800d, 500d), (1180d, 760d), (1280d, 720d), (1366d, 768d), (1600d, 900d), (1920d, 1040d), (800d, 500d) })
            {
                window.Width = width;
                window.Height = height;
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                double renderedWidth = window.ActualWidth;

                Button messages = window.BtnToggleNotifications;
                FrameworkElement buttons = Assert.IsAssignableFrom<FrameworkElement>(window.FindName("MainFooterButtons"));
                FrameworkElement summary = Assert.IsAssignableFrom<FrameworkElement>(window.FindName("CurrentSessionSummaryCard"));
                AssertElementsDoNotOverlap(window, messages, buttons, width, height);
                AssertElementsDoNotOverlap(window, messages, summary, width, height);
                FrameworkElement analysis = Assert.IsAssignableFrom<FrameworkElement>(window.FindName("AnalysisPanel"));
                Assert.Equal(Visibility.Collapsed, analysis.Visibility);
                Assert.Equal(6, window.DataGridAlliesList.Columns.Count);
                Assert.Equal(6, window.DataGridEnemiesList.Columns.Count);
                Assert.False(window.DataGridAlliesList.CanUserResizeColumns);
                Assert.False(window.DataGridEnemiesList.CanUserResizeColumns);
                Assert.All(window.DataGridAlliesList.Columns, column => Assert.False(column.CanUserResize));
                Assert.All(window.DataGridEnemiesList.Columns, column => Assert.False(column.CanUserResize));
                Assert.Equal(renderedWidth < 1030 ? Visibility.Collapsed : Visibility.Visible, summary.Visibility);
                Assert.Equal(window.DataGridAlliesList.Columns[1].ActualWidth, window.DataGridEnemiesList.Columns[1].ActualWidth, 1);
                AssertDataGridCellContentsStayInside(window.DataGridAlliesList, width, height);
                AssertDataGridCellContentsStayInside(window.DataGridEnemiesList, width, height);
                AssertLegacyMetricWidths(window.DataGridAlliesList);
                AssertLegacyMetricWidths(window.DataGridEnemiesList);

                if (renderedWidth >= 1900 && height >= 1000)
                {
                    ScrollViewer alliesScroll = Assert.IsType<ScrollViewer>(FindVisualChild<ScrollViewer>(window.DataGridAlliesList));
                    ScrollViewer enemiesScroll = Assert.IsType<ScrollViewer>(FindVisualChild<ScrollViewer>(window.DataGridEnemiesList));
                    Assert.Equal(Visibility.Collapsed, alliesScroll.ComputedVerticalScrollBarVisibility);
                    Assert.Equal(Visibility.Collapsed, enemiesScroll.ComputedVerticalScrollBarVisibility);
                    Assert.Equal(Visibility.Collapsed, alliesScroll.ComputedHorizontalScrollBarVisibility);
                    Assert.Equal(Visibility.Collapsed, enemiesScroll.ComputedHorizontalScrollBarVisibility);
                    Assert.True(window.DataGridAlliesList.RowHeight >= 61);
                    Assert.Equal(17, window.EffectivePlayerFontSize);
                    Assert.Equal(14, window.EffectiveStatisticsFontSize);
                    DataGridCell accountCell = Assert.Single(FindVisualChildren<DataGridCell>(window.DataGridAlliesList)
                        .Where(cell => cell.IsVisible && cell.Column?.SortMemberPath == "Account").Take(1));
                    Assert.Equal(new Thickness(0, 0, 1, 1), accountCell.BorderThickness);
                    Assert.IsType<SolidColorBrush>(accountCell.BorderBrush);
                    DataGridCell performanceCell = Assert.Single(FindVisualChildren<DataGridCell>(window.DataGridAlliesList)
                        .Where(cell => cell.IsVisible && cell.Column?.SortMemberPath == "Performance").Take(1));
                    Assert.Equal(new Thickness(1, 0, 0, 1), performanceCell.BorderThickness);

                    double alliesWidthBeforeDrawer = window.DataGridAlliesList.ActualWidth;
                    window.BtnToggleAnalysis.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    window.UpdateLayout();
                    Assert.Equal(Visibility.Visible, analysis.Visibility);
                    Assert.Equal(alliesWidthBeforeDrawer, window.DataGridAlliesList.ActualWidth, 1);
                    window.BtnToggleAnalysis.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    window.UpdateLayout();
                    Assert.Equal(Visibility.Collapsed, analysis.Visibility);
                }

                if (Math.Abs(width - 1280) < 0.1)
                {
                    double alliesWidthBeforeDrawer = window.DataGridAlliesList.ActualWidth;
                    window.BtnToggleAnalysis.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    window.UpdateLayout();
                    Assert.Equal(Visibility.Visible, analysis.Visibility);
                    Assert.Equal(alliesWidthBeforeDrawer, window.DataGridAlliesList.ActualWidth, 1);
                    window.BtnToggleAnalysis.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    window.UpdateLayout();
                    Assert.Equal(Visibility.Collapsed, analysis.Visibility);
                }

                if (Math.Abs(width - 800) < 0.1 || Math.Abs(width - 1280) < 0.1 || Math.Abs(width - 1366) < 0.1 || Math.Abs(width - 1600) < 0.1 || Math.Abs(width - 1920) < 0.1)
                {
                    SaveWindowSnapshot(window, $"main-{language}-{width:0}x{height:0}.png");
                }
            }
            AssertLegacyScrollPosition(window, language);
            DataGridRow firstRow = Assert.IsType<DataGridRow>(window.DataGridAlliesList.ItemContainerGenerator.ContainerFromIndex(0));
            OpenHoverPopup(window, firstRow, window.PlayerDetailPopup, $"{language} Legacy hover");
            Assert.True(window.PlayerDetailPopup.IsOpen);
            PlayerDetailCardViewModel detail = Assert.IsType<PlayerDetailCardViewModel>(window.PlayerDetailCardContent.DataContext);
            PlayerDetailCardLayoutAssertions.AssertCompleteNumbers(window.PlayerDetailCardContent, detail.Player, language, "main popup");
            Assert.Equal("Allied sample 1", detail.Player.Name);
            Assert.InRange(window.PlayerDetailCardBorder.Width, 360, 560);
            firstRow.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = System.Windows.Input.Mouse.MouseLeaveEvent,
                Source = firstRow
            });
            window.PlayerDetailPopup.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent,
                Source = window.PlayerDetailPopup
            });
            PumpDispatcher(TimeSpan.FromMilliseconds(300));
            Assert.True(window.PlayerDetailPopup.IsOpen);
            MoveToHoverExitTarget(window, firstRow, window.PlayerDetailPopup, $"{language} Legacy hover exit");
            PumpDispatcher(TimeSpan.FromMilliseconds(50));
            window.PlayerDetailPopup.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = System.Windows.Input.Mouse.MouseLeaveEvent,
                Source = window.PlayerDetailPopup
            });
            PumpDispatcher(TimeSpan.FromMilliseconds(300));
            Assert.False(window.PlayerDetailPopup.IsOpen, HoverExitDiagnostic(firstRow, window.PlayerDetailPopup));
            firstRow.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent,
                Source = firstRow
            });
            PumpDispatcher(TimeSpan.FromMilliseconds(400));
            Assert.True(window.PlayerDetailPopup.IsOpen);
            PumpDispatcher(TimeSpan.FromMilliseconds(250));
            Assert.False(window.PlayerDetailPopup.IsOpen);
            ValidatePinnedDetails(window.DataGridAlliesList, window.PlayerDetailPopup, window.PlayerDetailCardContent, language);
            ValidateRosterOutput(window, window.Analysis.Summary);
        }
        finally
        {
            window?.Close();
            ApeRadar.Properties.Settings.Default.ShowTierPerformanceStats = previousTierPerformanceSetting;
            ApeRadar.Properties.Settings.Default.ShowShipTypeIcon = previousShipTypeIconSetting;
            ApeRadar.Properties.Settings.Default.RosterDisplayDensity = previousDensity;
            ApeRadar.Properties.Settings.Default.ShowLegacyPerformanceTag = previousLegacyTag;
            ApeRadar.Properties.Settings.Default.ShowAccountRosterColumn = previousAccountColumn;
            ApeRadar.Properties.Settings.Default.ShowShipRosterColumn = previousShipColumn;
            ApeRadar.Properties.Settings.Default.ShowPerformanceRosterColumn = previousPerformanceColumn;
            ApeRadar.Properties.Settings.Default.RosterPerformanceMetric = previousPerformanceMetric;
            ApeRadar.Properties.Settings.Default.AccountWinrateVisibility = previousAccountWinrate;
            ApeRadar.Properties.Settings.Default.AccountAvgExpVisibility = previousAccountAvgExp;
            ApeRadar.Properties.Settings.Default.WeightedWinrateVisibility = previousWeightedWinrate;
            ApeRadar.Properties.Settings.Default.ShipWinrateVisibility = previousShipWinrate;
            ApeRadar.Properties.Settings.Default.ShipAvgDmgVisibility = previousShipAvgDamage;
            ApeRadar.Properties.Settings.Default.ShipAvgExpVisibility = previousShipAvgExp;
            ApeRadar.Properties.Settings.Default.PRVisibility = previousPr;
            ApeRadar.Properties.Settings.Default.MainInterfaceStyle = previousInterface;
        }
    }

    private static void ValidateDashboardWindowLayout(string language, HistoryServices historyServices)
    {
        string previousInterface = ApeRadar.Properties.Settings.Default.MainInterfaceStyle;
        bool previousAccountColumn = ApeRadar.Properties.Settings.Default.ShowAccountRosterColumn;
        bool previousShipColumn = ApeRadar.Properties.Settings.Default.ShowShipRosterColumn;
        bool previousPerformanceColumn = ApeRadar.Properties.Settings.Default.ShowPerformanceRosterColumn;
        bool previousLegacyPerformanceTag = ApeRadar.Properties.Settings.Default.ShowLegacyPerformanceTag;
        string previousPerformanceMetric = ApeRadar.Properties.Settings.Default.RosterPerformanceMetric;
        int previousWinrateType = ApeRadar.Properties.Settings.Default.WinrateTypeUsed;
        int previousPr = ApeRadar.Properties.Settings.Default.PRVisibility;
        string previousLanguage = ApeRadar.Properties.Settings.Default.Language;
        try
        {
            ApeRadar.Properties.Settings.Default.Language = language == "zh-cn" ? "ZH_CN" : "EN_US";
            ApeRadar.Properties.Settings.Default.MainInterfaceStyle = "Dashboard";
            ApeRadar.Properties.Settings.Default.ShowAccountRosterColumn = true;
            ApeRadar.Properties.Settings.Default.ShowShipRosterColumn = true;
            ApeRadar.Properties.Settings.Default.ShowPerformanceRosterColumn = true;
            ApeRadar.Properties.Settings.Default.ShowLegacyPerformanceTag = true;
            ApeRadar.Properties.Settings.Default.RosterPerformanceMetric = "PR";
            ApeRadar.Properties.Settings.Default.PRVisibility = 0;

            MainWindow window = new(historyServices, initializeRuntime: false)
            {
                WindowState = WindowState.Normal,
                ShowInTaskbar = false
            };
            List<Player> players = Enumerable.Range(1, 12)
                .Select(i => CreateTierPerformancePlayer($"Allied dashboard sample {i}", i == 1 ? "0" : "1", 100 + i))
                .Concat(Enumerable.Range(1, 12).Select(i => CreateTierPerformancePlayer($"Enemy dashboard sample {i}", "2", 200 + i)))
                .ToList();
            // Render every grade, including long English labels, in the actual cells.
            double[] grades = { 500, 900, 1200, 1400, 1600, 1900, 2200, 2600 };
            for (int i = 0; i < grades.Length; i++) players[i + 2].PR = grades[i];
            // Mix equal PR labels with and without win-rate badges on both teams.
            players[1].AccountWinrate = players[14].AccountWinrate = 0.52;
            players[2].AccountWinrate = 0.44;
            foreach (Player enemy in players.Skip(12))
            {
                enemy.ShipWinrate = 0.543;
                enemy.ShipPR = 1321;
            }
            players[0].Note = "可靠队友";
            players[0].IsCustomMarked = true;
            players[0].Karma = 27;
            players[1].Karma = 0;
            players[12].Note = "谨慎推进";
            players[13].Battles = -1;
            players[13].AccountWinrate = -1;
            players[13].PR = -1;
            players[13].ShipBattles = -1;
            players[13].ShipWinrate = -1;
            players[13].ShipAvgDmgPerBattle = -1;
            players[13].ShipPR = -1;
            players[13].TierBattles = -1;
            players[13].TierWinrate = -1;
            players[13].TierPR = -1;
            players[13].IsDataFetchFailed = true;
            Battlefield battlefield = new(
                players.Where(player => player.Relation is "0" or "1").ToList(),
                players.Where(player => player.Relation is not ("0" or "1")).ToList())
            { BattleType = "RandomBattle", BattleStartTime = DateTimeOffset.Now };
            window.Dashboard.Update(battlefield, true, new DashboardBattleMetadata(
                "Northern Lights", "pvp", Server.ASIA, DateTimeOffset.Now, APIType.VORTEX, DateTimeOffset.Now));

            // MainWindow starts maximized in production; test the requested logical viewport.
            window.WindowState = WindowState.Normal;
            SetDashboardViewport(window, 1600, 940);
            window.Show();
            SetDashboardViewport(window, 1600, 940);

            Assert.Equal(Visibility.Visible, window.DashboardView.Visibility);
            Assert.Equal(Visibility.Collapsed, window.LegacyRoot.Visibility);
            Assert.Equal(12, window.DashboardView.AlliesGrid.Items.Count);
            Assert.Equal(12, window.DashboardView.EnemiesGrid.Items.Count);
            Assert.True(window.DashboardView.BattleMetadataText.IsVisible);
            Assert.Contains(window.DashboardView.BattleMetadataText.Inlines.OfType<System.Windows.Documents.Run>(),
                run => run.Text == (language == "zh-cn" ? "北极之光" : "Northern Lights"));
            Assert.DoesNotContain(window.Dashboard.Allies, row => row.IsFetchFailed);
            Assert.Single(window.Dashboard.Enemies, row => row.IsFetchFailed);
            Assert.Equal(DashboardRosterContext.Account, window.Dashboard.Context);
            Assert.Equal(12, window.Dashboard.Allies.Count(row => row.HasContextWinrate));
            Assert.Equal(11, window.Dashboard.Enemies.Count(row => row.HasContextWinrate));
            Assert.Equal(window.DashboardView.AlliesGrid.RowHeight, window.DashboardView.EnemiesGrid.RowHeight);
            Assert.InRange(window.DashboardView.AlliesGrid.RowHeight, 46, 56);
            Assert.Equal(window.DashboardView.AlliesGrid.Columns.Count, window.DashboardView.EnemiesGrid.Columns.Count);
            Assert.Equal(5, window.DashboardView.AlliesGrid.Columns.Count);
            AssertDashboardColumnsFit(window);
            Assert.False(window.DashboardView.AlliesGrid.CanUserResizeColumns);
            Assert.False(window.DashboardView.EnemiesGrid.CanUserResizeColumns);
            Assert.Equal(Visibility.Collapsed, window.DashboardView.AnalysisDrawer.Visibility);
            Assert.NotNull(window.DashboardView.SortCombo.SelectedItem);
            AssertSelectorText(window.DashboardView.SortCombo);
            AssertSelectorText(window.DashboardView.LanguageCombo);
            double expectedSidebarWidth = language == "zh-cn" ? 208 : 64;
            Assert.Equal(new GridLength(expectedSidebarWidth), window.DashboardView.SidebarColumn.Width);
            Assert.Equal(44, window.DashboardView.AlliesGrid.ColumnHeaderHeight);
            Assert.True(window.DashboardView.AllyContextColumn.ActualWidth > 0);
            Assert.True(window.DashboardView.AllyShipColumn.ActualWidth > 0);
            AssertDashboardSummaryLayout(window);
            Assert.Contains("11/12", window.DashboardView.SharedComparisonCoverage.Text);
            Assert.Contains(FindVisualChildren<TextBlock>(window.DashboardView.ComparisonPanel),
                text => text.Name == "ComparisonDifference" && text.Text == "−71");
            AssertHiddenStatsNoticeThreshold(window, battlefield);
            Rect comparisonBounds = window.DashboardView.ComparisonPanel.TransformToAncestor(window.DashboardView.ComparisonCard)
                .TransformBounds(new Rect(window.DashboardView.ComparisonPanel.RenderSize));
            Assert.InRange(
                Math.Abs((comparisonBounds.Left + comparisonBounds.Right) / 2 - window.DashboardView.ComparisonCard.ActualWidth / 2),
                0,
                1);
            Assert.True(window.DashboardView.RosterToolbar.ActualHeight >= 30);
            Assert.True(window.DashboardView.AllyContextColumn.MinWidth >= 80);
            Assert.Equal(180, window.DashboardView.AllyShipColumn.MinWidth);
            if (window.DashboardView.ActualWidth >= 1400)
            {
                Assert.InRange(window.DashboardView.AlliesGrid.Columns[0].ActualWidth, 210, window.DashboardView.AlliesGrid.ActualWidth);
                Assert.True(window.DashboardView.AllyContextColumn.ActualWidth >= 80);
                Assert.True(window.DashboardView.AllyShipColumn.ActualWidth >= 180);
            }
            Assert.NotNull(window.DashboardView.AllyContextColumn.HeaderTemplate);
            Assert.NotNull(window.DashboardView.AllyShipColumn.HeaderTemplate);

            ScrollViewer alliesScroll = Assert.IsType<ScrollViewer>(FindVisualChild<ScrollViewer>(window.DashboardView.AlliesGrid));
            ScrollViewer enemiesScroll = Assert.IsType<ScrollViewer>(FindVisualChild<ScrollViewer>(window.DashboardView.EnemiesGrid));
            AssertRosterScrollBehavior(window.DashboardView.AlliesGrid, alliesScroll);
            AssertRosterScrollBehavior(window.DashboardView.EnemiesGrid, enemiesScroll);
            AssertDataGridCellContentsStayInside(window.DashboardView.AlliesGrid, 1600, 940);
            AssertDataGridCellContentsStayInside(window.DashboardView.EnemiesGrid, 1600, 940);
            AssertFullDashboardRosterVisible(window);
            SaveWindowSnapshot(window, $"dashboard-{language}-1600x940.png");

            DataGridRow dashboardFirstRow = Assert.IsType<DataGridRow>(window.DashboardView.AlliesGrid.ItemContainerGenerator.ContainerFromIndex(0));
            DataGridRow dashboardEnemyFirstRow = Assert.IsType<DataGridRow>(window.DashboardView.EnemiesGrid.ItemContainerGenerator.ContainerFromIndex(0));
            AssertDashboardWatchIdentity(window, dashboardFirstRow);
            Assert.Contains("可靠队友", ((DashboardPlayerRowViewModel)dashboardFirstRow.Item).AllStatusToolTip);
            Assert.Contains("谨慎推进", ((DashboardPlayerRowViewModel)dashboardEnemyFirstRow.Item).AllStatusToolTip);
            FrameworkElement accountContent = Assert.IsAssignableFrom<FrameworkElement>(window.DashboardView.AllyContextColumn.GetCellContent(dashboardFirstRow));
            Assert.Contains(FindVisualChildren<TextBlock>(accountContent), text => text.Text == "60.0%");
            Assert.Contains(FindVisualChildren<TextBlock>(accountContent), text => text.Text.StartsWith("5000"));
            FrameworkElement shipContent = Assert.IsAssignableFrom<FrameworkElement>(window.DashboardView.AllyShipColumn.GetCellContent(dashboardFirstRow));
            Assert.Contains(FindVisualChildren<TextBlock>(shipContent), text => text.Text == "56.2%");
            Assert.Contains(FindVisualChildren<TextBlock>(shipContent), text => text.Text.StartsWith("13850"));
            FrameworkElement prContent = Assert.IsAssignableFrom<FrameworkElement>(window.DashboardView.AllyPrColumn.GetCellContent(dashboardFirstRow));
            Assert.Contains(FindVisualChildren<TextBlock>(prContent), text => text.Text.Contains("1700"));
            Assert.Contains(FindVisualChildren<TextBlock>(prContent), text => text.Text.Contains("1250"));
            System.Windows.Documents.Run karmaRun = FindVisualChildren<TextBlock>(dashboardFirstRow)
                .SelectMany(text => text.Inlines.OfType<System.Windows.Documents.Run>())
                .Single(run => run.Text == "27");
            Assert.Equal(BaselineAlignment.Superscript, karmaRun.BaselineAlignment);
            FrameworkElement performanceContent = Assert.IsAssignableFrom<FrameworkElement>(window.DashboardView.AllyPerformanceColumn.GetCellContent(dashboardFirstRow));
            TextBlock performanceIcon = Assert.Single(FindVisualChildren<TextBlock>(performanceContent), text => text.Name == "LegacyPerformanceIcon");
            Assert.Equal(ApeRadar.Properties.Settings.Default.UnicumIcon, performanceIcon.Text);
            TextBlock performanceLabel = Assert.Single(FindVisualChildren<TextBlock>(performanceContent), text => text.Name == "PerformanceLabel");
            Assert.Equal(((DashboardPlayerRowViewModel)dashboardFirstRow.Item).Performance.Label, performanceLabel.Text);
            Assert.False(int.TryParse(performanceLabel.Text, out _));
            Assert.Equal(12, performanceLabel.FontSize);
            Assert.Contains("PR", window.DashboardView.AllyPerformanceColumn.Header.ToString());
            AssertDashboardSkillLabels(window, language);
            ValidateDashboardMetricDisplay(window, language);
            foreach ((int type, string basis, string resource) in new[]
            {
                (0, "WR", "RosterPerformanceAccountWinrate"),
                (1, "WWR", "RosterPerformanceWeightedWinrate")
            })
            {
                ApeRadar.Properties.Settings.Default.RosterPerformanceMetric = "Winrate";
                ApeRadar.Properties.Settings.Default.WinrateTypeUsed = type;
                window.DashboardView.RefreshSettings();
                Assert.EndsWith(basis, window.DashboardView.AllyPerformanceColumn.Header.ToString());
                Assert.Equal(window.DashboardView.AllyPerformanceColumn.Header, window.DashboardView.EnemyPerformanceColumn.Header);
                Setter tooltip = Assert.Single(window.DashboardView.AllyPerformanceColumn.HeaderStyle.Setters.OfType<Setter>(),
                    setter => setter.Property == FrameworkElement.ToolTipProperty);
                Assert.Equal(Application.Current.FindResource(resource), tooltip.Value);
            }
            ApeRadar.Properties.Settings.Default.RosterPerformanceMetric = "PR";
            ApeRadar.Properties.Settings.Default.WinrateTypeUsed = previousWinrateType;
            window.DashboardView.RefreshSettings();
            Assert.NotNull(window.DashboardView.HelpNavButton.ToolTip);
            Assert.NotNull(window.DashboardView.UpdateNavButton.ToolTip);
            Rect brandBounds = window.DashboardView.BrandText.TransformToAncestor(window.DashboardView).TransformBounds(new Rect(window.DashboardView.BrandText.RenderSize));
            Rect versionBounds = window.DashboardView.SidebarVersion.TransformToAncestor(window.DashboardView).TransformBounds(new Rect(window.DashboardView.SidebarVersion.RenderSize));
            Assert.InRange(brandBounds.Right, 0, window.DashboardView.SidebarColumn.ActualWidth + 0.5);
            Assert.InRange(versionBounds.Right, 0, window.DashboardView.SidebarColumn.ActualWidth + 0.5);

            SetDashboardViewport(window, 1920, 1040);
            AssertDataGridCellContentsStayInside(window.DashboardView.AlliesGrid, 1920, 1040);
            AssertDataGridCellContentsStayInside(window.DashboardView.EnemiesGrid, 1920, 1040);
            bool hasWideViewport = window.DashboardView.ActualWidth >= 1400;
            AssertFullDashboardRosterVisible(window);
            if (hasWideViewport)
            {
                Assert.True(alliesScroll.ScrollableWidth <= 1);
                Assert.True(enemiesScroll.ScrollableWidth <= 1);
            }
            AssertRosterScrollBehavior(window.DashboardView.AlliesGrid, alliesScroll);
            AssertRosterScrollBehavior(window.DashboardView.EnemiesGrid, enemiesScroll);
            {
                DataGridRow alliedLastRow = Assert.IsType<DataGridRow>(window.DashboardView.AlliesGrid.ItemContainerGenerator.ContainerFromIndex(11));
                DataGridRow enemyLastRow = Assert.IsType<DataGridRow>(window.DashboardView.EnemiesGrid.ItemContainerGenerator.ContainerFromIndex(11));
                Rect alliedLastBounds = alliedLastRow.TransformToAncestor(window.DashboardView.AlliesGrid).TransformBounds(new Rect(alliedLastRow.RenderSize));
                Rect enemyLastBounds = enemyLastRow.TransformToAncestor(window.DashboardView.EnemiesGrid).TransformBounds(new Rect(enemyLastRow.RenderSize));
                Assert.InRange(window.DashboardView.AlliesGrid.ActualHeight - alliedLastBounds.Bottom, 0, 24);
                Assert.InRange(window.DashboardView.EnemiesGrid.ActualHeight - enemyLastBounds.Bottom, 0, 24);
            }
            SaveWindowSnapshot(window, $"dashboard-{language}-1920x1040.png");
            ValidateBattleChartRendering(window, language, dashboard: true);
            ValidateNotificationHistory(window, language, dashboard: true);

            SetDashboardViewport(window, 1600, 940);
            AssertDashboardColumnsFit(window);
            dashboardFirstRow = Assert.IsType<DataGridRow>(window.DashboardView.AlliesGrid.ItemContainerGenerator.ContainerFromIndex(0));
            dashboardEnemyFirstRow = Assert.IsType<DataGridRow>(window.DashboardView.EnemiesGrid.ItemContainerGenerator.ContainerFromIndex(0));
            ContextMenu dashboardRowMenu = Assert.IsType<ContextMenu>(dashboardFirstRow.ContextMenu);
            ContextMenu dashboardEnemyRowMenu = Assert.IsType<ContextMenu>(dashboardEnemyFirstRow.ContextMenu);
            Assert.NotSame(dashboardRowMenu, dashboardEnemyRowMenu);
            dashboardRowMenu.PlacementTarget = dashboardFirstRow;
            dashboardRowMenu.IsOpen = true;
            PumpDispatcher(TimeSpan.FromMilliseconds(100));
            Assert.True(dashboardRowMenu.IsOpen);
            Assert.Same(window.FindResource("ActiveRowBrush"), dashboardFirstRow.Background);
            Assert.NotSame(window.FindResource("ActiveRowBrush"), dashboardEnemyFirstRow.Background);
            Assert.False(dashboardRowMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, PlayerAction.FixedTeammate)).IsEnabled);
            var menuPlayer = ((DashboardPlayerRowViewModel)dashboardFirstRow.Item).Player;
            Assert.Equal(menuPlayer.CanManageWatchList, dashboardRowMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, PlayerAction.EditNote)).IsEnabled);
            MenuItem action = dashboardRowMenu.Items.OfType<MenuItem>().First(item => item.IsVisible && item.IsEnabled);
            Assert.True(action.Focus());
            Assert.True(action.IsHighlighted);
            Assert.True(action.ActualHeight >= 28);
            dashboardRowMenu.UpdateLayout();
            Assert.Contains(FindVisualChildren<System.Windows.Shapes.Path>(action), path => path.IsVisible && path.Data != null);
            SaveControlSnapshot(dashboardRowMenu, $"menu-{language}.png");
            dashboardRowMenu.IsOpen = false;
            OpenHoverPopup(window, dashboardFirstRow, window.DashboardView.PlayerDetailPopup, $"{language} Dashboard hover");
            Assert.True(window.DashboardView.PlayerDetailPopup.IsOpen);
            PlayerDetailCardViewModel dashboardDetail = Assert.IsType<PlayerDetailCardViewModel>(window.DashboardView.PlayerDetailCardContent.DataContext);
            PlayerDetailCardLayoutAssertions.AssertCompleteNumbers(window.DashboardView.PlayerDetailCardContent, dashboardDetail.Player, language, "dashboard popup");
            DataGridRow popupTarget = Assert.IsType<DataGridRow>(window.DashboardView.PlayerDetailPopup.PlacementTarget);
            Assert.Same(dashboardFirstRow.DataContext, popupTarget.DataContext);
            Assert.Equal(System.Windows.Controls.Primitives.PlacementMode.Custom, window.DashboardView.PlayerDetailPopup.Placement);
            AssertDashboardHoverFollowsPlayers(window, language);
            dashboardFirstRow.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = System.Windows.Input.Mouse.MouseLeaveEvent,
                Source = dashboardFirstRow
            });
            window.DashboardView.PlayerDetailPopup.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent,
                Source = window.DashboardView.PlayerDetailPopup
            });
            PumpDispatcher(TimeSpan.FromMilliseconds(300));
            Assert.True(window.DashboardView.PlayerDetailPopup.IsOpen);
            MoveToHoverExitTarget(window, dashboardFirstRow, window.DashboardView.PlayerDetailPopup, $"{language} Dashboard hover exit");
            window.DashboardView.PlayerDetailPopup.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = System.Windows.Input.Mouse.MouseLeaveEvent,
                Source = window.DashboardView.PlayerDetailPopup
            });
            PumpDispatcher(TimeSpan.FromMilliseconds(300));
            Assert.False(window.DashboardView.PlayerDetailPopup.IsOpen,
                HoverExitDiagnostic(dashboardFirstRow, window.DashboardView.PlayerDetailPopup));
            ValidatePinnedDetails(window.DashboardView.AlliesGrid, window.DashboardView.PlayerDetailPopup,
                window.DashboardView.PlayerDetailCardContent, language);
            ValidateRosterOutput(window, window.Analysis.Summary);

            double widthBeforeDrawer = window.DashboardView.AlliesGrid.ActualWidth;
            Button analysisButton = Assert.IsType<Button>(FindVisualParent<Button>(window.DashboardView.NavAnalysisText));
            analysisButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(Visibility.Visible, window.DashboardView.AnalysisDrawer.Visibility);
            window.UpdateLayout();
            Assert.Equal(widthBeforeDrawer, window.DashboardView.AlliesGrid.ActualWidth, 1);
            PresentationSource presentationSource = Assert.IsAssignableFrom<PresentationSource>(PresentationSource.FromVisual(window));
            System.Windows.Input.KeyEventArgs escape = new(System.Windows.Input.Keyboard.PrimaryDevice, presentationSource,
                Environment.TickCount, System.Windows.Input.Key.Escape)
            {
                RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent
            };
            window.DashboardView.Root.RaiseEvent(escape);
            Assert.True(escape.Handled);
            Assert.Equal(Visibility.Collapsed, window.DashboardView.AnalysisDrawer.Visibility);
            var roster = window.DashboardView.AlliesGrid;
            var tracked = Assert.Single(window.Dashboard.Allies, row => row.Player.Name == "Allied dashboard sample 1");
            var trackedRow = Assert.IsType<DataGridRow>(roster.ItemContainerGenerator.ContainerFromItem(tracked));
            var trackedShip = window.DashboardView.AllyShipColumn.GetCellContent(trackedRow);
            int reloads = 0;
            void Loading(object? sender, DataGridRowEventArgs args) => reloads++;
            void CheckContext(Button button, DashboardRosterContext context, string label, string winrate, string battles, string pr)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Equal(context, window.Dashboard.Context);
                Assert.Contains(FindVisualChildren<TextBlock>(window.DashboardView.ComparisonPanel),
                    text => text.Name == "ComparisonMetricLabel" && text.Text == (string)window.FindResource(label));
                Assert.Same(tracked, trackedRow.Item);
                Assert.Same(trackedShip, window.DashboardView.AllyShipColumn.GetCellContent(trackedRow));
                var current = window.DashboardView.AllyContextColumn.GetCellContent(trackedRow);
                Assert.Contains(FindVisualChildren<TextBlock>(current), text => text.Text == winrate);
                Assert.Contains(FindVisualChildren<TextBlock>(current), text => text.Text.StartsWith(battles));
                var rating = window.DashboardView.AllyPrColumn.GetCellContent(trackedRow);
                Assert.Contains(FindVisualChildren<TextBlock>(rating), text => text.Text.Contains(pr));
                Assert.Contains(FindVisualChildren<TextBlock>(rating), text => text.Text.Contains("1250"));
                Assert.Equal(0, reloads);
            }

            roster.LoadingRow += Loading;
            window.DashboardView.EnemiesGrid.LoadingRow += Loading;
            CheckContext(window.DashboardView.TierContext, DashboardRosterContext.Tier,
                "DashboardMetricTierWinrate", "58.3%", "13850", "1480");
            SaveWindowSnapshot(window, $"dashboard-{language}-tier-switch.png");
            CheckContext(window.DashboardView.AccountContext, DashboardRosterContext.Account,
                "DashboardMetricAccountWinrate", "60.0%", "5000", "1700");
            roster.LoadingRow -= Loading;
            window.DashboardView.EnemiesGrid.LoadingRow -= Loading;

            window.DashboardView.AllyMarked.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            DashboardPlayerRowViewModel marked = Assert.Single(window.Dashboard.Allies);
            Assert.Equal("Allied dashboard sample 1", marked.Player.Name);
            Assert.Equal(12, window.Dashboard.Enemies.Count);
            window.DashboardView.AllyAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(12, window.Dashboard.Allies.Count);

            SetDashboardViewport(window, 1040, 680);
            Assert.Equal(new GridLength(64), window.DashboardView.SidebarColumn.Width);
            Assert.True(window.DashboardView.AlliesGrid.ActualWidth > 0);
            Assert.True(window.DashboardView.EnemiesGrid.ActualWidth > 0);
            SaveWindowSnapshot(window, $"dashboard-{language}-1040x680.png");
            ValidateTeamFilters(window, battlefield, language);
            ValidateDashboardScaling(window, language);
            SetDashboardViewport(window, 1280, 720);
            players[0].Name = "A_long_player_name_for_real_layout_validation_12345";
            players[1].PR = players[1].ShipPR = players[1].TierPR = -1;
            players[2].ShipBattles = 3;
            players[3].IsHidden = true;
            players[4].IsDataStale = true;
            players[5].AccountWinrate = players[5].ShipWinrate = 0;
            players[6].AccountWinrate = players[6].ShipWinrate = 1;
            window.Dashboard.Update(battlefield, true, window.Dashboard.Metadata);
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Contains(window.Dashboard.Allies, row => row.Player.IsHidden);
            Assert.Contains(window.Dashboard.Allies, row => row.IsShipLowSample);
            Assert.Contains(FindVisualChildren<TextBlock>(window.DashboardView.AlliesGrid), text => text.Text == "100.0%");
            Assert.Equal("", window.DashboardView.SharedComparisonCoverage.Text);
            Assert.Contains(FindVisualChildren<TextBlock>(window.DashboardView.ComparisonPanel),
                text => text.Name == "ComparisonCoverage" && text.IsVisible && text.Text.Contains("10/12"));
            SaveWindowSnapshot(window, $"dashboard-{language}-partial-states.png");
            battlefield.Allies = players.Where(player => player.Relation is "0" or "1")
                .Select(player => new Player(player.Name, player.Server, player.Relation, player.ShipID) { IsDataFetchFailed = true }).ToList();
            battlefield.Enemies = players.Where(player => player.Relation == "2")
                .Select(player => new Player(player.Name, player.Server, player.Relation, player.ShipID) { IsDataFetchFailed = true }).ToList();
            window.Dashboard.Update(battlefield, true, window.Dashboard.Metadata);
            window.RosterStatus.Set(RosterLoadState.Failed, language == "zh-cn" ? "战绩暂时不可用" : "Statistics temporarily unavailable");
            window.UpdateLayout();
            Assert.All(window.Dashboard.Allies, row => Assert.False(row.HasContextWinrate));
            Assert.Equal(0, window.Dashboard.Summary.Ally.ContextValidCount);
            Assert.All(FindVisualChildren<TextBlock>(window.DashboardView.ComparisonPanel)
                .Where(text => text.Name == "ComparisonDifference"), text => Assert.Equal("—", text.Text));
            SaveWindowSnapshot(window, $"dashboard-{language}-unavailable.png");
            battlefield.Allies.Clear();
            battlefield.Enemies.Clear();
            window.Dashboard.Update(battlefield, false, window.Dashboard.Metadata);
            window.RosterStatus.Set(RosterLoadState.Idle, "");
            window.UpdateLayout();
            Assert.Empty(window.DashboardView.AlliesGrid.Items);
            SaveWindowSnapshot(window, $"dashboard-{language}-empty.png");
            window.Close();
        }
        finally
        {
            ApeRadar.Properties.Settings.Default.MainInterfaceStyle = previousInterface;
            ApeRadar.Properties.Settings.Default.ShowAccountRosterColumn = previousAccountColumn;
            ApeRadar.Properties.Settings.Default.ShowShipRosterColumn = previousShipColumn;
            ApeRadar.Properties.Settings.Default.ShowPerformanceRosterColumn = previousPerformanceColumn;
            ApeRadar.Properties.Settings.Default.ShowLegacyPerformanceTag = previousLegacyPerformanceTag;
            ApeRadar.Properties.Settings.Default.RosterPerformanceMetric = previousPerformanceMetric;
            ApeRadar.Properties.Settings.Default.WinrateTypeUsed = previousWinrateType;
            ApeRadar.Properties.Settings.Default.PRVisibility = previousPr;
            ApeRadar.Properties.Settings.Default.Language = previousLanguage;
        }
    }

    private static void ValidateLegacySummaryAvailability(MainWindow window)
    {
        string[] paths = { "AllyAvgAccountWinrate", "EnemyAvgAccountWinrate", "AllyAvgBattleCount", "EnemyAvgBattleCount", "AllyAvgPR", "EnemyAvgPR" };
        TextBlock[] metrics = FindVisualChildren<TextBlock>(window)
            .Where(text => paths.Contains(text.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path?.Path))
            .ToArray();
        Assert.Equal(paths.Length, metrics.Length);
        object previousContext = window.DataContext;
        try
        {
            foreach (double value in new[] { -1d, 0d, 0.5d })
            {
                Battlefield battlefield = new([], []);
                battlefield.AllyAvgAccountWinrate = battlefield.EnemyAvgAccountWinrate = value;
                battlefield.AllyAvgBattleCount = battlefield.EnemyAvgBattleCount = value < 0 ? -1 : 5000 * value;
                battlefield.AllyAvgPR = battlefield.EnemyAvgPR = battlefield.AllyAvgBattleCount;
                window.DataContext = battlefield;
                window.UpdateLayout();
                foreach (TextBlock metric in metrics)
                {
                    string path = metric.GetBindingExpression(TextBlock.TextProperty)!.ParentBinding.Path.Path;
                    string expected = value < 0 ? "-" : path.EndsWith("Winrate")
                        ? value.ToString("p1", CultureInfo.GetCultureInfo(metric.Language.IetfLanguageTag))
                        : (5000 * value).ToString("f0", CultureInfo.GetCultureInfo(metric.Language.IetfLanguageTag));
                    Assert.Equal(expected, metric.Text);
                }
            }
        }
        finally { window.DataContext = previousContext; }
    }

    private static void SendFocusedKey(System.Windows.Input.Key key)
    {
        var focused = Assert.IsAssignableFrom<UIElement>(System.Windows.Input.Keyboard.FocusedElement);
        var args = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(focused), Environment.TickCount, key) { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent };
        focused.RaiseEvent(args);
    }

    private static void ValidateNotificationHistory(MainWindow window, string language, bool dashboard)
    {
        window.RosterStatus.Set(RosterLoadState.Complete, "RosterStatusComplete");
        window.Activate();
        window.UpdateLayout();
        var popup = dashboard ? window.DashboardView.NotificationPopup : window.NotificationPopup;
        Button button = dashboard ? window.DashboardView.StatusButton : window.BtnToggleNotifications;
        FrameworkElement root = dashboard ? window.DashboardView.Root : window.MainWindowGrid;
        var history = NotificationMessageUtils.NotificationMessageCollection;
        var previous = history.ToArray();
        var grid = popup.Messages;
        void Layout() => window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        void Open()
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
            Assert.True(popup.IsOpen);
            Assert.Same(button, popup.PlacementTarget);
            if (!dashboard) Assert.Equal("−", window.NotificationGlyph.Text);
        }
        void AssertClosed()
        {
            Layout();
            Assert.False(popup.IsOpen);
            Assert.True(button.IsKeyboardFocused);
            if (!dashboard) Assert.Equal("＋", window.NotificationGlyph.Text);
        }
        try
        {
            history.Clear();
            Open();
            Assert.True(popup.EmptyNotice.IsVisible);
            Assert.False(grid.IsVisible);
            Assert.True(popup.CloseHistory.IsKeyboardFocused);
            PressKey(root, System.Windows.Input.Key.Escape);
            AssertClosed();

            for (int i = 0; i < 20; i++) NotificationMessageUtils.CreateMessage(MessageType.INFO, $"Test {i}");
            NotificationMessageUtils.CreateMessage(MessageType.INFO, new string('A', 112));
            string text = (string)window.FindResource("YuyukoPushFailed");
            NotificationMessageUtils.CreateMessage(MessageType.ERROR, text);
            Open();
            Assert.True(grid.IsVisible && grid.IsReadOnly && grid.IsKeyboardFocusWithin);
            Assert.False(popup.EmptyNotice.IsVisible);
            Assert.Same(history[^1], grid.SelectedItem);
            Assert.Same(history[^1], grid.CurrentItem);
            Assert.True(System.Windows.Input.ApplicationCommands.Copy.CanExecute(null, grid));
            Assert.Equal(text, popup.MessageColumn.OnCopyingCellClipboardContent(grid.SelectedItem));
            Assert.False(grid.BeginEdit());
            var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(history[^1]));
            var message = Assert.Single(FindVisualChildren<TextBlock>(row), block => block.Text == text);
            Assert.Equal(TextWrapping.Wrap, message.TextWrapping);
            Assert.True(row.ActualHeight > grid.MinRowHeight);
            Assert.InRange(row.TranslatePoint(new Point(0, row.ActualHeight), grid).Y, 0, grid.ActualHeight);
            Assert.Same(window.FindResource("ErrorBrush"), message.Foreground);
            if (!dashboard) Assert.Equal(text, window.LatestNotification.Text);
            SaveControlSnapshot(grid, $"notifications-{language}-{(dashboard ? "dashboard" : "legacy")}.png");
            SendFocusedKey(System.Windows.Input.Key.Up);
            Layout();
            var current = history[^2];
            Assert.Same(current, grid.SelectedItem);
            var reading = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(current));
            double top = reading.TranslatePoint(new Point(), grid).Y;
            NotificationMessageUtils.CreateMessage(MessageType.INFO, "New arrival");
            Layout();
            Assert.Same(current, grid.SelectedItem);
            Assert.Equal(top, reading.TranslatePoint(new Point(), grid).Y, 1);
            if (!dashboard) Assert.Equal("New arrival", window.LatestNotification.Text);
            SendFocusedKey(System.Windows.Input.Key.Down);
            Layout();
            Assert.Same(history[^2], grid.SelectedItem);
            PressKey(grid, System.Windows.Input.Key.Escape);
            AssertClosed();
            Open();
            Assert.Same(history[^1], grid.SelectedItem);
            popup.CloseHistory.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AssertClosed();
        }
        finally
        {
            popup.IsOpen = false;
            history.Clear();
            foreach (var entry in previous) history.Add(entry);
        }
    }

    private static void ValidateBattleChartRendering(MainWindow window, string language, bool dashboard)
    {
        int previousMode = window.Analysis.ChartType.SelectedIndex;
        int previousMetric = window.Analysis.Metric.SelectedIndex;
        bool previousTopmost = window.Topmost;
        double previousWidth = window.Width, previousHeight = window.Height;
        double previousMinWidth = window.MinWidth, previousMinHeight = window.MinHeight;
        try
        {
            // Chart rendering needs a known viewport, not the runner's default window size.
            // Minimums also prevent native desktop tracking limits from shrinking this fixture.
            window.MinWidth = 1440;
            window.MinHeight = 800;
            window.Width = 1440;
            window.Height = 800;
            window.Topmost = true;
            window.Activate();
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal(1440d, window.ActualWidth, 1);
            Assert.Equal(800d, window.ActualHeight, 1);
            ValidateBattleChartRenderingCore(window, language, dashboard);
        }
        finally
        {
            window.Analysis.SetBattle(window.DataContext as Battlefield);
            window.Analysis.ChartType.SelectedIndex = previousMode;
            window.Analysis.Metric.SelectedIndex = previousMetric;
            window.MinWidth = previousMinWidth;
            window.MinHeight = previousMinHeight;
            window.Width = previousWidth;
            window.Height = previousHeight;
            window.Topmost = previousTopmost;
            window.UpdateLayout();
        }
    }

    private static void ValidateBattleChartRenderingCore(MainWindow window, string language, bool dashboard)
    {
        List<Player> players = Enumerable.Range(0, 24).Select(i =>
        {
            Player player = CreateTierPerformancePlayer($"Chart sample {i}", i < 12 ? "1" : "2", 300 + i);
            player.AccountWinrate = player.WeightedWinrate = (i < 12 ? 0.35 : 0.30) + i % 12 * 0.025;
            return player;
        }).ToList();
        Battlefield battlefield = new(players.Take(12).ToList(), players.Skip(12).ToList()) { BattleType = "RandomBattle" };
        FrameworkElement panel = dashboard ? window.DashboardView.AnalysisDrawer : window.AnalysisPanel;
        var settings = ApeRadar.Properties.Settings.Default;
        var charts = window.Analysis;
        var winrate = charts.Winrate;
        var kde = charts.Distribution;
        Button toggle = dashboard
            ? Assert.IsType<Button>(FindVisualParent<Button>(window.DashboardView.NavAnalysisText))
            : window.BtnToggleAnalysis;

        // Data arrives while the drawer is closed, as it does for an actual roster load.
        Assert.Equal(6, charts.ChartType.Items.Count);
        charts.SetBattle(battlefield);
        charts.ChartType.SelectedIndex = 0;
        charts.Metric.SelectedIndex = 0;
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
        foreach (string team in new[] { "LabelAllies", "LabelEnemies" })
            Assert.Contains(FindVisualChildren<TextBlock>(panel), label => label.IsVisible && label.Text == (string)window.FindResource(team));
        AssertChartPixels(panel, winrate, dashboard ? "Dashboard winrate" : "Legacy winrate");
        AssertChartPixels(panel, kde, dashboard ? "Dashboard distribution" : "Legacy distribution");
        var tooltip = Assert.IsType<ShipAwareChartTooltip>(winrate.Tooltip);
        var core = Assert.IsAssignableFrom<LiveChartsCore.Chart<LiveChartsCore.SkiaSharpView.Drawing.SkiaSharpDrawingContext>>(winrate.CoreChart);
        Assert.Same(tooltip, core.Tooltip);
        var point = winrate.Series.First().Fetch(core).First();
        Player sample = Assert.IsType<WinratePoint>(point.Context.DataSource).Player;
        string[] PopupText() => PresentationSource.CurrentSources.OfType<PresentationSource>()
            .Select(source => source.RootVisual).OfType<FrameworkElement>()
            .Where(root => root is not Window)
            .SelectMany(root => FindVisualChildren<TextBlock>(root)).Select(label => label.Text).ToArray();
        bool showNames = settings.PlayerNamesVisibility;
        try
        {
            settings.PlayerNamesVisibility = true;
            tooltip.Show(new[] { point }, core);
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Contains(TextUtils.PlayerHeading(sample), PopupText());
            Assert.Null(System.Windows.Input.Mouse.Captured);
            settings.PlayerNamesVisibility = false;
            Assert.DoesNotContain(PopupText(), text => text.Contains(sample.Name));
            tooltip.Show(new[] { point }, core);
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Contains("******", PopupText());
            Assert.DoesNotContain(PopupText(), text => text.Contains(sample.Name));
        }
        finally
        {
            tooltip.Hide();
            settings.PlayerNamesVisibility = showNames;
        }
        AssertSelectorText(charts.Metric);
        AssertSelectorText(charts.ChartType);
        charts.ChartType.IsDropDownOpen = true;
        PressKey(charts.ChartType, System.Windows.Input.Key.Escape);
        Assert.False(charts.ChartType.IsDropDownOpen);
        Assert.True(panel.IsVisible);
        if (dashboard && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("APERADAR_UI_SNAPSHOT_DIR")))
        {
            PumpDispatcher(TimeSpan.FromMilliseconds(900));
            SaveWindowSnapshot(window, $"dashboard-analysis-{language}.png");
        }
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
        AssertChartPixels(panel, winrate, "Reopened winrate");
        AssertChartPixels(panel, kde, "Reopened distribution");
        var density = kde.Series;
        foreach (int mode in new[] { 1, 2, 3, 5, 4 })
        {
            charts.ChartType.SelectedIndex = mode;
            Assert.Equal(mode, settings.WinrateChartType);
            Assert.All(winrate.Series, series => Assert.Equal(mode >= 4, series is LiveChartsCore.SkiaSharpView.LineSeries<WinratePoint>));
            Assert.Same(density, kde.Series);
        }
        AssertChartPixels(panel, winrate, "Line winrate");
        battlefield.Allies[0].AccountWinrate = battlefield.Allies[0].WeightedWinrate = 0;
        battlefield.Enemies[0].AccountWinrate = battlefield.Enemies[0].WeightedWinrate = 1;
        battlefield.Enemies[1].AccountWinrate = battlefield.Enemies[1].WeightedWinrate = -1;
        charts.ChartType.SelectedIndex = 0;
        charts.SetBattle(battlefield);
        window.UpdateLayout();
        AssertChartPixels(panel, winrate, "Reloaded winrate with boundary and missing values");
        AssertChartPixels(panel, kde, "Reloaded distribution with boundary and missing values");
        Assert.Contains("11/12", charts.Coverage.Text);
        int preference = settings.WinrateTypeUsed;
        foreach (var player in players) player.WeightedWinrate = -1;
        charts.Metric.SelectedIndex = 1;
        window.UpdateLayout();
        Assert.Equal(preference, settings.WinrateTypeUsed);
        Assert.True(charts.Empty.IsVisible);
        Assert.False(winrate.IsVisible);
        Assert.False(charts.OpenReplay.IsVisible);
        Assert.Equal(window.FindResource("ChartMissingMetric"), charts.EmptyHint.Text);
        charts.Metric.SelectedIndex = 0;
        window.UpdateLayout();
        AssertChartPixels(panel, winrate, "Account chart after missing weighted data");
        AssertChartPixels(panel, kde, "Account distribution after missing weighted data");

        window.MinWidth = 800;
        window.MinHeight = 500;
        window.Width = 800;
        window.Height = 500;
        window.UpdateLayout();
        Assert.True(charts.Metric.IsVisible && charts.ChartType.IsVisible);
        Assert.True(winrate.ActualHeight > 90 && kde.ActualHeight > 50);
        string style = dashboard ? "Dashboard" : "Legacy";
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("APERADAR_UI_SNAPSHOT_DIR")))
        {
            PumpDispatcher(TimeSpan.FromMilliseconds(450));
            SaveWindowSnapshot(window, $"analysis-{style}-{language}-small.png");
        }

        var scroll = charts.PanelScroll;
        scroll.ScrollToEnd();
        window.UpdateLayout();
        Assert.InRange(kde.TranslatePoint(new Point(0, kde.ActualHeight), panel).Y, 0, panel.ActualHeight + 1);
        scroll.ScrollToHome();
        window.UpdateLayout();
        foreach (var player in players) player.AccountWinrate = -1;
        charts.SetBattle(battlefield);
        window.UpdateLayout();
        Assert.Equal(window.FindResource("ChartMissingAll"), charts.EmptyHint.Text);
        Assert.True(charts.OpenReplay.IsVisible);
        var state = window.RosterStatus;
        var oldState = state.State;
        string oldText = state.Text;
        state.Set(RosterLoadState.Metadata, "Reading");
        window.UpdateLayout();
        Assert.Equal(window.FindResource("RosterStatusMetadata"), charts.EmptyHint.Text);
        Assert.False(charts.OpenReplay.IsVisible);
        state.Set(oldState, oldText);
        charts.SetBattle(null);
        window.UpdateLayout();
        Assert.Empty(winrate.Series);
        Assert.Empty(kde.Series);
        Assert.True(charts.OpenReplay.IsVisible);
        Assert.Equal(window.FindResource("ChartWaitingForBattle"), charts.EmptyHint.Text);
        PressKey(charts.ChartType, System.Windows.Input.Key.Escape);
        window.UpdateLayout();
        Assert.False(panel.IsVisible);
        Assert.True(toggle.IsKeyboardFocusWithin);
    }

    private static void AssertChartPixels(FrameworkElement panel, FrameworkElement chart, string description)
    {
        Window window = Window.GetWindow(panel);
        Assert.True(chart.ActualWidth > 100 && chart.ActualHeight > 50,
            $"{description}: no chart viewport; chart={chart.ActualWidth:F1}x{chart.ActualHeight:F1}, "
            + $"panel={panel.ActualWidth:F1}x{panel.ActualHeight:F1}, window={window.ActualWidth:F1}x{window.ActualHeight:F1}.");
        var liveChart = Assert.IsType<LiveChartsCore.SkiaSharpView.WPF.CartesianChart>(chart);
        int allyPixels = 0, enemyPixels = 0;
        int measured = 0, painted = 0, updated = 0;
        var surface = FindVisualChild<SkiaSharp.Views.WPF.SKElement>(chart);
        var motionCanvas = FindVisualChild<LiveChartsCore.SkiaSharpView.WPF.MotionCanvas>(chart);
        bool? initiallyLoaded = motionCanvas?.IsLoaded;
        string lifecycle = "";
        RoutedEventHandler OnCanvasLoaded = (_, _) => lifecycle += " Loaded";
        Action<LiveChartsCore.Motion.MotionCanvas<LiveChartsCore.SkiaSharpView.Drawing.SkiaSharpDrawingContext>> OnInvalidated = _ => lifecycle += " Invalidated";
        if (motionCanvas != null)
        {
            motionCanvas.Loaded += OnCanvasLoaded;
            motionCanvas.CanvasCore.Invalidated += OnInvalidated;
        }
        LiveChartsCore.Kernel.Events.ChartEventHandler<LiveChartsCore.SkiaSharpView.Drawing.SkiaSharpDrawingContext> OnMeasuring = _ => measured++;
        LiveChartsCore.Kernel.Events.ChartEventHandler<LiveChartsCore.SkiaSharpView.Drawing.SkiaSharpDrawingContext> OnUpdated = _ => updated++;
        void OnPainted(object? sender, SkiaSharp.Views.Desktop.SKPaintSurfaceEventArgs args) => painted++;
        liveChart.Measuring += OnMeasuring;
        liveChart.UpdateFinished += OnUpdated;
        if (surface != null) surface.PaintSurface += OnPainted;
        bool CoreLoaded() => liveChart.CoreChart is LiveChartsCore.Chart<LiveChartsCore.SkiaSharpView.Drawing.SkiaSharpDrawingContext> core && core.IsLoaded;
        string Diagnostic() => $"ally={allyPixels}, enemy={enemyPixels}, windowLoaded={window.IsLoaded}, windowActive={window.IsActive}, "
            + $"topmost={window.Topmost}, panelLoaded={panel.IsLoaded}, panelVisible={panel.IsVisible}, chartLoaded={chart.IsLoaded}, chartVisible={chart.IsVisible}, "
            + $"windowBounds={window.Left:F1},{window.Top:F1},{window.ActualWidth:F1}x{window.ActualHeight:F1}, surfaceVisible={surface?.IsVisible}, "
            + $"viewport={chart.ActualWidth:F1}x{chart.ActualHeight:F1}, source={(PresentationSource.FromVisual(chart) as System.Windows.Interop.HwndSource)?.Handle}, "
            + $"coreLoaded={CoreLoaded()}, canvasValid={liveChart.CoreCanvas?.IsValid}, series={liveChart.Series?.Count()}, "
            + $"measured={measured}, painted={painted}, updated={updated}, surfaceLoaded={surface?.IsLoaded}, surfaceSize={surface?.ActualWidth:F1}x{surface?.ActualHeight:F1}, "
            + $"canvasInitiallyLoaded={initiallyLoaded}, lifecycle={lifecycle}, "
            + $"foreground={NativeMouseInput.DescribeWindow(NativeMouseInput.GetForegroundWindow())}";
        // Observe the current drawing only. Never update the core, reopen the drawer, or reset Series to retry it.
        try
        {
            WaitForUiCondition(() =>
            {
                if (!chart.IsLoaded || !chart.IsVisible || !panel.IsVisible || !CoreLoaded()) return false;
                (allyPixels, enemyPixels) = CountChartPixels(window, chart);
                return allyPixels > 50 && enemyPixels > 50;
            }, TimeSpan.FromSeconds(5), $"{description}: rendered team pixels", Diagnostic, TimeSpan.FromMilliseconds(50));
            Assert.True(allyPixels > 50 && enemyPixels > 50,
                $"{description}: expected both teams to be plotted, found {allyPixels} ally and {enemyPixels} enemy pixels.");
        }
        finally
        {
            liveChart.Measuring -= OnMeasuring;
            liveChart.UpdateFinished -= OnUpdated;
            if (surface != null) surface.PaintSurface -= OnPainted;
            if (motionCanvas != null)
            {
                motionCanvas.Loaded -= OnCanvasLoaded;
                motionCanvas.CanvasCore.Invalidated -= OnInvalidated;
            }
        }
    }

    private static bool MatchesChartColor(Color expected, byte red, byte green, byte blue) =>
        Math.Abs(red - expected.R) <= 16 && Math.Abs(green - expected.G) <= 16 && Math.Abs(blue - expected.B) <= 16;

    private static (int Ally, int Enemy) CountChartPixels(Window window, FrameworkElement chart)
    {
        RenderTargetBitmap bitmap = new((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        int stride = bitmap.PixelWidth * 4;
        byte[] pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        Rect bounds = chart.TransformToAncestor(window).TransformBounds(new Rect(chart.RenderSize));
        // Compare the chart with the roster palette. Allow a small amount of edge antialiasing.
        Color ally = ((SolidColorBrush)window.FindResource("DashboardBlue")).Color;
        Color enemy = ((SolidColorBrush)window.FindResource("DashboardRed")).Color;

        int allyPixels = 0, enemyPixels = 0;
        for (int y = Math.Max(0, (int)bounds.Top); y < Math.Min(bitmap.PixelHeight, (int)bounds.Bottom); y++)
            for (int x = Math.Max(0, (int)bounds.Left); x < Math.Min(bitmap.PixelWidth, (int)bounds.Right); x++)
            {
                int offset = y * stride + x * 4;
                byte blue = pixels[offset], green = pixels[offset + 1], red = pixels[offset + 2];
                if (MatchesChartColor(ally, red, green, blue)) allyPixels++;
                if (MatchesChartColor(enemy, red, green, blue)) enemyPixels++;
            }
        return (allyPixels, enemyPixels);
    }

    private static void PressKey(FrameworkElement target, System.Windows.Input.Key key)
    {
        var source = Assert.IsAssignableFrom<PresentationSource>(PresentationSource.FromVisual(target));
        System.Windows.Input.KeyEventArgs args = new(System.Windows.Input.Keyboard.PrimaryDevice, source,
            Environment.TickCount, key) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(args);
        Assert.True(args.Handled);
        target.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static void OpenHoverPopup(MainWindow window, DataGridRow row, System.Windows.Controls.Primitives.Popup popup, string scenario)
    {
        int opened = 0, closed = 0, activated = 0, deactivated = 0, entered = 0, left = 0, resized = 0;
        EventHandler onOpened = (_, _) => opened++;
        EventHandler onClosed = (_, _) => closed++;
        EventHandler onActivated = (_, _) => activated++;
        EventHandler onDeactivated = (_, _) => deactivated++;
        System.Windows.Input.MouseEventHandler onEntered = (_, _) => entered++;
        System.Windows.Input.MouseEventHandler onLeft = (_, _) => left++;
        SizeChangedEventHandler onResized = (_, _) => resized++;
        popup.Opened += onOpened;
        popup.Closed += onClosed;
        window.Activated += onActivated;
        window.Deactivated += onDeactivated;
        window.SizeChanged += onResized;
        row.MouseEnter += onEntered;
        row.MouseLeave += onLeft;
        Point target = new();
        IInputElement? visualHit = null;
        bool rowHit = false;
        bool activationRequested = false;
        int enteredBeforeTarget = 0;
        bool previousTopmost = window.Topmost;
        var source = PresentationSource.FromVisual(row) as System.Windows.Interop.HwndSource;
        string Diagnostic() => $"IsOpen={popup.IsOpen}, windowActive={window.IsActive}, windowVisible={window.IsVisible}, "
            + $"windowSize={window.ActualWidth:F1}x{window.ActualHeight:F1}, rowLoaded={row.IsLoaded}, rowVisible={row.IsVisible}, "
            + $"rowMouseOver={row.IsMouseOver}, rowSize={row.ActualWidth:F1}x{row.ActualHeight:F1}, "
            + $"cursor={System.Windows.Forms.Cursor.Position}, targetScreen={target}, directlyOver={System.Windows.Input.Mouse.DirectlyOver?.GetType().Name ?? "null"}, "
            + $"visualHit={visualHit?.GetType().Name ?? "null"}, rowHit={rowHit}, mouseCaptured={System.Windows.Input.Mouse.Captured?.GetType().Name ?? "null"}, "
            + $"activationRequested={activationRequested}, sourceHwnd={source?.Handle}, "
            + $"mouseSourceHwnd={(System.Windows.Input.Mouse.PrimaryDevice.ActiveSource as System.Windows.Interop.HwndSource)?.Handle}, "
            + $"foreground={NativeMouseInput.DescribeWindow(NativeMouseInput.GetForegroundWindow())}, targetWindow={NativeMouseInput.DescribeWindow(NativeMouseInput.WindowAt(target))}, "
            + $"placementTargetMatches={ReferenceEquals(popup.PlacementTarget, row)}, opened={opened}, closed={closed}, "
            + $"activated={activated}, deactivated={deactivated}, rowEntered={entered}, enteredBeforeTarget={enteredBeforeTarget}, rowLeft={left}, resized={resized}";
        try
        {
            // Activate once, then establish a fresh input source using real OS mouse moves.
            // SetCursorPos + Mouse.Synchronize can reuse a null source or a cached WPF position.
            // Waiting only pumps the dispatcher; it never reactivates or retries the movement.
            // Keep the real target above the test runner without changing the production window.
            window.Topmost = true;
            activationRequested = window.Activate();
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            WaitForUiCondition(() => window.IsActive && row.IsLoaded && row.IsVisible && source != null &&
                System.Windows.Input.Mouse.Captured == null, TimeSpan.FromSeconds(2), $"{scenario}: input readiness", Diagnostic);
            target = row.PointToScreen(new Point(row.ActualWidth / 2, row.ActualHeight / 2));
            visualHit = window.InputHitTest(window.PointFromScreen(target));
            rowHit = row.InputHitTest(row.PointFromScreen(target)) != null;
            // Layout checks can leave another row's card over the usual header target.
            // Choose an unobscured, non-row point in this test window, then dismiss
            // the old card with real input. Keep the actual row hit-test unchanged.
            Point? neutral = new[]
            {
                row.PointToScreen(new Point(row.ActualWidth / 2, -8)),
                window.MainWindowGrid.PointToScreen(new Point(8, 8)),
                window.MainWindowGrid.PointToScreen(new Point(window.MainWindowGrid.ActualWidth - 8, 8)),
                window.MainWindowGrid.PointToScreen(new Point(8, window.MainWindowGrid.ActualHeight - 8))
            }.Where(point => NativeMouseInput.WindowAt(point) == source!.Handle &&
                FindVisualParent<DataGridRow>(window.InputHitTest(window.PointFromScreen(point)) as DependencyObject) == null)
                .Select(point => (Point?)point).FirstOrDefault();
            Assert.True(neutral.HasValue, $"{scenario}: no unobscured neutral target: {Diagnostic()}");
            NativeMouseInput.MoveTo(neutral!.Value);
            WaitForUiCondition(() => ReferenceEquals(System.Windows.Input.Mouse.PrimaryDevice.ActiveSource, source) &&
                !row.IsMouseOver && !popup.IsOpen, TimeSpan.FromSeconds(2), $"{scenario}: neutral mouse target", Diagnostic);
            Assert.True(source!.Handle == NativeMouseInput.WindowAt(target), $"{scenario}: native target is obscured: {Diagnostic()}");
            enteredBeforeTarget = entered;
            NativeMouseInput.MoveTo(target);
            // Popup layout can re-evaluate mouse hit testing and raise another enter event.
            // Verify real input reached this row, not an internal event count.
            WaitForUiCondition(() => window.IsActive && row.IsMouseOver && entered > enteredBeforeTarget &&
                ReferenceEquals(System.Windows.Input.Mouse.PrimaryDevice.ActiveSource, source),
                TimeSpan.FromSeconds(2), $"{scenario}: real hover target", Diagnostic);
            WaitForUiCondition(() => popup.IsOpen, TimeSpan.FromSeconds(2), $"{scenario}: popup opening", Diagnostic);
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        finally
        {
            window.Topmost = previousTopmost;
            popup.Opened -= onOpened;
            popup.Closed -= onClosed;
            window.Activated -= onActivated;
            window.Deactivated -= onDeactivated;
            window.SizeChanged -= onResized;
            row.MouseEnter -= onEntered;
            row.MouseLeave -= onLeft;
        }
    }

    private static void AssertDashboardHoverFollowsPlayers(MainWindow window, string language)
    {
        var view = window.DashboardView;
        var popup = view.PlayerDetailPopup;
        FrameworkElement child = Assert.IsAssignableFrom<FrameworkElement>(popup.Child);
        bool previousTopmost = window.Topmost;
        Point previousPosition = new();
        double previousHeight = 0;
        try
        {
            window.Topmost = true;
            window.Activate();
            foreach (int index in new[] { 1, 7, 0 })
            {
                DataGridRow row = Assert.IsType<DataGridRow>(view.AlliesGrid.ItemContainerGenerator.ContainerFromIndex(index));
                DashboardPlayerRowViewModel expected = Assert.IsType<DashboardPlayerRowViewModel>(row.Item);
                // This wide fixture can extend beyond a small CI desktop. Use the same
                // visible row center as the initial hover check, rather than its left edge.
                Point target = row.PointToScreen(new Point(row.ActualWidth / 2, row.ActualHeight / 2));
                var source = Assert.IsType<System.Windows.Interop.HwndSource>(PresentationSource.FromVisual(row));
                Assert.Equal(source.Handle, NativeMouseInput.WindowAt(target));
                NativeMouseInput.MoveTo(target);
                WaitForUiCondition(() => row.IsMouseOver, TimeSpan.FromSeconds(2),
                    $"{language} Dashboard hover row {index}", () => HoverExitDiagnostic(row, popup));

                // Check as soon as real input reaches the row, before another 350 ms timer.
                Assert.True(popup.IsOpen);
                Assert.Same(row, popup.PlacementTarget);
                PlayerDetailCardViewModel detail = Assert.IsType<PlayerDetailCardViewModel>(view.PlayerDetailCardContent.DataContext);
                Assert.Same(expected.Player, detail.Player);
                Assert.Equal(System.Windows.Controls.Primitives.PopupAnimation.Fade, popup.PopupAnimation);
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Point position = child.PointToScreen(new Point());
                if (index == 7)
                {
                    // Equal card heights must still yield new native popup coordinates.
                    Assert.Equal(previousHeight, child.ActualHeight, 1);
                    Assert.True(Math.Abs(position.Y - previousPosition.Y) > 2,
                        $"{language} popup stayed at {previousPosition} after moving to row {index}: {position}");
                }
                previousPosition = position;
                previousHeight = child.ActualHeight;
            }
        }
        finally { window.Topmost = previousTopmost; }
    }

    private static void MoveToHoverExitTarget(MainWindow window, DataGridRow row,
        System.Windows.Controls.Primitives.Popup popup, string scenario)
    {
        // A screen corner can still be over another player when this fixture exceeds the desktop.
        // Use the same neutral column-header target as the real hover-entry check instead.
        Assert.Same(window, Window.GetWindow(row));
        Point target = row.PointToScreen(new Point(row.ActualWidth / 2, -8));
        var source = Assert.IsType<System.Windows.Interop.HwndSource>(PresentationSource.FromVisual(row));
        Assert.Equal(source.Handle, NativeMouseInput.WindowAt(target));
        NativeMouseInput.MoveTo(target);
        WaitForUiCondition(() => !row.IsMouseOver && !popup.IsMouseOver && popup.Child?.IsMouseOver != true &&
            FindVisualParent<DataGridRow>(System.Windows.Input.Mouse.DirectlyOver as DependencyObject) == null &&
            ReferenceEquals(System.Windows.Input.Mouse.PrimaryDevice.ActiveSource, source),
            TimeSpan.FromSeconds(2), scenario, () => HoverExitDiagnostic(row, popup));
    }

    private static string HoverExitDiagnostic(DataGridRow row, System.Windows.Controls.Primitives.Popup popup) =>
        $"popupOpen={popup.IsOpen}, rowMouseOver={row.IsMouseOver}, popupMouseOver={popup.IsMouseOver}, "
        + $"popupContentMouseOver={popup.Child?.IsMouseOver}, "
        + $"hoveredRow={FindVisualParent<DataGridRow>(System.Windows.Input.Mouse.DirectlyOver as DependencyObject)?.Item}, "
        + $"directlyOver={System.Windows.Input.Mouse.DirectlyOver?.GetType().Name}, cursor={System.Windows.Forms.Cursor.Position}";

    private static class NativeMouseInput
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct MouseInput
        {
            public int X;
            public int Y;
            public uint Data;
            public uint Flags;
            public uint Time;
            public UIntPtr ExtraInfo;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct Input
        {
            public uint Type;
            public MouseInput Mouse;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct ScreenPoint
        {
            public int X;
            public int Y;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, Input[] inputs, int size);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(ScreenPoint point);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr window, uint flags);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr window, System.Text.StringBuilder text, int count);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, System.Text.StringBuilder text, int count);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        internal static string DescribeWindow(IntPtr window)
        {
            System.Text.StringBuilder title = new(256), type = new(256);
            GetWindowText(window, title, title.Capacity);
            GetClassName(window, type, type.Capacity);
            GetWindowThreadProcessId(window, out uint processId);
            return $"{{hwnd={window}, class={type}, title={title}, pid={processId}, testPid={Environment.ProcessId}}}";
        }

        internal static IntPtr WindowAt(Point screenPoint) => GetAncestor(WindowFromPoint(new ScreenPoint
        {
            X = (int)Math.Round(screenPoint.X),
            Y = (int)Math.Round(screenPoint.Y)
        }), 2); // GA_ROOT

        internal static void MoveTo(Point screenPoint)
        {
            System.Drawing.Rectangle desktop = System.Windows.Forms.SystemInformation.VirtualScreen;
            Assert.True(desktop.Contains((int)Math.Round(screenPoint.X), (int)Math.Round(screenPoint.Y)),
                $"Mouse target {screenPoint} is outside the virtual desktop {desktop}.");
            Input[] inputs =
            {
                new()
                {
                    Type = 0, // INPUT_MOUSE; no button or keyboard input is generated.
                    Mouse = new MouseInput
                    {
                        X = (int)Math.Round((screenPoint.X - desktop.Left) * 65535 / (desktop.Width - 1)),
                        Y = (int)Math.Round((screenPoint.Y - desktop.Top) * 65535 / (desktop.Height - 1)),
                        Flags = 0x0001 | 0x2000 | 0x4000 | 0x8000 // MOVE | MOVE_NOCOALESCE | VIRTUALDESK | ABSOLUTE
                    }
                }
            };
            uint accepted = SendInput(1, inputs, System.Runtime.InteropServices.Marshal.SizeOf<Input>());
            Assert.True(accepted == 1, $"SendInput mouse move failed: accepted={accepted}, Win32 error={System.Runtime.InteropServices.Marshal.GetLastWin32Error()}.");
        }
    }

    private static void WaitForUiCondition(Func<bool> condition, TimeSpan timeout, string scenario, Func<string> diagnostic, TimeSpan? pollInterval = null)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (elapsed.Elapsed >= timeout)
                Assert.Fail($"{scenario} timed out after {elapsed.Elapsed.TotalMilliseconds:F0} ms: {diagnostic()}");
            PumpDispatcher(pollInterval ?? TimeSpan.FromMilliseconds(20));
        }
    }

    private static void PumpDispatcher(TimeSpan duration)
    {
        // Evaluate assertions outside a dispatcher callback. A failed check should unwind
        // the test, and an idle WPF queue must still wake up for the next deadline.
        System.Windows.Threading.DispatcherFrame frame = new();
        using var timer = new System.Threading.Timer(_ => frame.Continue = false, null, duration, Timeout.InfiniteTimeSpan);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static void AssertFullDashboardRosterVisible(MainWindow window)
    {
        foreach (DataGrid grid in new[] { window.DashboardView.AlliesGrid, window.DashboardView.EnemiesGrid })
        {
            ScrollViewer scroll = Assert.IsType<ScrollViewer>(FindVisualChild<ScrollViewer>(grid));
            Assert.Equal(12, grid.Items.Count);
            Assert.Equal(Visibility.Collapsed, scroll.ComputedVerticalScrollBarVisibility);
            Assert.True(scroll.ScrollableHeight <= 0.5, $"12 rows need {scroll.ScrollableHeight} extra DIP at {window.Width}x{window.Height}");
            DataGridRow last = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(11));
            Rect lastBounds = last.TransformToAncestor(grid).TransformBounds(new Rect(last.RenderSize));
            Assert.True(lastBounds.Bottom <= grid.ActualHeight + 0.5, $"Twelfth row clipped at {window.Width}x{window.Height}");
            AssertDataGridCellContentsStayInside(grid, window.Width, window.Height);
        }
    }

    private static void AssertDashboardSkillLabels(MainWindow window, string language)
    {
        string[] expected = language == "zh-cn"
            ? new[] { "较差", "偏低", "平均", "良好", "很好", "优秀", "顶尖", "超级顶尖" }
            : new[] { "Bad", "Below average", "Average", "Good", "Very good", "Great", "Unicum", "Super unicum" };
        TextBlock[] labels = FindVisualChildren<TextBlock>(window.DashboardView.AlliesGrid)
            .Where(text => text.Name == "PerformanceLabel" && text.IsVisible).ToArray();
        Assert.All(expected, grade => Assert.Contains(labels, text => text.Text == grade));
        Assert.All(labels, label =>
        {
            Assert.False(int.TryParse(label.Text, out _));
            Assert.True(label.ActualHeight + 0.5 >= label.DesiredSize.Height, $"Skill label '{label.Text}' is clipped.");
        });
        Assert.Contains(FindVisualChildren<TextBlock>(window.DashboardView.EnemiesGrid),
            text => text.Name == "PerformanceLabel" && text.Text == "—");

        foreach (DataGrid grid in new[] { window.DashboardView.AlliesGrid, window.DashboardView.EnemiesGrid })
        {
            TextBlock[] icons = FindVisualChildren<TextBlock>(grid).Where(text => text.Name == "LegacyPerformanceIcon").ToArray();
            Assert.Contains(icons, icon => icon.IsVisible);
            Assert.Contains(icons, icon => !icon.IsVisible);
            var centers = FindVisualChildren<TextBlock>(grid)
                .Where(text => text.Name == "PerformanceLabel" && text.IsVisible)
                .Select(label => label.TranslatePoint(new Point(label.ActualWidth / 2, 0), grid).X).ToArray();
            Assert.True(centers.Max() - centers.Min() <= 0.5,
                $"{grid.Name}: skill label centers range from {centers.Min()} to {centers.Max()} DIP.");
        }
    }

    private static void AssertSelectorText(ComboBox combo)
    {
        combo.ApplyTemplate();
        ContentPresenter presenter = Assert.IsType<ContentPresenter>(combo.Template.FindName("SelectionContent", combo));
        string expected = combo.SelectedItem switch
        {
            ListItem item => item.Content.ToString() ?? "",
            ComboBoxItem item => item.Content.ToString() ?? "",
            HistoryFilterOption item => item.Display,
            _ => combo.SelectedItem?.ToString() ?? ""
        };
        Assert.Contains(FindVisualChildren<TextBlock>(presenter), text => text.Text == expected);
        combo.Focus();
        Assert.True(combo.IsKeyboardFocusWithin);
        combo.IsDropDownOpen = true;
        combo.UpdateLayout();
        Assert.True(combo.IsDropDownOpen);
        combo.IsDropDownOpen = false;
    }

    private static void SetDashboardViewport(MainWindow window, double width, double height)
    {
        // Native tracking limits can otherwise silently test a smaller viewport on CI.
        window.MinWidth = width;
        window.MinHeight = height;
        window.Width = width;
        window.Height = height;
        if (!window.IsVisible) return;
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Assert.Equal(width, window.ActualWidth, 1);
        Assert.Equal(height, window.ActualHeight, 1);
    }

    private static void ValidateDashboardScaling(MainWindow window, string language)
    {
        FrameworkElement root = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        Transform previous = root.LayoutTransform;
        try
        {
            foreach ((int width, int height) in new[] { (1280, 720), (1366, 768), (1440, 900), (1536, 864), (1600, 900), (1920, 1080) })
                foreach (double scale in new[] { 1d, 1.25, 1.5, 2 })
                {
                    SetDashboardViewport(window, width, height);
                    root.LayoutTransform = new ScaleTransform(scale, scale);
                    window.UpdateLayout();
                    window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    var view = window.DashboardView;
                    Assert.True(view.AlliesGrid.ActualHeight >= 46, $"No readable row: {width}x{height}/{scale}");
                    Assert.Equal(view.AlliesGrid.RowHeight, view.EnemiesGrid.RowHeight);
                    Assert.True(view.AllyContextColumn.ActualWidth >= 80);
                    Assert.True(view.AllyShipColumn.ActualWidth >= 180);
                    AssertDashboardColumnsFit(window);
                    if (scale == 1 && width >= 1366)
                    {
                        foreach (DataGrid grid in new[] { view.AlliesGrid, view.EnemiesGrid })
                            Assert.True(FindVisualChild<ScrollViewer>(grid)!.ScrollableWidth <= 1,
                                $"{language} skill column clipped at {width}x{height}");
                    }
                    Assert.True(view.HelpNavButton.IsVisible);
                    Assert.True(view.UpdateNavButton.IsVisible);
                    Assert.True(view.DataSourceButton.IsVisible);
                    Assert.True(view.GamePathButton.IsVisible);
                    AssertElementsDoNotOverlap(window, view.DataSourceButton, view.GamePathButton, width, height);
                    AssertElementsDoNotOverlap(window, view.GamePathButton, view.HeaderActions, width, height);
                    var right = (FrameworkElement)(view.SortCaption.IsVisible ? view.SortCaption : view.SortCombo);
                    double namesEnd = view.ShowPlayerNames.TranslatePoint(new Point(view.ShowPlayerNames.ActualWidth, 0), view).X;
                    Assert.True(right.TranslatePoint(new Point(0, 0), view).X - namesEnd >= 8,
                        $"Name visibility touches sorting at {width}x{height}/{scale}.");
                    if (view.DetailHint.IsVisible)
                    {
                        AssertElementsDoNotOverlap(window, view.DetailHint, right, width, height);
                        AssertElementsDoNotOverlap(window, view.DetailHint, view.ShowPlayerNames, width, height);
                        var natural = new TextBlock { Text = view.DetailHint.Text, FontSize = view.DetailHint.FontSize,
                            FontFamily = view.DetailHint.FontFamily };
                        natural.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        Assert.True(view.DetailHint.ActualWidth >= natural.DesiredSize.Width - 1,
                            $"Pin hint cut off at {width}x{height}/{scale}.");
                    }
                    Assert.NotEmpty(System.Windows.Automation.AutomationProperties.GetName(view.SortCombo));
                    Assert.NotEmpty(System.Windows.Automation.AutomationProperties.GetName(view.HelpNavButton));
                    Rect help = view.HelpNavButton.TransformToAncestor(view).TransformBounds(new Rect(view.HelpNavButton.RenderSize));
                    Assert.InRange(help.Right, 0, view.SidebarColumn.ActualWidth + 0.5);
                    Button settings = Assert.IsType<Button>(FindVisualParent<Button>(view.NavSettingsText));
                    Rect settingsBounds = settings.TransformToAncestor(view).TransformBounds(new Rect(settings.RenderSize));
                    Rect sessionBounds = view.CompactSessionButton.TransformToAncestor(view).TransformBounds(new Rect(view.CompactSessionButton.RenderSize));
                    if (view.CompactSessionButton.IsVisible) Assert.True(settingsBounds.Bottom <= sessionBounds.Top + 0.5);
                    FrameworkElement title = Assert.IsAssignableFrom<FrameworkElement>(((Grid)VisualTreeHelper.GetParent(view.AllyAll.Parent)).Children[0]);
                    AssertElementsDoNotOverlap(window, title, view.AllyAll, width, height);
                    DataGridRow row = Assert.IsType<DataGridRow>(view.AlliesGrid.ItemContainerGenerator.ContainerFromIndex(0));
                    FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(view.AllyContextColumn.GetCellContent(row));
                    TextBlock number = Assert.Single(FindVisualChildren<TextBlock>(content), t => t.Text == "60.0%");
                    Assert.True(number.FontSize >= 14);
                    Assert.True(number.ActualWidth + 0.5 >= number.DesiredSize.Width);
                    AssertDataGridCellContentsStayInside(view.AlliesGrid, width, height);
                    AssertDataGridCellContentsStayInside(view.EnemiesGrid, width, height);
                    AssertDashboardSummaryLayout(window);
                    if (scale == 1 && height >= 900)
                    {
                        AssertFullDashboardRosterVisible(window);
                        AssertDashboardSkillLabels(window, language);
                    }
                    SaveWindowSnapshot(window, $"dashboard-{language}-{width}x{height}-{scale.ToString("0.##", CultureInfo.InvariantCulture)}x.png");
                }
        }
        finally { root.LayoutTransform = previous; }
    }

    private static void AssertDashboardWatchIdentity(MainWindow window, DataGridRow row)
    {
        var player = ((DashboardPlayerRowViewModel)row.Item).Player;
        TextBlock name = Assert.Single(FindVisualChildren<TextBlock>(row), text => text.Name == "PlayerName");
        TextBlock tier = Assert.Single(FindVisualChildren<TextBlock>(row), text => text.Name == "PlayerShipTier");
        TextBlock ship = Assert.Single(FindVisualChildren<TextBlock>(row), text => text.Name == "PlayerShipName");
        Border notesHost = Assert.Single(FindVisualChildren<Border>(row), border => border.Name == "NoteTagsHost");
        NoteTagsControl note = Assert.IsType<NoteTagsControl>(notesHost.Child);
        Size noteSize = note.RenderSize;
        double rowHeight = row.ActualHeight;
        Assert.Equal(window.FontFamily.Source, name.FontFamily.Source);
        Assert.Equal(FontWeights.Normal, name.FontWeight);
        Assert.Equal(15, name.FontSize);
        Assert.Contains(name.Inlines.OfType<System.Windows.Documents.Run>(), run => run.Text == " ★");
        WatchStatus priorWatch = player.WatchStatus;
        bool priorMark = player.IsCustomMarked;
        try
        {
            foreach ((WatchStatus status, string color) in new[]
            {
                (WatchStatus.POSITIVE, "#FFA00DC5"), (WatchStatus.NEGTIVE, "#FFFE0E00"), (WatchStatus.CHEATER, "#FFFF96CA")
            })
            {
                player.WatchStatus = status;
                window.UpdateLayout();
                Assert.Equal(color, name.Foreground.ToString());
                Assert.Equal(color, tier.Foreground.ToString());
                Assert.Equal(color, ship.Foreground.ToString());
                Assert.DoesNotContain(name.Inlines.OfType<System.Windows.Documents.Run>(), run => run.Text.Contains('⚠'));
                Assert.Equal(noteSize, note.RenderSize);
                Assert.Equal(rowHeight, row.ActualHeight);
                SaveWindowSnapshot(window, $"dashboard-watch-{CultureInfo.CurrentUICulture.Name.ToLowerInvariant()}-{status}.png");
            }
            player.WatchStatus = WatchStatus.NONE;
            player.IsCustomMarked = false;
            window.UpdateLayout();
            Assert.Equal(window.DashboardView.FindResource("DashboardText").ToString(), name.Foreground.ToString());
            Assert.Equal(window.DashboardView.FindResource("DashboardMuted").ToString(), ship.Foreground.ToString());
            Assert.DoesNotContain(name.Inlines.OfType<System.Windows.Documents.Run>(), run => run.Text.Contains('★'));
        }
        finally
        {
            player.WatchStatus = priorWatch;
            player.IsCustomMarked = priorMark;
            window.UpdateLayout();
        }
    }

    private static void AssertDashboardSummaryLayout(MainWindow window)
    {
        var view = window.DashboardView;
        Assert.InRange(view.ComparisonCard.ActualHeight, DashboardLayout.SummaryHeight - 1, DashboardLayout.SummaryHeight + 1);
        TextBlock[] texts = FindVisualChildren<TextBlock>(view.ComparisonPanel).Where(text => text.IsVisible).ToArray();
        TextBlock[] values = texts.Where(text => text.Name is "AllyAverage" or "EnemyAverage" or "ComparisonDifference").ToArray();
        TextBlock[] differences = values.Where(text => text.Name == "ComparisonDifference").ToArray();
        Assert.Equal(12, values.Length);
        Assert.Equal(4, differences.Length);
        Assert.All(differences, difference =>
        {
            string brush = difference.Text[0] switch
            {
                '+' => "DashboardBlue",
                '−' => "DashboardRed",
                _ => "DashboardMuted"
            };
            Assert.Equal(view.FindResource(brush), difference.Foreground);
        });
        foreach (TextBlock text in texts)
        {
            Rect bounds = text.TransformToAncestor(view.ComparisonPanel).TransformBounds(new Rect(text.RenderSize));
            Assert.InRange(bounds.Left, -0.5, view.ComparisonPanel.ActualWidth + 0.5);
            Assert.InRange(bounds.Right, -0.5, view.ComparisonPanel.ActualWidth + 0.5);
            Assert.InRange(bounds.Top, -0.5, view.ComparisonPanel.ActualHeight + 0.5);
            Assert.InRange(bounds.Bottom, -0.5, view.ComparisonPanel.ActualHeight + 0.5);
        }
        foreach (TextBlock value in values)
        {
            var formatted = new FormattedText(value.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(value.FontFamily, value.FontStyle, value.FontWeight, value.FontStretch), value.FontSize,
                value.Foreground, VisualTreeHelper.GetDpi(value).PixelsPerDip);
            Assert.True(value.ActualWidth + 0.5 >= formatted.WidthIncludingTrailingWhitespace,
                $"Summary value '{value.Text}' is clipped at {view.ActualWidth} DIP.");
        }
    }

    private static void AssertHiddenStatsNoticeThreshold(MainWindow window, Battlefield battlefield)
    {
        Player[] allies = battlefield.Allies.ToArray(), enemies = battlefield.Enemies.ToArray();
        bool[] original = allies.Concat(enemies).Select(player => player.IsHidden).ToArray();
        var view = window.DashboardView;
        Rect roster = view.RosterTeamsGrid.TransformToAncestor(view).TransformBounds(new Rect(view.RosterTeamsGrid.RenderSize));
        double rowHeight = view.AlliesGrid.RowHeight;
        try
        {
            foreach ((int allyHidden, int enemyHidden) in new[] {(3, 3), (4, 3), (3, 4), (4, 4)})
            {
                for (int i = 0; i < allies.Length; i++) allies[i].IsHidden = i < allyHidden;
                for (int i = 0; i < enemies.Length; i++) enemies[i].IsHidden = i < enemyHidden;
                window.Dashboard.Update(battlefield, true, window.Dashboard.Metadata);
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Equal(allyHidden > 3 ? Visibility.Visible : Visibility.Collapsed, view.AllyHiddenStatsNotice.Visibility);
                Assert.Equal(enemyHidden > 3 ? Visibility.Visible : Visibility.Collapsed, view.EnemyHiddenStatsNotice.Visibility);
                Assert.Equal(roster, view.RosterTeamsGrid.TransformToAncestor(view).TransformBounds(new Rect(view.RosterTeamsGrid.RenderSize)));
                Assert.Equal(rowHeight, view.AlliesGrid.RowHeight);
                AssertDashboardSummaryLayout(window);
            }
        }
        finally
        {
            int index = 0;
            foreach (Player player in allies.Concat(enemies)) player.IsHidden = original[index++];
            window.Dashboard.Update(battlefield, true, window.Dashboard.Metadata);
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
    }

    private static void AssertShipTypeIconsRefreshWithoutReload(MainWindow window, string language)
    {
        string expectedTooltip = language == "zh-cn" ? "巡洋舰" : "Cruiser";
        ShipTypeIconBadge[] icons = FindVisualChildren<ShipTypeIconBadge>(window)
            .Where(badge => Equals(badge.ToolTip, expectedTooltip))
            .ToArray();
        Assert.NotEmpty(icons);
        Assert.All(icons, badge =>
        {
            Assert.Equal(Visibility.Visible, badge.Visibility);
            Assert.Equal(20, badge.Width);
            SolidColorBrush background = Assert.IsType<SolidColorBrush>(badge.Background);
            Assert.Equal(0, background.Color.A);
            Assert.Equal(new Thickness(0), badge.BorderThickness);
            Assert.NotNull(badge.IconSource);

            PlayerRosterRowViewModel row = Assert.IsType<PlayerRosterRowViewModel>(badge.DataContext);
            SolidColorBrush tint = Assert.IsType<SolidColorBrush>(badge.TintBrush);
            if (row.Player.Relation is "0" or "1")
                Assert.True(tint.Color.G > tint.Color.R && tint.Color.G > tint.Color.B);
            else
                Assert.True(tint.Color.R > tint.Color.G && tint.Color.R > tint.Color.B);

            Panel shipLine = Assert.IsAssignableFrom<Panel>(VisualTreeHelper.GetParent(badge));
            Assert.Equal(1, shipLine.Children.IndexOf(badge));
            TextBlock shipName = Assert.IsType<TextBlock>(shipLine.Children[0]);
            Rect shipNameBounds = shipName.TransformToAncestor(shipLine).TransformBounds(new Rect(shipName.RenderSize));
            Rect iconBounds = badge.TransformToAncestor(shipLine).TransformBounds(new Rect(badge.RenderSize));
            Assert.InRange(iconBounds.Left - shipNameBounds.Right, 4, 6);
            Assert.InRange(shipNameBounds.Left, -1, shipLine.ActualWidth);
            Assert.InRange(iconBounds.Right, 20, shipLine.ActualWidth + 1);
        });

        ApeRadar.Properties.Settings.Default.ShowShipTypeIcon = false;
        Assert.All(icons, badge =>
        {
            Assert.Equal(Visibility.Collapsed, badge.Visibility);
            Assert.Null(badge.IconSource);
        });

        ApeRadar.Properties.Settings.Default.ShowShipTypeIcon = true;
        Assert.All(icons, badge =>
        {
            Assert.Equal(Visibility.Visible, badge.Visibility);
            Assert.NotNull(badge.IconSource);
        });
    }

    private static Player CreateTierPerformancePlayer(string name, string relation, int accountId)
    {
        return new Player(name, accountId.ToString(CultureInfo.InvariantCulture), Server.ASIA, WatchStatus.NONE)
        {
            Relation = relation,
            ShipName = "Sample ship",
            ShipType = "Cruiser",
            ShipTier = 11,
            Battles = 5_000,
            AccountWinrate = 0.60,
            AvgExpPerBattle = 2_500,
            WeightedWinrate = 0.55,
            ShipBattles = 13_850,
            ShipWinrate = 0.5619,
            ShipAvgDmgPerBattle = 136_869,
            ShipAvgExpPerBattle = 2_500,
            PR = 1_700,
            ShipPR = 1_250,
            TierBattles = 13_850,
            TierWinrate = 0.5833,
            TierPR = 1_480,
            IsTierSampleSmall = true,
            TierReferenceMin = 10,
            TierReferenceMax = 11,
            TierReferenceBattles = 420,
            TierReferenceWinrate = 0.535,
            TierReferencePR = 1_320,
            HasTierReference = true,
            MostPlayedTier = 5,
            MostPlayedTierBattles = 4_000,
            MostPlayedTierShare = 0.80,
            IsLowTierBiased = true,
        };
    }

    private static void AssertRosterScrollBehavior(DataGrid dataGrid, ScrollViewer scrollViewer)
    {
        var headers = FindVisualChild<System.Windows.Controls.Primitives.DataGridColumnHeadersPresenter>(dataGrid);
        double requiredHeight = dataGrid.Items.Count * dataGrid.RowHeight
            + (headers?.ActualHeight ?? 0)
            + dataGrid.BorderThickness.Top
            + dataGrid.BorderThickness.Bottom
            + 1;
        Visibility expected = dataGrid.ActualHeight + 0.5 >= requiredHeight
            ? Visibility.Collapsed
            : Visibility.Visible;

        Assert.True(scrollViewer.ComputedVerticalScrollBarVisibility == expected,
            $"Roster scrollbar should be {expected} when the grid has {dataGrid.ActualHeight:F1} DIP for {requiredHeight:F1} DIP of rows.");
    }

    private static void AssertLegacyScrollPosition(MainWindow window, string language)
    {
        void Layout()
        {
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        var allies = Assert.IsType<ScrollViewer>(FindVisualChild<ScrollViewer>(window.DataGridAlliesList));
        var enemies = Assert.IsType<ScrollViewer>(FindVisualChild<ScrollViewer>(window.DataGridEnemiesList));
        Assert.True(allies.ScrollableWidth > 60 && enemies.ScrollableWidth > 60);
        allies.ScrollToHorizontalOffset(40);
        enemies.ScrollToHorizontalOffset(60);
        Layout();
        window.RefreshDataGridColumns(mirrored: false);
        Layout();
        Assert.Equal(40, allies.HorizontalOffset, 1);
        Assert.Equal(60, enemies.HorizontalOffset, 1);

        window.RefreshDataGridColumns(mirrored: true);
        Layout();
        Assert.Equal(40, allies.HorizontalOffset, 1);
        Assert.Equal(enemies.ScrollableWidth, enemies.HorizontalOffset, 1);
        SaveWindowSnapshot(window, $"main-{language}-mirrored-small.png");
        enemies.ScrollToHorizontalOffset(40);
        Layout();
        window.RefreshDataGridColumns(mirrored: true);
        Layout();
        Assert.Equal(40, enemies.HorizontalOffset, 1);

        // If the grid still overflows, keep the user's position as it resizes.
        window.Width = 960;
        Layout();
        Assert.True(enemies.ScrollableWidth > 41);
        Assert.Equal(40, enemies.HorizontalOffset, 1);
        window.Width = 800;
        Layout();
        Assert.Equal(40, enemies.HorizontalOffset, 1);

        // Hosted desktops can cap window tracking below 1366. Verify that the
        // grid actually fits before testing whether the mirrored edge follows.
        double minimum = window.MinWidth;
        window.MinWidth = window.Width = 1366;
        Layout();
        Assert.Equal(1366, window.ActualWidth, 1);
        Assert.InRange(enemies.ScrollableWidth, 0, 1);
        window.MinWidth = minimum;
        window.Width = 960;
        Layout();
        window.Width = 800;
        Layout();
        Assert.Equal(enemies.ScrollableWidth, enemies.HorizontalOffset, 1);
        window.RefreshDataGridColumns(mirrored: false);
        Layout();
        Assert.Equal(0, enemies.HorizontalOffset, 1);
    }

    private static void AssertLegacyMetricWidths(DataGrid grid)
    {
        var values = FindVisualChildren<TextBlock>(grid)
            .Where(t => t.IsVisible && t.DataContext is MetricItemViewModel metric && t.Text == metric.DisplayValue)
            .ToArray();
        Assert.NotEmpty(values);
        foreach (var value in values)
        {
            var measured = new FormattedText(value.Text, CultureInfo.CurrentCulture, value.FlowDirection,
                new Typeface(value.FontFamily, value.FontStyle, value.FontWeight, value.FontStretch),
                value.FontSize, value.Foreground, null, TextOptions.GetTextFormattingMode(value),
                VisualTreeHelper.GetDpi(value).PixelsPerDip);
            double width = Math.Min(value.ActualWidth, System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(value).Width);
            Assert.True(width + 1 >= measured.Width,
                $"Legacy metric '{value.Text}' needs {measured.Width:0.#} DIP but has {width:0.#} in {grid.Name}.");
        }
    }

    private static void AssertDataGridCellContentsStayInside(DataGrid dataGrid, double width, double height)
    {
        foreach (DataGridCell cell in FindVisualChildren<DataGridCell>(dataGrid).Where(x => x.IsVisible && x.ActualWidth > 0))
        {
            foreach (FrameworkElement content in FindVisualChildren<FrameworkElement>(cell)
                         .Where(x => x is TextBlock or Image && x.IsVisible && x.ActualWidth > 0))
            {
                Rect bounds = content.TransformToAncestor(cell).TransformBounds(new Rect(content.RenderSize));
                Assert.True(bounds.Left >= -1 && bounds.Right <= cell.ActualWidth + 1,
                    $"{content.GetType().Name} '{(content as TextBlock)?.Text}' escapes roster column {cell.Column?.DisplayIndex} " +
                    $"at {width}x{height}: {bounds} outside width {cell.ActualWidth:0.##}.");
                Assert.True(bounds.Top >= -1 && bounds.Bottom <= cell.ActualHeight + 1,
                    $"{content.GetType().Name} '{(content as TextBlock)?.Text}' is vertically clipped in roster column {cell.Column?.DisplayIndex} " +
                    $"at {width}x{height}: {bounds} outside height {cell.ActualHeight:0.##}.");
                if (content is TextBlock text && text.TextTrimming == TextTrimming.None)
                {
                    Assert.True(text.DesiredSize.Height <= cell.ActualHeight + 1,
                        $"Text '{text.Text}' needs {text.DesiredSize.Height:0.##} DIP but the cell provides {cell.ActualHeight:0.##} DIP.");
                }
            }
        }
    }

    private static void ValidateShipTypePresentation(string language)
    {
        bool previous = ApeRadar.Properties.Settings.Default.ShowShipTypeIcon;
        try
        {
            ApeRadar.Properties.Settings.Default.ShowShipTypeIcon = false;
            ShipTypeIconBadge badge = new() { ShipType = "cruiser" };
            Assert.Equal(Visibility.Collapsed, badge.Visibility);
            Assert.Null(badge.IconSource);
            Assert.Null(ShipTypePresentation.GetIcon("Unknown"));
            foreach (string shipType in new[] { "AirCarrier", "Battleship", "Cruiser", "Destroyer", "Submarine" })
            {
                ImageSource icon = Assert.IsAssignableFrom<ImageSource>(ShipTypePresentation.GetIcon(shipType));
                Assert.True(icon.IsFrozen);
                Assert.Same(icon, ShipTypePresentation.GetIcon(shipType));
            }

            ApeRadar.Properties.Settings.Default.ShowShipTypeIcon = true;
            Assert.Equal(Visibility.Visible, badge.Visibility);
            Assert.Same(ShipTypePresentation.GetIcon("Cruiser"), badge.IconSource);
            Assert.Equal(ShipTypePresentation.GetDisplayName("Cruiser"), badge.ToolTip);
            Assert.Equal(language == "zh-cn" ? "巡洋舰" : "Cruiser", ShipTypePresentation.GetDisplayName("Cruiser"));

            ShipRelationBrushConverter converter = new();
            SolidColorBrush ally = Assert.IsType<SolidColorBrush>(converter.Convert("1", typeof(Brush), null!, CultureInfo.InvariantCulture));
            SolidColorBrush enemy = Assert.IsType<SolidColorBrush>(converter.Convert("2", typeof(Brush), null!, CultureInfo.InvariantCulture));
            Assert.True(ally.Color.G > ally.Color.R);
            Assert.True(enemy.Color.R > enemy.Color.G);
        }
        finally
        {
            ApeRadar.Properties.Settings.Default.ShowShipTypeIcon = previous;
        }
    }

    private static void ValidateNoteEditor(string language)
    {
        string previous = ApeRadar.Properties.Settings.Default.NoteQuickOptions;
        try
        {
            ApeRadar.Properties.Settings.Default.NoteQuickOptions = "";
            NoteEditWindow window = new("ExamplePlayer");
            window.Show();
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            Assert.Equal(4, window.QuickOptionsPanel.Children.Count);
            Assert.All(window.QuickOptionsPanel.Children.OfType<Button>(), button => Assert.True(button.ActualHeight >= 28));
            Assert.Equal(Visibility.Collapsed, window.QuickOptionsEditor.Visibility);
            SaveWindowSnapshot(window, $"note-editor-{language}.png");
            window.Close();
        }
        finally
        {
            ApeRadar.Properties.Settings.Default.NoteQuickOptions = previous;
        }
    }

    private static void ValidateConfigWindowLayout(string language)
    {
        ConfigWindow window = new(initializeRuntime: false)
        {
            WindowState = WindowState.Normal,
            ShowInTaskbar = false
        };
        window.ConfigTabs.SelectedIndex = window.ConfigTabs.Items.Count - 1;
        window.ComboBoxAPIType.SelectedIndex = 0;
        window.ComboBoxMainInterfaceStyle.SelectedValue = "Dashboard";
        window.ComboBoxSoftwareUpdateChannel.SelectedValue = SoftwareReleaseSelector.StableSettingValue;
        window.NavigateTo(SettingsDestination.DataSource);
        window.Show();
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Assert.Same(window.AdvancedSettingsTab, window.ConfigTabs.SelectedItem);
        Assert.True(window.ComboBoxAPIType.IsKeyboardFocusWithin, $"{language}: initial settings destination was not focused");
        window.ConfigTabs.SelectedIndex = 0;
        window.UpdateLayout();
        TextBlock version = Assert.Single(FindVisualChildren<TextBlock>(window), text => text.Inlines.OfType<System.Windows.Documents.Run>()
            .Any(run => run.GetBindingExpression(System.Windows.Documents.Run.TextProperty)?.ParentBinding.Path?.Path == "SoftwareDate"));
        Rect versionEnd = version.Inlines.OfType<System.Windows.Documents.Run>().Last().ContentEnd
            .GetCharacterRect(System.Windows.Documents.LogicalDirection.Backward);
        Assert.False(versionEnd.IsEmpty);
        Assert.InRange(versionEnd.Right, 0, version.ActualWidth + 1);
        Assert.InRange(versionEnd.Bottom, 0, version.ActualHeight + 1);
        window.ConfigTabs.SelectedIndex = window.ConfigTabs.Items.Count - 1;
        Assert.Equal(2, window.ComboBoxSoftwareUpdateChannel.Items.Count);
        window.ConfigTabs.SelectedItem = window.GeneralSettingsTab;
        window.UpdateLayout();
        Assert.True(window.ComboBoxSoftwareUpdateChannel.IsVisible);
        window.ConfigTabs.SelectedItem = window.AppearanceSettingsTab;
        window.UpdateLayout();
        Assert.True(window.ComboBoxMainInterfaceStyle.IsVisible);
        Assert.True(window.ChkBoxShowTierPerformanceStats.IsVisible);
        window.ConfigTabs.SelectedIndex = 5;
        window.UpdateLayout();
        Assert.False(window.BtnDefault.IsEnabled);
        window.ConfigTabs.SelectedItem = window.WinrateSettingsTab;
        window.ApplyDefaultsForSelectedPage();
        window.ConfigTabs.SelectedIndex = 1;
        bool persistedIconSetting = ApeRadar.Properties.Settings.Default.ShowShipTypeIcon;
        string persistedDensity = ApeRadar.Properties.Settings.Default.RosterDisplayDensity;
        bool persistedLegacyTag = ApeRadar.Properties.Settings.Default.ShowLegacyPerformanceTag;
        string persistedPerformanceMetric = ApeRadar.Properties.Settings.Default.RosterPerformanceMetric;
        try
        {
            ApeRadar.Properties.Settings.Default.ShowShipTypeIcon = false;
            ApeRadar.Properties.Settings.Default.RosterDisplayDensity = "Comfortable";
            ApeRadar.Properties.Settings.Default.ShowLegacyPerformanceTag = true;
            ApeRadar.Properties.Settings.Default.RosterPerformanceMetric = "Winrate";
            window.ChkBoxShowShipTypeIcon.IsChecked = false;
            window.ComboBoxRosterDisplayDensity.SelectedValue = "Comfortable";
            window.ComboBoxTagVisibility.SelectedIndex = 1;
            window.ComboBoxRosterPerformanceMetric.SelectedValue = "Winrate";
            window.ApplyDefaultsForSelectedPage();
            Assert.True(window.ChkBoxShowShipTypeIcon.IsChecked);
            Assert.Equal("Standard", window.ComboBoxRosterDisplayDensity.SelectedValue);
            Assert.Equal(2, window.ComboBoxTagVisibility.SelectedIndex);
            Assert.Equal(Visibility.Collapsed, window.BadgePreview.Visibility);
            Assert.Contains("PR 1920", window.SkillPreviewValue.Text);
            window.ComboBoxTagVisibility.SelectedIndex = 0;
            Assert.Equal(Visibility.Visible, window.BadgePreview.Visibility);
            Assert.Equal(1, window.BadgePreview.Opacity);
            window.ComboBoxTagVisibility.SelectedIndex = 1;
            Assert.Equal(0.55, window.BadgePreview.Opacity);
            window.TxtUnicumIcon.Text = "★";
            Assert.Equal("★", window.BadgePreview.Text);
            window.TxtUnicumWinrateThreshold.Text = "90";
            Assert.Equal(window.FindResource("SampleWithoutBadge"), window.BadgePreview.Text);
            Assert.Equal(1, window.BadgePreview.Opacity);
            window.TxtApeWinrateThreshold.Text = "70";
            Assert.Equal(window.TxtApeIcon.Text, window.BadgePreview.Text);
            window.TxtApeWinrateThreshold.Text = "47";
            window.TxtUnicumWinrateThreshold.Text = "58";
            Assert.Equal("★", window.BadgePreview.Text);
            window.ComboBoxRosterPerformanceMetric.SelectedValue = "Winrate";
            window.ComboBoxWinrateTypeSelect.SelectedIndex = 1;
            Assert.Contains($"WWR {.581:p1}", window.SkillPreviewValue.Text);
            window.ComboBoxWinrateTypeSelect.SelectedIndex = 0;
            Assert.Contains($"WR {.602:p1}", window.SkillPreviewValue.Text);
            foreach (var control in new Control[] { window.ChkBoxShowShipTypeIcon, window.ChkBoxShowTierPerformanceStats,
                window.ComboBoxTagVisibility, window.ComboBoxRosterPerformanceMetric })
                Assert.Equal(Assert.IsType<string>(control.ToolTip), System.Windows.Automation.AutomationProperties.GetHelpText(control));
            window.UpdateLayout();
            SaveWindowSnapshot(window, $"config-{language}-badges.png");
            window.ApplyDefaultsForSelectedPage();
            Assert.Equal("PR", window.ComboBoxRosterPerformanceMetric.SelectedValue);
            Assert.False(ApeRadar.Properties.Settings.Default.ShowShipTypeIcon);
            Assert.Equal("Comfortable", ApeRadar.Properties.Settings.Default.RosterDisplayDensity);
            Assert.True(ApeRadar.Properties.Settings.Default.ShowLegacyPerformanceTag);
            Assert.Equal("Winrate", ApeRadar.Properties.Settings.Default.RosterPerformanceMetric);
        }
        finally
        {
            ApeRadar.Properties.Settings.Default.ShowShipTypeIcon = persistedIconSetting;
            ApeRadar.Properties.Settings.Default.RosterDisplayDensity = persistedDensity;
            ApeRadar.Properties.Settings.Default.ShowLegacyPerformanceTag = persistedLegacyTag;
            ApeRadar.Properties.Settings.Default.RosterPerformanceMetric = persistedPerformanceMetric;
        }
        window.ConfigTabs.SelectedIndex = window.ConfigTabs.Items.Count - 1;
        foreach ((double width, double height) in new[] { (600d, 360d), (900d, 560d), (1100d, 700d) })
        {
            window.Width = width;
            window.Height = height;
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            AssertChildrenDoNotOverlap(window, window.AdvancedOptionsGrid);
            Rect saveButtonBounds = window.BtnSave.TransformToAncestor(window).TransformBounds(new Rect(window.BtnSave.RenderSize));
            Assert.InRange(saveButtonBounds.Bottom, 0, window.ActualHeight + 0.5);
            if (Math.Abs(width - 1100) < 0.1)
            {
                SaveWindowSnapshot(window, $"config-advanced-{language}-{width:0}x{height:0}.png");
            }
        }
        for (int tab = 0; tab < window.ConfigTabs.Items.Count; tab++)
        {
            window.ConfigTabs.SelectedIndex = tab;
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            TabItem item = (TabItem)window.ConfigTabs.Items[tab];
            Assert.True(item.IsVisible && item.ActualHeight > 0);
            Assert.True(window.BtnSave.IsVisible);
            if (tab == 5)
            {
                DataGrid watch = window.WatchListGrid;
                SaveWindowSnapshot(window, $"config-{language}-empty-watch.png");
                Assert.True(watch.Columns[0].ActualWidth >= 55 && watch.Columns[1].ActualWidth >= 80);
                window.SetWatchListPlayers(new[] { new Player("BlueHarbor", "1234567890", Server.ASIA, WatchStatus.POSITIVE) { Note = "Blue" } });
                window.WatchSearchBox.Text = "missing";
                Assert.Empty(watch.Items);
                window.WatchSearchBox.Text = "blue";
                Assert.Single(watch.Items.Cast<object>());
                window.WatchSearchBox.Clear();
                window.UpdateLayout();
                Assert.True(watch.Columns.Sum(c => c.ActualWidth) <= watch.ActualWidth);
                Assert.Contains(FindVisualChildren<TextBlock>(watch), t => t.Text == "BlueHarbor" && t.IsVisible);
                ValidateWatchMenu(window);
            }
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("APERADAR_UI_SNAPSHOT_DIR")))
                PumpDispatcher(TimeSpan.FromMilliseconds(160));
            SaveWindowSnapshot(window, $"config-{language}-tab-{tab}.png");
        }
        ValidateSummaryPreviews(window, language);
        ValidateSettingsSearch(window, language);
        ValidateDashboardSettingsNavigation(window, language);
        window.Close();
        ValidateCacheClearing(language);
    }

    private static void ValidateSummaryPreviews(ConfigWindow window, string language)
    {
        var settings = ApeRadar.Properties.Settings.Default;
        var saved = (settings.PlayerNamesVisibility, settings.OutputTextTemplateGeneralStatistics,
            settings.OutputTextTemplateParticularPlayerStatistics, settings.UnicumWinrateThreshold, settings.WinrateTypeUsed);
        var team = window.TxtOutputTextTemplateGeneralStatistics;
        var player = window.TxtOutputTextTemplateParticularPlayerStatistics;
        var preview = window.GeneralStatisticsPreview;
        var details = window.ParticularPlayerStatisticsPreview;
        void Layout()
        {
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        void Click(Button button)
        {
            Layout();
            Assert.True(button.IsVisible && button.IsEnabled);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
        }

        try
        {
            settings.PlayerNamesVisibility = true;
            window.ConfigTabs.SelectedItem = window.WinrateSettingsTab;
            window.ApplyDefaultsForSelectedPage();
            window.ComboBoxWinrateTypeSelect.SelectedIndex = 0;
            window.TxtApeWinrateThreshold.Text = "46";
            window.TxtApeBattleCountThreshold.Text = "0";
            window.TxtUnicumWinrateThreshold.Text = "58";
            window.TxtUnicumBattleCountThreshold.Text = "500";
            window.ConfigTabs.SelectedItem = window.TeamSummarySettingsTab;
            team.Text = "   ";
            window.ChkBoxShortMode.IsChecked = false;
            window.ChkBoxExcludeYourself.IsChecked = false;
            window.TxtDelimiter.Text = " / ";
            Assert.Equal(window.FindResource("TemplateEmptyHint"), preview.Text);
            Layout();
            SaveWindowSnapshot(window, $"config-{language}-summary-blank.png");
            Click(window.TeamPreviewAction);
            Assert.Contains("{AllyAvgAccountWinrate}", team.Text);
            Assert.Contains("{EnemyAvgAccountWinrate}", team.Text);
            Assert.Contains(((.602 + .46 + .59) / 3).ToString("p2"), preview.Text);
            Assert.Contains(((.45 + .61 + .49) / 3).ToString("p2"), preview.Text);
            Assert.True(team.IsKeyboardFocusWithin);
            Assert.False(window.TeamPreviewAction.IsVisible);
            const string template = "{AllyUnicumList} | {AllyUnicumCount} | {AllyApeCount} | {EnemyNegtiveWatchList} | {EnemyHiddenList}";
            team.Text = template;
            Assert.Equal("Yamato(Sora) / Mogami(Wave) | 2 | 1 | Fuso(Sky) | Hipper(Reef)", preview.Text);
            window.ChkBoxShortMode.IsChecked = true;
            Assert.Equal("Yamato / Mogami | 2 | 1 | Fuso(Sky) | Hipper", preview.Text);
            window.ChkBoxExcludeYourself.IsChecked = true;
            Assert.Equal("Mogami | 1 | 1 | Fuso(Sky) | Hipper", preview.Text);
            window.TxtUnicumBattleCountThreshold.Text = "2901";
            string none = (string)window.FindResource("StringNone");
            Assert.Equal($"{none} | 0 | 1 | Fuso(Sky) | Hipper", preview.Text);
            window.TxtUnicumBattleCountThreshold.Text = "2900";
            window.TxtUnicumWinrateThreshold.Text = "100";
            Assert.Equal($"{none} | 0 | 1 | Fuso(Sky) | Hipper", preview.Text);
            window.TxtUnicumWinrateThreshold.Text = "59";
            Assert.Equal($"{none} | 0 | 1 | Fuso(Sky) | Hipper", preview.Text);
            window.TxtUnicumWinrateThreshold.Text = "58";
            window.ChkBoxExcludeYourself.IsChecked = false;
            window.ComboBoxWinrateTypeSelect.SelectedIndex = 1;
            Assert.Equal("Yamato | 1 | 0 | Fuso(Sky) | Hipper", preview.Text);
            Layout();
            SaveWindowSnapshot(window, $"config-{language}-summary-preview.png");

            window.TxtUnicumWinrateThreshold.Text = "101";
            Assert.Equal(window.FindResource("PreviewThresholdError"), preview.Text);
            Assert.Same(window.TeamSummarySettingsTab, window.ConfigTabs.SelectedItem);
            Layout();
            SaveWindowSnapshot(window, $"config-{language}-summary-fix.png");
            Click(window.TeamPreviewAction);
            Assert.Same(window.WinrateSettingsTab, window.ConfigTabs.SelectedItem);
            Assert.True(window.TxtUnicumWinrateThreshold.IsKeyboardFocusWithin);
            Assert.Equal("101", window.TxtUnicumWinrateThreshold.SelectedText);
            Assert.Equal(window.FindResource("InvalidPercent"), window.ThresholdError.Text);
            window.TxtApeBattleCountThreshold.Text = "2";
            Assert.True(window.ThresholdError.IsVisible);
            window.TxtUnicumWinrateThreshold.Text = "58";
            window.TxtApeBattleCountThreshold.Text = "-1";
            window.ConfigTabs.SelectedItem = window.TeamSummarySettingsTab;
            Click(window.TeamPreviewAction);
            Assert.True(window.TxtApeBattleCountThreshold.IsKeyboardFocusWithin);
            Assert.Equal(window.FindResource("InvalidBattles"), window.ThresholdError.Text);
            window.TxtApeBattleCountThreshold.Text = "0";
            Assert.Equal(template, team.Text);
            Assert.False(window.ThresholdError.IsVisible);

            settings.PlayerNamesVisibility = false;
            window.ChkBoxShortMode.IsChecked = false;
            Assert.Equal("Yamato | 1 | 0 | Fuso | Hipper", preview.Text);
            window.ConfigTabs.SelectedIndex = 4;
            player.Clear();
            Click(window.PlayerPreviewAction);
            Assert.Contains("{PlayerName}", player.Text);
            Assert.Contains("******", details.Text);
            player.Text = "{PlayerName}|{ClanTag}|{ShipName}|{AccountBattles}|{ShipWinrate}|{PR}|{Note}";
            Assert.Equal($"******|******|Yamato|5200|{.576:p2}|1920|{window.FindResource("SamplePlayerNote")}", details.Text);
            Layout();
            Assert.Contains(FindVisualChildren<TextBlock>(window), block => block.IsVisible &&
                block.Text == (string)window.FindResource("OutputSampleMasked"));
            SaveWindowSnapshot(window, $"config-{language}-player-preview.png");
            settings.PlayerNamesVisibility = true;
            player.Clear();
            ConfigWindow.InsertTag(player, "PlayerName");
            ConfigWindow.InsertTag(player, "ShipName");
            Assert.Equal("{PlayerName}{ShipName}", player.Text);
            Assert.Equal("SoraYamato", details.Text);
        }
        finally { settings.PlayerNamesVisibility = saved.PlayerNamesVisibility; }
        Assert.Equal(saved, (settings.PlayerNamesVisibility, settings.OutputTextTemplateGeneralStatistics,
            settings.OutputTextTemplateParticularPlayerStatistics, settings.UnicumWinrateThreshold, settings.WinrateTypeUsed));
    }

    private static void ValidateSettingsSearch(ConfigWindow window, string language)
    {
        window.Width = 600;
        window.Height = 360;
        window.ConfigTabs.SelectedItem = window.GeneralSettingsTab;
        window.Activate();
        window.UpdateLayout();
        T Part<T>(string name) => Assert.IsType<T>(window.ConfigTabs.Template.FindName(name, window.ConfigTabs));
        var search = Part<TextBox>("SettingsSearchBox");
        var results = Part<ListBox>("SettingsMatches");
        var categories = Part<ScrollViewer>("CategoryScroll");
        var empty = Part<TextBlock>("SettingsSearchEmpty");
        void Press(System.Windows.Input.Key key) => PressKey(search, key);

        Assert.True(search.Focus());
        search.Text = language == "zh-cn" ? "更新" : "UPDATE";
        window.UpdateLayout();
        Assert.True(results.Items.Count >= 2);
        Assert.False(categories.IsVisible);
        Press(System.Windows.Input.Key.Down);
        Assert.Equal(1, results.SelectedIndex);
        Press(System.Windows.Input.Key.Up);
        Assert.Equal(0, results.SelectedIndex);
        SaveWindowSnapshot(window, $"config-search-{language}-600x360.png");

        search.Text = "BlueHarbor"; // A player from the draft above, not a setting.
        window.UpdateLayout();
        Assert.Empty(results.Items);
        Assert.True(empty.IsVisible);
        Assert.Same(window.GeneralSettingsTab, window.ConfigTabs.SelectedItem);
        Press(System.Windows.Input.Key.Escape);
        Assert.Empty(search.Text);
        Assert.True(categories.IsVisible);

        search.Text = (string)window.FindResource("LabelRosterDisplay");
        Press(System.Windows.Input.Key.Enter);
        Assert.Same(window.AppearanceSettingsTab, window.ConfigTabs.SelectedItem);
        Assert.True(window.ComboBoxRosterDisplayDensity.IsKeyboardFocusWithin);
        Assert.True(categories.IsVisible);
        Rect density = window.ComboBoxRosterDisplayDensity.TransformToAncestor(window)
            .TransformBounds(new Rect(window.ComboBoxRosterDisplayDensity.RenderSize));
        Assert.InRange(density.Top, 0, window.ActualHeight);
        Assert.InRange(density.Bottom, 0, window.ActualHeight);
        SaveWindowSnapshot(window, $"config-search-target-{language}-600x360.png");

        Assert.True(search.Focus());
        window.ChkBoxShowPerformanceRosterColumn.IsChecked = false;
        Assert.False(window.ComboBoxTagVisibility.IsEnabled);
        Assert.Equal(Visibility.Collapsed, window.BadgePreview.Visibility);
        search.Text = (string)window.FindResource("LabelColumnVisibilityTag");
        Press(System.Windows.Input.Key.Enter);
        Assert.True(window.ChkBoxShowPerformanceRosterColumn.IsKeyboardFocusWithin);
        window.ChkBoxShowPerformanceRosterColumn.IsChecked = true;
        Assert.True(window.ComboBoxTagVisibility.IsEnabled);
        Assert.True(search.Focus());
        search.Text = language == "zh-cn" ? "图表提示" : "chart tooltips";
        Press(System.Windows.Input.Key.Enter);
        Assert.True(window.ChkBoxShowShipTypeIcon.IsKeyboardFocusWithin);
        Assert.True(search.Focus());
        search.Text = (string)window.FindResource("LabelColumnVisibilityTag");
        Press(System.Windows.Input.Key.Enter);
        Assert.True(window.ComboBoxTagVisibility.IsKeyboardFocusWithin);
        Rect badge = window.ComboBoxTagVisibility.TransformToAncestor(window)
            .TransformBounds(new Rect(window.ComboBoxTagVisibility.RenderSize));
        Assert.InRange(badge.Right, 0, window.ActualWidth);
        Assert.InRange(badge.Bottom, 0, window.ActualHeight);
        SaveWindowSnapshot(window, $"config-{language}-badge-search.png");
        Assert.True(search.Focus());
        var push = window.ChkBoxEnableYuyukoAPIPush;
        bool? wasEnabled = push.IsChecked;
        search.Text = language == "zh-cn" ? "原始昵称" : "original names";
        Assert.Single(results.Items);
        Press(System.Windows.Input.Key.Enter);
        Assert.Same(window.AdvancedSettingsTab, window.ConfigTabs.SelectedItem);
        Assert.True(push.IsKeyboardFocusWithin);
        Assert.Equal(wasEnabled, push.IsChecked);
        var help = System.Windows.Automation.AutomationProperties.GetHelpText(push);
        Assert.Equal(window.FindResource("PushDataExplanation"), help);
        var explanation = Assert.Single(FindVisualChildren<TextBlock>(window), t => t.IsVisible && t.Text == help);
        var visible = explanation.TransformToAncestor(window).TransformBounds(new Rect(explanation.RenderSize));
        Assert.InRange(visible.Top, 0, window.ActualHeight);
        Assert.InRange(visible.Bottom, 0, window.BtnSave.TranslatePoint(new Point(), window).Y);
        SaveWindowSnapshot(window, $"config-{language}-push-search.png");
        Assert.True(search.Focus());
        search.Text = "vOrTeX";
        window.UpdateLayout();
        Button result = Assert.Single(FindVisualChildren<Button>(results), button => button.DataContext == results.SelectedItem);
        result.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Assert.Same(window.AdvancedSettingsTab, window.ConfigTabs.SelectedItem);
        Assert.True(window.ComboBoxAPIType.IsKeyboardFocusWithin);
        window.TxtWgApplicationId.Text = "private-test-draft";
        Assert.False(window.TxtWgApplicationId.IsEnabled);
        Assert.True(search.Focus());
        search.Text = "application_id";
        Press(System.Windows.Input.Key.Enter);
        Assert.True(window.ComboBoxAPIType.IsKeyboardFocusWithin);
        window.ComboBoxAPIType.SelectedValue = "WG_PUBLIC";
        Assert.True(window.TxtWgApplicationId.IsEnabled);
        Assert.True(search.Focus());
        search.Text = "private-test-draft";
        Assert.Empty(results.Items);
        search.Text = "application_id";
        Press(System.Windows.Input.Key.Enter);
        Assert.True(window.TxtWgApplicationId.IsKeyboardFocusWithin);
        Assert.True(window.TxtWgApplicationId.IsVisible);
        Assert.Equal(window.FindResource("ToolTipWgApplicationId"), window.WgHint.Text);
        window.ComboBoxAPIType.SelectedValue = "WG_PUBLIC_WITH_YUYUKO_PROXY";
        Assert.False(window.TxtWgApplicationId.IsEnabled);
        window.ComboBoxAPIType.SelectedValue = "WG_PUBLIC";
        Assert.Equal("private-test-draft", window.TxtWgApplicationId.Text);
        window.TxtWgApplicationId.Clear();
        window.ComboBoxAPIType.SelectedValue = "VORTEX";
        Assert.False(window.TxtWgApplicationId.IsEnabled);
        Assert.Equal(Visibility.Collapsed, window.TxtWgApplicationId.Visibility);
        Assert.Equal(window.FindResource("WgIdNotUsed"), window.WgHint.Text);
        window.WgHint.BringIntoView();
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        SaveWindowSnapshot(window, $"config-{language}-source-hint.png");
        Assert.Equal("{PlayerName}{ShipName}", window.TxtOutputTextTemplateParticularPlayerStatistics.Text);
        Assert.Empty(search.Text);
    }

    private static void ValidateDashboardSettingsNavigation(ConfigWindow settings, string language)
    {
        DashboardMainView view = new() { DataContext = new BattleDashboardViewModel() };
        view.RefreshLanguage();
        Window host = new() { Content = view, Width = 1040, Height = 680, ShowInTaskbar = false };
        string originalPath = ApeRadar.Properties.Settings.Default.GamePath;
        string draftPath = @"C:\Unsaved game path";
        settings.ComboBoxGamePath.Text = draftPath;
        settings.Width = 900;
        settings.Height = 560;
        SettingsDestination? requested = null;
        view.SettingsRequested += destination =>
        {
            requested = destination;
            settings.NavigateTo(destination);
            settings.Activate();
        };
        try
        {
            host.Show();
            host.UpdateLayout();
            ValidatePressFeedback(view.RefreshButton, language);
            ValidatePressFeedback(view.BattleNavButton, language);
            foreach ((Button button, SettingsDestination destination, TabItem page, Control target) in new[]
            {
                (view.SettingsNavButton, SettingsDestination.General, settings.GeneralSettingsTab, (Control)settings.ComboBoxServer),
                (view.GamePathButton, SettingsDestination.GamePath, settings.GeneralSettingsTab, (Control)settings.ComboBoxGamePath),
                (view.RosterSettingsButton, SettingsDestination.RosterAppearance, settings.AppearanceSettingsTab, (Control)settings.ChkBoxShowAccountRosterColumn),
                (view.SidebarVersion, SettingsDestination.Updates, settings.GeneralSettingsTab, (Control)settings.ComboBoxSoftwareUpdateChannel),
                (view.DataSourceButton, SettingsDestination.DataSource, settings.AdvancedSettingsTab, (Control)settings.ComboBoxAPIType)
            })
            {
                host.Activate();
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(destination, requested);
                WaitForUiCondition(() => target.IsKeyboardFocusWithin, TimeSpan.FromSeconds(2),
                    $"{language} {destination} settings focus", () =>
                        $"wanted {target.Name}, active={settings.IsActive}, visible={target.IsVisible}, " +
                        $"focused={System.Windows.Input.Keyboard.FocusedElement}, tab={settings.ConfigTabs.SelectedIndex}");
                settings.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Same(page, settings.ConfigTabs.SelectedItem);
                Assert.True(target.IsKeyboardFocusWithin);
                Rect bounds = target.TransformToAncestor(settings).TransformBounds(new Rect(target.RenderSize));
                Assert.InRange(bounds.Top, 0, settings.ActualHeight);
                Assert.InRange(bounds.Bottom, 0, settings.ActualHeight);
                Assert.Equal(draftPath, settings.ComboBoxGamePath.Text);
                Assert.Equal(originalPath, ApeRadar.Properties.Settings.Default.GamePath);
                Assert.NotEmpty(System.Windows.Automation.AutomationProperties.GetName(button));
                Assert.True(button.Focusable);
            }
            SaveWindowSnapshot(settings, $"config-shortcut-{language}-data-source.png");

            host.Activate();
            view.AnalysisNavButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(Visibility.Visible, view.AnalysisDrawer.Visibility);
            Assert.Same(view.FindResource("NavButtonSelected"), view.AnalysisNavButton.Style);
            view.BattleNavButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(Visibility.Collapsed, view.AnalysisDrawer.Visibility);
            Assert.Same(view.FindResource("NavButtonSelected"), view.BattleNavButton.Style);
            view.AnalysisNavButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.CloseAnalysisButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(Visibility.Collapsed, view.AnalysisDrawer.Visibility);
            Assert.True(view.AnalysisNavButton.IsKeyboardFocused);

            List<bool> sessionRequests = [];
            view.HistoryRequested += sessionRequests.Add;
            Assert.True(view.SessionCard.Focusable);
            Assert.NotEmpty(System.Windows.Automation.AutomationProperties.GetName(view.SessionCard));
            view.SessionCard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.CompactSessionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.HistoryNavButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal([true, true, false], sessionRequests);
        }
        finally { host.Close(); }
    }

    private static void AssertElementsDoNotOverlap(Window window, FrameworkElement firstElement, FrameworkElement secondElement, double width, double height)
    {
        Rect first = firstElement.TransformToAncestor(window).TransformBounds(new Rect(firstElement.RenderSize));
        Rect second = secondElement.TransformToAncestor(window).TransformBounds(new Rect(secondElement.RenderSize));
        Rect overlap = Rect.Intersect(first, second);
        Assert.False(overlap.Width > 0.5 && overlap.Height > 0.5,
            $"{firstElement.Name} overlaps {secondElement.Name} at {width}x{height}.");
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            T? nested = FindVisualChild<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (T nested in FindVisualChildren<T>(child)) yield return nested;
        }
    }

    private static T? FindVisualParent<T>(DependencyObject? child) where T : DependencyObject
    {
        DependencyObject? current = child;
        while (current != null)
        {
            if (current is T match) return match;
            // Mouse.DirectlyOver can be an inline Run when the target contains text.
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private static void ValidatePressFeedback(Button button, string language)
    {
        // Route Space through the live WPF Button, without sending input to another process.
        Assert.True(button.Focus());
        PresentationSource source = Assert.IsAssignableFrom<PresentationSource>(PresentationSource.FromVisual(button));
        void Key(System.Windows.RoutedEvent routedEvent) =>
            button.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source,
                Environment.TickCount, System.Windows.Input.Key.Space) { RoutedEvent = routedEvent });
        Border feedback = Assert.IsType<Border>(button.Template.FindName("Feedback", button));
        Size size = button.RenderSize;
        int clicks = 0;
        void Click(object sender, RoutedEventArgs args) => clicks++;
        button.Click += Click;
        try
        {
            SaveControlSnapshot(button, $"rest-{button.Name}-{language}.png");
            Key(System.Windows.Input.Keyboard.KeyDownEvent);
            PumpDispatcher(TimeSpan.FromMilliseconds(40));
            Assert.True(button.IsPressed);
            Assert.True(feedback.Opacity > 0.1);
            Assert.Equal(size, button.RenderSize);
            SaveControlSnapshot(button, $"press-{button.Name}-{language}.png");
            Key(System.Windows.Input.Keyboard.KeyUpEvent);
            Assert.False(button.IsPressed);
            Assert.Equal(1, clicks);
            WaitForUiCondition(() => feedback.Opacity < 0.1, TimeSpan.FromSeconds(1),
                "Button feedback must release", () => $"{button.Name}: opacity={feedback.Opacity}");
            Assert.Equal(size, button.RenderSize);
        }
        finally
        {
            button.Click -= Click;
            if (button.IsPressed) Key(System.Windows.Input.Keyboard.KeyUpEvent);
        }
    }

    private static void SaveSnapshotIfRequested(Window window, string language, double width, double height, int tab)
    {
        string? directory = Environment.GetEnvironmentVariable("APERADAR_UI_SNAPSHOT_DIR");
        if (string.IsNullOrWhiteSpace(directory) || (Math.Abs(width - 860) > 0.1 && Math.Abs(width - 1000) > 0.1)) return;
        SaveWindowSnapshot(window, $"history-{language}-{width:0}x{height:0}-tab-{tab}.png");
    }

    private static void SaveControlSnapshot(Control control, string fileName)
    {
        string? directory = Environment.GetEnvironmentVariable("APERADAR_UI_SNAPSHOT_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        int bitmapWidth = Math.Max(1, (int)Math.Ceiling(control.ActualWidth));
        int bitmapHeight = Math.Max(1, (int)Math.Ceiling(control.ActualHeight));
        RenderTargetBitmap bitmap = new(bitmapWidth, bitmapHeight, 96, 96, PixelFormats.Pbgra32);
        DrawingVisual background = new();
        using (DrawingContext drawing = background.RenderOpen())
        {
            Rect bounds = new(0, 0, bitmapWidth, bitmapHeight);
            drawing.DrawRectangle(control is Window ? control.Background ?? Brushes.White : Brushes.White, null, bounds);
            if (control is not Window)
            {
                Rect viewbox = new((Point)VisualTreeHelper.GetOffset(control), bounds.Size);
                drawing.DrawRectangle(new VisualBrush(control) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = viewbox }, null, bounds);
            }
        }
        bitmap.Render(background);
        if (control is Window) bitmap.Render(control);
        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream stream = File.Create(Path.Combine(directory, fileName));
        encoder.Save(stream);
    }

    private static void SaveWindowSnapshot(Window window, string fileName) => SaveControlSnapshot(window, fileName);
}
