using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace BIMassist.UI.LegacyDialogs;

/// <summary>Stable scalar choice; no live document, element or API callback crosses into this window.</summary>
public sealed record PipePlaceholderChoice(long Id, string Name);

public sealed record PipePlaceholderValues(long SystemTypeId, long PipeTypeId, long LevelId,
    decimal DiameterMillimeters, decimal MaxBridgeGapCentimeters, bool ConvertPlaceholdersToPipes);

public sealed class PipePlaceholderOptionsWindow : Window
{
    internal ComboBox SystemCombo { get; } = new();
    internal ComboBox PipeTypeCombo { get; } = new();
    internal ComboBox LevelCombo { get; } = new();
    internal LegacyDecimalInput DiameterInput { get; } = new(1, 10000, 100, 1);
    internal LegacyDecimalInput BridgeGapInput { get; } = new(0, 100000, 0, 10);
    internal CheckBox ConvertCheckBox { get; } = new() { Content = "Platzhalter nach Erstellung direkt in Rohrleitungssystem konvertieren", IsChecked = true };
    internal Button AcceptButton { get; }
    internal Button CancelButton { get; }
    internal TextBlock Error { get; } = LegacyDialogLayout.Text(string.Empty, "Brush.Error");
    public PipePlaceholderValues? Values { get; private set; }

    public PipePlaceholderOptionsWindow(IEnumerable<PipePlaceholderChoice> systems,
        IEnumerable<PipePlaceholderChoice> pipeTypes, IEnumerable<PipePlaceholderChoice> levels, nint ownerHandle = default)
    {
        LegacyDialogLayout.Initialize(this, "Neue Leitung aus Linien erstellen", 760, ownerHandle);
        var panel = new StackPanel();
        SetupChoices(SystemCombo, systems);
        SetupChoices(PipeTypeCombo, pipeTypes);
        SetupChoices(LevelCombo, levels);
        AddField(panel, "_Systemtyp", SystemCombo);
        AddField(panel, "_Rohrtyp", PipeTypeCombo);
        AddField(panel, "_Bezugsebene", LevelCombo);
        AddField(panel, "_Durchmesser [mm]", DiameterInput, DiameterInput.Editor);
        AddField(panel, "Max. _Überbrückungslücke [cm]", BridgeGapInput, BridgeGapInput.Editor);
        panel.Children.Add(LegacyDialogLayout.Text("0 = alle Lücken zwischen den gewählten Linien automatisch überbrücken", "Brush.TextSecondary"));
        panel.Children.Add(ConvertCheckBox);
        Error.Visibility = Visibility.Collapsed;
        Error.Margin = new Thickness(0, 12, 0, 0);
        AutomationProperties.SetLiveSetting(Error, AutomationLiveSetting.Assertive);
        panel.Children.Add(Error);
        AcceptButton = LegacyDialogLayout.Button("_Erstellen", "PrimaryButton");
        AcceptButton.IsDefault = true;
        AcceptButton.Click += (_, _) => Accept();
        CancelButton = LegacyDialogLayout.Button("_Abbrechen", "SecondaryButton");
        CancelButton.IsCancel = true;
        CancelButton.Click += (_, _) => DialogResult = false;
        panel.Children.Add(LegacyDialogLayout.Actions(CancelButton, AcceptButton));
        Content = LegacyDialogLayout.Body(panel);
        Loaded += (_, _) => SystemCombo.Focus();
    }

    private static void SetupChoices(ComboBox combo, IEnumerable<PipePlaceholderChoice> choices)
    {
        // Copy the sequence so subsequent caller collection edits cannot change the offered snapshot.
        combo.ItemsSource = choices.ToArray();
        combo.DisplayMemberPath = nameof(PipePlaceholderChoice.Name);
        combo.SelectedIndex = combo.Items.Count > 0 ? 0 : -1;
    }

    private static void AddField(StackPanel panel, string caption, FrameworkElement control, UIElement? target = null)
    {
        panel.Children.Add(new Label { Content = caption, Target = target ?? control });
        control.Margin = new Thickness(0, 0, 0, 8);
        AutomationProperties.SetName(target ?? control, caption.Replace("_", string.Empty));
        panel.Children.Add(control);
    }

    private void Accept()
    {
        if (SystemCombo.SelectedItem is not PipePlaceholderChoice system ||
            PipeTypeCombo.SelectedItem is not PipePlaceholderChoice pipe ||
            LevelCombo.SelectedItem is not PipePlaceholderChoice level)
        {
            Reject("Bitte Systemtyp, Rohrtyp und Bezugsebene auswählen.", SystemCombo);
            return;
        }
        if (!DiameterInput.TryRead(out decimal diameter))
        {
            Reject("Bitte einen Durchmesser von 1,0 bis 10000,0 mm eingeben.", DiameterInput.Editor);
            return;
        }
        if (!BridgeGapInput.TryRead(out decimal gap))
        {
            Reject("Bitte eine Überbrückungslücke von 0,0 bis 100000,0 cm eingeben.", BridgeGapInput.Editor);
            return;
        }
        Values = new(system.Id, pipe.Id, level.Id, diameter, gap, ConvertCheckBox.IsChecked == true);
        DialogResult = true;
    }

    private void Reject(string text, UIElement input)
    {
        Error.Text = text;
        Error.Visibility = Visibility.Visible;
        input.Focus();
    }
}

/// <summary>Native decimal editor retaining the old NumericUpDown limits, precision and increments.</summary>
internal sealed class LegacyDecimalInput : Grid
{
    internal TextBox Editor { get; } = new();
    internal RepeatButton IncreaseButton { get; } = new() { Content = "▴", Focusable = false, Padding = new Thickness(4, 0, 4, 0) };
    internal RepeatButton DecreaseButton { get; } = new() { Content = "▾", Focusable = false, Padding = new Thickness(4, 0, 4, 0) };
    private readonly decimal minimum, maximum, increment;
    private decimal lastValue;

    internal LegacyDecimalInput(decimal minimum, decimal maximum, decimal initial, decimal increment)
    {
        this.minimum = minimum;
        this.maximum = maximum;
        this.increment = increment;
        lastValue = initial;
        MaxWidth = 240;
        HorizontalAlignment = HorizontalAlignment.Left;
        Width = 220;
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Editor.Text = Format(initial);
        Children.Add(Editor);
        var spinner = new Grid();
        spinner.RowDefinitions.Add(new RowDefinition());
        spinner.RowDefinitions.Add(new RowDefinition());
        spinner.Children.Add(IncreaseButton);
        spinner.Children.Add(DecreaseButton);
        SetRow(DecreaseButton, 1);
        SetColumn(spinner, 1);
        Children.Add(spinner);
        AutomationProperties.SetName(IncreaseButton, "Wert erhöhen");
        AutomationProperties.SetName(DecreaseButton, "Wert verringern");
        IncreaseButton.Click += (_, _) => Step(1);
        DecreaseButton.Click += (_, _) => Step(-1);
        Editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down) { Step(e.Key == Key.Up ? 1 : -1); e.Handled = true; }
        };
    }

    internal bool TryRead(out decimal value)
    {
        if (!decimal.TryParse(Editor.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out value) || value < minimum || value > maximum)
            return false;
        value = decimal.Round(value, 1);
        lastValue = value;
        Editor.Text = Format(value);
        return true;
    }

    private void Step(int direction)
    {
        if (!TryRead(out decimal value)) value = lastValue;
        lastValue = Math.Clamp(value + direction * increment, minimum, maximum);
        Editor.Text = Format(lastValue);
    }

    private static string Format(decimal value) => value.ToString("F1", CultureInfo.CurrentCulture);
}
