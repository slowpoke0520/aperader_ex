using ApeRadar.Controls;
using ApeRadar.History;
using ApeRadar.Models;
using ApeRadar.Services;
using ApeRadar.Utils;
using ApeRadar.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ApeRadar;

partial class MainWindow
{
    private readonly EncounterHistoryStore? recentEncounters;
    internal string WatchListPath { get; init; } = WatchListUtils.DefaultPath;

    private bool WatchListAvailable => dashboard.WatchListAvailable;

    private void SetWatchAvailability(bool available)
    {
        dashboard.SetWatchAvailability(available);
        WatchWarning.Visibility = available ? Visibility.Collapsed : Visibility.Visible;
        WatchWarningText.SetResourceReference(TextBlock.TextProperty, "WatchReadFailed");
    }

    private void RetryWatchList_Click(object sender, RoutedEventArgs e) => ReloadWatchList();

    private void ReloadWatchList()
    {
        if (DataContext is not Battlefield battle) return;
        if (!WatchListUtils.TryApply(battle.Allies.Concat(battle.Enemies), () => WatchListUtils.ReadWatchList(WatchListPath)))
        {
            WatchWarningText.SetResourceReference(TextBlock.TextProperty, "WatchReadRetryFailed");
            return;
        }

        SetWatchAvailability(true);
        RefreshPlayerList();
        if (!Analysis.HasEditedSummary) RefreshSummary();
        ShowFeedback("WatchReloaded", true);
    }

    private void SaveRecentBattle(IEnumerable<Player> players, bool markersAvailable)
    {
        if (recentEncounters == null) return;
        bool saved = markersAvailable && recentEncounters.RecordBattle(players, currentBattleID, currentBattleStartTime);
        RecentWarning.Visibility = saved ? Visibility.Collapsed : Visibility.Visible;
        RecentWarningText.SetResourceReference(TextBlock.TextProperty, "RecentFileUnavailable");
    }

    private void RetryRecent_Click(object sender, RoutedEventArgs e)
    {
        if (recentEncounters == null || DataContext is not Battlefield battle || currentBattleID == "") return;
        var players = battle.Allies.Concat(battle.Enemies).ToList();
        if (!recentEncounters.ApplyRecentEncounterMarkers(players, currentBattleID, currentBattleStartTime) ||
            !recentEncounters.RecordBattle(players, currentBattleID, currentBattleStartTime))
        {
            RecentWarningText.SetResourceReference(TextBlock.TextProperty, "RecentFileRetryFailed");
            return;
        }
        RecentWarning.Visibility = Visibility.Collapsed;
        RefreshPlayerList();
        ShowFeedback("RecentSaved", true);
    }

    private DataGrid AllyRoster => useDashboardInterface ? DashboardView.AlliesGrid : DataGridAlliesList;
    private DataGrid EnemyRoster => useDashboardInterface ? DashboardView.EnemiesGrid : DataGridEnemiesList;

    private void RefreshMarkers(Player player)
    {
        if (DataContext is not Battlefield battle) return;
        bool ally = player.Relation is "0" or "1";
        if (!(ally ? battle.Allies : battle.Enemies).Contains(player)) return;

        var replacement = RosterPresentationService.CreateRow(player, RosterPresentationOptions.FromCurrentSettings());
        RosterSelection.Preserve(() =>
        {
            if (useDashboardInterface)
            {
                dashboard.RefreshMarkers(replacement);
                return;
            }
            ClosePlayerDetail();
            var rows = ally ? alliesRosterRows : enemiesRosterRows;
            for (int i = 0; i < rows.Count; i++)
            {
                if (!ReferenceEquals(rows[i].Player, player)) continue;
                rows[i] = replacement;
                break;
            }
        }, ally ? AllyRoster : EnemyRoster);
    }

    private void InitializePlayerActions()
    {
        foreach (var card in new[] { PlayerDetailCardContent, DashboardView.PlayerDetailCardContent })
        {
            card.RefreshRequested += RefreshPlayer;
            card.EncounterRequested += OpenEncounters;
            card.CopyRequested += player => CopyPlayerSummary(player, card.CopyFeedback);
        }
        PlayerMenu.Attach(AllyRoster, ApplyPlayerAction, RosterActionReason);
        PlayerMenu.Attach(EnemyRoster, ApplyPlayerAction, RosterActionReason);
    }

    private Player? EncounterAccount()
    {
        var self = (DataContext as Battlefield)?.Allies.FirstOrDefault(p => p.Relation == "0");
        return self != null && PlayerEncounter.ValidPlayer($"{self.Server}:{self.ID}", self.ID) ? self : null;
    }

    private bool CanOpenEncounter(Player? self, Player target) =>
        self != null && target.IsOtherPlayer && PlayerEncounter.ValidPlayer($"{target.Server}:{target.ID}", target.ID) &&
        (target.Server != self.Server || target.ID != self.ID) && DataContext is Battlefield battle &&
        (battle.Allies.Contains(target) || battle.Enemies.Contains(target));

    private string? RosterActionReason(Player player, PlayerAction action) => action switch
    {
        PlayerAction.CustomMarker or PlayerAction.ClearNote or PlayerAction.EditNote or
        PlayerAction.WatchRemove or PlayerAction.WatchCheater or PlayerAction.WatchPositive or
        PlayerAction.WatchNegative when !WatchListAvailable => "WatchRetryBeforeEditing",
        PlayerAction.Refresh when !BtnRefresh.IsEnabled || RosterStatus.IsBusy => "PlayerRefreshBusy",
        PlayerAction.Encounter when !CanOpenEncounter(EncounterAccount(), player) => "EncounterNoId",
        _ => null
    };

    private void ApplyPlayerAction(Player player, PlayerAction action)
    {
        switch (action)
        {
            case PlayerAction.Copy: CopyPlayerSummary(player); return;
            case PlayerAction.Refresh: RefreshPlayer(player); return;
            case PlayerAction.Encounter: OpenEncounters(player); return;
            case PlayerAction.FixedTeammate:
                if (recentEncounters?.ToggleFixedTeammate(player) != true)
                {
                    ShowFeedback("FixedTeammateSaveFailed", false);
                    return;
                }
                ClearFeedback();
                if (DataContext is Battlefield battle && currentBattleID != "")
                    recentEncounters.ApplyRecentEncounterMarkers(battle.Allies.Concat(battle.Enemies), currentBattleID, currentBattleStartTime);
                RefreshPlayerList();
                return;
        }

        // Keep the visible row intact until the selected field is safely written.
        Player change = player.Identity.CreatePlayer();
        bool Save(Action<Player, string> write)
        {
            try
            {
                write(change, WatchListPath);
                return true;
            }
            catch (Exception ex) when (JsonUtils.IsLocalDataError(ex))
            {
                if (action != PlayerAction.EditNote) ShowFeedback("PlayerActionSaveFailed", false);
                return false;
            }
        }

        if (PlayerMenu.WatchValue(action) is WatchStatus status)
        {
            change.WatchStatus = status;
            if (!Save(WatchListUtils.SaveWatchStatus)) return;
            player.WatchStatus = status;
        }
        else if (action == PlayerAction.CustomMarker)
        {
            change.IsCustomMarked = !player.IsCustomMarked;
            if (!Save(WatchListUtils.SaveCustomMarker)) return;
            player.IsCustomMarked = change.IsCustomMarked;
        }
        else if (action == PlayerAction.EditNote)
        {
            var editor = new NoteEditWindow(TextUtils.PlayerHeading(player))
            {
                Owner = this,
                NoteText = player.Note,
                TrySaveNote = note =>
                {
                    change.Note = note;
                    return Save(WatchListUtils.SaveWatchListNote);
                }
            };
            if (editor.ShowDialog() != true) return;
            player.Note = change.Note;
        }
        else if (action == PlayerAction.ClearNote)
        {
            if (!NoteEditWindow.ConfirmClear(this, TextUtils.PlayerHeading(player))) return;
            change.Note = "";
            if (!Save(WatchListUtils.SaveWatchListNote)) return;
            player.Note = "";
        }
        else return;

        ClearFeedback();
        RefreshMarkers(player);
        if (!Analysis.HasEditedSummary) RefreshSummary();
    }
}
