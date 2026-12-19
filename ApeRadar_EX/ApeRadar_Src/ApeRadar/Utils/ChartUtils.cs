using ApeRadar.Models;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView;
using SkiaSharp;
using System;
using System.Collections.Generic;
using LiveChartsCore.Defaults;
using ApeRadar.Utils.Converters;
using System.Windows.Threading;

namespace ApeRadar.Utils
{
    static internal class ChartUtils
    {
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

        public static RectangularSection[] GetWinrateChartSections(Battlefield battlefield, int chartType)
        {
            List<RectangularSection> result = new();
            List<double[]> sections = battlefield.GetSectionsForPlot(chartType);
            if (sections.Count <= 1)
            {
                return result.ToArray();
            }
            for (int i = 0; i < sections.Count; i++)
            {
                result.Add(new RectangularSection
                {
                    Xi = sections[i][0],
                    Xj = sections[i][1],
                    Fill = i % 2 == 0 ? new SolidColorPaint { Color = new SKColor(243, 246, 250) } : new SolidColorPaint { Color = SKColors.White }
                });
            }
            return result.ToArray();
        }

        public static ISeries[] GetWinrateChartSeries(Battlefield battlefield, int chartType)
        {
            List<List<Player?>> playerListForPlot = battlefield.GetPlayersForPlot(chartType);
            return chartType switch
            {
                0 => GetWinrateChartColumnSeries(playerListForPlot),
                1 => GetWinrateChartColumnSeries(playerListForPlot),
                2 => GetWinrateChartColumnSeries(playerListForPlot),
                3 => GetWinrateChartColumnSeries(playerListForPlot),
                4 => GetWinrateChartLineSeries(playerListForPlot),
                5 => GetWinrateChartLineSeries(playerListForPlot),
                _ => GetWinrateChartLineSeries(playerListForPlot),
            };
        }

        private static ISeries[] GetWinrateChartLineSeries(List<List<Player?>> playerList)
        {
            return new ISeries[]
            {
                new LineSeries<Player?>
                {
                    Name = "Allies",
                    Values = playerList[0],
                    Mapping = (player, point) =>
                    {
                        point.PrimaryValue = (Properties.Settings.Default.WinrateTypeUsed == 0) ? player!.AccountWinrate : player!.WeightedWinrate;
                        point.SecondaryValue = player.PlotXPosition;
                    },
                    Stroke = new SolidColorPaint(AllyColor) { StrokeThickness = 3 },
                    Fill = null,
                    GeometrySize = 9,
                    GeometryFill = new SolidColorPaint(AllyColor),
                    GeometryStroke = null,
                    TooltipLabelFormatter = (chartPoint) => $"{chartPoint.Model!.ClanTag} {chartPoint.Model.Name}\r\n{new ShipTierConverter().Convert(chartPoint.Model.ShipTier,null,null,null)} {chartPoint.Model.ShipName}\r\n{chartPoint.PrimaryValue:p2}"
                },
                new LineSeries<Player?>
                {
                    Name = "Enemies",
                    Values = playerList[1],
                    Mapping = (player, point) =>
                    {
                        point.PrimaryValue = (Properties.Settings.Default.WinrateTypeUsed == 0) ? player!.AccountWinrate : player!.WeightedWinrate;
                        point.SecondaryValue = player.PlotXPosition;
                    },
                    Stroke = new SolidColorPaint(EnemyColor) { StrokeThickness = 3 },
                    Fill = null,
                    GeometrySize = 9,
                    GeometryFill = new SolidColorPaint(EnemyColor),
                    GeometryStroke = null,
                    TooltipLabelFormatter = (chartPoint) => $"{chartPoint.Model!.ClanTag} {chartPoint.Model.Name}\r\n{new ShipTierConverter().Convert(chartPoint.Model.ShipTier,null,null,null)} {chartPoint.Model.ShipName}\r\n{chartPoint.PrimaryValue:p2}",
                }
            };
        }

        private static ISeries[] GetWinrateChartColumnSeries(List<List<Player?>> playerList)
        {
            return new ISeries[]
            {
                new ColumnSeries<Player?>
                {
                    Values = playerList[0],
                    Mapping = (player, point) =>
                    {
                        point.PrimaryValue = (Properties.Settings.Default.WinrateTypeUsed == 0) ? player!.AccountWinrate : player!.WeightedWinrate;
                        point.SecondaryValue = player.PlotXPosition;
                    },
                    Stroke = null,
                    MaxBarWidth = 8,
                    Fill = new SolidColorPaint(AllyColor),
                    TooltipLabelFormatter = (chartPoint) => $"{chartPoint.Model!.ClanTag} {chartPoint.Model.Name}\r\n{new ShipTierConverter().Convert(chartPoint.Model.ShipTier,null,null,null)} {chartPoint.Model.ShipName}\r\n{chartPoint.PrimaryValue:p2}",
                },
                new ColumnSeries<Player?>
                {
                    Values = playerList[1],
                    Mapping = (player, point) =>
                    {
                        point.PrimaryValue = (Properties.Settings.Default.WinrateTypeUsed == 0) ? player!.AccountWinrate : player!.WeightedWinrate;
                        point.SecondaryValue = player.PlotXPosition;
                    },
                    Stroke = null,
                    MaxBarWidth = 8,
                    Fill = new SolidColorPaint(EnemyColor),
                    TooltipLabelFormatter = (chartPoint) => $"{chartPoint.Model!.ClanTag} {chartPoint.Model.Name}\r\n{new ShipTierConverter().Convert(chartPoint.Model.ShipTier,null,null,null)} {chartPoint.Model.ShipName}\r\n{chartPoint.PrimaryValue:p2}",
                },
            };
        }

        public static ISeries[] GetKDEChartSeries(Battlefield battlefield)
        {
            List<ObservablePoint[]> KDEListForPlot = battlefield.GetPlayersKDEForPlot();

            ISeries[] chartSeriesWinrateKDE = new ISeries[]
            {
                new LineSeries<ObservablePoint>
                {
                    Name = "Allies",
                    Values = KDEListForPlot[0],
                    Stroke = new SolidColorPaint(AllyColor) { StrokeThickness = 3 },
                    Fill = null,
                    GeometryFill = null,
                    GeometryStroke = null,
                    IsHoverable = false
                },
                new LineSeries<ObservablePoint>
                {
                    Name = "Enemies",
                    Values = KDEListForPlot[1],
                    Stroke = new SolidColorPaint(EnemyColor) { StrokeThickness = 3 },
                    Fill = null,
                    GeometryFill = null,
                    GeometryStroke = null,
                    IsHoverable = false
                }
            };
            return chartSeriesWinrateKDE;
        }
    }
}
