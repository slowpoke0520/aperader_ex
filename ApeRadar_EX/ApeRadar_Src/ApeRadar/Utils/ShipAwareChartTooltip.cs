using ApeRadar.History;
using ApeRadar.Models;
using LiveChartsCore;
using LiveChartsCore.Kernel;
using LiveChartsCore.Kernel.Sketches;
using LiveChartsCore.SkiaSharpView.Drawing;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CartesianChart = LiveChartsCore.SkiaSharpView.WPF.CartesianChart;

namespace ApeRadar.Utils
{
    internal sealed class ShipAwareChartTooltip : IChartTooltip<SkiaSharpDrawingContext>
    {
        private readonly Popup popup = new()
        {
            AllowsTransparency = true,
            Placement = PlacementMode.RelativePoint,
            StaysOpen = true,
            IsHitTestVisible = false,
            Focusable = false
        };

        internal static void Attach(CartesianChart chart)
        {
            var tooltip = new ShipAwareChartTooltip();
            tooltip.popup.PlacementTarget = chart;
            Window? owner = null;
            void Close(object? sender, System.EventArgs e) => tooltip.Hide();
            chart.MouseLeave += Close;
            chart.IsVisibleChanged += (_, _) =>
            {
                if (owner != null) owner.Deactivated -= Close;
                if (!chart.IsVisible)
                {
                    tooltip.Hide();
                    owner = null;
                    return;
                }

                // The WPF template installs its default tooltip, including on a delayed first show.
                ChartUtils.EnsureLoaded(chart);
                chart.Tooltip = tooltip;
                owner = Window.GetWindow(chart);
                if (owner != null) owner.Deactivated += Close;
            };
        }

        public void Show(IEnumerable<ChartPoint> points, Chart<SkiaSharpDrawingContext> chart)
        {
            ChartPoint[] visiblePoints = points.Where(point => !point.IsEmpty).ToArray();
            if (visiblePoints.Length == 0)
            {
                Hide();
                return;
            }

            popup.Dispatcher.Invoke(() =>
            {
                if (popup.PlacementTarget is not CartesianChart { IsVisible: true } target) return;
                Point pointer = Mouse.GetPosition(target);
                popup.HorizontalOffset = pointer.X + 12;
                popup.VerticalOffset = pointer.Y + 12;
                StackPanel rows = new() { Margin = new Thickness(2) };
                foreach (ChartPoint point in visiblePoints) rows.Children.Add(BuildPoint(point));
                popup.Child = new Border
                {
                    Background = Brushes.White,
                    BorderBrush = new SolidColorBrush(Color.FromRgb(204, 214, 226)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(9, 7, 9, 7),
                    Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, Opacity = 0.18, ShadowDepth = 2 },
                    Child = rows
                };
                popup.IsOpen = true;
            });
        }

        public void Hide()
        {
            if (popup.Dispatcher.HasShutdownStarted) return;
            popup.Dispatcher.Invoke(() =>
            {
                popup.IsOpen = false;
                popup.Child = null;
            });
        }

        private static FrameworkElement BuildPoint(ChartPoint point)
        {
            object? model = point.Context.DataSource;
            string shipName = "";
            string shipType = "";
            string heading = point.Context.Series.Name ?? "";
            string value = point.PrimaryValue.ToString("0.00", CultureInfo.CurrentCulture);

            if (model is WinratePoint winrate)
            {
                Player player = winrate.Player;
                heading = TextUtils.PlayerHeading(player);
                shipName = $"{new Converters.ShipTierConverter().Convert(player.ShipTier, null!, null!, CultureInfo.CurrentCulture)} {player.ShipName}".Trim();
                shipType = player.ShipType;
                value = point.PrimaryValue.ToString("P2", CultureInfo.CurrentCulture);
            }
            else if (model is HistoryTrendPoint history)
            {
                heading = history.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);
                shipName = history.ShipName;
                shipType = history.ShipType;
                value = $"{point.Context.Series.Name}: {point.AsTooltipString}";
            }
            else if (!string.IsNullOrWhiteSpace(point.AsTooltipString))
            {
                value = point.AsTooltipString;
            }

            StackPanel content = new() { Margin = new Thickness(0, 1, 0, 3) };
            if (!string.IsNullOrWhiteSpace(heading))
                content.Children.Add(new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(22, 34, 53)) });
            if (!string.IsNullOrWhiteSpace(shipName))
            {
                StackPanel ship = new() { Orientation = Orientation.Horizontal };
                ship.Children.Add(new TextBlock { Text = shipName, Foreground = new SolidColorBrush(Color.FromRgb(83, 97, 116)), VerticalAlignment = VerticalAlignment.Center });
                if (model is WinratePoint)
                    ship.Children.Add(new ShipTypeIconBadge { ShipType = shipType, Margin = new Thickness(4, 0, 0, 0) });
                content.Children.Add(ship);
            }
            content.Children.Add(new TextBlock { Text = value, Foreground = Brushes.Black });
            return content;
        }
    }
}
