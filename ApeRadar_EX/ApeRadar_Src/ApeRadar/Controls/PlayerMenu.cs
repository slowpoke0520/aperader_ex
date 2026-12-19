using ApeRadar.Models;
using ApeRadar.ViewModels;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace ApeRadar.Controls;

internal enum PlayerAction
{
    Encounter, Refresh, Copy, Official, Numbers, CustomMarker, FixedTeammate, EditNote, ClearNote,
    WatchPositive, WatchNegative, WatchCheater, WatchRemove
}

internal static class PlayerMenu
{
    // A recycled row must never act on a different player than the one the menu opened for.
    internal static void Attach(DataGrid grid, Action<Player, PlayerAction> execute,
        Func<Player, PlayerAction, string?>? rosterCheck = null)
    {
        grid.LoadingRow += (_, e) =>
        {
            if (e.Row.ContextMenu != null) return;
            DataGridRow row = e.Row;
            ContextMenu menu = new();
            row.ContextMenu = menu;
            Player? selected = null;
            void Invalidate()
            {
                selected = null;
                menu.IsOpen = false;
            }
            row.DataContextChanged += (_, _) => Invalidate();
            row.Unloaded += (_, _) => Invalidate();

            Player? Current() => row.Item switch
            {
                DashboardPlayerRowViewModel item => item.Player,
                PlayerRosterRowViewModel item => item.Player,
                Player player => player,
                _ => null
            };

            string? Reason(Player p, PlayerAction action) =>
                DisabledReason(p, action) ?? rosterCheck?.Invoke(p, action);

            menu.Opened += (_, _) =>
            {
                selected = Current();
                if (selected == null || !row.IsLoaded)
                {
                    menu.IsOpen = false;
                    return;
                }

                if (menu.Items.Count == 0) AddItems(menu, rosterCheck != null);
                foreach (MenuItem item in menu.Items.OfType<MenuItem>())
                {
                    var action = (PlayerAction)item.Tag;
                    item.Visibility = action == PlayerAction.Encounter && !selected.IsOtherPlayer
                        ? Visibility.Collapsed : Visibility.Visible;
                    string? reason = Reason(selected, action);
                    item.IsEnabled = reason == null;
                    item.IsChecked = action switch
                    {
                        PlayerAction.FixedTeammate => selected.IsFixedTeammate,
                        PlayerAction.CustomMarker => selected.IsCustomMarked,
                        _ => action != PlayerAction.WatchRemove && WatchValue(action) == selected.WatchStatus
                    };
                    if (action == PlayerAction.CustomMarker)
                        item.SetResourceReference(HeaderedItemsControl.HeaderProperty, item.IsChecked ? "ContextMenuUnsetCustomMarker" : "ContextMenuCustomMarker");
                    if (action == PlayerAction.FixedTeammate)
                        item.SetResourceReference(HeaderedItemsControl.HeaderProperty, item.IsChecked ? "ContextMenuUnsetFixedTeammate" : "ContextMenuFixedTeammate");

                    string? hint = reason ?? action switch
                    {
                        PlayerAction.WatchRemove => "PlayerClearStatusHint",
                        PlayerAction.FixedTeammate => "PlayerFixedHint",
                        _ => null
                    };
                    item.ToolTip = hint == null ? null : menu.TryFindResource(hint);
                    AutomationProperties.SetHelpText(item, item.ToolTip as string ?? "");
                }
            };

            menu.AddHandler(MenuItem.ClickEvent, new RoutedEventHandler((_, args) =>
            {
                if (args.OriginalSource is not MenuItem { Tag: PlayerAction action } ||
                    selected == null || !ReferenceEquals(selected, Current()) || Reason(selected, action) != null) return;
                if (action is PlayerAction.Official or PlayerAction.Numbers) OpenProfile(row, selected, action);
                else execute(selected, action);
            }));
        };
    }

    private static void AddItems(ContextMenu menu, bool roster)
    {
        void Add(PlayerAction action, string? key = null)
        {
            var item = new MenuItem { Tag = action, Icon = menu.FindResource($"MenuGlyph{action}") };
            if (key != null) item.SetResourceReference(HeaderedItemsControl.HeaderProperty, key);
            ToolTipService.SetShowOnDisabled(item, true);
            menu.Items.Add(item);
        }

        if (roster)
        {
            Add(PlayerAction.Encounter, "EncounterOpen");
            Add(PlayerAction.Refresh, "ContextMenuRefreshPlayer");
            Add(PlayerAction.Copy, "ContextMenuCopyPlayerStatistics");
            menu.Items.Add(new Separator());
        }
        Add(PlayerAction.Official, "ContextMenuCheckOnWoWSOfficialSite");
        Add(PlayerAction.Numbers, "ContextMenuCheckOnWoWSNumbers");
        menu.Items.Add(new Separator());
        Add(PlayerAction.CustomMarker);
        if (roster) Add(PlayerAction.FixedTeammate);
        Add(PlayerAction.EditNote, "ContextMenuEditNote");
        Add(PlayerAction.ClearNote, "ContextMenuClearNote");
        menu.Items.Add(new Separator());
        Add(PlayerAction.WatchPositive, "ContextMenuAddToWatchListPositive");
        Add(PlayerAction.WatchNegative, "ContextMenuAddToWatchListNegtive");
        Add(PlayerAction.WatchCheater, "ContextMenuAddToWatchListCheater");
        Add(PlayerAction.WatchRemove, "ContextMenuRemoveFromWatchList");
    }

    internal static WatchStatus? WatchValue(PlayerAction action) => action switch
    {
        PlayerAction.WatchPositive => WatchStatus.POSITIVE,
        PlayerAction.WatchNegative => WatchStatus.NEGTIVE,
        PlayerAction.WatchCheater => WatchStatus.CHEATER,
        PlayerAction.WatchRemove => WatchStatus.NONE,
        _ => null
    };

    internal static string? DisabledReason(Player player, PlayerAction action)
    {
        if (action == PlayerAction.Copy)
            return player.CanCopySummary ? null : "PlayerActionNoAccount";
        if (player.Server == Server.AUTO || !Enum.IsDefined(player.Server)) return "PlayerActionNoAccount";
        if (action == PlayerAction.Refresh)
            return player.CanRefreshData ? null : "PlayerActionNoAccount";
        if (!player.CanManageWatchList)
            return "PlayerActionNoAccount";
        if (WatchValue(action) == player.WatchStatus)
            return action == PlayerAction.WatchRemove ? "PlayerNotWatched" : "PlayerAlreadyWatched";
        return action switch
        {
            PlayerAction.Numbers when ServerExt.GetWoWSNumbersUrlStringByServer(player.Server) == null => "NumbersUnavailable",
            PlayerAction.FixedTeammate when !player.CanBeFixedTeammate => "FixedTeammateAllyOnly",
            PlayerAction.ClearNote when string.IsNullOrWhiteSpace(player.Note) => "PlayerNoteEmpty",
            _ => null
        };
    }

    internal static string? ProfileUrl(Player player, PlayerAction action)
    {
        if (DisabledReason(player, action) != null) return null;
        return action switch
        {
            PlayerAction.Official => $"https://profile.{ServerExt.GetFullUrlStringByServer(player.Server)}/statistics/{player.ID}/",
            PlayerAction.Numbers => $"{ServerExt.GetWoWSNumbersUrlStringByServer(player.Server)}/player/{player.ID}%2C{Uri.EscapeDataString(player.Name)}/",
            _ => null
        };
    }

    private static void OpenProfile(DataGridRow row, Player player, PlayerAction action)
    {
        if (ProfileUrl(player, action) is not string url) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(Window.GetWindow(row), (string)row.FindResource("PlayerProfileFailed"));
        }
    }
}
