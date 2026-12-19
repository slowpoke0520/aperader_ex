using System;
using System.Windows.Controls;
using ApeRadar.ViewModels;

namespace ApeRadar.Controls
{
    public partial class PlayerMetricGroup : UserControl
    {
        private readonly RosterItems<MetricItemViewModel> items = new();

        public PlayerMetricGroup()
        {
            InitializeComponent();
            MetricItems.ItemsSource = items;
            DataContextChanged += (_, e) => items.ReplaceWith(
                (e.NewValue as RosterMetricColumnViewModel)?.Items ?? Array.Empty<MetricItemViewModel>());
        }
    }
}
