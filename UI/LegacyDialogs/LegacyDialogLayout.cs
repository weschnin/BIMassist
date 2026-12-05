using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using BIMassist.UI.Services;

namespace BIMassist.UI.LegacyDialogs;

/// <summary>Native, host-independent dialog composition. Owners are handles, never API objects.</summary>
internal static class LegacyDialogLayout
{
    internal static void Initialize(Window window, string title, double width, nint ownerHandle = default)
    {
        window.Title = title;
        window.Width = width;
        window.MinWidth = 340;
        window.SizeToContent = SizeToContent.Height;
        window.MaxHeight = SystemParameters.WorkArea.Height;
        window.ResizeMode = ResizeMode.CanResize;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = ownerHandle == 0 ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ThemeService.Apply(window);
        if (ownerHandle != 0) new WindowInteropHelper(window).Owner = ownerHandle;
    }

    internal static TextBlock Text(string text, string brush = "Brush.TextPrimary")
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }

    internal static Button Button(string text, string style)
    {
        var button = new Button { Content = text, MinWidth = 100, Margin = new Thickness(8, 0, 0, 0) };
        button.SetResourceReference(FrameworkElement.StyleProperty, style);
        return button;
    }

    internal static StackPanel Actions(params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        foreach (var button in buttons) row.Children.Add(button);
        return row;
    }

    internal static ScrollViewer Body(StackPanel body) => new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Content = new Border { Padding = new Thickness(24), Child = body }
    };
}
