using ApeRadar.Models;
using ApeRadar.Utils;
using ApeRadar.ViewModels;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ApeRadar.Controls
{
    public partial class BattleAnalysisCharts : UserControl
    {
        private Battlefield? battle;
        private bool needsDistribution = true;
        private bool needsPlot = true;
        private RosterStatusViewModel? status;

        public BattleAnalysisCharts()
        {
            InitializeComponent();
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible) RenderCharts();
            };
            ShipAwareChartTooltip.Attach(Winrate);
            Distribution.IsVisibleChanged += (_, _) =>
            {
                if (Distribution.IsVisible) ChartUtils.EnsureLoaded(Distribution);
            };
        }

        internal void Initialize(RosterStatusViewModel rosterStatus, bool savePreference)
        {
            status = rosterStatus;
            status.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(RosterStatusViewModel.IsBusy) && Empty.IsVisible)
                    UpdateHint();
            };

            string font = ChartFontUtils.Resolve(Winrate.FontFamily);
            Winrate.XAxes = new[] { new Axis { IsVisible = false } };
            Winrate.YAxes = new[] { PercentageAxis() };
            var distribution = PercentageAxis();
            distribution.SeparatorsPaint = new SolidColorPaint(ChartUtils.GridLineColor);
            Distribution.XAxes = new[] { distribution };
            Distribution.YAxes = new[] { new Axis { IsVisible = false } };

            Axis PercentageAxis() => new()
            {
                Labeler = d => d.ToString("p1"),
                LabelsPaint = new SolidColorPaint { Color = ChartUtils.AxisTextColor, FontFamily = font },
                CrosshairPaint = new SolidColorPaint(SKColors.Gray)
            };

            int saved = Properties.Settings.Default.WinrateChartType;
            ChartType.SelectedIndex = saved is >= 0 and <= 5 ? saved : 5;
            Metric.SelectedIndex = DefaultMetric;
            Metric.SelectionChanged += (_, _) => InvalidatePlot();
            ChartType.SelectionChanged += (_, _) =>
            {
                if (ChartType.SelectedIndex < 0) return;
                Properties.Settings.Default.WinrateChartType = ChartType.SelectedIndex;
                if (savePreference) Properties.Settings.Default.Save();
                InvalidatePlot(distribution: false);
            };
        }

        private static int DefaultMetric => Properties.Settings.Default.WinrateTypeUsed == 0 ? 0 : 1;

        private string generatedSummary = "";
        internal bool HasEditedSummary => !Summary.IsReadOnly && Summary.Text != generatedSummary;

        internal void SetSummary(string? text)
        {
            bool unlocked = Properties.Settings.Default.OutputTextUnlock;
            SummaryPanel.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
            Summary.Text = text ?? "";
            generatedSummary = Summary.Text;
            Summary.IsEnabled = Summary.IsReadOnly || unlocked;
            SummaryAction.SetResourceReference(ContentControl.ContentProperty, unlocked ? "SummaryCopy" : "SummaryUnlock");
            if (unlocked) SummaryAction.ClearValue(ToolTipProperty);
            else SummaryAction.SetResourceReference(ToolTipProperty, "SummaryUnlockHint");
        }

        internal void SetBattle(Battlefield? next, bool resetMetric = false)
        {
            bool changed = next?.BattleStartTime != battle?.BattleStartTime || next?.BattleType != battle?.BattleType;
            if (changed) PanelScroll.ScrollToHome();
            battle = next;
            if ((changed || resetMetric) && Metric.SelectedIndex != DefaultMetric)
                Metric.SelectedIndex = DefaultMetric;
            else
                InvalidatePlot();
        }

        private void InvalidatePlot(bool distribution = true)
        {
            DismissTooltip();
            needsPlot = true;
            needsDistribution |= distribution;
            if (IsVisible) RenderCharts();
        }

        internal void DismissTooltip() => (Winrate.Tooltip as ShipAwareChartTooltip)?.Hide();

        private void RenderCharts()
        {
            if (!needsPlot)
            {
                if (Empty.Visibility == Visibility.Visible) UpdateHint();
                return;
            }

            needsPlot = false;
            var plot = battle == null ? null : new WinratePlot(battle, ChartType.SelectedIndex, Metric.SelectedIndex == 1);
            if (plot == null || plot.Allies.Length + plot.Enemies.Length == 0)
            {
                Plots.Visibility = Visibility.Collapsed;
                Empty.Visibility = Visibility.Visible;
                Winrate.Series = Distribution.Series = Array.Empty<ISeries>();
                Winrate.Sections = Array.Empty<RectangularSection>();
                UpdateHint();
                return;
            }

            Coverage.Text = string.Format((string)FindResource("ChartSample"), plot.Allies.Length, battle!.Allies.Count,
                plot.Enemies.Length, battle.Enemies.Count);
            Winrate.Series = ChartUtils.Winrates(plot);
            Winrate.Sections = ChartUtils.Sections(plot);
            if (needsDistribution) Distribution.Series = ChartUtils.Distribution(plot);
            needsDistribution = false;
            Empty.Visibility = Visibility.Collapsed;
            Plots.Visibility = Visibility.Visible;
        }

        private void UpdateHint()
        {
            bool busy = status?.IsBusy == true;
            bool noRoster = battle == null || battle.Allies.Count + battle.Enemies.Count == 0;
            bool alternate = !noRoster && battle!.Allies.Concat(battle.Enemies).Any(p => p.VisibleWinrate(Metric.SelectedIndex == 0).HasValue);
            EmptyHint.SetResourceReference(TextBlock.TextProperty, busy ? "RosterStatusMetadata" :
                noRoster ? "ChartWaitingForBattle" : alternate ? "ChartMissingMetric" : "ChartMissingAll");
            OpenReplay.Visibility = busy || alternate ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
