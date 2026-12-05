using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace BIMassist.UI.Infrastructure;

internal static class KitUi
{
    internal static TextBlock Text(string text, string size = "Body", string brush = "TextPrimary")
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        block.SetResourceReference(FrameworkElement.StyleProperty, "Typography." + size);
        block.SetResourceReference(TextBlock.FontSizeProperty, "FontSize." + size);
        block.SetResourceReference(TextBlock.ForegroundProperty, "Brush." + brush);
        return block;
    }
    internal static TextBlock Heading(string text) => Text(text, "Heading");
    internal static StackPanel Stack(params UIElement[] items)
    {
        var panel = new StackPanel(); foreach (var item in items) panel.Children.Add(item); return panel;
    }
    internal static WrapPanel Row(params UIElement[] items)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (var item in items) { if (item is FrameworkElement element) element.Margin = new Thickness(0, 0, 8, 8); row.Children.Add(item); }
        return row;
    }
    internal static Button Button(string text, string style = "SecondaryButton", Action? action = null)
    {
        var button = new Button { Content = text, MinHeight = 34, ToolTip = text };
        button.SetResourceReference(FrameworkElement.StyleProperty, style);
        AutomationProperties.SetName(button, text.Replace("_", ""));
        if (action != null) button.Click += (_, _) => action(); return button;
    }
    internal static Border Card(UIElement content)
    {
        var border = new Border { Child = content, Padding = new Thickness(20), Margin = new Thickness(0, 0, 0, 16), BorderThickness = new Thickness(1) };
        border.SetResourceReference(Border.BackgroundProperty, "Brush.Surface");
        border.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        border.SetResourceReference(Border.CornerRadiusProperty, "Radius.Large"); return border;
    }
    internal static StackPanel Field(string label, FrameworkElement control)
    {
        AutomationProperties.SetName(control, label.Replace("_", ""));
        UIElement target = control switch { Controls.NumericInput numeric => numeric.Editor, Controls.SearchBox search => search.Editor, _ => control };
        var caption = new Label { Content = label, Target = target, Padding = new Thickness(0, 0, 0, 4) };
        caption.SetResourceReference(Control.ForegroundProperty, "Brush.TextPrimary");
        return Stack(caption, control);
    }
    internal static ScrollViewer Scroll(UIElement content)
    {
        var scroll = new ScrollViewer { Content = content, Padding = new Thickness(24), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        scroll.SetResourceReference(Control.BackgroundProperty, "Brush.Background");
        return scroll;
    }
    internal static Viewbox Icon(string key, string name, double size = 24)
    {
        var path = new Path { Width = 24, Height = 24, StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        path.SetResourceReference(Path.DataProperty, "Icon." + key); path.SetResourceReference(Shape.StrokeProperty, "Brush.TextPrimary");
        var box = new Viewbox { Child = path, Width = size, Height = size, ToolTip = name }; AutomationProperties.SetName(box, name); return box;
    }
}
