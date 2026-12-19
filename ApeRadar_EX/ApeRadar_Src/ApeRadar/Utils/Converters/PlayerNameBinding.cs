using System;
using System.Globalization;
using System.Windows.Data;

namespace ApeRadar.Utils.Converters
{
    // Every copy of the identity, including tooltips and open cards, follows the same live setting.
    public sealed class PlayerNameBinding : MultiBinding
    {
        private static readonly IMultiValueConverter Mask = new NameConverter();

        public PlayerNameBinding(string path)
        {
            Mode = BindingMode.OneWay;
            Bindings.Add(new Binding(path));
            Bindings.Add(new Binding(nameof(Properties.Settings.PlayerNamesVisibility)) { Source = Properties.Settings.Default });
            Converter = Mask;
        }

        private sealed class NameConverter : IMultiValueConverter
        {
            public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
                TextUtils.DisplayIdentity(values[0] as string, values[1] is true);

            public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
                throw new NotSupportedException();
        }
    }
}
