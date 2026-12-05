using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace BIMassist.UI.Controls;

public sealed class SearchBox : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(SearchBox),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    internal TextBox Editor { get; } = new();
    public SearchBox()
    {
        Focusable = false;
        var grid = new DockPanel();
        var clear = new Button { Content = "×", ToolTip = "Clear search (Escape)", MinWidth = 32, Margin = new Thickness(4, 0, 0, 0) };
        AutomationProperties.SetName(clear, "Clear search");
        clear.SetResourceReference(StyleProperty, "GhostButton");
        clear.Click += (_, _) => { Clear(); Editor.Focus(); };
        DockPanel.SetDock(clear, Dock.Right); grid.Children.Add(clear); grid.Children.Add(Editor); Content = grid;
        Editor.SetBinding(TextBox.TextProperty, new Binding(nameof(Text)) { Source = this, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        Editor.SetBinding(AutomationProperties.NameProperty, new Binding("(AutomationProperties.Name)") { Source = this });
        Editor.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Clear(); e.Handled = true; } };
    }
    public void Clear() => SetCurrentValue(TextProperty, "");
}
