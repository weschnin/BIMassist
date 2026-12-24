using System.Windows;

namespace BIMassist.UI.Services;

/// <summary>Opts a themed grid out of resizing via the next column's left edge.</summary>
public static class DataGridColumnResize
{
    public static readonly DependencyProperty RightEdgeOnlyProperty = DependencyProperty.RegisterAttached(
        "RightEdgeOnly", typeof(bool), typeof(DataGridColumnResize),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetRightEdgeOnly(DependencyObject target) => (bool)target.GetValue(RightEdgeOnlyProperty);

    public static void SetRightEdgeOnly(DependencyObject target, bool value) => target.SetValue(RightEdgeOnlyProperty, value);
}
