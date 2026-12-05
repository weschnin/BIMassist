using System.Windows;
using System.Windows.Controls;

namespace BIMassist.UI.Services;

/// <summary>Local style opt-in for detached popup roots, including string-generated tooltips.</summary>
public static class PopupTheme
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(PopupTheme), new PropertyMetadata(false, Changed));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void Changed(DependencyObject source, DependencyPropertyChangedEventArgs args)
    {
        switch (source)
        {
            case ToolTip tooltip:
                if ((bool)args.NewValue) tooltip.Opened += Opened;
                else tooltip.Opened -= Opened;
                break;
            case ContextMenu menu:
                if ((bool)args.NewValue) menu.Opened += Opened;
                else menu.Opened -= Opened;
                break;
        }
    }

    private static void Opened(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement root) ThemeService.Apply(root);
    }
}
