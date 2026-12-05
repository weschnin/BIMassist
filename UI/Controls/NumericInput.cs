using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace BIMassist.UI.Controls;

/// <summary>Native text editing with explicit, finite, culture-aware numeric commit.</summary>
public sealed class NumericInput : UserControl
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(NumericInput),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, ValueChanged), value => double.IsFinite((double)value));
    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(nameof(Minimum), typeof(double), typeof(NumericInput), new PropertyMetadata(double.MinValue));
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(NumericInput), new PropertyMetadata(double.MaxValue));
    private static readonly DependencyPropertyKey HasErrorKey = DependencyProperty.RegisterReadOnly(nameof(HasError), typeof(bool), typeof(NumericInput), new PropertyMetadata(false));
    public static readonly DependencyProperty HasErrorProperty = HasErrorKey.DependencyProperty;
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public bool HasError => (bool)GetValue(HasErrorProperty);
    internal TextBox Editor { get; } = new();
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

    public NumericInput()
    {
        Focusable = false;
        var panel = new StackPanel(); panel.Children.Add(Editor); panel.Children.Add(error); Content = panel;
        error.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Error");
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        BindingOperations.SetBinding(Editor, AutomationProperties.NameProperty, new Binding("(AutomationProperties.Name)") { Source = this });
        Editor.LostKeyboardFocus += (_, _) => TryCommit(Editor.Text);
        Editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { TryCommit(Editor.Text); e.Handled = true; }
            if (e.Key == Key.Escape) { Editor.Text = Value.ToString(CultureInfo.CurrentCulture); ClearError(); e.Handled = true; }
        };
        Editor.Text = Value.ToString(CultureInfo.CurrentCulture);
    }

    public bool TryCommit(string text)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) ||
            !double.IsFinite(value) || Minimum > Maximum || value < Minimum || value > Maximum)
        {
            SetValue(HasErrorKey, true);
            error.Text = $"Enter a number from {Minimum:G} to {Maximum:G}.";
            error.Visibility = Visibility.Visible;
            AutomationProperties.SetHelpText(Editor, error.Text);
            return false;
        }
        SetCurrentValue(ValueProperty, value);
        Editor.Text = value.ToString(CultureInfo.CurrentCulture);
        ClearError();
        return true;
    }

    private void ClearError()
    {
        SetValue(HasErrorKey, false); error.Visibility = Visibility.Collapsed;
        AutomationProperties.SetHelpText(Editor, "Enter commits; Escape restores the last valid value.");
    }
    private static void ValueChanged(DependencyObject source, DependencyPropertyChangedEventArgs args)
    {
        var input = (NumericInput)source;
        input.Editor.Text = ((double)args.NewValue).ToString(CultureInfo.CurrentCulture);
    }
}
