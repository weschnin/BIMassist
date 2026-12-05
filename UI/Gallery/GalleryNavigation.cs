using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using BIMassist.UI.Controls;

namespace BIMassist.UI.Gallery;

internal static class GalleryNavigation
{
    internal static DataTemplate CreateTemplate(FrameworkElement resources)
    {
        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var icon = new FrameworkElementFactory(typeof(VectorIcon));
        icon.SetBinding(VectorIcon.GeometryProperty, new Binding { Converter = new PageIcon(resources) });
        row.AppendChild(icon);
        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetBinding(TextBlock.TextProperty, new Binding());
        label.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 0, 0, 0));
        label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        label.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(NavigationView.IsPaneOpen))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(NavigationView), 1),
            Converter = new BooleanToVisibilityConverter()
        });
        row.AppendChild(label);
        return new DataTemplate { VisualTree = row };
    }

    private sealed class PageIcon(FrameworkElement resources) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => resources.FindResource("Icon." + ((value as string) switch
        {
            "Dashboard" => "Dashboard", "Foundations" => "Layers", "Buttons & menus" => "Grid",
            "Inputs & selection" => "Edit", "Data & editing" => "Table", "Lists & structure" => "List",
            "Feedback & dialogs" => "Information", "Icons & attribution" => "Box", _ => "Folder"
        }));
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
