using System.Globalization;
using System.IO;
using System.Windows;
using BIMassist.Ava.Core;
using W = System.Windows.Controls;

namespace BIMassist.Ava.Views;

internal sealed class CumulativeLvQuantityPickerWindow : Window
{
    internal ParameterSource? Result { get; private set; }

    internal CumulativeLvQuantityPickerWindow(AvaTemplate template, string? selectedId = null)
    {
        BIMassist.UI.Services.ThemeService.Apply(this);
        Title = "LV-Katalog – kumulierte Menge auswählen";
        Width = 980; Height = 620; MinWidth = 760; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new W.DockPanel { Margin = new Thickness(14) };
        var hint = EditorUi.Text("Die kumulierte Menge der gewählten LV-Position stammt aus dem letzten gespeicherten Mengenlauf und wird vor der Berechnung in der LV-Einheit auf 3 Nachkommastellen gerundet. Ohne gespeicherte Mengenzeile wird 0 angesetzt.");
        W.DockPanel.SetDock(hint, W.Dock.Top); root.Children.Add(hint);

        var entries = template.EffectiveLvEntries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        var tree = new W.TreeView();
        var buttons = new W.WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        W.DockPanel.SetDock(buttons, W.Dock.Bottom); root.Children.Add(buttons);
        var accept = EditorUi.Button("Übernehmen", () =>
        {
            if (tree.SelectedItem is W.TreeViewItem { Tag: CatalogTreeNode node } && EntryFor(node) is { } entry)
                EditorUi.Guard(this, () => Accept(entry));
        });
        accept.IsEnabled = false;
        tree.SelectedItemChanged += (_, e) =>
            accept.IsEnabled = e.NewValue is W.TreeViewItem { Tag: CatalogTreeNode node } && EntryFor(node) != null;
        buttons.Children.Add(accept);
        buttons.Children.Add(EditorUi.Button("Abbrechen", Close));
        root.Children.Add(tree);
        Content = root;

        W.TreeViewItem? savedRow = null;
        foreach (var node in CatalogTreeModel.BuildLv(template)) tree.Items.Add(CreateRow(node));
        if (savedRow == null)
        {
            foreach (W.TreeViewItem boq in tree.Items) boq.IsExpanded = true;
        }
        else
        {
            var target = savedRow;
            Loaded += RevealSavedRow;
            void RevealSavedRow(object sender, RoutedEventArgs e)
            {
                Loaded -= RevealSavedRow;
                EditorUi.RevealTreeRow(tree, target);
                target.IsSelected = true;
            }
        }

        LvEntry? EntryFor(CatalogTreeNode node) => node.Key.StartsWith("item:", StringComparison.Ordinal)
            ? entries.GetValueOrDefault(node.SourceId) : null;

        W.TreeViewItem CreateRow(CatalogTreeNode node)
        {
            var entry = EntryFor(node);
            var label = entry == null ? node.Label : $"{entry.Ordinal} {entry.Text} ({entry.Unit})";
            var price = entry?.UnitPrice?.ToString("#,0.00#", CultureInfo.GetCultureInfo("de-DE"));
            var header = new W.TextBlock
            {
                Text = price == null ? label : $"{label}  |  EP: {price}",
                FontWeight = node.IsLvSupplement || node.IsLvProjectTitle ? FontWeights.Bold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(3, 4, 3, 4)
            };
            var row = new W.TreeViewItem { Tag = node, Header = header };
            if (entry != null)
            {
                if (string.Equals(entry.Id, selectedId, StringComparison.Ordinal)) savedRow = row;
                // Only the position header may accept a double-click; expanders and empty tree space cannot.
                header.MouseLeftButtonDown += (_, e) =>
                {
                    if (e.ClickCount != 2) return;
                    e.Handled = true;
                    EditorUi.Guard(this, () => Accept(entry));
                };
            }
            foreach (var child in node.Children) row.Items.Add(CreateRow(child));
            return row;
        }
    }

    private void Accept(LvEntry entry)
    {
        var spec = UnitCatalog.SpecForUnit(entry.Unit) ?? throw new InvalidDataException($"Für die LV-Einheit '{entry.Unit}' ist keine Einheitenspezifikation hinterlegt.");
        Result = new ParameterSource
        {
            Kind = ParameterKind.CumulativeLvQuantity,
            Name = entry.Ordinal,
            Spec = spec,
            Scope = ParameterScope.Instance,
            LvItemId = entry.Id,
            LvUnit = entry.Unit
        };
        Close();
    }
}
