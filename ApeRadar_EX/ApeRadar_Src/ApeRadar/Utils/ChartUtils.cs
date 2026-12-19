using ApeRadar.Models;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView;
using SkiaSharp;
using System;
using System.Linq;
using LiveChartsCore.Defaults;
using ApeRadar.Utils.Converters;
using System.Windows.Threading;

namespace ApeRadar.Utils
{
    static internal class ChartUtils
    {
        private static string PlayerTooltip(Player player, double winrate) =>
            $"{TextUtils.PlayerHeading(player)}\r\n{new ShipTierConverter().Convert(player.ShipTier, null!, null!, null!)} {player.ShipName}\r\n{winrate:p2}";

        // Match the two team labels in the roster and chart legend.
        private static readonly SKColor AllyColor = SKColor.Parse("#1B61CA");
        private static readonly SKColor EnemyColor = SKColor.Parse("#C73750");
        internal static readonly SKColor AxisTextColor = SKColor.Parse("#536174");
        internal static readonly SKColor GridLineColor = SKColor.Parse("#D7E0EA");

        public static void EnsureLoaded(LiveChartsCore.SkiaSharpView.WPF.CartesianChart chart)
        {
            // Initially collapsed charts can receive Loaded before their template creates the core.
            chart.ApplyTemplate();
            if (chart.IsLoaded && chart.CoreChart is Chart<LiveChartsCore.SkiaSharpView.Drawing.SkiaSharpDrawingContext> core && !core.IsLoaded)
            {
                // The new canvas subscribes to drawing requests in its own Loaded event.
                // Starting the core sooner can lose the first request and leave a blank chart.
                chart.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    if (chart.IsLoaded && chart.IsVisible && chart.CoreChart is Chart<LiveChartsCore.SkiaSharpView.Drawing.SkiaSharpDrawingContext> current && !current.IsLoaded)
                    {
                        current.Load();
                    }
                }));
            }
        }

        internal static RectangularSection[] Sections(WinratePlot plot) =>
            plot.Sections.Select((bounds, index) => new RectangularSection
            {
                Xi = bounds.Start,
                Xj = bounds.End,
                Fill = new SolidColorPaint(index % 2 == 0 ? new SKColor(243, 246, 250) : SKColors.White)
            }).ToArray();

        internal static ISeries[] Winrates(WinratePlot plot)
        {
            return new[] { Team(plot.Allies, AllyColor), Team(plot.Enemies, EnemyColor) };

            ISeries Team(WinratePoint[] values, SKColor color)
            {
                if (plot.IsLine)
                    return new LineSeries<WinratePoint>
                    {
                        Values = values,
                        Mapping = Map,
                        Stroke = new SolidColorPaint(color) { StrokeThickness = 3 },
                        Fill = null,
                        GeometrySize = 9,
                        GeometryFill = new SolidColorPaint(color),
                        GeometryStroke = null,
                        TooltipLabelFormatter = p => PlayerTooltip(p.Model!.Player, p.Model.Winrate)
                    };

                return new ColumnSeries<WinratePoint>
                {
                    Values = values,
                    Mapping = Map,
                    Stroke = null,
                    MaxBarWidth = 8,
                    Fill = new SolidColorPaint(color),
                    TooltipLabelFormatter = p => PlayerTooltip(p.Model!.Player, p.Model.Winrate)
                };
            }

            static void Map(WinratePoint value, LiveChartsCore.Kernel.ChartPoint point)
            {
                point.PrimaryValue = value.Winrate;
                point.SecondaryValue = value.Position;
            }
        }

        internal static ISeries[] Distribution(WinratePlot plot)
        {
            var density = plot.Density();
            return new ISeries[] { Team(density.Allies, AllyColor), Team(density.Enemies, EnemyColor) };

            static LineSeries<ObservablePoint> Team(ObservablePoint[] values, SKColor color) => new()
            {
                Values = values,
                Stroke = new SolidColorPaint(color) { StrokeThickness = 3 },
                Fill = null,
                GeometryFill = null,
                GeometryStroke = null,
                IsHoverable = false
            };
        }
    }
}
