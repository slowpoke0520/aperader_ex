using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ApeRadar.Utils
{
    internal static class ShipTypePresentation
    {
        private static readonly IReadOnlyDictionary<string, string> IconFiles =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["AirCarrier"] = "aircarrier",
                ["Battleship"] = "battleship",
                ["Cruiser"] = "cruiser",
                ["Destroyer"] = "destroyer",
                ["Submarine"] = "submarine"
            };

        private static readonly Dictionary<string, ImageSource> IconCache = new(StringComparer.OrdinalIgnoreCase);

        public static ImageSource? GetIcon(string? shipType)
        {
            if (string.IsNullOrWhiteSpace(shipType) || !IconFiles.TryGetValue(shipType, out string? file)) return null;
            lock (IconCache)
            {
                if (IconCache.TryGetValue(shipType, out ImageSource? cached)) return cached;
                BitmapImage image = new();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.UriSource = new Uri($"pack://application:,,,/ApeRadar;component/Resources/Image/ShipTypes/{file}.png", UriKind.Absolute);
                image.EndInit();
                image.Freeze();
                IconCache[shipType] = image;
                return image;
            }
        }

        internal static string DisplayNameKey(string shipType) =>
            "ShipType" + (IconFiles.Keys.FirstOrDefault(name => name.Equals(shipType, StringComparison.OrdinalIgnoreCase)) ?? shipType);

        public static string GetDisplayName(string? shipType)
        {
            if (string.IsNullOrWhiteSpace(shipType)) return "";
            string resourceKey = DisplayNameKey(shipType);
            return Application.Current?.TryFindResource(resourceKey) as string ?? shipType;
        }
    }

    public sealed class ShipTypeIconBadge : Border
    {
        private static readonly SolidColorBrush NeutralTint = CreateFrozenBrush(Color.FromRgb(76, 96, 120));
        private readonly Border iconShape = new()
        {
            Background = NeutralTint,
            SnapsToDevicePixels = true
        };

        public static readonly DependencyProperty ShipTypeProperty = DependencyProperty.Register(
            nameof(ShipType),
            typeof(string),
            typeof(ShipTypeIconBadge),
            new FrameworkPropertyMetadata("", (dependencyObject, _) => ((ShipTypeIconBadge)dependencyObject).Refresh()));

        public string ShipType
        {
            get => (string)GetValue(ShipTypeProperty);
            set => SetValue(ShipTypeProperty, value);
        }

        public static readonly DependencyProperty TintBrushProperty = DependencyProperty.Register(
            nameof(TintBrush),
            typeof(Brush),
            typeof(ShipTypeIconBadge),
            new FrameworkPropertyMetadata(NeutralTint, (dependencyObject, _) => ((ShipTypeIconBadge)dependencyObject).Refresh()));

        public Brush TintBrush
        {
            get => (Brush)GetValue(TintBrushProperty);
            set => SetValue(TintBrushProperty, value);
        }

        internal ImageSource? IconSource { get; private set; }

        public ShipTypeIconBadge()
        {
            Width = 20;
            Height = 20;
            Padding = new Thickness(0);
            BorderThickness = new Thickness(0);
            Background = Brushes.Transparent;
            BorderBrush = Brushes.Transparent;
            VerticalAlignment = VerticalAlignment.Center;
            SnapsToDevicePixels = true;
            Child = iconShape;
            PropertyChangedEventManager.AddHandler(Properties.Settings.Default, VisibilityChanged,
                nameof(Properties.Settings.ShowShipTypeIcon));
            Refresh();
        }

        private void VisibilityChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

        private void Refresh()
        {
            ImageSource? source = Properties.Settings.Default.ShowShipTypeIcon
                ? ShipTypePresentation.GetIcon(ShipType)
                : null;
            iconShape.Background = TintBrush ?? NeutralTint;
            Visibility = source == null ? Visibility.Collapsed : Visibility.Visible;
            if (ReferenceEquals(source, IconSource)) return;
            IconSource = source;
            iconShape.OpacityMask = source == null ? null : new ImageBrush(source) { Stretch = Stretch.Uniform };
            if (source == null) ClearValue(ToolTipProperty);
            else SetResourceReference(ToolTipProperty, ShipTypePresentation.DisplayNameKey(ShipType));
        }

        private static SolidColorBrush CreateFrozenBrush(Color color)
        {
            SolidColorBrush brush = new(color);
            brush.Freeze();
            return brush;
        }
    }

    public sealed class ShipRelationBrushConverter : IValueConverter
    {
        private static readonly SolidColorBrush Ally = CreateFrozenBrush(Color.FromRgb(35, 126, 78));
        private static readonly SolidColorBrush Enemy = CreateFrozenBrush(Color.FromRgb(184, 50, 50));
        private static readonly SolidColorBrush Neutral = CreateFrozenBrush(Color.FromRgb(76, 96, 120));

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => (value as string) switch
        {
            "0" or "1" => Ally,
            "2" => Enemy,
            _ => Neutral
        };

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();

        private static SolidColorBrush CreateFrozenBrush(Color color)
        {
            SolidColorBrush brush = new(color);
            brush.Freeze();
            return brush;
        }
    }
}
