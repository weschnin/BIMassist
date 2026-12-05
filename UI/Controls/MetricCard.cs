using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using BIMassist.UI.Infrastructure;

namespace BIMassist.UI.Controls;

public sealed class MetricCard : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(MetricCard), new PropertyMetadata(""));
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(string), typeof(MetricCard), new PropertyMetadata("—"));
    public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(nameof(Detail), typeof(string), typeof(MetricCard), new PropertyMetadata(""));
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Value { get => (string)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public string Detail { get => (string)GetValue(DetailProperty); set => SetValue(DetailProperty, value); }
    public static readonly DependencyProperty IconKeyProperty = DependencyProperty.Register(nameof(IconKey), typeof(string), typeof(MetricCard), new PropertyMetadata("", IconChanged));
    public string IconKey { get => (string)GetValue(IconKeyProperty); set => SetValue(IconKeyProperty, value); }
    private readonly ContentControl icon = new() { Margin = new Thickness(0, 0, 10, 8), VerticalContentAlignment = VerticalAlignment.Top };
    public MetricCard()
    {
        Focusable = false; MinWidth = 160;
        var title = KitUi.Text("", "Small", "TextSecondary"); title.SetBinding(TextBlock.TextProperty, new Binding(nameof(Title)) { Source = this });
        var value = KitUi.Text("", "Title"); value.SetBinding(TextBlock.TextProperty, new Binding(nameof(Value)) { Source = this });
        var detail = KitUi.Text("", "Caption", "TextMuted"); detail.SetBinding(TextBlock.TextProperty, new Binding(nameof(Detail)) { Source = this });
        var header = new DockPanel(); DockPanel.SetDock(icon, Dock.Left); header.Children.Add(icon); header.Children.Add(title);
        Content = KitUi.Card(KitUi.Stack(header, value, detail));
    }
    private static void IconChanged(DependencyObject source, DependencyPropertyChangedEventArgs args)
    {
        var card = (MetricCard)source;
        card.icon.Content = string.IsNullOrEmpty(card.IconKey) ? null : KitUi.Icon(card.IconKey, card.IconKey, 20);
        card.icon.Visibility = string.IsNullOrEmpty(card.IconKey) ? Visibility.Collapsed : Visibility.Visible;
    }
}
