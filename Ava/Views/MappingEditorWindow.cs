using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Binding = System.Windows.Data.Binding;
using BIMassist.Ava.Core;
using W = System.Windows.Controls;

namespace BIMassist.Ava.Views;

/// <summary>One BGK/type/condition group, containing independently quantified LV positions.</summary>
internal sealed class MappingEditorWindow : Window
{
    private readonly AvaTemplate template;
    private readonly AvaOwnedEditor childEditors;
    private readonly MappingRule draft;
    private readonly IReadOnlyList<string> manualUnitChoices;
    private readonly bool allowInvalidDraft;
    private readonly W.TreeView bgk = new();
    private readonly W.Button bgkExpandAll;
    private readonly W.Button bgkCollapseAll;
    private readonly Dictionary<string, bool> bgkExpansion = new(StringComparer.Ordinal);
    private readonly W.ListBox conditions = new();
    private readonly W.DataGrid positions = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, SelectionMode = W.DataGridSelectionMode.Single };
    private readonly W.TextBox bgkSearch = EditorUi.Input();
    private readonly W.TextBox typeSearch = EditorUi.Input();
    private string selectedBgkKey;
    private string selectedTypeNumber;
    private bool bgkInitialized;
    private bool updatingBgkTree;
    public MappingRule? Result { get; private set; }

    public MappingEditorWindow(AvaTemplate template, MappingRule? existing, IReadOnlyList<string>? manualUnitChoices = null,
        string? bgkKey = null, string? typeNumber = null)
        : this(template, existing, manualUnitChoices, bgkKey, typeNumber, allowInvalidDraft: false)
    {
    }

    internal MappingEditorWindow(AvaTemplate template, MappingRule? existing, IReadOnlyList<string>? manualUnitChoices,
        string? bgkKey, string? typeNumber, bool allowInvalidDraft)
    {
        BIMassist.UI.Services.ThemeService.Apply(this);
        this.template = template;
        this.allowInvalidDraft = allowInvalidDraft;
        childEditors = new(this);
        this.manualUnitChoices = manualUnitChoices ?? UnitCatalog.AllUnits;
        draft = existing == null ? new() : TemplateJson.Copy(existing);
        selectedBgkKey = existing?.BgkKey ?? bgkKey ?? "";
        selectedTypeNumber = existing?.TypeNumber ?? typeNumber ?? "";

        bgkExpandAll = EditorUi.Button("Alles aufklappen", () => ExpandBgk(true)); bgkExpandAll.Name = "BgkExpandAll";
        bgkCollapseAll = EditorUi.Button("Alles zuklappen", () => ExpandBgk(false)); bgkCollapseAll.Name = "BgkCollapseAll";
        Title = existing == null ? "AVA-Zuordnung hinzufügen" : "AVA-Zuordnung bearbeiten";
        Width = 1140; Height = 800; MinWidth = 880; MinHeight = 600; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new W.DockPanel { Margin = new Thickness(16) };
        var buttons = new W.WrapPanel(); W.DockPanel.SetDock(buttons, W.Dock.Bottom); root.Children.Add(buttons);
        buttons.Children.Add(EditorUi.Button("Zuordnung übernehmen", () => EditorUi.Guard(this, () => {
            if (childEditors.IsBusy) return;
            var candidate = BuildRule(); var copy = TemplateJson.Copy(template);
            copy.Mappings.RemoveAll(m => m.Id == candidate.Id); copy.Mappings.Add(candidate);
            TemplateEditor.EnsureEditableCandidate(template, copy, allowInvalidDraft);
            Result = candidate; Close();
        })));
        buttons.Children.Add(EditorUi.Button("Abbrechen", Close));
        if (existing == null)
        {
            var group = template.BgkCatalog.Entries.Single(entry => entry.Key == selectedBgkKey);
            var context = new W.StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            W.DockPanel.SetDock(context, W.Dock.Top); root.Children.Add(context);
            context.Children.Add(EditorUi.Text("BGK: " + group.Key + " — " + group.Description));
            if (selectedTypeNumber.Length > 0)
            {
                var type = group.Types.Single(candidate => candidate.Number == selectedTypeNumber);
                context.Children.Add(EditorUi.Text("Typ: " + type.Number + " — " + type.Description));
            }
            else
            {
                var choices = group.Types.OrderBy(type => type.Number, StringComparer.Ordinal)
                    .Select(type => (type.Number, type.Number + " — " + type.Description));
                var type = EditorUi.Choice(choices, group.Types.Count == 1 ? group.Types[0].Number : "");
                if (type.SelectedItem != null) selectedTypeNumber = EditorUi.Selected<string>(type);
                type.SelectionChanged += (_, _) => selectedTypeNumber = type.SelectedItem == null ? "" : EditorUi.Selected<string>(type);
                EditorUi.Field(context, "Typ der ausgewählten BGK", type);
            }
        }
        var tabs = new W.TabControl(); root.Children.Add(tabs);
        if (existing != null) tabs.Items.Add(BuildEditTargetTab());
        var conditionPanel = new W.DockPanel { Margin = new Thickness(12) };
        var conditionHint = EditorUi.Text("UND bindet stärker als ODER; z. B. (DN=150 UND Winkel=90) ODER (DN=125 UND Winkel=90). Alle Eingänge werden gelesen; fehlende Werte bleiben Fehler, auch wenn ein anderer Zweig zutrifft.");
        W.DockPanel.SetDock(conditionHint, W.Dock.Top); conditionPanel.Children.Add(conditionHint);
        var conditionButtons = new W.WrapPanel(); W.DockPanel.SetDock(conditionButtons, W.Dock.Top); conditionPanel.Children.Add(conditionButtons);
        void RefreshConditions(int selectedIndex)
        {
            conditions.ItemsSource = null;
            conditions.ItemsSource = draft.Conditions;
            conditions.SelectedIndex = selectedIndex;
            if (conditions.SelectedItem is { } item) conditions.ScrollIntoView(item);
        }
        void EditCondition(bool edit)
        {
            var selected = conditions.SelectedItem as RuleCondition; if (edit && selected == null) return;
            int selectedIndex = edit ? draft.Conditions.IndexOf(selected!) : draft.Conditions.Count;
            childEditors.Show(() => new ConditionEditorWindow(template, edit ? selected : null,
                selectedIndex == 0 ? ConditionJoin.And : edit ? selected!.JoinWithPrevious : ConditionJoin.And,
                selectedIndex == 0, manualUnitChoices), child => child.Result, result =>
            {
                // Legacy conditions do not always have IDs. Use the actual draft row, not UI selection.
                int index = edit ? draft.Conditions.FindIndex(row => ReferenceEquals(row, selected)) : draft.Conditions.Count;
                if (index < 0) return;
                if (edit) draft.Conditions[index] = result; else draft.Conditions.Add(result);
                RefreshConditions(index);
            });
        }
        void MoveCondition(int offset)
        {
            int index = conditions.SelectedIndex, target = index + offset;
            var rows = draft.Conditions;
            if (index < 0 || target < 0 || target >= rows.Count) return;
            (rows[index], rows[target]) = (rows[target], rows[index]);
            if (index == 0 || target == 0)
            {
                // The first row has no predecessor. Keep the existing connector between these two rows.
                rows[1].JoinWithPrevious = rows[0].JoinWithPrevious;
                rows[0].JoinWithPrevious = ConditionJoin.And;
            }
            RefreshConditions(target);
        }
        conditionButtons.Children.Add(EditorUi.Button("Bedingung hinzufügen", () => EditCondition(false)));
        conditionButtons.Children.Add(EditorUi.Button("Bearbeiten", () => EditCondition(true)));
        conditionButtons.Children.Add(EditorUi.Button("Duplizieren", () =>
        {
            if (conditions.SelectedItem is not RuleCondition selected) return;
            int insertAt = conditions.SelectedIndex + 1;
            draft.Conditions.Insert(insertAt, TemplateEditor.DuplicateCondition(selected));
            RefreshConditions(insertAt);
        }));
        conditionButtons.Children.Add(EditorUi.Button("Entfernen", () =>
        {
            int index = conditions.SelectedIndex;
            if (index < 0) return;
            draft.Conditions.RemoveAt(index);
            if (index == 0 && draft.Conditions.Count > 0) draft.Conditions[0].JoinWithPrevious = ConditionJoin.And;
            RefreshConditions(Math.Min(index, draft.Conditions.Count - 1));
        }));
        conditionButtons.Children.Add(EditorUi.Button("Nach oben", () => MoveCondition(-1)));
        conditionButtons.Children.Add(EditorUi.Button("Nach unten", () => MoveCondition(1)));
        conditions.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source
                || W.ItemsControl.ContainerFromElement(conditions, source) is not W.ListBoxItem row) return;
            row.IsSelected = true;
            e.Handled = true;
            EditCondition(true);
        };
        conditions.ItemsSource = draft.Conditions; conditionPanel.Children.Add(conditions);
        tabs.Items.Add(new W.TabItem { Header = existing == null ? "1  Bedingungen (UND / ODER)" : "2  Bedingungen (UND / ODER)", Content = conditionPanel });

        var positionPanel = new W.DockPanel { Margin = new Thickness(12) };
        var positionHint = EditorUi.Text("Jede Zeile ist eine eigene Leistungsposition mit eigener Mengenquelle: feste Zahl, Parameter oder Formel. Änderungen werden erst mit 'Zuordnung übernehmen' gespeichert.");
        W.DockPanel.SetDock(positionHint, W.Dock.Top); positionPanel.Children.Add(positionHint);
        var positionButtons = new W.WrapPanel(); W.DockPanel.SetDock(positionButtons, W.Dock.Top); positionPanel.Children.Add(positionButtons);
        void EditPosition(bool edit)
        {
            var selected = positions.SelectedItem as PositionRow; if (edit && selected == null) return;
            var current = edit ? selected!.Position : null;
            var unavailable = draft.Positions.Where(p => p.Id != current?.Id).Select(p => p.LvItemId).ToHashSet(StringComparer.Ordinal);
            childEditors.Show(() => new PositionEditorWindow(template, current, unavailable), child => child.Result, UpsertPosition);
        }
        positionButtons.Children.Add(EditorUi.Button("Leistungsposition hinzufügen…", () => EditPosition(false)));
        positionButtons.Children.Add(EditorUi.Button("Position / Menge bearbeiten…", () => EditPosition(true)));
        positionButtons.Children.Add(EditorUi.Button("Position entfernen", () => { if (positions.SelectedItem is PositionRow row) RemovePosition(row.Position.Id); }));
        positions.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source
                || W.ItemsControl.ContainerFromElement(positions, source) is not W.DataGridRow row) return;
            row.IsSelected = true;
            e.Handled = true;
            EditPosition(true);
        };
        positions.Columns.Add(new W.DataGridTextColumn { Header = "OZ", Binding = new Binding("Ordinal"), Width = 130 });
        positions.Columns.Add(new W.DataGridTextColumn { Header = "Leistung", Binding = new Binding("Text"), Width = new W.DataGridLength(1, W.DataGridLengthUnitType.Star) });
        positions.Columns.Add(new W.DataGridTextColumn { Header = "Eigene Mengenvorschrift", Binding = new Binding("Quantity"), Width = 330 });
        positions.RowStyle = new Style(typeof(W.DataGridRow), (Style)FindResource(typeof(W.DataGridRow)))
        {
            Setters = { new Setter(ToolTipProperty, new Binding("Status")) }
        };
        var positionDetail = new LvPositionDetail(150) { Visibility = Visibility.Collapsed };
        positions.SelectionChanged += (_, _) => positionDetail.ShowPosition(template.LvCatalog, (positions.SelectedItem as PositionRow)?.Entry);
        W.DockPanel.SetDock(positionDetail, W.Dock.Bottom); positionPanel.Children.Add(positionDetail);
        positionPanel.Children.Add(positions); RefreshPositions();
        if (existing?.Positions.Count > 0) positions.SelectedIndex = 0;
        tabs.Items.Add(new W.TabItem { Header = existing == null ? "2  Leistungspositionen / Mengen" : "3  Leistungspositionen / Mengen", Content = positionPanel });
        if (existing != null) tabs.SelectedIndex = 2;
        Content = root;
    }
    private W.TabItem BuildEditTargetTab()
    {
        var selector = new W.DockPanel { Margin = new Thickness(12) };
        var hint = EditorUi.Text("Eine Zuordnung gilt für BGK + Typ. Bedingungen können mit UND oder ODER verknüpft werden; UND bindet stärker als ODER. Darunter können beliebig viele Leistungspositionen mit jeweils eigener Menge stehen.");
        W.DockPanel.SetDock(hint, W.Dock.Top); selector.Children.Add(hint);
        var grid = new W.Grid();
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        void Column(int index, string label, W.TextBox search, UIElement list)
        {
            var panel = new W.DockPanel { Margin = new Thickness(0, 0, 12, 0) }; W.Grid.SetColumn(panel, index);
            var text = EditorUi.Text(label); W.DockPanel.SetDock(text, W.Dock.Top); panel.Children.Add(text);
            W.DockPanel.SetDock(search, W.Dock.Top); panel.Children.Add(search); panel.Children.Add(list); grid.Children.Add(panel);
        }
        var bgkColumn = new W.DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        var bgkLabel = EditorUi.Text("BGK suchen / wählen"); W.DockPanel.SetDock(bgkLabel, W.Dock.Top); bgkColumn.Children.Add(bgkLabel);
        W.DockPanel.SetDock(bgkSearch, W.Dock.Top); bgkColumn.Children.Add(bgkSearch);
        var bgkButtons = new W.WrapPanel(); W.DockPanel.SetDock(bgkButtons, W.Dock.Top); bgkColumn.Children.Add(bgkButtons);
        bgkButtons.Children.Add(bgkExpandAll); bgkButtons.Children.Add(bgkCollapseAll);
        bgkColumn.Children.Add(bgk); W.Grid.SetColumn(bgkColumn, 0); grid.Children.Add(bgkColumn);
        Column(1, "Typ suchen / wählen", typeSearch, new W.TextBlock { Text = "Typen im BGK-Baum auswählen.", Margin = new Thickness(6) });
        selector.Children.Add(grid);
        bgkSearch.TextChanged += (_, _) => RefreshBgkTree(); typeSearch.TextChanged += (_, _) => RefreshBgkTree();
        bgk.SelectedItemChanged += (_, _) =>
        {
            if (updatingBgkTree || bgk.SelectedItem is not W.TreeViewItem { Tag: CatalogTreeNode node }) return;
            if (node.Key.StartsWith("bgk:", StringComparison.Ordinal)) { selectedBgkKey = node.SourceId; selectedTypeNumber = ""; }
            else if (node.Key.StartsWith("typ:", StringComparison.Ordinal)
                && W.ItemsControl.ItemsControlFromItemContainer((W.TreeViewItem)bgk.SelectedItem) is W.TreeViewItem parent
                && parent.Tag is CatalogTreeNode parentNode && parentNode.Key.StartsWith("bgk:", StringComparison.Ordinal))
            { selectedBgkKey = parentNode.SourceId; selectedTypeNumber = node.SourceId; }
        };
        RefreshBgkTree();
        return new W.TabItem { Header = "1  BGK / Typ", Content = selector };
    }
    internal void UpsertPosition(MappingPosition position)
    {
        int index = draft.Positions.FindIndex(p => p.Id == position.Id);
        if (index < 0) draft.Positions.Add(TemplateJson.Copy(position)); else draft.Positions[index] = TemplateJson.Copy(position);
        RefreshPositions();
        positions.SelectedItem = positions.Items.Cast<PositionRow>().Single(row => row.Position.Id == position.Id);
        positions.ScrollIntoView(positions.SelectedItem);
    }
    internal void RemovePosition(Guid id) { draft.Positions.RemoveAll(p => p.Id == id); RefreshPositions(); }
    private void RefreshPositions()
    {
        var lvById = template.EffectiveLvEntries.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var supplements = (template.LvSupplements ?? []).ToDictionary(s => s.Id, StringComparer.Ordinal);
        positions.ItemsSource = draft.Positions.Select(p => {
            var lv = lvById.GetValueOrDefault(p.LvItemId);
            var supplement = supplements.GetValueOrDefault(p.LvItemId);
            string text = lv?.Text ?? supplement?.Text ?? "";
            var entry = lv ?? supplement?.ToEntry();
            return new PositionRow(p, entry?.Ordinal ?? p.LvItemId, text, p.Quantity?.ToString() ?? "Menge noch offen", entry,
                supplement?.IsUnresolved == true ? "Projekt-Ergänzung (nicht eingeordnet)" : "");
        }).ToList();
    }
    internal MappingRule BuildRule()
    {
        if (string.IsNullOrWhiteSpace(selectedBgkKey) || string.IsNullOrWhiteSpace(selectedTypeNumber))
            throw new InvalidDataException("Einen Typ für die Baugruppe auswählen.");
        var b = template.BgkCatalog.Entries.SingleOrDefault(entry => entry.Key == selectedBgkKey);
        var t = b?.Types.SingleOrDefault(type => type.Number == selectedTypeNumber);
        if (b == null || t == null) throw new InvalidDataException("Die gewählte BGK-/Typ-Kombination ist nicht mehr im Katalog enthalten.");
        if (draft.Positions.Count == 0) throw new InvalidDataException("Mindestens eine Leistungsposition hinzufügen.");
        var result = TemplateJson.Copy(draft); result.BgkKey = b.Key; result.TypeNumber = t.Number; return result;
    }
    private void RefreshBgkTree()
    {
        var restoreScroll = EditorUi.RememberTreeScroll(bgk);
        bool revealInitial = !bgkInitialized;
        bgkInitialized = true;
        var nodes = CatalogTreeModel.BuildBgk(template, string.Join(" ", new[] { bgkSearch.Text, typeSearch.Text }.Where(x => !string.IsNullOrWhiteSpace(x))));
        W.TreeViewItem Create(CatalogTreeNode node)
        {
            var item = new W.TreeViewItem { Tag = node, Header = new W.TextBlock { Text = node.Label, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
                IsExpanded = bgkExpansion.GetValueOrDefault(node.Key, false) };
            EditorUi.SelectTreeItemOnClick(item);
            item.Expanded += (_, e) => { if (ReferenceEquals(e.OriginalSource, item)) bgkExpansion[node.Key] = true; };
            item.Collapsed += (_, e) => { if (ReferenceEquals(e.OriginalSource, item)) bgkExpansion[node.Key] = false; };
            foreach (var child in node.Children) item.Items.Add(Create(child));
            return item;
        }
        updatingBgkTree = true;
        try
        {
            bgk.Items.Clear();
            foreach (var node in nodes) bgk.Items.Add(Create(node));
            var selected = FindBgkNode(selectedBgkKey, selectedTypeNumber, revealInitial);
            // A hidden selection remains a logical target, not a reason to reopen user-collapsed branches.
            bool VisiblePath(W.TreeViewItem item) => W.ItemsControl.ItemsControlFromItemContainer(item) is not W.TreeViewItem parent
                || parent.IsExpanded && VisiblePath(parent);
            if (selected != null && VisiblePath(selected)) selected.IsSelected = true;
            restoreScroll();
            if (revealInitial && selected != null)
            {
                void Reveal() => ((FrameworkElement)selected.Header).BringIntoView();
                if (selected.IsLoaded) Reveal();
                else selected.Loaded += InitialLoaded;
                void InitialLoaded(object sender, RoutedEventArgs e) { selected.Loaded -= InitialLoaded; Reveal(); }
            }
        }
        finally { updatingBgkTree = false; }
    }
    private W.TreeViewItem? FindBgkNode(string key, string typeNumber, bool reveal)
    {
        string target = typeNumber.Length == 0 ? "bgk:" + key : "typ:" + key + ":" + typeNumber;
        W.TreeViewItem? Search(W.ItemsControl parent)
        {
            foreach (W.TreeViewItem item in parent.Items)
            {
                if (item.Tag is CatalogTreeNode node && node.Key == target) return item;
                var found = Search(item);
                if (found != null) { if (reveal) item.IsExpanded = true; return found; }
            }
            return null;
        }
        return Search(bgk);
    }
    private void ExpandBgk(bool expand)
    {
        void Apply(W.ItemsControl parent)
        {
            foreach (W.TreeViewItem item in parent.Items)
            {
                item.IsExpanded = bgkExpansion[((CatalogTreeNode)item.Tag).Key] = expand;
                Apply(item);
            }
        }
        updatingBgkTree = true;
        try { Apply(bgk); }
        finally { updatingBgkTree = false; }
    }
    private sealed record PositionRow(MappingPosition Position, string Ordinal, string Text, string Quantity, LvEntry? Entry, string Status);
}

internal sealed class ConditionEditorWindow : Window
{
    private readonly IReadOnlyList<string> manualUnitChoices;
    private readonly W.ComboBox unit = new() { MinHeight = 30 };
    private readonly W.CheckBox manualUnit = new()
    {
        Content = "Einheit manuell deklarieren (Revit kann physikalische Einheit nicht verifizieren)",
        Margin = new Thickness(0, 4, 0, 8),
        ToolTip = "Nur für NUMBER/INTEGER. Physikalische/freie Einheiten sind in Revit nicht verifizierbar und blockieren die Mengenermittlung bei passenden Regeln. Für m usw. einen LENGTH-Parameter verwenden."
    };

    public RuleCondition? Result { get; private set; }
    public ConditionEditorWindow(AvaTemplate template, RuleCondition? existing, ConditionJoin join, bool isFirst,
        IReadOnlyList<string>? manualUnitChoices = null)
    {
        BIMassist.UI.Services.ThemeService.Apply(this);
        this.manualUnitChoices = manualUnitChoices ?? UnitCatalog.AllUnits;
        var draft = existing == null ? new RuleCondition() : TemplateJson.Copy(existing);
        Title = "Bedingung bearbeiten – UND / ODER"; Width = 780; Height = 790; MinWidth = 620; MinHeight = 570; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new W.DockPanel { Margin = new Thickness(16) };
        var buttons = new W.WrapPanel(); W.DockPanel.SetDock(buttons, W.Dock.Bottom); root.Children.Add(buttons);
        var panel = new W.StackPanel(); root.Children.Add(EditorUi.Scroll(panel));
        var joinWithPrevious = EditorUi.Choice(new[] { (ConditionJoin.And, "UND – gehört zur vorherigen Bedingungsgruppe"), (ConditionJoin.Or, "ODER – beginnt eine Bedingungsalternative") }, join);
        joinWithPrevious.IsEnabled = !isFirst;
        EditorUi.Field(panel, "Verknüpfung mit vorheriger Bedingung (UND vor ODER)", joinWithPrevious);
        var source = new ParameterSourceEditor(template.ParameterCatalog.Entries, draft.Source); panel.Children.Add(source);
        var op = EditorUi.Choice(new[] { (ConditionOperator.Equal, "= gleich"), (ConditionOperator.NotEqual, "≠ ungleich"), (ConditionOperator.Greater, "> größer"), (ConditionOperator.GreaterOrEqual, "≥ größer oder gleich"), (ConditionOperator.Less, "< kleiner"), (ConditionOperator.LessOrEqual, "≤ kleiner oder gleich") }, draft.Operator);
        EditorUi.Field(panel, "Operator (Text / Ja-Nein: nur gleich oder ungleich)", op);
        var value = EditorUi.Input(draft.Operand == OperandKind.Numeric ? draft.Number.ToString(CultureInfo.InvariantCulture) : draft.Operand == OperandKind.Boolean ? (draft.Boolean ? "true" : "false") : draft.Text);
        EditorUi.Field(panel, "Vergleichswert: Zahl mit Punkt oder Komma; Ja-Nein: true / false; Text exakt", value);
        EditorUi.Field(panel, "Explizite Einheit (für Text / Ja-Nein leer)", unit);
        panel.Children.Add(manualUnit);
        string SelectedUnit() => unit.IsEditable ? unit.Text : unit.SelectedItem as string ?? "";
        void RefreshUnits(string selected)
        {
            string spec;
            try { spec = source.ReadSource().Spec; } catch (InvalidDataException) { spec = ""; }
            bool supportsCustomUnit = spec is "NUMBER" or "INTEGER";
            if (!supportsCustomUnit) manualUnit.IsChecked = false;
            manualUnit.IsEnabled = supportsCustomUnit;
            bool custom = supportsCustomUnit && manualUnit.IsChecked == true;
            unit.IsEditable = custom;
            unit.ItemsSource = custom ? manualUnitChoices : UnitCatalog.ForSpec(spec);
            if (custom) unit.Text = selected;
            else unit.SelectedItem = selected;
        }
        manualUnit.IsChecked = draft.AllowCustomUnit;
        RefreshUnits(draft.Unit);
        manualUnit.Checked += (_, _) => RefreshUnits(SelectedUnit());
        manualUnit.Unchecked += (_, _) => RefreshUnits(SelectedUnit());
        source.SourceChanged += () => RefreshUnits(SelectedUnit());
        buttons.Children.Add(EditorUi.Button("Übernehmen", () => EditorUi.Guard(this, () => {
            var s = source.ReadSource();
            var c = new RuleCondition { Id = draft.Id == Guid.Empty ? Guid.NewGuid() : draft.Id,
                Source = s, Operator = EditorUi.Selected<ConditionOperator>(op), Unit = SelectedUnit(),
                AllowCustomUnit = manualUnit.IsChecked == true };
            if (s.Spec == "TEXT") { c.Operand = OperandKind.Text; c.Text = value.Text; }
            else if (s.Spec == "YESNO") { c.Operand = OperandKind.Boolean; if (!bool.TryParse(value.Text, out var boolean)) throw new InvalidDataException("Ja-Nein benötigt true oder false."); c.Boolean = boolean; }
            else
            {
                c.Operand = OperandKind.Numeric;
                if (!decimal.TryParse(value.Text.Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)) throw new InvalidDataException("Eine Zahl ohne Tausendertrennzeichen eingeben.");
                c.Number = number;
            }
            var copy = TemplateJson.Copy(template); copy.Mappings = [new MappingRule { Conditions = [c] }];
            var errors = TemplateValidator.Validate(copy).Where(d => d.Severity == DiagnosticSeverity.Error && (d.Code.StartsWith("CONDITION", StringComparison.Ordinal) || d.Path.EndsWith(" / Bedingung", StringComparison.Ordinal))).ToList();
            if (errors.Count > 0) throw new InvalidDataException(string.Join("\n", errors));
            // Validate the operand on its own, then apply the connector for its actual place in the rule.
            c.JoinWithPrevious = isFirst ? ConditionJoin.And : EditorUi.Selected<ConditionJoin>(joinWithPrevious);
            Result = c; Close();
        })));
        buttons.Children.Add(EditorUi.Button("Abbrechen", Close)); Content = root;
    }
}
