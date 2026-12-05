using System;
using System.Globalization;
using System.Linq;
using System.Windows.Data;

namespace BIMassist
{
    public class SearchTextConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            string _treeitemBlock = values.ElementAtOrDefault(0) as string ?? string.Empty;
            string _searchtext = values.ElementAtOrDefault(1) as string ?? string.Empty;

            return !string.IsNullOrEmpty(_searchtext)
                && _treeitemBlock.IndexOf(_searchtext, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
