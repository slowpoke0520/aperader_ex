using ApeRadar.Controls;
using ApeRadar.History;
using ApeRadar.Models;
using ApeRadar.Utils;
using System;
using System.IO;
using System.Linq;

namespace ApeRadar;

partial class MainWindow
{
    internal string WatchListPath { get; init; } = WatchListUtils.DefaultPath;

    private void InitializePlayerActions()
    {
        foreach (var card in new[] { PlayerDetailCardContent, DashboardView.PlayerDetailCardContent })
        {
            card.RefreshRequested += RefreshPlayer;
            card.EncounterRequested += OpenEncounters;
            card.CopyRequested += player => CopyPlayerSummary(player, card.CopyFeedback);
        }
        PlayerMenu.Attach(useDashboardInterface ? DashboardView.AlliesGrid : DataGridAlliesList, ApplyPlayerAction, RosterActionReason);
        PlayerMenu.Attach(useDashboardInterface ? DashboardView.EnemiesGrid : DataGridEnemiesList, ApplyPlayerAction, RosterActionReason);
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
                EncounterHistoryUtils.ToggleFixedTeammate(player);
                if (DataContext is Battlefield battle && currentBattleID != "")
                    EncounterHistoryUtils.ApplyRecentEncounterMarkers(battle.Allies.Concat(battle.Enemies), currentBattleID, currentBattleStartTime);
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                ArgumentException or InvalidCastException or FormatException or Newtonsoft.Json.JsonException or OverflowException)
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
        RefreshPlayerList();
        if (!Analysis.HasEditedSummary) RefreshSummary();
    }
}
