using ApeRadar.Controls;
using ApeRadar.History;
using ApeRadar.Utils;
using ApeRadar.ViewModels;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ApeRadar
{
    public partial class EncounterWindow : Window
    {
        private sealed record Account(string Server, string Id, string Name)
        {
            public string Display => $"{Server}  ·  {Name}  #{Id}";
        }

        private readonly HistoryTableColumns tableColumns = new(extraSpace: 2);
        private void FitTableColumns(object sender, RoutedEventArgs e) => tableColumns.Fit((DataGrid)sender);

        private readonly HistoryServices services;
        private readonly CancellationTokenSource lifetime = new();
        private IReadOnlyList<EncounterProfile> profiles = Array.Empty<EncounterProfile>();
        private HashSet<string> fixedPlayers = new();
        private JObject? watchList;
        private readonly EncounterHistoryStore recentEncounters;
        private readonly string watchListPath;
        private readonly string? requestedServer;
        private readonly string? requestedAccount;
        private readonly string? requestedPlayer;
        private bool busy;

        internal EncounterWindow(HistoryServices services, string? server = null, string? accountId = null, string? playerKey = null,
            EncounterHistoryStore? encounters = null, string? watchPath = null)
        {
            this.services = services;
            recentEncounters = encounters ?? EncounterHistoryStore.Default;
            watchListPath = watchPath ?? WatchListUtils.DefaultPath;
            requestedServer = server;
            requestedAccount = accountId;
            requestedPlayer = playerKey;
            InitializeComponent();
            Loaded += async (_, _) => await LoadAsync(true);
            Properties.Settings.Default.PropertyChanged += OnSettingChanged;
            Closed += (_, _) =>
            {
                Properties.Settings.Default.PropertyChanged -= OnSettingChanged;
                lifetime.Cancel();
            };
        }

        private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Properties.Settings.PlayerNamesVisibility) && !Properties.Settings.Default.PlayerNamesVisibility)
                Close();
        }

        private string Text(string key, params object[] args) => string.Format((string)FindResource(key), args);

        private async void AccountChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!busy && IsLoaded) await LoadAsync(false);
        }

        private async void RefreshClick(object sender, RoutedEventArgs e) => await LoadAsync(true);

        private async Task<IReadOnlyList<Account>> AccountsAsync(CancellationToken token)
        {
            IHistoryRepository repository = services.Repository;
            List<Account> options = new();
            foreach (var server in await repository.GetServersAsync(token))
            {
                foreach (var item in await repository.GetAccountsAsync(server.Value, token))
                {
                    if (PlayerEncounter.ValidPlayer($"{server.Value}:{item.Value}", item.Value))
                        options.Add(new(server.Value, item.Value, item.Display));
                }
            }
            var accounts = options.DistinctBy(x => (x.Server, x.Id)).ToArray();
            if (accounts.Length <= 1) return accounts;
            var recent = (await repository.GetBattlesAsync(new HistoryQuery
                { SingleBattlesOnly = true, Descending = true, Limit = 1 }, token)).FirstOrDefault();
            return accounts.OrderByDescending(a => recent != null && a.Server == recent.Server && a.Id == recent.AccountId).ToArray();
        }

        private async Task LoadAsync(bool refreshAccounts)
        {
            if (busy) return;
            busy = true;
            var token = lifetime.Token;
            RefreshButton.IsEnabled = OwnerPicker.IsEnabled = PlayerFilters.IsEnabled = false;
            ResetFilters.Visibility = RetryLoad.Visibility = Visibility.Collapsed;
            profiles = Array.Empty<EncounterProfile>();
            Players.ItemsSource = null;
            Profile.Visibility = Visibility.Collapsed;
            PlayerCount.Text = Scope.Text = "";
            MarkerWarning.Visibility = HideFixed.Visibility = Visibility.Collapsed;
            Empty.Visibility = Visibility.Visible;
            Empty.Text = Text("EncounterLoading");
            try
            {
                if (!Properties.Settings.Default.PlayerNamesVisibility)
                {
                    OwnerPicker.ItemsSource = null;
                    Empty.Text = Text("EncounterHidden");
                    return;
                }

                if (refreshAccounts)
                {
                    var current = OwnerPicker.SelectedItem as Account;
                    string? server = current?.Server ?? requestedServer;
                    string? id = current?.Id ?? requestedAccount;
                    var accounts = await Task.Run(() => AccountsAsync(token), token);
                    token.ThrowIfCancellationRequested();
                    OwnerPicker.ItemsSource = accounts;
                    OwnerPicker.SelectedItem = accounts.FirstOrDefault(x =>
                        (string.IsNullOrEmpty(server) || server == x.Server) && (string.IsNullOrEmpty(id) || id == x.Id));
                    if (current == null && requestedPlayer != null) Search.Text = requestedPlayer;
                }

                if (OwnerPicker.SelectedItem is not Account owner)
                {
                    Empty.Text = Text("EncounterNoAccount");
                    return;
                }

                var result = await Task.Run(async () =>
                {
                    var rows = await services.Repository.GetEncountersAsync(owner.Server, owner.Id, token);
                    return (Profiles: EncounterProfile.Build(rows), Count: rows.Select(r => r.BattleId).Distinct().Count());
                }, token);
                token.ThrowIfCancellationRequested();
                profiles = result.Profiles;
                LoadMarkers();

                if (profiles.Count > 0 && profiles[0].Total == 1) IncludeSingles.IsChecked = true;
                if (profiles.Count > 0)
                    Scope.Text = Text("EncounterScope", profiles.Min(x => x.First), profiles.Max(x => x.Last),
                        result.Count, profiles.Count(x => x.Total >= 2));
                ApplyFilter();
                PlayerFilters.IsEnabled = profiles.Count > 0;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                LogUtils.WriteError("Cannot load player encounters.", ex);
                Empty.Text = Text("NotificationMessageHistoryUnavailable");
                RetryLoad.Visibility = Visibility.Visible;
            }
            finally
            {
                RefreshButton.IsEnabled = true;
                OwnerPicker.IsEnabled = OwnerPicker.Items.Count > 0;
                busy = false;
            }
        }

        private void ClearSearchClick(object sender, RoutedEventArgs e)
        {
            Search.Clear();
            Search.Focus();
        }

        private void ResetFiltersClick(object sender, RoutedEventArgs e)
        {
            if (!PlayerFilters.IsEnabled) return;
            HideFixed.IsChecked = false;
            IncludeSingles.IsChecked = profiles[0].Total == 1;
            if (Search.Text.Length == 0) ApplyFilter();
            else Search.Clear(); // TextChanged applies the updated checkboxes as well.
            Search.Focus();
        }

        private void FiltersChanged(object sender, RoutedEventArgs e)
        {
            if (sender == Search)
            {
                Hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                ClearSearch.Visibility = Search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            if (!busy && IsLoaded && PlayerFilters.IsEnabled) ApplyFilter();
        }

        private void ApplyFilter()
        {
            string text = Search.Text.Trim();
            bool searching = text.Length > 0;
            IncludeSingles.IsEnabled = !searching;
            IncludeSingles.ToolTip = searching ? Text("EncounterSearchAll") : null;
            var selected = Players.SelectedItem as EncounterProfile;
            bool direct = searching && text == requestedPlayer;
            var matches = profiles.Where(p =>
                (HideFixed.IsChecked != true || !fixedPlayers.Contains(p.PlayerKey)) &&
                (searching ? (direct ? p.PlayerKey == text : p.Matches(text)) : IncludeSingles.IsChecked == true || p.Total >= 2))
                .ToArray();
            Players.ItemsSource = matches;
            Players.SelectedItem = selected != null && matches.Contains(selected) ? selected : matches.FirstOrDefault();
            if (Players.SelectedItem != null) Players.ScrollIntoView(Players.SelectedItem);
            PlayerCount.Text = Text("EncounterCount", matches.Length);
            ResetFilters.Visibility = profiles.Count > 0 && matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Empty.Text = Text(profiles.Count == 0 ? "EncounterNone" :
                direct && matches.Length == 0 && !profiles.Any(p => p.PlayerKey == text) ? "EncounterNoPlayer" : "EncounterNoMatch");
        }

        private void ShowResults(TextBlock record, TextBlock rate, IEnumerable<PlayerEncounter> battles,
            int total, int known, int wins)
        {
            rate.Text = known == 0 ? "" : Text("EncounterRateOnly", (double)wins / known);
            rate.Visibility = known == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (total == 0)
            {
                record.Text = Text("EncounterNoBattles");
                return;
            }

            // A draw and an API result that only says "not won" are not confirmed losses.
            int draws = battles.Count(b => b.Won == false && b.Result == BattleResult.Draw);
            int nonWins = battles.Count(b => b.Won == false && b.Result == BattleResult.UnknownNonWin);
            List<string> parts = new();
            if (known > draws + nonWins)
                parts.Add(Text("EncounterOutcomeCount", wins, known - wins - draws - nonWins));
            if (draws > 0) parts.Add(Text("EncounterDrawCount", draws));
            if (nonWins > 0) parts.Add(Text("EncounterNonWinCount", nonWins));
            if (total > known) parts.Add(Text("EncounterUnknownCount", total - known));
            record.Text = string.Join(" · ", parts);
        }

        private void LoadMarkers()
        {
            var unavailable = new List<string>();
            var keys = recentEncounters.GetFixedTeammateKeys();
            if (keys == null) unavailable.Add("EncounterHistory.json");
            fixedPlayers = keys ?? [];
            bool canHideFixed = profiles.Any(p => fixedPlayers.Contains(p.PlayerKey));
            HideFixed.Visibility = canHideFixed ? Visibility.Visible : Visibility.Collapsed;
            if (!canHideFixed) HideFixed.IsChecked = false;

            try { watchList = WatchListUtils.ReadWatchList(watchListPath); }
            catch (Exception ex) when (JsonUtils.IsLocalDataError(ex))
            {
                watchList = null;
                unavailable.Add("WatchList.json");
            }
            MarkerWarning.Visibility = unavailable.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            MarkerError.Text = unavailable.Count == 0 ? "" : Text("EncounterReadMarkersFailed", string.Join(", ", unavailable));
        }

        private void RetryMarkers_Click(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            bool wasHiding = HideFixed.IsChecked == true;
            LoadMarkers();
            if (wasHiding) ApplyFilter();
            if (Players.SelectedItem is EncounterProfile player) ShowPlayerMarkers(player);
        }

        private void ShowPlayerMarkers(EncounterProfile player)
        {
            Identity.Text = player.PlayerKey.Replace(":", "  #") +
                (fixedPlayers.Contains(player.PlayerKey) ? "   ·   " + Text("RosterBadgeTeammateTip") : "") +
                (player.PreviousNames.Length > 0 ? "   ·   " + Text("EncounterFormer", player.PreviousNames) : "");
            string[] key = player.PlayerKey.Split(':');
            var entry = (watchList?[key[0]] as JObject)?[key[1]] as JObject;
            string? note = entry?["note"]?.ToString();
            Note.Text = Text("LabelNote", note ?? "");
            Note.Visibility = string.IsNullOrWhiteSpace(note) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void PlayerSelected(object sender, SelectionChangedEventArgs e)
        {
            var player = Players.SelectedItem as EncounterProfile;
            Profile.DataContext = player;
            Profile.Visibility = player == null ? Visibility.Collapsed : Visibility.Visible;
            Empty.Visibility = player == null ? Visibility.Visible : Visibility.Collapsed;
            if (player == null) { Battles.ItemsSource = null; return; }
            Dates.Text = Text("EncounterFirstLast", player.First, player.Last);
            ShowPlayerMarkers(player);
            ShowResults(AllyRecord, AllyRate, player.Battles.Where(b => b.Relation == "1"), player.Allies, player.KnownAllies, player.AllyWins);
            ShowResults(EnemyRecord, EnemyRate, player.Battles.Where(b => b.Relation == "2"), player.Opponents, player.KnownOpponents, player.OpponentWins);
            Battles.ItemsSource = player.Battles.Select(b => new
            {
                Encounter = b,
                Time = b.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                Side = Text(b.Relation == "1" ? "EncounterAlly" : "EncounterEnemy"),
                Map = HistoryMapNameLocalizer.GetDisplayName(b.MapName),
                Result = Text($"HistoryResult{b.Result}")
            }).ToArray();
            Battles.ScrollIntoView(Battles.Items[0]);
        }

        private void OpenBattleClick(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: long id } || OwnerPicker.SelectedItem is not Account account) return;
            HistoryWindow window = new(services, initializeOnLoaded: true) { Owner = this, InitialBattleId = id };
            window.SetAccountContext(account.Server, account.Id);
            window.Show();
        }
    }
}
