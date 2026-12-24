using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using BIMassist.Ava.Core;

namespace BIMassist.Ava.Views;

internal sealed class CumulativeLvQuantityPickerWindow : Window
{
    private readonly DataGrid grid = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
        CanUserDeleteRows = false, SelectionMode = DataGridSelectionMode.Single, MinHeight = 260 };

    internal ParameterSource? Result { get; private set; }

    internal CumulativeLvQuantityPickerWindow(AvaTemplate template, string? selectedId = null)
    {
        BIMassist.UI.Services.ThemeService.Apply(this);

        Title = "LV-Katalog – kumulierte Menge auswählen";
        Width = 980; Height = 620; MinWidth = 760; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(14) };
        var hint = EditorUi.Text("Wählen Sie eine LV-Position aus dem Katalog. Ihre kumulierte Menge wird aus dem letzten gespeicherten Mengenermittlungslauf gelesen und als Eingangsgröße übernommen.");
        DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);
        grid.Columns.Add(Column("OZ", nameof(LvRow.Ordinal), 130));
        grid.Columns.Add(Column("Kurztext", nameof(LvRow.Text), 1, true));
        grid.Columns.Add(Column("Einheit", nameof(LvRow.Unit), 90));
        grid.Columns.Add(Column("EP", nameof(LvRow.UnitPriceText), 100));
        var rows = template.EffectiveLvEntries.Select(entry => new LvRow(entry)).ToArray();
        grid.ItemsSource = rows;
        grid.SelectedItem = rows.FirstOrDefault(row => row.Id == selectedId);
        grid.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject origin && ItemsControl.ContainerFromElement(grid, origin) is DataGridRow { Item: LvRow row })
            {
                e.Handled = true;
                EditorUi.Guard(this, () => Accept(row));
            }
        };
        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
        buttons.Children.Add(EditorUi.Button("Übernehmen", () => EditorUi.Guard(this, () => Accept(grid.SelectedItem as LvRow))));
        buttons.Children.Add(EditorUi.Button("Abbrechen", Close));
        root.Children.Add(grid);
        Content = root;
    }

    private static DataGridTextColumn Column(string header, string path, double width, bool star = false) => new()
    {
        Header = header, Binding = new Binding(path), Width = star ? new DataGridLength(width, DataGridLengthUnitType.Star) : new DataGridLength(width)
    };

    private void Accept(LvRow? row)
    {
        if (row == null) throw new InvalidDataException("Eine LV-Position auswählen.");
        var spec = UnitCatalog.SpecForUnit(row.Unit) ?? throw new InvalidDataException($"Für die LV-Einheit '{row.Unit}' ist keine Einheitenspezifikation hinterlegt.");
        Result = new ParameterSource
        {
            Kind = ParameterKind.CumulativeLvQuantity,
            Name = row.Ordinal,
            Spec = spec,
            Scope = ParameterScope.Instance,
            LvItemId = row.Id,
            LvUnit = row.Unit
        };
        Close();
    }

    private sealed class LvRow(LvEntry entry)
    {
        public string Id { get; } = entry.Id;
        public string Ordinal { get; } = entry.Ordinal;
        public string Text { get; } = entry.Text;
        public string Unit { get; } = entry.Unit;
        public string UnitPriceText { get; } = entry.UnitPrice?.ToString("N2", CultureInfo.GetCultureInfo("de-DE")) ?? "";
    }
}
