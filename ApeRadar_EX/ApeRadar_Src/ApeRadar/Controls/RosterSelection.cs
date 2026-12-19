using ApeRadar.Models;
using ApeRadar.ViewModels;
using System;
using System.Linq;
using System.Windows.Controls;

namespace ApeRadar.Controls;

internal static class RosterSelection
{
    internal static Player? PlayerFor(object? item) => item switch
    {
        DashboardPlayerRowViewModel dashboard => dashboard.Player,
        PlayerRosterRowViewModel classic => classic.Player,
        Player player => player,
        _ => null
    };

    // Only for changes within one battle. Row indices and containers can be reused by WPF.
    internal static void Preserve(Action change, params DataGrid[] grids)
    {
        var selected = grids.Select(grid => (grid, PlayerFor(grid.SelectedItem), grid.CurrentColumn)).ToArray();
        change();
        foreach (var (grid, player, column) in selected)
        {
            if (player == null) continue;
            if (ReferenceEquals(PlayerFor(grid.SelectedItem), player) &&
                ReferenceEquals(grid.SelectedItem, grid.CurrentCell.Item)) continue;

            object? item = grid.Items.Cast<object>().FirstOrDefault(row => ReferenceEquals(PlayerFor(row), player));
            if (item == null && !player.Identity.HasAccountId)
            {
                // A retry can replace a player with an unknown account by a resolved one.
                var matches = grid.Items.Cast<object>().Where(row => PlayerFor(row) is Player candidate &&
                    player.Identity.MatchesResult(candidate.Identity)).Take(2).ToArray();
                if (matches.Length == 1) item = matches[0];
            }
            grid.SelectedItem = item;
            if (item == null)
            {
                // Filtering out a player must not redirect the next keyboard command to another row.
                grid.CurrentCell = default;
                continue;
            }
            var active = column != null && grid.Columns.Contains(column) ? column : grid.Columns.FirstOrDefault();
            if (active != null) grid.CurrentCell = new DataGridCellInfo(item, active);
            grid.ScrollIntoView(item);
        }
    }
}
