using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Binding = System.Windows.Data.Binding;
using BIMassist.Ava.Core;
using W = System.Windows.Controls;

namespace BIMassist.Ava.Views;

/// <summary>LV selection and one independent quantity prescription. Preview values are never saved.</summary>
internal sealed class PositionEditorWindow : Window
{
    private readonly AvaTemplate template;
    private readonly AvaOwnedEditor childEditors;
    private readonly IReadOnlyDictionary<string, LvEntry> lvById;
    private readonly MappingPosition draft;
    private readonly W.TreeView lvTree = new() { Margin = new Thickness(4) };
    private readonly W.TextBox lvSearch = EditorUi.Input();
    private readonly W.Button lvExpandAll;
    private readonly W.Button lvCollapseAll;
    private readonly LvPositionDetail lvDetail = new(180);
    private readonly W.CheckBox hasQuantity = new() { Content = "Menge ausdrücklich definieren", Margin = new Thickness(0, 8, 0, 12) };
    private readonly W.CheckBox allowCustomUnit = new() { Content = "Freie Einheit manuell interpretieren", ToolTip = "Nur für direkte NUMBER/INTEGER-Mengen. Der Rohwert wird ohne Umrechnung als diese Einheit ausgegeben; Quell- und LV-Einheit müssen exakt gleich sein.", Margin = new Thickness(0, 0, 0, 8) };
    private readonly ParameterSourceEditor quantity;
    private readonly W.ComboBox quantityKind;
    private readonly W.TextBox constantValue;
    private readonly W.ComboBox quantityUnit = new() { MinHeight = 30, IsEditable = true, IsTextSearchEnabled = false };
    private readonly W.TextBox expression = EditorUi.Input();
    private readonly W.ListBox variables = new() { MinHeight = 75, MaxHeight = 140, DisplayMemberPath = nameof(VariableRow.Label) };
    private readonly List<FormulaVariable> bindings;
    private ParameterSource? cumulativeSource;
    private readonly W.StackPanel formulaPanel = new();
    private readonly W.DataGrid testValues = new() { AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, MinHeight = 70, MaxHeight = 160 };
    private readonly W.TextBlock preview = EditorUi.Text("");
    private List<PreviewRow> previewRows = [];
    private bool syncingLvTree;
    private LvEntry? selectedLv;
    private readonly Dictionary<string, bool> lvTreeExpansion = new(StringComparer.Ordinal);
    private readonly IReadOnlySet<string>? unavailablePositions;
    private readonly bool hasSavedPosition;
    public MappingPosition? Result { get; private set; }
    internal Action<Exception>? ErrorReporter { get; set; }

    public PositionEditorWindow(AvaTemplate template, MappingPosition? existing, IReadOnlySet<string>? unavailablePositions = null)
    {
        BIMassist.UI.Services.ThemeService.Apply(this);
        this.template = template;
        childEditors = new(this);
        this.unavailablePositions = unavailablePositions;
        lvById = template.EffectiveLvEntries.ToDictionary(position => position.Id, StringComparer.Ordinal); draft = existing == null ? new() : TemplateJson.Copy(existing);
        hasSavedPosition = existing != null && lvById.ContainsKey(existing.LvItemId);
        lvExpandAll = EditorUi.Button("Alles aufklappen", () => ExpandLv(true));
        lvCollapseAll = EditorUi.Button("Alles zuklappen", () => ExpandLv(false));
        bindings = TemplateJson.Copy(draft.Quantity?.Variables ?? new List<FormulaVariable>());
        cumulativeSource = draft.Quantity?.Source?.Kind == ParameterKind.CumulativeLvQuantity ? TemplateJson.Copy(draft.Quantity.Source) : null;
        Title = existing == null ? "Leistungsposition hinzufügen" : "Leistungsposition / Menge bearbeiten";
        Width = 1050; Height = 850; MinWidth = 850; MinHeight = 620; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new W.DockPanel { Margin = new Thickness(16) };
        var buttons = new W.WrapPanel(); W.DockPanel.SetDock(buttons, W.Dock.Bottom); root.Children.Add(buttons);
        buttons.Children.Add(EditorUi.Button("Position übernehmen", AcceptPosition));
        buttons.Children.Add(EditorUi.Button("Abbrechen", Close));
        var tabs = new W.TabControl(); root.Children.Add(tabs);
        var lvPanel = new W.DockPanel { Margin = new Thickness(12) };
        var hint = EditorUi.Text("LV hierarchisch nach Titel und OZ auswählen. Titel dienen der Orientierung; nur eine einzelne OZ kann dieser Leistungsposition zugewiesen werden.");
        W.DockPanel.SetDock(hint, W.Dock.Top); lvPanel.Children.Add(hint);
        var lvToolbar = new W.WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        lvToolbar.Children.Add(lvExpandAll); lvToolbar.Children.Add(lvCollapseAll);
        lvSearch.ToolTip = "LV nach OZ oder Leistungstext filtern";
        lvToolbar.Children.Add(lvSearch);
        W.DockPanel.SetDock(lvToolbar, W.Dock.Top); lvPanel.Children.Add(lvToolbar);
        W.DockPanel.SetDock(lvDetail, W.Dock.Bottom); lvPanel.Children.Add(lvDetail); lvPanel.Children.Add(lvTree);
        lvSearch.Width = 380;
        bool preserveUnit = draft.Quantity != null;
        bool updatingUnits = false;
        string lastAssignedUnit = "";
        W.Button? cumulativeButton = null;
        var quantityUnitLabel = EditorUi.Text("Einheit der Menge");
        allowCustomUnit.IsChecked = draft.Quantity?.AllowCustomUnit == true;
        lvTree.SelectedItemChanged += (_, _) => {
            if (syncingLvTree) return;
            syncingLvTree = true;
            try
            {
                selectedLv = lvTree.SelectedItem is W.TreeViewItem { Tag: CatalogTreeNode node }
                    && node.Key.StartsWith("item:", StringComparison.Ordinal)
                    ? lvById.GetValueOrDefault(node.SourceId)
                    : null;
                lvDetail.ShowPosition(template.LvCatalog, selectedLv);
                preview.Text = "";
                RefreshQuantity();
            }
            finally { syncingLvTree = false; }
        };
        lvSearch.TextChanged += (_, _) => RefreshLvTree();
        selectedLv = lvById.GetValueOrDefault(draft.LvItemId);
        RefreshLvTree(revealSelection: true);
        Loaded += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() =>
        {
            if (lvTree.IsVisible && lvTree.SelectedItem is W.TreeViewItem selected) BringTreeItemIntoView(selected);
        }));
        lvDetail.ShowPosition(template.LvCatalog, selectedLv);
        tabs.Items.Add(new W.TabItem { Header = "1  Leistungsposition", Content = lvPanel });
        var panel = new W.StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(EditorUi.Text("Die Menge gilt je passendem Element. Auswahl: feste Zahl, Parameterwert oder Kombination aus Zahlen und Parametern als Formel."));
        panel.Children.Add(hasQuantity); hasQuantity.IsChecked = draft.Quantity != null;
        quantityKind = EditorUi.Choice(new[] { (QuantityKind.Constant, "Feste Zahl je Element"), (QuantityKind.Parameter, "Parameterwert lesen"), (QuantityKind.Formula, "Formel aus Zahlen und Parametern") }, draft.Quantity?.Kind ?? QuantityKind.Constant);
        EditorUi.Field(panel, "Art der Mengenberechnung", quantityKind);
        constantValue = EditorUi.Input((draft.Quantity?.ConstantValue ?? 1m).ToString(CultureInfo.InvariantCulture));
        EditorUi.Field(panel, "Feste Zahl (positiv, für St ganzzahlig)", constantValue);
        quantity = new ParameterSourceEditor(template.ParameterCatalog.Entries, draft.Quantity?.Source?.Kind == ParameterKind.CumulativeLvQuantity ? new() : draft.Quantity?.Source ?? new()); panel.Children.Add(quantity);
        string CumulativeSourceLabel(ParameterSource? source) => source?.Kind == ParameterKind.CumulativeLvQuantity
            ? "Kumulierte LV-Menge: [" + source.Name + "]" : "Kumulierte LV-Menge auswählen…";
        cumulativeButton = EditorUi.Button(CumulativeSourceLabel(cumulativeSource), () => EditorUi.Guard(this, () =>
        {
            childEditors.Show(() => new CumulativeLvQuantityPickerWindow(template, cumulativeSource?.LvItemId), picker => picker.Result, result =>
            {
                cumulativeSource = result;
                allowCustomUnit.IsChecked = false;
                preserveUnit = true;
                quantityUnit.Text = result.LvUnit;
                cumulativeButton!.Content = CumulativeSourceLabel(result);
                RefreshQuantity();
            }, isCurrent: () => hasQuantity.IsChecked == true && EditorUi.Selected<QuantityKind>(quantityKind) == QuantityKind.Parameter,
                reportError: ReportError);
        }));
        cumulativeButton.ToolTip = "Wählt eine LV-Katalogposition; ihre kumulierte Menge wird aus dem letzten gespeicherten Mengenermittlungslauf als Eingangsgröße gelesen.";
        panel.Children.Add(cumulativeButton);
        panel.Children.Add(quantityUnitLabel); panel.Children.Add(quantityUnit);
        panel.Children.Add(allowCustomUnit);
        panel.Children.Add(EditorUi.Text("Revit NUMBER/INTEGER ist einheitenlos. Für direkte Mengen darfst du mit der aktivierten Option eine Bedeutung wie Stunden manuell festlegen: Der Zahlenwert wird unverändert gelesen, nicht umgerechnet und nur exportiert, wenn die deklarierte Einheit exakt der Einheit der LV-Position entspricht. Bei physikalisch typisierten Parametern prüft Revit die Spezifikation und kompatible Einheiten werden in die unveränderte LV-Einheit umgerechnet."));
        expression.Text = draft.Quantity?.Expression ?? ""; expression.MinHeight = 60; expression.AcceptsReturn = true; expression.TextWrapping = TextWrapping.Wrap;
        EditorUi.Field(formulaPanel, "Formel: +, −, *, /, ^, sqrt(…) und Klammern; z. B. (2*H+B)*Schnittlänge", expression);
        formulaPanel.Children.Add(EditorUi.Text("Über 'Parameter hinzufügen…' Revit-Quelle und Eingabeeinheit wählen. 'Kumulierte LV-Menge auswählen…' übernimmt die LV-Einheit und fügt die OZ in eckigen Klammern ein, z. B. [19.20.0300] * 2. Einfache Parameternamen wie Volumen dürfen direkt stehen; Namen mit Leerzeichen stehen in [Klammern]. 'Name in Formel einfügen' setzt den ausgewählten Namen ein. Formeln prüfen Dimensionen und rechnen physikalische Eingänge auf Basiseinheiten um; Zahlen bei Addition gelten in der Ergebniseinheit. Beispiel: 44,0[kg/m]*L ergibt kg, wenn L eine Länge (LENGTH) in m ist. NUMBER/INTEGER bleibt einheitenlos und kann eine Länge nicht ersetzen. Parameterfreie Zahlenformeln sind ausdrücklich deklarierte Konstanten."));
        var variableButtons = new W.WrapPanel(); formulaPanel.Children.Add(variableButtons);
        FormulaVariable? SelectedVariable() => (variables.SelectedItem as VariableRow)?.Variable;
        void InsertVariable(string name, int start, int length)
        {
            string token = "[" + name + "]";
            expression.Select(start, length);
            expression.SelectedText = token;
            expression.Select(start + token.Length, 0);
            expression.Focus();
        }
        bool IsAlreadyReferencedInCompleteFormula(string name)
        {
            try { return QuantityFormula.GetParameterNames(expression.Text).Contains(name, StringComparer.Ordinal); }
            catch (InvalidDataException) { return false; } // The draft can still be waiting for an operand.
        }
        void EditVariable(bool edit)
        {
            var selected = edit ? SelectedVariable() : null;
            if (edit && selected == null) return;
            int start = expression.SelectionStart, length = expression.SelectionLength;
            childEditors.Show(() => new FormulaVariableWindow(template, selected), child => child.Result, result =>
            {
                int index = edit ? bindings.FindIndex(binding => ReferenceEquals(binding, selected)) : -1;
                if (edit && index < 0) return;
                if (bindings.Any(v => v.Name == result.Name && !ReferenceEquals(v, selected))) throw new InvalidDataException("Dieser Formelname ist bereits gebunden.");
                if (edit) bindings[index] = result; else bindings.Add(result);
                RefreshBindings(result);
                if (!edit && result.Source.Kind == ParameterKind.CumulativeLvQuantity && (length > 0 || !IsAlreadyReferencedInCompleteFormula(result.Name)))
                    InsertVariable(result.Name, start, length);
            }, reportError: ReportError);
        }
        variableButtons.Children.Add(EditorUi.Button("Parameter hinzufügen…", () => EditorUi.Guard(this, () => EditVariable(false))));
        variableButtons.Children.Add(EditorUi.Button("Kumulierte LV-Menge auswählen…", () => EditorUi.Guard(this, () =>
        {
            int start = expression.SelectionStart, length = expression.SelectionLength;
            childEditors.Show(() => new CumulativeLvQuantityPickerWindow(template), picker => picker.Result, source =>
            {
                var existing = bindings.FirstOrDefault(variable => variable.Name == source.Name);
                if (existing != null && (existing.Source.Kind != ParameterKind.CumulativeLvQuantity || existing.Source.LvItemId != source.LvItemId))
                    throw new InvalidDataException($"[{source.Name}] ist bereits mit einer anderen Quelle verknüpft. Wählen Sie unter 'Parameter hinzufügen…' einen eindeutigen Formelnamen.");
                QuantityFormula.Validate("[" + source.Name + "]", new[] { source.Name });
                var binding = existing ?? new FormulaVariable { Name = source.Name, Source = source, Unit = source.LvUnit };
                if (existing == null) bindings.Add(binding);
                RefreshBindings(binding);
                if (existing != null || length > 0 || !IsAlreadyReferencedInCompleteFormula(binding.Name))
                    InsertVariable(binding.Name, start, length);
            }, isCurrent: () => hasQuantity.IsChecked == true && EditorUi.Selected<QuantityKind>(quantityKind) == QuantityKind.Formula,
                reportError: ReportError);
        })));
        variableButtons.Children.Add(EditorUi.Button("Bearbeiten…", () => EditorUi.Guard(this, () => EditVariable(true))));
        variableButtons.Children.Add(EditorUi.Button("Entfernen", () => { if (SelectedVariable() is { } item) { bindings.Remove(item); RefreshBindings(); } }));
        variableButtons.Children.Add(EditorUi.Button("Name in Formel einfügen", () => { if (SelectedVariable() is { } item) InsertVariable(item.Name, expression.SelectionStart, expression.SelectionLength); }));
        formulaPanel.Children.Add(variables);
        formulaPanel.Children.Add(EditorUi.Text("Nur verwendete Bindungen werden übernommen. Eingaben werden vor der Formelberechnung auf 3 Nachkommastellen gerundet. Testwerte in Eingabeeinheiten eingeben; sie stammen nicht aus Revit."));
        testValues.Columns.Add(new W.DataGridTextColumn { Header = "Formelname / Quelle / Eingabeeinheit", Binding = new Binding(nameof(PreviewRow.Label)), IsReadOnly = true, Width = new W.DataGridLength(1, W.DataGridLengthUnitType.Star), MinWidth = 240 });
        testValues.Columns.Add(new W.DataGridTextColumn { Header = "Testwert", Binding = new Binding("Value") { Mode = System.Windows.Data.BindingMode.TwoWay, UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 160 });
        formulaPanel.Children.Add(testValues);
        formulaPanel.Children.Add(EditorUi.Button("Mit Testwerten berechnen", () => {
            try
            {
                preview.Text = ""; testValues.CommitEdit(); testValues.CommitEdit();
                var inputs = previewRows.ToDictionary(r => r.Name, StringComparer.Ordinal);
                var value = EvaluatePreviewWith(name => ParseNumber(inputs[name].Value));
                preview.Text = $"Testrechnung: {value.ToString(CultureInfo.GetCultureInfo("de-DE"))} {quantityUnit.Text} je Element – kein Modellwert";
            }
            catch (Exception ex) when (EditorUi.IsInputError(ex)) { ReportError(ex); }
        }));
        formulaPanel.Children.Add(preview); panel.Children.Add(formulaPanel); RefreshBindings();
        void RefreshQuantity()
        {
            bool enabled = hasQuantity.IsChecked == true;
            var kindSelector = quantityKind;
            var valueEditor = constantValue;
            var sourceEditor = quantity;
            if (kindSelector == null || valueEditor == null || sourceEditor == null || cumulativeButton == null) return;
            var kind = EditorUi.Selected<QuantityKind>(kindSelector);
            kindSelector.IsEnabled = enabled; valueEditor.IsEnabled = enabled && kind == QuantityKind.Constant;
            sourceEditor.IsEnabled = enabled && kind == QuantityKind.Parameter; sourceEditor.Visibility = kind == QuantityKind.Parameter ? Visibility.Visible : Visibility.Collapsed;
            cumulativeButton.IsEnabled = enabled;
            cumulativeButton.Visibility = kind == QuantityKind.Parameter ? Visibility.Visible : Visibility.Collapsed;
            bool manualUnitEligible = false;
            if (kind == QuantityKind.Parameter)
            {
                try { manualUnitEligible = cumulativeSource == null && sourceEditor.ReadSource().Spec is "INTEGER" or "NUMBER"; }
                catch (InvalidDataException) { }
            }
            allowCustomUnit.IsEnabled = enabled && kind == QuantityKind.Parameter && (manualUnitEligible || allowCustomUnit.IsChecked == true);
            allowCustomUnit.Visibility = kind == QuantityKind.Parameter ? Visibility.Visible : Visibility.Collapsed;
            allowCustomUnit.Content = manualUnitEligible ? "Freie Einheit manuell interpretieren"
                : allowCustomUnit.IsChecked == true ? "Nicht verfügbar: nur für NUMBER/INTEGER" : "Freie Einheit nur für NUMBER/INTEGER";
            allowCustomUnit.ToolTip = manualUnitEligible
                ? "Manuelle Bedeutung der Zahl, nicht aus Revit verifiziert. Rohwert ohne Umrechnung; Export nur bei exakter Übereinstimmung mit der LV-Einheit."
                : "Diese Option setzt eine NUMBER- oder INTEGER-Quelle voraus. Bei bestehender ungültiger Auswahl deaktivieren Sie sie vor dem Speichern.";
            quantityUnitLabel.Text = kind == QuantityKind.Parameter
                ? allowCustomUnit.IsChecked == true ? "Manuell deklarierte Einheit (physikalische Einheit nicht verifizierbar)" : "Parameter-Leseeinheit"
                : "Einheit der Menge / Formelergebnis";
            formulaPanel.Visibility = kind == QuantityKind.Formula ? Visibility.Visible : Visibility.Collapsed; formulaPanel.IsEnabled = enabled;
            quantityUnit.IsEnabled = enabled;
            quantityUnit.IsEditable = kind != QuantityKind.Parameter || allowCustomUnit.IsChecked == true;
            // Editable ComboBox.Text can change before its inner TextBox is realized or raises a routed event.
            if (quantityUnit.Text != lastAssignedUnit && !string.IsNullOrWhiteSpace(quantityUnit.Text)) preserveUnit = true;
            var prior = quantityUnit.Text.Length > 0 ? quantityUnit.Text : draft.Quantity?.Unit;
            // Only an untouched default follows LV selection; never relabel a saved or edited quantity.
            var selectedUnit = preserveUnit ? prior : selectedLv?.Unit ?? prior;
            updatingUnits = true;
            try
            {
                try { quantityUnit.ItemsSource = kind == QuantityKind.Parameter ? UnitCatalog.ForQuantitySpec(cumulativeSource?.Spec ?? sourceEditor.ReadSource().Spec)
                        .Concat(allowCustomUnit.IsChecked == true && !string.IsNullOrWhiteSpace(selectedUnit) ? new[] { selectedUnit } : [])
                        .Distinct(StringComparer.Ordinal).ToArray()
                    : new[] { "NUMBER", "LENGTH", "AREA", "VOLUME", "ANGLE", "MASS_DENSITY" }.SelectMany(UnitCatalog.ForSpec)
                        .Concat(new[] { selectedLv?.Unit ?? "", selectedUnit ?? "" }).Where(u => !string.IsNullOrWhiteSpace(u)).Distinct().ToArray(); }
                catch (InvalidDataException) { quantityUnit.ItemsSource = Array.Empty<string>(); }
                quantityUnit.SelectedItem = selectedUnit;
                quantityUnit.Text = selectedUnit ?? "";
                lastAssignedUnit = quantityUnit.Text;
            }
            finally { updatingUnits = false; }
            preview.Text = "";
        }
        quantityKind.SelectionChanged += (_, _) => RefreshQuantity(); quantity.SourceChanged += () =>
        {
            cumulativeSource = null;
            cumulativeButton.Content = CumulativeSourceLabel(null);
            RefreshQuantity();
        };
        allowCustomUnit.Checked += (_, _) => RefreshQuantity(); allowCustomUnit.Unchecked += (_, _) => RefreshQuantity();
        hasQuantity.Checked += (_, _) => RefreshQuantity(); hasQuantity.Unchecked += (_, _) => RefreshQuantity();
        void QuantityEdited() { if (!string.IsNullOrWhiteSpace(quantityUnit.Text)) preserveUnit = true; preview.Text = ""; }
        expression.TextChanged += (_, _) => QuantityEdited(); constantValue.TextChanged += (_, _) => QuantityEdited();
        quantityUnit.SelectionChanged += (_, _) => { if (!updatingUnits) QuantityEdited(); };
        // Realizing the editable TextBox also raises TextChanged for the untouched assigned default.
        quantityUnit.AddHandler(W.Primitives.TextBoxBase.TextChangedEvent, new W.TextChangedEventHandler((_, _) => { if (!updatingUnits && quantityUnit.Text != lastAssignedUnit) QuantityEdited(); }));
        RefreshQuantity(); tabs.Items.Add(new W.TabItem { Header = "2  Eigene Menge / Formel", Content = EditorUi.Scroll(panel) }); Content = root;
    }
    private void RefreshBindings(FormulaVariable? selected = null)
    {
        var prior = previewRows.ToDictionary(r => r.Name, r => r.Value, StringComparer.Ordinal);
        var rows = bindings.Select(v => new VariableRow(v, VariableLabel(v))).ToArray();
        variables.ItemsSource = rows;
        if (selected != null) variables.SelectedItem = rows.FirstOrDefault(row => ReferenceEquals(row.Variable, selected));
        previewRows = rows.Select(row => new PreviewRow(row.Variable.Name, row.Label,
            prior.GetValueOrDefault(row.Variable.Name, ""), () => preview.Text = "")).ToList();
        testValues.ItemsSource = previewRows; preview.Text = "";
    }
    private string VariableLabel(FormulaVariable variable)
    {
        var source = variable.Source;
        if (source is { Kind: ParameterKind.CumulativeLvQuantity })
            return $"[{variable.Name}] — kumulierte LV-Menge (OZ {source.Name}) [{variable.Unit}]";
        string? name = source?.Name;
        if (source is { Kind: ParameterKind.SharedGuid, SharedGuid: var guid } && guid != Guid.Empty)
            name = template.ParameterCatalog.Entries.FirstOrDefault(entry => entry.Guid == guid)?.Name ?? name;
        if (string.IsNullOrWhiteSpace(name) && source is { Kind: ParameterKind.BuiltIn }) name = source.BuiltInId;
        if (string.IsNullOrWhiteSpace(name)) name = "Revit-Parametername fehlt";
        var scope = source?.Scope switch { ParameterScope.Instance => "Instanz", ParameterScope.Type => "Typ", _ => "unbekannte Geltung" };
        var unit = string.IsNullOrWhiteSpace(variable.Unit) ? "keine Einheit" : variable.Unit;
        return $"{variable.Name} — {name} ({scope}) [{unit}]";
    }
    private void RefreshLvTree(bool revealSelection = false)
    {
        syncingLvTree = true;
        try
        {
            lvTree.Items.Clear();
            W.TreeViewItem Create(CatalogTreeNode node, bool root)
            {
                bool alreadyAssigned = node.Key.StartsWith("item:", StringComparison.Ordinal) && unavailablePositions?.Contains(node.SourceId) == true;
                var item = new W.TreeViewItem
                {
                    Tag = node,
                    IsExpanded = lvTreeExpansion.GetValueOrDefault(node.Key, root && !hasSavedPosition),
                    IsEnabled = !alreadyAssigned,
                    ToolTip = alreadyAssigned ? "Diese LV-Position ist in der Zuordnung bereits enthalten." : null,
                    Header = new W.TextBlock { Text = node.Label, FontWeight = node.IsLvSupplement ? FontWeights.Bold : FontWeights.Normal,
                        TextWrapping = TextWrapping.Wrap, MaxWidth = 850,
                        Margin = new Thickness(3, 4, 3, 4) }
                };
                EditorUi.SelectTreeItemOnClick(item);
                if (node.Key.StartsWith("item:", StringComparison.Ordinal) && lvById.ContainsKey(node.SourceId))
                    item.MouseDoubleClick += AcceptLvRow;
                item.Expanded += (_, e) => { if (!syncingLvTree && ReferenceEquals(e.OriginalSource, item)) lvTreeExpansion[node.Key] = true; };
                item.Collapsed += (_, e) => { if (!syncingLvTree && ReferenceEquals(e.OriginalSource, item)) lvTreeExpansion[node.Key] = false; };
                foreach (var child in node.Children) item.Items.Add(Create(child, false));
                return item;
            }
            foreach (var node in CatalogTreeModel.BuildLv(template, lvSearch.Text)) lvTree.Items.Add(Create(node, true));
            if (selectedLv is { } selected && FindPosition(lvTree, selected.Id, revealSelection) is { } selectedItem)
                selectedItem.IsSelected = true;
        }
        finally { syncingLvTree = false; }
    }
    private void ExpandLv(bool expand)
    {
        void Apply(W.ItemsControl parent)
        {
            bool expanded = expand || ReferenceEquals(parent, lvTree);
            foreach (W.TreeViewItem item in parent.Items)
            {
                item.IsExpanded = expanded;
                if (item.Tag is CatalogTreeNode node) lvTreeExpansion[node.Key] = expanded;
                Apply(item);
            }
        }
        Apply(lvTree);
    }
    internal void SelectLvEntry(string id)
    {
        if (!string.IsNullOrWhiteSpace(lvSearch.Text)) lvSearch.Text = "";
        var target = FindPosition(lvTree, id, reveal: true);
        if (target == null) throw new InvalidDataException($"LV-Position {id} ist im Katalog nicht vorhanden.");
        target.IsSelected = true;
        if (IsLoaded) BringTreeItemIntoView(target);
    }

    private void BringTreeItemIntoView(W.TreeViewItem target)
    {
        var path = new Stack<W.TreeViewItem>();
        for (W.TreeViewItem? current = target; current != null;
             current = W.ItemsControl.ItemsControlFromItemContainer(current) as W.TreeViewItem)
            path.Push(current);

        W.ItemsControl parent = lvTree;
        while (path.Count > 0)
        {
            var item = path.Pop();
            if (parent is W.TreeViewItem parentItem) parentItem.IsExpanded = true;
            parent.ApplyTemplate();
            parent.UpdateLayout();
            int index = parent.ItemContainerGenerator.IndexFromContainer(item);
            if (index < 0) index = parent.Items.IndexOf(item);
            if (index >= 0 && FindVisualDescendant<W.VirtualizingStackPanel>(parent) is { } panel)
                panel.BringIndexIntoViewPublic(index);
            parent.UpdateLayout();
            parent = item;
        }

        target.BringIntoView();
        target.Focus();
    }

    private static T? FindVisualDescendant<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject
    {
        if (root is not System.Windows.Media.Visual && root is not System.Windows.Media.Media3D.Visual3D) return null;
        for (int index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            if (child is T match) return match;
            if (FindVisualDescendant<T>(child) is { } nested) return nested;
        }
        return null;
    }
    private W.TreeViewItem? FindPosition(W.ItemsControl parent, string id, bool reveal)
    {
        foreach (W.TreeViewItem item in parent.Items)
        {
            var node = (CatalogTreeNode)item.Tag;
            if (node.Key.StartsWith("item:", StringComparison.Ordinal) && node.SourceId == id)
                return item;
            if (FindPosition(item, id, reveal) is not { } child) continue;
            if (reveal) { lvTreeExpansion[node.Key] = true; item.IsExpanded = true; }
            return child;
        }
        return null;
    }
    internal void UpsertVariable(FormulaVariable variable)
    {
        int index = bindings.FindIndex(v => v.Name == variable.Name);
        if (index < 0) bindings.Add(TemplateJson.Copy(variable)); else bindings[index] = TemplateJson.Copy(variable);
        RefreshBindings();
    }
    internal MappingPosition BuildPosition()
    {
        if (selectedLv is not { } item) throw new InvalidDataException("Eine LV-Position auswählen.");
        if (unavailablePositions?.Contains(item.Id) == true) throw new InvalidDataException("Diese LV-Position ist in der Zuordnung bereits enthalten.");
        var result = TemplateJson.Copy(draft); result.LvItemId = item.Id; result.Quantity = null;
        if (hasQuantity.IsChecked == true)
        {
            var kind = EditorUi.Selected<QuantityKind>(quantityKind); var unit = quantityUnit.Text;
            result.Quantity = kind switch {
                QuantityKind.Constant => new() { Kind = kind, Source = null, ConstantValue = ParseNumber(constantValue.Text), Unit = unit },
                QuantityKind.Parameter => new() { Kind = kind, Source = cumulativeSource ?? quantity.ReadSource(), Unit = unit, AllowCustomUnit = allowCustomUnit.IsChecked == true },
                QuantityKind.Formula => new() { Kind = kind, Source = null, Unit = unit, Expression = expression.Text, Variables = TemplateJson.Copy(bindings) },
                _ => throw new InvalidDataException("Unbekannte Mengenart.")
            };
        }
        return result;
    }
    private void AcceptLvRow(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        e.Handled = true;
        ((W.TreeViewItem)sender).IsSelected = true;
        AcceptPosition();
    }
    private void AcceptPosition()
    {
        if (childEditors.IsBusy) return;
        try
        {
            Result = BuildValidatedPosition();
            Close();
        }
        catch (Exception ex) when (EditorUi.IsInputError(ex))
        {
            ReportError(ex);
        }
    }
    private void ReportError(Exception ex) { if (ErrorReporter != null) ErrorReporter(ex); else EditorUi.Error(this, ex); }
    private MappingPosition BuildValidatedPosition()
    {
        var position = BuildPosition();
        if (position.Quantity is { Kind: QuantityKind.Formula } formula)
        {
            var used = QuantityFormula.GetParameterNames(formula.Expression).ToHashSet(StringComparer.Ordinal);
            // Only the result is narrowed; keep the bindings in the open draft while the formula is being edited.
            formula.Variables.RemoveAll(variable => !used.Contains(variable.Name));
        }
        EnsurePositionValid(position);
        return position;
    }
    private void EnsurePositionValid(MappingPosition position)
    {
        var bgk = template.BgkCatalog.Entries.FirstOrDefault(b => b.Types.Count > 0) ?? throw new InvalidDataException("BGK mit Typen fehlt.");
        var copy = TemplateJson.Copy(template); copy.Mappings = [new() { BgkKey = bgk.Key, TypeNumber = bgk.Types[0].Number, Positions = [position] }];
        TemplateEditor.EnsureValid(copy);
    }
    internal decimal EvaluatePreview(IReadOnlyDictionary<string, decimal> values)
        => EvaluatePreviewWith(name => values.TryGetValue(name, out var input) ? input
            : throw new InvalidDataException($"Testwert für '{name}' fehlt."));

    private decimal EvaluatePreviewWith(Func<string, decimal> readValue)
    {
        var position = BuildValidatedPosition();
        if (position.Quantity is not { Kind: QuantityKind.Formula } formula) throw new InvalidDataException("Für eine Testrechnung zuerst Formel wählen.");
        var value = QuantityFormula.EvaluateWithUnits(formula.Expression,
                formula.Variables.ToDictionary(v => v.Name,
                    v => (Value: decimal.Round(readValue(v.Name), 3, MidpointRounding.AwayFromZero), v.Unit, v.Source.Spec),
                    StringComparer.Ordinal), formula.Unit,
                formula.Variables.Where(variable => variable.Source.Kind == ParameterKind.CumulativeLvQuantity)
                    .Select(variable => variable.Name).ToHashSet(StringComparer.Ordinal));
        if (value < 0 || (formula.Unit == "St" && decimal.Truncate(value) != value)) throw new InvalidDataException("Formelergebnis ist negativ oder für Stückmengen nicht ganzzahlig.");
        return value;
    }
    internal static decimal ParseNumber(string text) => decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
        ? number : throw new InvalidDataException("Eine Zahl ohne Tausendertrennzeichen eingeben.");
    private sealed record VariableRow(FormulaVariable Variable, string Label);
    private sealed class PreviewRow(string name, string label, string value, Action changed)
    {
        public string Name { get; } = name;
        public string Label { get; } = label;
        private string currentValue = value;
        public string Value { get => currentValue; set { if (currentValue == value) return; currentValue = value; changed(); } }
    }
}

internal sealed class FormulaVariableWindow : Window
{
    public FormulaVariable? Result { get; private set; }
    public FormulaVariableWindow(AvaTemplate template, FormulaVariable? existing)
    {
        BIMassist.UI.Services.ThemeService.Apply(this);
        var draft = existing == null ? new FormulaVariable() : TemplateJson.Copy(existing);
        Title = "Formelparameter verknüpfen"; Width = 780; Height = 790; MinWidth = 650; MinHeight = 570; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new W.DockPanel { Margin = new Thickness(16) }; var buttons = new W.WrapPanel(); W.DockPanel.SetDock(buttons, W.Dock.Bottom); root.Children.Add(buttons);
        var panel = new W.StackPanel(); root.Children.Add(EditorUi.Scroll(panel));
        var name = EditorUi.Input(draft.Name); EditorUi.Field(panel, "Name in der Formel (exakt; normalerweise der Parametername)", name);
        var unit = new W.ComboBox { MinHeight = 30 }; EditorUi.Field(panel, "Eingabeeinheit des Zahlenwerts", unit);
        ParameterSource? cumulativeSource = draft.Source.Kind == ParameterKind.CumulativeLvQuantity ? TemplateJson.Copy(draft.Source) : null;
        var source = new ParameterSourceEditor(template.ParameterCatalog.Entries, cumulativeSource == null ? draft.Source : new()); panel.Children.Add(source);
        var pickerOwner = new AvaOwnedEditor(this);
        var cumulativeLabel = EditorUi.Text("");
        panel.Children.Add(EditorUi.Button("Kumulierte LV-Menge auswählen…", () => EditorUi.Guard(this, () =>
        {
            pickerOwner.Show(() => new CumulativeLvQuantityPickerWindow(template, cumulativeSource?.LvItemId), picker => picker.Result, result =>
            {
                if (string.IsNullOrWhiteSpace(name.Text) || (existing == null && name.Text == cumulativeSource?.Name))
                    name.Text = result.Name;
                cumulativeSource = result;
                RefreshUnits();
                unit.SelectedItem = result.LvUnit;
            });
        })));
        panel.Children.Add(cumulativeLabel);
        panel.Children.Add(EditorUi.Button("Parametername übernehmen", () => EditorUi.Guard(this, () => name.Text = (cumulativeSource ?? source.ReadSource()).Name)));
        void RefreshUnits()
        {
            cumulativeLabel.Text = cumulativeSource is { } lv ? $"LV-Quelle: [{lv.Name}] ({lv.LvUnit})" : "";
            cumulativeLabel.Visibility = cumulativeSource != null ? Visibility.Visible : Visibility.Collapsed;
            var prior = unit.SelectedItem as string ?? draft.Unit;
            try
            {
                var value = cumulativeSource ?? source.ReadSource();
                unit.ItemsSource = value.Kind == ParameterKind.CumulativeLvQuantity
                    ? UnitCatalog.ForSpec(value.Spec) : UnitCatalog.ForFormulaInputSpec(value.Spec);
                if (name.Text.Length == 0) name.Text = value.Name;
            }
            catch (InvalidDataException) { unit.ItemsSource = Array.Empty<string>(); }
            unit.SelectedItem = prior;
        }
        source.SourceChanged += () =>
        {
            cumulativeSource = null;
            RefreshUnits();
        };
        RefreshUnits();
        buttons.Children.Add(EditorUi.Button("Übernehmen", () => EditorUi.Guard(this, () => {
            var parameter = cumulativeSource ?? source.ReadSource();
            var selected = unit.SelectedItem as string ?? "";
            bool validInput = parameter.Kind == ParameterKind.CumulativeLvQuantity
                ? UnitCatalog.Allows(parameter.Spec, selected) : UnitCatalog.AllowsFormulaInput(parameter.Spec, selected);
            if (!validInput) throw new InvalidDataException("Numerischen Parameter und passende Eingabeeinheit wählen. NUMBER/INTEGER-Revitparameter bleiben in Formeln einheitenlos.");
            var candidate = new FormulaVariable { Name = name.Text, Source = parameter, Unit = selected };
            QuantityFormula.Validate("[" + candidate.Name + "]", new[] { candidate.Name });
            Result = candidate; Close();
        })));
        buttons.Children.Add(EditorUi.Button("Abbrechen", Close)); Content = root;
    }
}
