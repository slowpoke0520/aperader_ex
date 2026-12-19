using ApeRadar.History;
using ApeRadar.Models;
using ApeRadar.Utils;
using ApeRadar.ViewModels;
using Microsoft.Data.Sqlite;
using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace ApeRadar.Tests;

public sealed partial class HistoryWindowSmokeTests
{
    private static void ValidateEncounterWindow(string language, string? source = null)
    {
        using EncounterTestHistory fixture = new();
        var originalCulture = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(language);
        var repository = fixture.Repository;
        bool real = !string.IsNullOrWhiteSpace(source);
        if (real)
        {
            // Only the private copy may be initialized, migrated or queried by the app.
            Directory.CreateDirectory(Path.GetDirectoryName(repository.DatabasePath)!);
            using SqliteConnection input = new(new SqliteConnectionStringBuilder
                { DataSource = source, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            using SqliteConnection output = new($"Data Source={repository.DatabasePath};Pooling=False");
            input.Open();
            output.Open();
            input.BackupDatabase(output);
        }
        else
        {
            for (int i = 1; i <= 7; i++)
            {
                BattleRecord battle = new()
                {
                    BattleKey = $"sample-{i}", AccountId = "100001", AccountName = "North_Sea", Server = "ASIA",
                    MapName = i % 2 == 0 ? "35_NE_north_winter" : "20_NE_two_brothers",
                    ShipName = language == "zh-cn" ? "威尼斯" : "Venezia", ShipId = "101",
                    StartedAt = new DateTimeOffset(2026, 10, 1, 20, 45, 0, TimeSpan.FromHours(8)).AddDays(i * 4),
                    Result = i == 7 ? BattleResult.Unknown : i % 3 == 0 ? BattleResult.Loss : BattleResult.Win,
                    WinCount = i == 7 ? null : i % 3 == 0 ? 0 : 1,
                    Source = BattleMetricSource.ApiExact, Completeness = BattleCompleteness.Complete
                };
                List<BattlePlayerRecord> players = new();
                string[] names = ["BlueHarbor", "Driftwood", "CopperFin", "Puffin_21", "Tidepool", "Daybreak", "Nimbus"];
                for (int j = 0; j <= 7 - i; j++)
                    players.Add(new BattlePlayerRecord
                    {
                        AccountId = (200001+j).ToString(), PlayerKey = $"ASIA:{200001+j}",
                        AccountName = j == 0 && i < 3 ? "BlueHarbor_7" : names[j], Relation = i % 2 == 0 ? "1" : "2",
                        ShipName = language == "zh-cn" ? (i % 2 == 0 ? "得梅因" : "大和") : (i % 2 == 0 ? "Des Moines" : "Yamato")
                    });
                repository.UpsertDraftAsync(battle, players, null).GetAwaiter().GetResult();
            }
        }

        PRUtils.LoadExpectedValues(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "expected_values.json"));
        HistoryAnalysisService analysis = new();
        HistoryServices services = new(repository, analysis, new SessionAnalysisService(analysis),
            new ImprovementInsightService(analysis), () => new HistoryPagingTests.IdleTrackingCoordinator());
        MainWindow main = new(services, initializeRuntime: false);
        var previous = Properties.Settings.Default.PlayerNamesVisibility;
        try
        {
            Properties.Settings.Default.PlayerNamesVisibility = true;
            main.Show();
            main.DashboardView.EncounterNavButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var window = Assert.Single(main.OwnedWindows.OfType<EncounterWindow>());
            WaitForUiCondition(() => window.RefreshButton.IsEnabled && window.Players.Items.Count > 0,
                TimeSpan.FromSeconds(12), "Encounter list", () => window.Empty.Text);
            window.UpdateLayout();
            var profiles = window.Players.Items.Cast<EncounterProfile>().ToArray();
            var first = profiles[0];
            Assert.True(profiles.All(x => x.Total >= 2));
            Assert.Equal(first.Total, window.Battles.Items.Count);
            if (!real)
            {
                Assert.Equal(6, profiles.Length);
                Assert.Equal((7, 3, 4, 3, 3), (first.Total, first.Allies, first.Opponents, first.KnownAllies, first.KnownOpponents));
                SaveWindowSnapshot(window, $"encounters-{language}.png");
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                window.UpdateLayout();
                PumpDispatcher(TimeSpan.FromMilliseconds(120));
                SaveWindowSnapshot(window, $"encounters-{language}-small.png");
                foreach (var table in new[] { window.Players, window.Battles })
                    Assert.True(FindVisualChild<ScrollViewer>(table)!.ScrollableWidth < 1, $"Horizontal overflow: {table.Name}");
                window.Search.Text = "blueharbor_7";
                Assert.Equal(first, Assert.Single(window.Players.Items.Cast<EncounterProfile>()));
                window.Search.Text = "Nimbus";
                Assert.Single(window.Battles.Items);
                window.Search.Text = "missing";
                Assert.Empty(window.Players.Items);
                Assert.Equal(Visibility.Collapsed, window.Profile.Visibility);
                Assert.Equal(Visibility.Visible, window.ResetFilters.Visibility);
                Assert.Equal(window.FindResource("EncounterResetFilters"), window.ResetFilters.Content);
                window.UpdateLayout();
                SaveWindowSnapshot(window, $"encounters-{language}-no-match.png");
                window.ResetFilters.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Empty(window.Search.Text);
                Assert.Equal(6, window.Players.Items.Count);
                Assert.Same(first, window.Players.SelectedItem);
                Assert.Equal(Visibility.Collapsed, window.ResetFilters.Visibility);
                window.Search.Text = "missing";
                window.ClearSearch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(6, window.Players.Items.Count);
            }
            window.IncludeSingles.IsChecked = true;
            window.IncludeSingles.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var all = window.Players.Items.Cast<EncounterProfile>().ToArray();
            if (real)
            {
                var rows = all.SelectMany(x => x.Battles).ToArray();
                var dir = Environment.GetEnvironmentVariable("APERADAR_UI_SNAPSHOT_DIR");
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, $"encounters-check-{language}.txt"),
                        $"Battles={rows.Select(r => r.BattleId).Distinct().Count()} Players={all.Length} Repeat={profiles.Length} " +
                        $"Rows={rows.Length} Top={first.Total} Allies={first.Allies} Known={first.KnownAllies} Wins={first.AllyWins} " +
                        $"From={all.Min(p=>p.First):yyyy-MM-dd} To={all.Max(p=>p.Last):yyyy-MM-dd}");
                }
            }
            else Assert.Equal(7, all.Length);

            var mixed = profiles.First(x => x.Allies > 0 && x.Opponents > 0);
            window.Search.Text = mixed.PlayerKey;
            Assert.Equal(mixed, window.Players.SelectedItem);
            window.UpdateLayout();
            long id = mixed.Battles.Last().BattleId;
            window.Battles.ScrollIntoView(window.Battles.Items[window.Battles.Items.Count - 1]);
            window.UpdateLayout();
            Button open = FindVisualChildren<Button>(window.Battles).First(b => b.Tag is long tag && tag == id);
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var detail = Assert.Single(window.OwnedWindows.OfType<HistoryWindow>());
            var vm = Assert.IsType<HistoryViewModel>(detail.DataContext);
            WaitForUiCondition(() => vm.IsBattleDetailOpen && vm.SelectedBattle?.Battle.Id == id && !vm.IsBattleDetailLoading,
                TimeSpan.FromSeconds(15), "Shared battle details", () => vm.StatusText);
            Assert.Contains(vm.AllyPlayers.Concat(vm.EnemyPlayers), p => p.PlayerKey == mixed.PlayerKey);
            if (!real)
            {
                detail.UpdateLayout();
                var nameButton = FindVisualChildren<Button>(detail.BattleDetailTabs)
                    .First(b => b.DataContext is BattlePlayerRowViewModel p && p.PlayerKey == mixed.PlayerKey);
                nameButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var fromHistory = Assert.Single(detail.OwnedWindows.OfType<EncounterWindow>());
                WaitForUiCondition(() => fromHistory.RefreshButton.IsEnabled && fromHistory.Battles.Items.Count == mixed.Total,
                    TimeSpan.FromSeconds(5), "History roster to encounters", () => fromHistory.Empty.Text);
                Assert.Equal(mixed.PlayerKey, Assert.IsType<EncounterProfile>(fromHistory.Players.SelectedItem).PlayerKey);
                fromHistory.Close();
            }
            detail.Close();
            window.Close();

            if (!real)
            {
                ValidateEncounterMarkerReload(main, services, language);
                Player self = new("North_Sea", "100001", Server.ASIA, WatchStatus.NONE) { Relation = "0" };
                Player target = new("Nimbus", "200007", Server.ASIA, WatchStatus.NONE) { Relation = "2" };
                var field = (Battlefield)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Battlefield));
                field.Allies = [self];
                field.Enemies = [target];
                main.DataContext = field;
                foreach (var card in new[] { main.PlayerDetailCardContent, main.DashboardView.PlayerDetailCardContent })
                {
                    card.DataContext = new PlayerDetailCardViewModel(target, []);
                    card.EncounterButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var direct = Assert.Single(main.OwnedWindows.OfType<EncounterWindow>());
                    WaitForUiCondition(() => direct.RefreshButton.IsEnabled && direct.Battles.Items.Count == 1,
                        TimeSpan.FromSeconds(5), "Player detail to encounters", () => direct.Empty.Text);
                    Assert.Equal("Nimbus", Assert.IsType<EncounterProfile>(direct.Players.SelectedItem).Name);
                    Properties.Settings.Default.PlayerNamesVisibility = false;
                    Assert.False(direct.IsVisible);
                    Properties.Settings.Default.PlayerNamesVisibility = true;
                }
                ValidateEncounterRecovery(main, analysis);
            }
        }
        finally
        {
            main.Close();
            services.DisposeAsync().AsTask().GetAwaiter().GetResult();
            Properties.Settings.Default.PlayerNamesVisibility = previous;
            System.Globalization.CultureInfo.CurrentUICulture = originalCulture;
        }
    }

    private static void ValidateEncounterRecovery(MainWindow main, HistoryAnalysisService analysis)
    {
        var repository = new EncounterRecoveryRepository();
        HistoryServices services = new(repository, analysis, new SessionAnalysisService(analysis),
            new ImprovementInsightService(analysis), () => new HistoryPagingTests.IdleTrackingCoordinator());
        Properties.Settings.Default.PlayerNamesVisibility = false;
        EncounterWindow window = new(services, "ASIA", "999999", "ASIA:200001") { Owner = main };
        void WaitForMessage(string key) => WaitForUiCondition(
            () => window.RefreshButton.IsEnabled && window.Empty.Text == (string)window.FindResource(key),
            TimeSpan.FromSeconds(5), key, () => window.Empty.Text);
        try
        {
            window.Show();
            WaitForMessage("EncounterHidden");
            Assert.False(window.Search.IsEnabled);
            Assert.Empty(window.Search.Text);
            Assert.Equal(0, repository.AccountReads);

            Properties.Settings.Default.PlayerNamesVisibility = true;
            window.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForMessage("EncounterNoAccount");
            Assert.False(window.Search.IsEnabled);
            Assert.Equal(Visibility.Collapsed, window.Hint.Visibility);
            Assert.Equal(Visibility.Collapsed, window.ResetFilters.Visibility);
            Assert.Equal(0, repository.PlayerReads);

            window.OwnerPicker.SelectedIndex = 0;
            WaitForMessage("NotificationMessageHistoryUnavailable");
            Assert.False(window.Search.IsEnabled);
            Assert.Equal(Visibility.Visible, window.RetryLoad.Visibility);
            window.Search.Clear();
            Assert.Equal(window.FindResource("NotificationMessageHistoryUnavailable"), window.Empty.Text);
            Assert.Equal(1, repository.PlayerReads);

            window.RetryLoad.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForUiCondition(() => window.RefreshButton.IsEnabled && window.Players.Items.Count == 1,
                TimeSpan.FromSeconds(5), "Retry encounters", () => window.Empty.Text);
            Assert.True(window.Search.IsEnabled);
            Assert.Equal(Visibility.Collapsed, window.RetryLoad.Visibility);
            window.IncludeSingles.IsChecked = false;
            window.IncludeSingles.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Empty(window.Players.Items);
            Assert.Equal(Visibility.Visible, window.ResetFilters.Visibility);
            window.ResetFilters.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(window.Players.Items.Cast<EncounterProfile>());
            Assert.Equal(2, repository.PlayerReads);
        }
        finally
        {
            window.Close();
            services.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private sealed class EncounterRecoveryRepository : HistoryReadTestRepository
    {
        internal int AccountReads { get; private set; }
        internal int PlayerReads { get; private set; }

        public override Task<IReadOnlyList<HistoryFilterOption>> GetServersAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<HistoryFilterOption>>([new() { Value = "ASIA" }]);

        public override Task<IReadOnlyList<HistoryFilterOption>> GetAccountsAsync(string? server, CancellationToken cancellationToken = default)
        {
            AccountReads++;
            return Task.FromResult<IReadOnlyList<HistoryFilterOption>>([new() { Value = "100001", Display = "North_Sea" }]);
        }

        public override Task<IReadOnlyList<PlayerEncounter>> GetEncountersAsync(string server, string accountId, CancellationToken cancellationToken = default)
        {
            if (++PlayerReads == 1) throw new IOException("Simulated encounter read failure");
            return Task.FromResult<IReadOnlyList<PlayerEncounter>>(
                [new(1, "ASIA:200001", "BlueHarbor", "1", DateTimeOffset.UnixEpoch, "A", "B", "20_NE_two_brothers", BattleResult.Win, true)]);
        }
    }
}
