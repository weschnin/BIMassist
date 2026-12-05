using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using BIMassist.UI.Infrastructure;

namespace BIMassist.UI.Controls;

public enum BannerSeverity { Information, Success, Warning, Error }

public sealed class InformationBanner : UserControl
{
    public static readonly DependencyProperty SeverityProperty = DependencyProperty.Register(nameof(Severity), typeof(BannerSeverity), typeof(InformationBanner), new PropertyMetadata(BannerSeverity.Information, Changed));
    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(nameof(Message), typeof(string), typeof(InformationBanner), new PropertyMetadata(""));
    public BannerSeverity Severity { get => (BannerSeverity)GetValue(SeverityProperty); set => SetValue(SeverityProperty, value); }
    public string Message { get => (string)GetValue(MessageProperty); set => SetValue(MessageProperty, value); }
    private readonly TextBlock label = KitUi.Text("", "Small");
    private readonly Border border;
    public InformationBanner()
    {
        Focusable = false;
        var message = KitUi.Text(""); message.SetBinding(TextBlock.TextProperty, new Binding(nameof(Message)) { Source = this });
        border = KitUi.Card(KitUi.Stack(label, message)); border.BorderThickness = new Thickness(3, 1, 1, 1); Content = border;
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite); UpdateSeverity();
    }
    private static void Changed(DependencyObject source, DependencyPropertyChangedEventArgs args) => ((InformationBanner)source).UpdateSeverity();
    private void UpdateSeverity()
    {
        label.Text = Severity.ToString(); label.FontWeight = FontWeights.SemiBold;
        label.SetResourceReference(TextBlock.ForegroundProperty, "Brush." + Severity);
        border.SetResourceReference(Border.BorderBrushProperty, "Brush." + Severity);
        AutomationProperties.SetName(this, Severity.ToString());
    }
}
