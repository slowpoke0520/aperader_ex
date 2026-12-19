using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ApeRadar.Controls;

// WPF can shrink even pixel columns when a resize and an ItemsSource change happen together.
// Keep the declared star ratios and assign only those columns the space left by the fixed ones.
internal sealed class HistoryTableColumns(double extraSpace)
{
    private readonly Dictionary<DataGridColumn, double> weights = new();

    public void Fit(DataGrid table)
    {
        foreach (var column in table.Columns.Where(c => c.Width.IsStar))
            weights.TryAdd(column, column.Width.Value);

        var pending = table.Columns.Where(weights.ContainsKey).ToList();
        if (pending.Count == 0 || table.ActualWidth <= 0) return;
        double fixedWidth = table.Columns.Where(c => !weights.ContainsKey(c))
            .Sum(c => Math.Max(c.MinWidth, c.Width.Value));
        double remaining = Math.Max(0, table.ActualWidth - SystemParameters.VerticalScrollBarWidth - extraSpace - fixedWidth);

        while (pending.Count > 0)
        {
            double total = pending.Sum(c => weights[c]);
            var constrained = pending.Where(c => remaining * weights[c] / total < c.MinWidth).ToArray();
            if (constrained.Length == 0)
            {
                foreach (var column in pending)
                    column.Width = new DataGridLength(remaining * weights[column] / total);
                return;
            }
            foreach (var column in constrained)
            {
                column.Width = new DataGridLength(column.MinWidth);
                remaining = Math.Max(0, remaining - column.MinWidth);
                pending.Remove(column);
            }
        }
    }
}
