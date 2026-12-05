using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using BIMassist.UI.Infrastructure;

namespace BIMassist.UI.Gallery;

internal static class DemoTable
{
    internal static DataGrid Create(GalleryDemo demo, double height = 300)
    {
        var grid = new DataGrid
        {
            ItemsSource = demo.Rows, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
            CanUserSortColumns = true, CanUserReorderColumns = true, CanUserResizeColumns = true,
            EnableRowVirtualization = true, EnableColumnVirtualization = true, Height = height,
            SelectionUnit = DataGridSelectionUnit.FullRow, SelectionMode = DataGridSelectionMode.Extended,
            ClipboardCopyMode = DataGridClipboardCopyMode.IncludeHeader, HeadersVisibility = DataGridHeadersVisibility.Column,
            Margin = new Thickness(0, 8, 0, 8)
        };
        AutomationProperties.SetName(grid, "Editable mock building components");
        AutomationProperties.SetHelpText(grid, "Space toggles included; F2 edits; Enter commits; Escape cancels. Header click sorts. Ctrl+C copies selected mock rows.");
        grid.Columns.Add(new DataGridCheckBoxColumn { Header = "Use", Binding = new Binding(nameof(DemoElement.Included)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 54 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Category", Binding = new Binding(nameof(DemoElement.Category)), IsReadOnly = true, Width = 105 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Component", Binding = Editable(nameof(DemoElement.Name)), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 150 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Material", Binding = Editable(nameof(DemoElement.Material)), Width = 150 });
        var volume = Editable(nameof(DemoElement.Volume)); volume.StringFormat = "N2"; volume.ValidationRules.Add(new VolumeRule());
        grid.Columns.Add(new DataGridTextColumn { Header = "Volume · m³", Binding = volume, Width = 110 });
        var status = new Style(typeof(TextBlock));
        status.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(4)));
        foreach (var (value, brush) in new[] { ("Ready", "Success"), ("Review", "Warning"), ("Incomplete", "Error"), ("Excluded", "TextMuted") })
        {
            var trigger = new DataTrigger { Binding = new Binding(nameof(DemoElement.Status)), Value = value };
            trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("Brush." + brush))); status.Triggers.Add(trigger);
        }
        grid.Columns.Add(new DataGridTextColumn { Header = "Status", Binding = new Binding(nameof(DemoElement.Status)), IsReadOnly = true, ElementStyle = status, Width = 115 });
        var menu = new ContextMenu();
        var copy = new MenuItem { Header = "_Copy selected mock rows", Command = System.Windows.Input.ApplicationCommands.Copy, CommandTarget = grid };
        menu.Items.Add(copy); grid.ContextMenu = menu;
        return grid;
    }
    private static Binding Editable(string path) => new(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus, ValidatesOnDataErrors = true, ValidatesOnExceptions = true, NotifyOnValidationError = true };
    private sealed class VolumeRule : ValidationRule
    {
        public override ValidationResult Validate(object value, CultureInfo cultureInfo) => double.TryParse(Convert.ToString(value, cultureInfo), NumberStyles.Float, cultureInfo, out double volume) && double.IsFinite(volume) && volume >= 0
            ? ValidationResult.ValidResult : new ValidationResult(false, "Enter a finite volume greater than or equal to zero.");
    }
}
