using ApeRadar.History;
using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace ApeRadar.Utils.Converters
{
    /// <summary>
    /// Accessible colour tokens used by the history window.  The foregrounds are
    /// deliberately darker than the traditional PR palette so they stay legible
    /// on the light backgrounds used by the standard WPF theme.
    /// </summary>
    internal static class HistoryColorPalette
    {
        internal static readonly Brush WinForeground = CreateBrush("#1E7A3A");
        internal static readonly Brush WinBackground = CreateBrush("#EAF6EC");
        internal static readonly Brush LossForeground = CreateBrush("#B42318");
        internal static readonly Brush LossBackground = CreateBrush("#FDECEA");
        internal static readonly Brush DrawForeground = CreateBrush("#7A5B00");
        internal static readonly Brush DrawBackground = CreateBrush("#FFF8D7");
        internal static readonly Brush UnknownForeground = CreateBrush("#5B636B");
        internal static readonly Brush UnknownBackground = CreateBrush("#F1F3F5");

        internal static Brush GetResultBackground(object? value) => value switch
        {
            BattleResult.Win => WinBackground,
            BattleResult.Loss => LossBackground,
            BattleResult.Draw or BattleResult.UnknownNonWin => DrawBackground,
            _ => UnknownBackground
        };

        internal static Brush GetPrForeground(object? value) => TryGetPr(value, out var pr)
            ? RosterMetricBrushConverter.ForValue(pr, ViewModels.RosterMetricKind.PersonalRating)
            : UnknownForeground;

        private static bool TryGetPr(object? value, out double pr)
        {
            switch (value)
            {
                case double number when double.IsFinite(number) && number >= 0:
                    pr = number;
                    return true;
                case float number when float.IsFinite(number) && number >= 0:
                    pr = number;
                    return true;
                case decimal number when number >= 0:
                    pr = (double)number;
                    return true;
                case int number when number >= 0:
                    pr = number;
                    return true;
                default:
                    pr = 0;
                    return false;
            }
        }

        private static Brush CreateBrush(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }
    }

    internal sealed class BattleResultBackgroundColorConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            HistoryColorPalette.GetResultBackground(value);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    internal sealed class HistoryPrColorConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            HistoryColorPalette.GetPrForeground(value);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
