using System;
using System.Globalization;
using System.Windows.Data;

namespace BIMassist.Views
{
    // The toolbar rows can wrap. Keep a usable list viewport at either splitter limit.
    public sealed class BgkPaneMinimumHeightConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            double minimum = double.Parse((string)parameter, CultureInfo.InvariantCulture);
            foreach (var value in values)
                if (value is double height) minimum += height;
            return minimum;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
