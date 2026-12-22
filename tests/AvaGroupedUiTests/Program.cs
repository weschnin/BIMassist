using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using BIMassist.Ava.Core;
using BIMassist.Ava.Views;

internal static class Program
{

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            TestConditionLabelsMatchMappingTree();
            CatalogInteractionSpecs.Run();
            TestModelessBgkCompletionLifetime();
            TestModelessMappingCommit();
            if (args is ["--conditions"])
            {
                TestSavedConditionUnit(new AvaTemplate());
                TestConditionOrderingAndDuplication();
                TestRowDoubleClick();
                return 0;
            }
            if (args is ["--mapping-tree"])
            {
                TestMappingTreeOpenAndDuplicate();
                TestBgkSubtreeRemoval();
                return 0;
            }
            var t = new AvaTemplate { ReviewScope = "Flansche" };
            t.BgkCatalog.Entries.Add(new("44-40", "Flansche", "", [new("110", "Losflansch")]));
            t.LvCatalog.Entries.Add(new("pieces", "b", ["01"], "01", "Flansch", "", "St"));
            t.LvCatalog.Entries.Add(new("length", "b", ["02"], "02", "Leistung", "", "m"));
            var first = new MappingPosition { LvItemId = "pieces", Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 1, Unit = "St" } };
            var second = new MappingPosition { LvItemId = "length", Quantity = new() { Kind = QuantityKind.Formula, Source = null, Unit = "m", Expression = "2 * AVA_Laenge + 0.5", Variables = [new() { Name = "AVA_Laenge", Source = new() { Kind = ParameterKind.LocalFamily, Name = "AVA_Laenge", Spec = "LENGTH", Scope = ParameterScope.Instance }, Unit = "m" }] } };
            var bgkDialog = new BgkEntryEditorWindow(new("44-40", "Flansche", "", [new("110", "Losflansch")])) ;
            var bgkDialogErrors = new List<Exception>(); bgkDialog.ErrorReporter = bgkDialogErrors.Add;
            var addType = Field<Button>(bgkDialog, "addTypeButton");
            addType.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Field<TextBox>(bgkDialog, "typeNumber").Text = "110"; addType.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Field<TextBox>(bgkDialog, "typeNumber").Text = "120"; addType.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Field<Button>(bgkDialog, "updateTypeButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Field<Button>(bgkDialog, "removeTypeButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(bgkDialogErrors.Count == 4 && Field<DataGrid>(bgkDialog, "types").Items.Count == 2,
                "BGK type editor did not guard blank/duplicate additions and missing update/remove selections");
            var saveTypeDialog = new BgkEntryEditorWindow(new("44-40", "Flansche", "", [new("110", "Alter Text")]));
            Field<DataGrid>(saveTypeDialog, "types").SelectedIndex = 0;
            var editKey = Field<TextBox>(saveTypeDialog, "key");
            var editTypeNumber = Field<TextBox>(saveTypeDialog, "typeNumber");
            Check(!editKey.IsReadOnly && !editTypeNumber.IsReadOnly, "Existing BGK and type identifiers must be editable.");
            editKey.Text = "44-41"; editTypeNumber.Text = "111";
            Field<TextBox>(saveTypeDialog, "typeDescription").Text = "Direkt mit Speichern übernommen";
            try { typeof(BgkEntryEditorWindow).GetMethod("Save", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(saveTypeDialog, null); }
            catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { }
            Check(saveTypeDialog.Result is { Key: "44-41" } && saveTypeDialog.Result.Types.Single() is { Number: "111", Description: "Direkt mit Speichern übernommen" }
                && saveTypeDialog.TypeNumberRenames.GetValueOrDefault("110") == "111",
                "BGK dialog Save dropped an edited identifier or type description when the separate apply button was not pressed");
            var sources = new ParameterSourceEditor(Array.Empty<SharedParameter>(), new ParameterSource
            {
                Kind = ParameterKind.LocalFamily, Name = "Durchmesser", Spec = "LENGTH", Scope = ParameterScope.Instance
            });
            var sourceKinds = Field<ComboBox>(sources, "kind").Items.Cast<ComboBoxItem>()
                .Select(item => (ParameterKind)item.Tag).ToArray();
            Check(sourceKinds.SequenceEqual([ParameterKind.ByName, ParameterKind.SharedGuid]),
                "Exact parameter name should be the first parameter source option");
            var freshCondition = new ConditionEditorWindow(t, null, ConditionJoin.And, true);
            var freshFormula = new FormulaVariableWindow(t, null);
            var freshPosition = new PositionEditorWindow(t, null);
            foreach (var source in new[]
            {
                ((ScrollViewer)((DockPanel)freshCondition.Content).Children[1]).Content as StackPanel,
                ((ScrollViewer)((DockPanel)freshFormula.Content).Children[1]).Content as StackPanel
            })
                Check(Field<ComboBox>(source!.Children.OfType<ParameterSourceEditor>().Single(), "kind").SelectedItem is ComboBoxItem { Tag: ParameterKind.ByName },
                    "New conditions and formula variables must start with an exact parameter name");
            Check(Field<ComboBox>(Field<ParameterSourceEditor>(freshPosition, "quantity"), "kind").SelectedItem is ComboBoxItem { Tag: ParameterKind.ByName },
                "A new position's parameter quantity must start with an exact parameter name");
            var shared = new SharedParameter(Guid.NewGuid(), "Spezial", "LENGTH", "");
            var savedGuidEditor = new ParameterSourceEditor([shared], new ParameterSource { Kind = ParameterKind.SharedGuid, SharedGuid = shared.Guid });
            Check(savedGuidEditor.ReadSource().SharedGuid == shared.Guid, "An explicitly saved GUID must remain selected");
            freshCondition.Close(); freshFormula.Close(); freshPosition.Close();
            Check(Field<ComboBox>(sources, "kind").SelectedItem is ComboBoxItem { Tag: ParameterKind.ByName }
                && sources.ReadSource() is { Kind: ParameterKind.ByName, Name: "Durchmesser", Spec: "LENGTH", Scope: ParameterScope.Instance },
                "opening a legacy named source did not simplify it to universal name lookup");
            var customUnitCondition = new ConditionEditorWindow(t, new RuleCondition
            {
                Source = new() { Kind = ParameterKind.ByName, Name = "sdvsd", Spec = "NUMBER", Scope = ParameterScope.Instance },
                Operand = OperandKind.Numeric, Operator = ConditionOperator.Equal, Number = 2, Unit = "m", AllowCustomUnit = true
            }, ConditionJoin.And, false, ["m", "Feet"]);
            var conditionUnit = Field<ComboBox>(customUnitCondition, "unit");
            var manualConditionUnit = Field<CheckBox>(customUnitCondition, "manualUnit");
            Check(manualConditionUnit.IsChecked == true && conditionUnit.IsEditable && conditionUnit.Text == "m"
                && ((IEnumerable<string>)conditionUnit.ItemsSource!).Contains("m")
                && ((IEnumerable<string>)conditionUnit.ItemsSource!).Contains("Feet"),
                "manual condition units did not expose known symbols and the Revit unit catalog");
            manualConditionUnit.IsChecked = false;
            Check(!conditionUnit.IsEditable && !((IEnumerable<string>)conditionUnit.ItemsSource!).Contains("m"),
                "unchecking manual units did not restore dimension-safe NUMBER units");
            customUnitCondition.Close();
            TestSavedConditionUnit(t);
            TestConditionOrderingAndDuplication();
            TestRowDoubleClick();
            var preselectedTypeDialog = new BgkEntryEditorWindow(new("44-40", "Flansche", "", [new("110", "Losflansch")]), "110");
            Check(Field<DataGrid>(preselectedTypeDialog, "types").SelectedItem is BgkType { Number: "110" }
                && Field<TextBox>(preselectedTypeDialog, "typeDescription").Text == "Losflansch",
                "opening a type node did not preselect its type text for immediate editing");
            var reservedBgkDialog = new BgkEntryEditorWindow(null) { ErrorReporter = bgkDialogErrors.Add };
            Field<TextBox>(reservedBgkDialog, "key").Text = "///"; Field<TextBox>(reservedBgkDialog, "description").Text = "Reserved";
            Field<Button>(reservedBgkDialog, "saveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(bgkDialogErrors.Count == 5 && reservedBgkDialog.Result == null, "reserved invisible BGK key was accepted");
            t.LvCatalog.Entries.Add(new("nested", "b", ["01", "10", "010"], "01.10.010", "Ventil", "Detail", "St"));
            t.LvCatalog = CatalogWithTitleSnapshot(t.LvCatalog.Entries);
            var rule = new MappingRule { BgkKey = "44-40", TypeNumber = "110", Positions = [first] }; t.Mappings.Add(rule);
            var duplicateSource = new MappingRule { BgkKey = "44-40", TypeNumber = "110", Conditions = [new RuleCondition
            {
                Source = new() { Kind = ParameterKind.LocalFamily, Name = "AVA_DN", Spec = "LENGTH", Scope = ParameterScope.Type },
                Operator = ConditionOperator.Equal, Operand = OperandKind.Numeric, Number = 200, Unit = "mm"
            }], Positions = [first, second] };
            var duplicate = (MappingRule)typeof(AvaTemplateWindow).GetMethod("DuplicateMappingRule", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [duplicateSource])!;
            Check(duplicate.Id != duplicateSource.Id && duplicate.Positions.Count == 2
                && duplicate.Positions.Zip(duplicateSource.Positions).All(pair => pair.First.Id != pair.Second.Id)
                && duplicate.Conditions.Single().Number == 200
                && duplicate.Positions.Single(p => p.LvItemId == "length").Quantity?.Expression == "2 * AVA_Laenge + 0.5",
                "Duplicating a rule did not preserve its conditions/quantities with independent IDs");
            var group = new MappingEditorWindow(t, rule);
            Check(((TabControl)((DockPanel)group.Content).Children.OfType<TabControl>().Single()).SelectedIndex == 2
                && Field<DataGrid>(group, "positions").SelectedIndex == 0,
                "Opening an existing mapping must focus its assigned positions and select the first one");
            group.UpsertPosition(second);
            Check(group.BuildRule().Positions.Count == 2 && rule.Positions.Count == 1, "child add mutates original/loses sibling");
            var change = TemplateJson.Copy(second); change.Quantity!.Expression = "3 * AVA_Laenge"; group.UpsertPosition(change);
            Check(group.BuildRule().Positions.Count == 2 && group.BuildRule().Positions[1].Id == second.Id, "child edit duplicates identity");
            group.RemovePosition(second.Id); Check(group.BuildRule().Positions.Count == 1, "child removal lost sibling"); group.UpsertPosition(second);
            Field<TextBox>(group, "bgkSearch").Text = "44-40"; Check(group.BuildRule().TypeNumber == "110", "BGK filter clears surviving type");
            var assignmentTree = Field<TreeView>(group, "bgk");
            Check(assignmentTree.Items.Cast<TreeViewItem>().Any(root => ((CatalogTreeNode)root.Tag).Children.Count == 1), "Mapping dialog lacks hierarchical BGK/type selection");
            Field<Button>(group, "bgkExpandAll").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Field<TextBox>(group, "typeSearch").Text = "110";
            Check(((TreeViewItem)Field<TreeView>(group, "bgk").Items[0]).IsExpanded,
                "BGK expansion state was lost when the filtered tree refreshed");
            Field<TextBox>(group, "typeSearch").Text = "";
            Field<Button>(group, "bgkCollapseAll").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            t.Mappings = [group.BuildRule()]; group.Close(); TemplateEditor.EnsureValid(t);
            var position = new PositionEditorWindow(t, second); Layout(position);
            Check(Field<DataGrid>(position, "testValues").Columns[0].MinWidth >= 200, "formula input name column can collapse in scroll layout");
            Check(Field<StackPanel>(position, "formulaPanel").Children.OfType<TextBlock>().Any(text => text.Text.Contains("Parameter hinzufügen", StringComparison.Ordinal)
                && text.Text.Contains("Eingabeeinheit", StringComparison.OrdinalIgnoreCase)
                && text.Text.Contains("Basiseinheiten", StringComparison.OrdinalIgnoreCase)), "formula editor does not explain variable binding and unit semantics");
            Check(position.BuildPosition().Quantity!.Variables.Single().Source.Name == "AVA_Laenge", "formula binding lost");
            Check(position.EvaluatePreview(new Dictionary<string, decimal> { ["AVA_Laenge"] = 2 }) == 4.5m, "arithmetic incorrect");
            t.LvCatalog.Entries.Add(new("beam-area", "b", ["03"], "03", "Balkenfläche", "", "m²"));
            var beamPreview = new PositionEditorWindow(t, new MappingPosition { LvItemId = "beam-area", Quantity = new()
            {
                Kind = QuantityKind.Formula, Source = null, Unit = "cm2",
                Expression = "sqrt(Volumen/Schnittlänge)*Schnittlänge",
                Variables = [
                    new() { Name = "Volumen", Source = new() { Kind = ParameterKind.ByName, Name = "Volumen", Spec = "VOLUME", Scope = ParameterScope.Instance }, Unit = "m3" },
                    new() { Name = "Schnittlänge", Source = new() { Kind = ParameterKind.ByName, Name = "Schnittlänge", Spec = "LENGTH", Scope = ParameterScope.Instance }, Unit = "m" }
                ]
            } });
            Layout(beamPreview);
            Check(beamPreview.EvaluatePreview(new Dictionary<string, decimal> { ["Volumen"] = 1.30086m, ["Schnittlänge"] = 14.454m }) == 43362m,
                "Formula preview must normalize typed inputs and show the declared result unit, not raw input-unit arithmetic");
            beamPreview.Close();
            t.LvCatalog.Entries.RemoveAll(entry => entry.Id == "beam-area");
            t.LvCatalog.Entries.Add(new("pipe-mass", "b", ["03"], "03", "Rohrmasse", "", "kg"));
            var pipePosition = new MappingPosition { LvItemId = "pipe-mass", Quantity = new()
            {
                Kind = QuantityKind.Formula, Source = null, Unit = "kg", Expression = "44,0[kg/m]*L",
                Variables = [new() { Name = "L", Unit = "m", Source = new()
                    { Kind = ParameterKind.ByName, Name = "Länge", Spec = "LENGTH", Scope = ParameterScope.Instance } }]
            } };
            var pipePreview = new PositionEditorWindow(t, pipePosition);
            try
            {
                Layout(pipePreview);
                Check(pipePreview.EvaluatePreview(new Dictionary<string, decimal> { ["L"] = 2.5m }) == 110m,
                    "Pipe mass preview must evaluate the dimensional factor");
                Check(Field<StackPanel>(pipePreview, "formulaPanel").Children.OfType<TextBlock>().Any(text =>
                    text.Text.Contains("44,0[kg/m]*L", StringComparison.Ordinal) && text.Text.Contains("LENGTH", StringComparison.Ordinal)
                    && text.Text.Contains("NUMBER/INTEGER", StringComparison.Ordinal)), "Missing guidance for a real LENGTH binding");
                Field<TextBox>(pipePreview, "expression").Text = "44,0*L";
                Reject(() => pipePreview.EvaluatePreview(new Dictionary<string, decimal> { ["L"] = 2.5m }));
                Field<TextBox>(pipePreview, "expression").Text = "44,0[kg/m]*L";
                pipePreview.UpsertVariable(new() { Name = "L", Unit = "1", Source = new()
                    { Kind = ParameterKind.ByName, Name = "Länge", Spec = "NUMBER", Scope = ParameterScope.Instance } });
                Reject(() => pipePreview.EvaluatePreview(new Dictionary<string, decimal> { ["L"] = 2.5m }));
            }
            finally { pipePreview.Close(); }
            pipePosition.Quantity!.Expression = "1[kg] + 3[kg]";
            pipePosition.Quantity.Variables.Clear();
            var constantPreview = new PositionEditorWindow(t, pipePosition);
            try { Check(constantPreview.EvaluatePreview(new Dictionary<string, decimal>()) == 4m, "Unit-bearing constant was not evaluated"); }
            finally { constantPreview.Close(); }
            t.LvCatalog.Entries.RemoveAll(entry => entry.Id == "pipe-mass");
            var manualUnitPosition = new PositionEditorWindow(t, new MappingPosition { LvItemId = "pieces", Quantity = new()
            {
                Source = new() { Kind = ParameterKind.LocalFamily, Name = "Days", Spec = "INTEGER", Scope = ParameterScope.Instance },
                Unit = "d", AllowCustomUnit = true
            } });
            Layout(manualUnitPosition);
            Check(Field<CheckBox>(manualUnitPosition, "allowCustomUnit").IsChecked == true
                && Field<CheckBox>(manualUnitPosition, "allowCustomUnit").IsEnabled
                && manualUnitPosition.BuildPosition().Quantity is { AllowCustomUnit: true, Unit: "d" },
                "position editor did not persist the explicit unconverted unit option");
            manualUnitPosition.Close();
            var dimensionalPosition = new PositionEditorWindow(t, new MappingPosition { LvItemId = "length", Quantity = new()
            {
                Source = new() { Kind = ParameterKind.LocalFamily, Name = "Length", Spec = "LENGTH", Scope = ParameterScope.Instance },
                Unit = "m"
            } });
            Layout(dimensionalPosition);
            Check(!Field<CheckBox>(dimensionalPosition, "allowCustomUnit").IsEnabled,
                "manual-unit configuration was enabled for a dimensional Revit parameter");
            dimensionalPosition.Close();
            var volumePosition = new PositionEditorWindow(t, new MappingPosition { LvItemId = "length", Quantity = new()
            {
                Source = new() { Kind = ParameterKind.LocalFamily, Name = "Volumen", Spec = "VOLUME", Scope = ParameterScope.Instance },
                Unit = "kg"
            } });
            Layout(volumePosition);
            Check(!Field<ComboBox>(volumePosition, "quantityUnit").IsEditable
                && !((IEnumerable<string>)Field<ComboBox>(volumePosition, "quantityUnit").ItemsSource!).Contains("kg"),
                "dimensioned parameter unit editor still permits a manually typed incompatible unit");
            volumePosition.Close();
            var hierarchicalPosition = new PositionEditorWindow(t, first); Layout(hierarchicalPosition);
            var positionLvTree = Field<TreeView>(hierarchicalPosition, "lvTree");
            Check(positionLvTree.Items.Cast<TreeViewItem>().Any(x => ((TextBlock)x.Header).Text.StartsWith("LV ", StringComparison.Ordinal)),
                "Position editor does not display the LV hierarchy");
            Check(hierarchicalPosition.BuildPosition().LvItemId == "pieces", "Hierarchical LV view lost the selected position");
            var lvDocument = Field<RichTextBox>(hierarchicalPosition, "lvDetail").Document;
            Check(new System.Windows.Documents.TextRange(lvDocument.ContentStart, lvDocument.ContentEnd).Text.Contains("Flansch", StringComparison.Ordinal),
                "Position editor does not show details for the selected LV position");
            var positionLvRoot = (TreeViewItem)positionLvTree.Items[0];
            var positionLvTitle = positionLvRoot.Items.Cast<TreeViewItem>().First(x => ((TextBlock)x.Header).Text == "01 Baustelleneinrichtung");
            Check(positionLvRoot.IsExpanded && positionLvTitle.IsExpanded
                && positionLvTree.SelectedItem is TreeViewItem { Tag: CatalogTreeNode { SourceId: "pieces" } }
                && !positionLvRoot.Items.Cast<TreeViewItem>().Single(x => ((TextBlock)x.Header).Text == "02 Weitere Leistungen").IsExpanded,
                "Position editor must reveal the assigned LV position without opening sibling titles");
            Field<Button>(hierarchicalPosition, "lvCollapseAll").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!positionLvTitle.IsExpanded, "Position editor LV collapse-all did not collapse titles");
            Field<Button>(hierarchicalPosition, "lvExpandAll").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(positionLvTitle.IsExpanded, "Position editor LV expand-all did not expand titles");
            var nestedPositionTitle = FindTreeItem(positionLvTree, "10 Unter titel"); nestedPositionTitle.IsExpanded = false;
            Field<TextBox>(hierarchicalPosition, "lvSearch").Text = "Leistung";
            Field<TextBox>(hierarchicalPosition, "lvSearch").Text = "";
            nestedPositionTitle = FindTreeItem(positionLvTree, "10 Unter titel");
            Check(!nestedPositionTitle.IsExpanded, "LV title expansion state was lost after filtering and refreshing the tree");
            if (args.Length > 1 && args[0] == "--render") RenderContent(hierarchicalPosition, args[1], "position-editor.png", 1050, 850);
            hierarchicalPosition.Close();
            var inputRow = Field<DataGrid>(position, "testValues").ItemsSource.Cast<object>().Single();
            var inputValue = inputRow.GetType().GetProperty("Value")!; inputValue.SetValue(inputRow, "2");
            Field<StackPanel>(position, "formulaPanel").Children.OfType<Button>().Single(b => (string)b.Content == "Mit Testwerten berechnen").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(Field<TextBlock>(position, "preview").Text.Contains("4,5"), "preview button does not calculate current test input");
            inputValue.SetValue(inputRow, "3");
            Check(Field<TextBlock>(position, "preview").Text.Length == 0, "changed test value leaves stale formula result visible");
            if (args.Length > 1) Render(position, args[1], "formula.png", 1);
            Field<TextBox>(position, "expression").Text = "AVA_Laenge / 0"; Reject(() => position.EvaluatePreview(new Dictionary<string, decimal> { ["AVA_Laenge"] = 2 }));
            Field<TextBox>(position, "expression").Text = "Unknown + 1"; Reject(() => position.EvaluatePreview(new Dictionary<string, decimal> { ["AVA_Laenge"] = 2 })); position.Close();
            Check(MappingTreeModel.Build(t).Single().Children.Single().Children.Single().Children.Count == 2, "wrong BGK/type/group/position tree");
            var bgkTree = CatalogTreeModel.BuildBgk(t, "110");
            Check(bgkTree.Count == 1 && bgkTree[0].Children.Single().Label.Contains("Typ 110"), "BGK source tree does not retain BGK → type hierarchy or filtering");
            var hierarchyTemplate = new AvaTemplate();
            hierarchyTemplate.BgkCatalog.Entries.Add(new("01", "Baustelleneinrichtung", "", []));
            hierarchyTemplate.BgkCatalog.Entries.Add(new("01-10", "Einrichten", "", [new("100", "Grundposition")]));
            var hierarchy = CatalogTreeModel.BuildBgk(hierarchyTemplate);
            Check(hierarchy.Single().Label == "01 Baustelleneinrichtung"
                && hierarchy.Single().Children.Single().Label == "01-10 Einrichten",
                "BGK view omits the first source level or does not nest descendants under it");
            var mappingHierarchy = MappingTreeModel.Build(hierarchyTemplate);
            Check(mappingHierarchy.Single().Label == "01 Baustelleneinrichtung"
                && mappingHierarchy.Single().Children.Any(x => x.Label == "01-10 Einrichten"),
                "Mapping view omits the first BGK source level");
            var lvTree = CatalogTreeModel.BuildLv(t);
            Check(lvTree.Count == 1 && lvTree[0].Children.Any(x => x.Label == "01 Baustelleneinrichtung"), "LV source tree does not show the source title short text");
            var lvTitle = lvTree[0].Children.Single(x => x.Label == "01 Baustelleneinrichtung");
            Check(lvTitle.Children.Any(x => x.Label.StartsWith("01 ", StringComparison.Ordinal)), "LV leaves do not show the OZ number without a redundant prefix");
            var nestedTitle = lvTitle.Children.Single(x => x.Label == "10 Unter titel");
            Check(nestedTitle.Children.Single().Label.StartsWith("01.10.010 ", StringComparison.Ordinal), "Nested LV position does not show its OZ number without a redundant prefix");
            Check(!nestedTitle.Children.Single().Label.Contains("nested", StringComparison.Ordinal), "LV internal key/GUID leaked into the visible row");
            var picker = new LvPositionPickerWindow(t);
            int confirmedCount = 0; picker.TitleSelectionPrompt = count => { confirmedCount = count; return true; };
            Check(picker.SetNodeChecked(lvTitle, true) && confirmedCount == 2 && picker.SelectedPositionIds.Count == 2,
                "Selecting a title did not confirm and select all descendant LV positions");
            var rejectedPicker = new LvPositionPickerWindow(t) { TitleSelectionPrompt = _ => false };
            Check(!rejectedPicker.SetNodeChecked(lvTitle, true) && rejectedPicker.SelectedPositionIds.Count == 0,
                "Declining title confirmation still selected its positions");
            var interactivePicker = new LvPositionPickerWindow(t) { TitleSelectionPrompt = _ => true };
            var interactiveTree = Field<TreeView>(interactivePicker, "tree");
            var interactiveRoot = (TreeViewItem)interactiveTree.Items[0]; interactiveRoot.IsExpanded = false;
            var interactiveTitle = FindTreeItem(interactiveTree, "01 Baustelleneinrichtung");
            var titleCheck = ((StackPanel)interactiveTitle.Header).Children.OfType<CheckBox>().Single();
            titleCheck.IsChecked = true; titleCheck.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(interactivePicker.SelectedPositionIds.Count == 2 && !interactiveRoot.IsExpanded,
                "Title checkbox did not select all descendants or reset the collapsed tree");
            int filteredConfirmationCount = 0;
            var filteredPicker = new LvPositionPickerWindow(t) { TitleSelectionPrompt = count => { filteredConfirmationCount = count; return true; } };
            var filteredTopTitle = CatalogTreeModel.BuildLv(t, "01.10.010")[0].Children.Single(x => x.Label == "01 Baustelleneinrichtung");
            Check(filteredPicker.SetNodeChecked(filteredTopTitle, true) && filteredConfirmationCount == 2,
                "Filtering the LV caused title selection to omit hidden descendant positions");
            Check(CatalogTreeModel.GetPositionIds(nestedTitle).SequenceEqual(new[] { "nested" }), "Nested title descendant selection is incorrect");

            var temp = Path.Combine(Path.GetTempPath(), "ava-group-ui-" + Guid.NewGuid() + ".json");
            try
            {
                TemplateJson.Save(temp, t);
                var main = new AvaTemplateWindow(new AvaWorkspace(temp + ".workspace.json")) { PendingPrompt = () => MessageBoxResult.No,
                    ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
                Field<TemplateEditor>(main, "editor").Open(temp);
                main.Show();
                Layout(main);
                var bgkEditPrompt = typeof(AvaTemplateWindow).GetProperty("BgkEditPrompt", BindingFlags.NonPublic | BindingFlags.Instance);
                Check(bgkEditPrompt != null, "BGK tree does not expose the direct edit interaction for its double-click handler");
                if (bgkEditPrompt != null)
                {
                    int editOpens = 0;
                    bgkEditPrompt.SetValue(main, (Func<BgkEntry, BgkEntry?>)(entry => { editOpens++; return entry; }));
                    var bgkTreeForDoubleClick = Field<TreeView>(main, "bgkCatalogTree");
                    var bgkItem = (TreeViewItem)bgkTreeForDoubleClick.Items[0]; bgkItem.IsSelected = true;
                    bgkTreeForDoubleClick.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent });
                    Check(editOpens == 1, "double-clicking a BGK catalog entry did not open its editor");
                }
                var editorTabs = (TabControl)main.FindName("EditorTabs");
                var headers = editorTabs.Items.Cast<TabItem>().Select(item => item.Header?.ToString()).ToArray();
                Check(headers.Any(h => h!.Contains("BGK-Katalog", StringComparison.Ordinal))
                    && headers.Any(h => h!.Contains("LV-Katalog", StringComparison.Ordinal))
                    && headers.Any(h => h!.Contains("Parameter-Katalog", StringComparison.Ordinal))
                    && !headers.Any(h => h!.Contains("Quellkataloge", StringComparison.Ordinal)),
                    "BGK, LV and parameter catalogs must have separate top-level tabs");
                var tree = (TreeView)main.FindName("MappingsTree"); var root = (TreeViewItem)tree.Items[0]; var type = (TreeViewItem)root.Items[0]; var row = (TreeViewItem)type.Items[0];
                var mappingTab = editorTabs.Items.Cast<TabItem>().Single(item => item.Header!.ToString()!.Contains("Zuordnungen", StringComparison.Ordinal));
                var mappingPanel = (DockPanel)mappingTab.Content;
                Check(main.FindName("MappingExpandAll") is Button { Content: "Alle aufklappen", Parent: WrapPanel mappingNav }
                    && main.FindName("MappingCollapseAll") is Button { Content: "Alle zuklappen" } collapse
                    && ReferenceEquals(collapse.Parent, mappingNav) && mappingNav.Parent is DockPanel searchRow
                    && ReferenceEquals(searchRow.Parent, mappingPanel) && ReferenceEquals(((TextBox)main.FindName("MappingSearch")).Parent, searchRow),
                    "mapping expansion controls and search must share one row separate from the editing actions");
                Check(main.FindName("MoveMappingUp") is Button && main.FindName("MoveMappingDown") is Button,
                    "mapping tab lacks named up/down controls");
                editorTabs.SelectedItem = mappingTab;
                ClickInTab(mappingTab, "Alle aufklappen"); Layout(main);
                var targetedBgkEdit = typeof(AvaTemplateWindow).GetProperty("BgkEditTargetPrompt", BindingFlags.NonPublic | BindingFlags.Instance);
                Check(targetedBgkEdit != null, "mapping catalog double-click does not expose its selected BGK/type edit target");
                if (targetedBgkEdit != null)
                {
                    void DoubleClickMappingHeader(string key)
                    {
                        Pump(main);
                        var target = FindMappingTreeItem(tree, key);
                        target.BringIntoView(); Pump(main);
                        var header = (FrameworkElement)target.Header;
                        Check(header.IsVisible && header.IsLoaded, "Mapping header must be realized before the double-click: " + key);
                        var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent };
                        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(click, 2);
                        header.RaiseEvent(click);
                    }
                    string? editedTarget = "noch nicht bearbeitet";
                    targetedBgkEdit.SetValue(main, (Func<BgkEntry, string?, BgkEntry?>)((entry, target) =>
                    {
                        editedTarget = target;
                        return target == null
                            ? entry with { Description = "Flansche aktualisiert" }
                            : entry with { Types = entry.Types.Select(item => item.Number == target
                                ? item with { Description = "Losflansch aktualisiert" } : item).ToList() };
                    }));
                    DoubleClickMappingHeader("bgk:44-40");
                    Check(editedTarget == null, "double-clicking a BGK node was not targeted at the BGK entry");
                    DoubleClickMappingHeader("bgk:44-40/typ:110");
                    Check(editedTarget == "110" && Field<TemplateEditor>(main, "editor").Document.BgkCatalog.Entries.Single().Types.Single().Description == "Losflansch aktualisiert",
                        "double-clicking a mapping type did not edit that exact type through the catalog update path");
                }
                root = (TreeViewItem)tree.Items[0]; type = (TreeViewItem)root.Items[0]; row = (TreeViewItem)type.Items[0];
                row.IsExpanded = false; type.IsSelected = true;
                var stableTypeContainer = type; var stableRuleContainer = row;
                main.RefreshMappings(); Layout(main);
                root = (TreeViewItem)tree.Items[0]; type = (TreeViewItem)root.Items[0]; row = (TreeViewItem)type.Items[0];
                Check(!row.IsExpanded && row.Items.Count == 2, "collapsed state/children lost on refresh");
                Check(ReferenceEquals(type, stableTypeContainer) && ReferenceEquals(row, stableRuleContainer),
                    "Mapping refresh replaced stable type/rule containers instead of reconciling the hierarchy.");
                Check((tree.SelectedItem as TreeViewItem)?.Tag is MappingTreeNode node && node.Key == ((MappingTreeNode)type.Tag).Key, "selection lost on refresh");
                var mappedRule = Field<TemplateEditor>(main, "editor").Document.Mappings.Single();
                var updatedBgk = BgkCatalogEditor.Update(Field<TemplateEditor>(main, "editor").Document.BgkCatalog,
                    "44-40", new("44-40", "Flansche aktualisiert", "", [new("110", "Losflansch aktualisiert")]),
                    Field<TemplateEditor>(main, "editor").Document.Mappings);
                Field<TemplateEditor>(main, "editor").ReplaceBgk(updatedBgk);
                main.GetType().GetMethod("Refresh", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(main, null); Layout(main);
                root = (TreeViewItem)tree.Items[0]; type = (TreeViewItem)root.Items[0]; row = (TreeViewItem)type.Items[0];
                Check(((MappingTreeNode)root.Tag).Label == "44-40 Flansche aktualisiert"
                    && ((MappingTreeNode)type.Tag).Label == "Typ 110 — Losflansch aktualisiert"
                    && ((MappingTreeNode)row.Tag).Rule is { } refreshedRule
                    && refreshedRule.Id == mappedRule.Id && refreshedRule.BgkKey == mappedRule.BgkKey
                    && refreshedRule.TypeNumber == mappedRule.TypeNumber
                    && refreshedRule.Positions.Select(p => p.Id).SequenceEqual(mappedRule.Positions.Select(p => p.Id)),
                    "editing BGK descriptions did not refresh mapped labels while preserving the existing mapping and its positions");
                var catalogTree = (TreeView)main.FindName("CatalogTree");
                editorTabs.SelectedIndex = Array.FindIndex(headers, h => h!.Contains("BGK-Katalog", StringComparison.Ordinal)); Layout(main);
                var invalidBgkButton = (Button)main.FindName("ReviewInvalidBgk");
                var quantityExclusionButton = (Button)main.FindName("QuantityExclusion");
                var excludedElementsButton = (Button)main.FindName("ReviewExcludedElements");
                string[] Actions(Button button) => button.ContextMenu!.Items.OfType<MenuItem>().Select(item => item.Header?.ToString() ?? "").ToArray();
                var bgkActions = ((DockPanel)editorTabs.SelectedContent).Children.OfType<WrapPanel>().SelectMany(panel => panel.Children.OfType<Button>()).Select(button => button.Content?.ToString()).ToArray();
                Check(new[] { "BGK hinzufügen…", "BGK bearbeiten…", "BGK / Typ entfernen…" }.All(label => bgkActions.Contains(label))
                    && invalidBgkButton.Content?.ToString() == "Elemente ohne gültige BGK ▾"
                    && Actions(invalidBgkButton).SequenceEqual(["Elemente ohne gültige BGK isolieren", "Elemente ohne gültige BGK auswählen"])
                    && quantityExclusionButton.Content?.ToString() == "Mengenausschluss ▾"
                    && Actions(quantityExclusionButton).SequenceEqual(["Für Mengenermittlung ausschließen…", "Mengenausschluss aufheben…"])
                    && excludedElementsButton.Content?.ToString() == "Ausgeschlossene Elemente ▾"
                    && Actions(excludedElementsButton).SequenceEqual(["Ausgeschlossene Elemente isolieren", "Ausgeschlossene Elemente auswählen"])
                    && main.FindName("BgkModelAssignments") is DockPanel && main.FindName("BgkModelElements") is DockPanel
                    && !bgkActions.Contains("BGK-Manager-XML exportieren…")
                    && !bgkActions.Contains("AVA-JSON-Vorlage mit BGK-Katalog exportieren…"),
                    "BGK catalog CRUD should stay available; complete JSON export belongs in the main toolbar");
                var requests = new List<BgkRevitRequest>();
                main.PostBgkRevitAction = requests.Add;
                main.BgkRevitActionsEnabled = true;
                void InvokeAction(Button button, string caption) => button.ContextMenu!.Items.OfType<MenuItem>()
                    .Single(item => Equals(item.Header, caption)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                InvokeAction(invalidBgkButton, "Elemente ohne gültige BGK isolieren");
                InvokeAction(invalidBgkButton, "Elemente ohne gültige BGK auswählen");
                InvokeAction(quantityExclusionButton, "Für Mengenermittlung ausschließen…");
                InvokeAction(quantityExclusionButton, "Mengenausschluss aufheben…");
                InvokeAction(excludedElementsButton, "Ausgeschlossene Elemente isolieren");
                InvokeAction(excludedElementsButton, "Ausgeschlossene Elemente auswählen");
                Check(requests[0] is BgkRevitRequest.IsolateInvalidBgk && requests[1] is BgkRevitRequest.SelectInvalidBgk
                    && requests[2] is BgkRevitRequest.SetQuantityExclusion { Exclude: true }
                    && requests[3] is BgkRevitRequest.SetQuantityExclusion { Exclude: false }
                    && requests[4] is BgkRevitRequest.SelectQuantityExcluded { Isolate: true }
                    && requests[5] is BgkRevitRequest.SelectQuantityExcluded { Isolate: false },
                    "Each BGK dropdown item must post only its matching model action and preserve the isolate/select or mark/restore intent");
                Check(((TreeViewItem)catalogTree.Items[0]).Items.Count == 1, "BGK catalog is not displayed as a hierarchy");
                var bgkRoot = (TreeViewItem)catalogTree.Items[0]; var bgkType = (TreeViewItem)bgkRoot.Items[0];
                Check(!bgkRoot.IsExpanded && !bgkType.IsExpanded, "BGK catalog must initially collapse every first-level branch");
                bgkType.IsExpanded = false; ((Button)main.FindName("BgkCatalogExpandAll")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(bgkType.IsExpanded, "BGK expand-all did not expand types");
                ((Button)main.FindName("BgkCatalogCollapseAll")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!bgkRoot.IsExpanded && !bgkType.IsExpanded, "BGK collapse-all did not restore the first-level view");
                editorTabs.SelectedIndex = Array.FindIndex(headers, h => h!.Contains("LV-Katalog", StringComparison.Ordinal)); Layout(main);
                                var mainLvTree = (TreeView)main.FindName("LvCatalogTree");
                                                var lvRoot = (TreeViewItem)mainLvTree.Items[0];
                Check(lvRoot.Header is TextBlock rootLabel && rootLabel.Text.StartsWith("LV ", StringComparison.Ordinal), "LV source tree root missing");
                Check(lvRoot.Items.Count >= 1, "LV category hierarchy not rendered");
                var category = lvRoot.Items.Cast<TreeViewItem>().Single(x => ((TextBlock)x.Header).Text == "01 Baustelleneinrichtung");
                Check(category.Header is TextBlock categoryLabel && categoryLabel.Text == "01 Baustelleneinrichtung", "LV title source short text not rendered");
                category.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });
                Check(ReferenceEquals(mainLvTree.SelectedItem, category), "Clicking a catalog row did not select it before expansion");
                category.IsExpanded = false;
                var catalogSearch = Field<TextBox>(main, "lvCatalogSearch");
                catalogSearch.Text = "02 Leistung";
                catalogSearch.Text = "";
                category = ((TreeViewItem)mainLvTree.Items[0]).Items.Cast<TreeViewItem>()
                    .Single(x => ((TextBlock)x.Header).Text == "01 Baustelleneinrichtung");
                Check(!category.IsExpanded, "Catalog title expansion state was lost after filtering and refreshing the tree");
                category.IsExpanded = false;
                ((Button)main.FindName("LvCatalogExpandAll")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(category.IsExpanded, "Catalog expand-all did not expand LV titles");
                ((Button)main.FindName("LvCatalogCollapseAll")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!category.IsExpanded, "Catalog collapse-all did not collapse LV titles");
                Check(main.FindName("BgkCatalogExpandAll") is Button && main.FindName("BgkCatalogCollapseAll") is Button
                    && main.FindName("LvCatalogExpandAll") is Button && main.FindName("LvCatalogCollapseAll") is Button,
                    "BGK and LV catalogs lack independent expand-all / collapse-all controls");
                Check(main.FindName("TemplateFilePath") is TextBlock pathLabel && pathLabel.Text.Contains(temp, StringComparison.OrdinalIgnoreCase),
                    "Current AVA template path is not shown below the toolbar");
                editorTabs.SelectedIndex = Array.FindIndex(headers, h => h!.Contains("Parameter-Katalog", StringComparison.Ordinal)); Layout(main);
                Check(main.FindName("ParameterCatalogGrid") is DataGrid, "Parameter catalog is not an independent tab with its own grid");
                if (args.Length > 1)
                {
                    row.IsExpanded = true;
                    bool renderCatalog = args[0] == "--render";
                    if (renderCatalog) ((Button)main.FindName("BgkCatalogExpandAll")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Render(main, args[1], renderCatalog ? "catalog.png" : "grouped.png", renderCatalog ? 1 : 2);
                    if (renderCatalog)
                    {
                        var pickerWindow = new LvPositionPickerWindow(t);
                        RenderContent(pickerWindow, args[1], "lv-picker.png", 1000, 760);
                        pickerWindow.Close();
                    }
                }
                main.Close();
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            TestValidationNavigation();
            TestBgkSubtreeRemoval();
            TestMappingMove();
            TestMappingTreeOpenAndDuplicate();
            if (args.Length > 0 && args[0] != "--render")
            {
                var old = TemplateJson.Load(args[0]); TemplateEditor.EnsureValid(old); var nodes = MappingTreeModel.Build(old);
                Check(nodes.Single().Children.Single().Children.Count == 13 && nodes.Single().Children.Single().Children.Sum(n => n.Children.Count) == 13, "old DN rules merged or lost");
            }
            Console.WriteLine("PASS multi-position isolation, formula preview/errors, BGK filtering, tree hierarchy, expansion/selection and old template"); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    private static void Layout(Window w) { w.Measure(new Size(1200, 850)); w.Arrange(new Rect(0, 0, 1200, 850)); w.UpdateLayout(); }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr handle);

    private static void TestModelessMappingCommit()
    {
        var (template, rule) = ConditionFixture();
        template.LvCatalog.Entries[0] = template.LvCatalog.Entries[0] with { Description = "Erste Zeile\n\n  < 5 und vollständig" };
        template.BgkCatalog.Entries.Add(new("90", "Zielgruppe", "", []));
        template.BgkCatalog.Entries.Add(new("90-01", "Ziel-Untergruppe", "", [new("110", "Typ")]));
        for (int i = 0; i < 50; i++)
            template.Mappings.Add(new() { BgkKey = rule.BgkKey, TypeNumber = rule.TypeNumber, Positions = [new() { LvItemId = "position" }] });
        var host = new Window { Width = 1000, Height = 750, ShowInTaskbar = false };
        var window = new AvaTemplateWindow { Width = 900, Height = 620, ShowInTaskbar = false, PendingPrompt = () => MessageBoxResult.No };
        var path = Path.Combine(Path.GetTempPath(), "ava-modeless-" + Guid.NewGuid() + ".json");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        bool enteredNestedLoop = false;
        timer.Tick += (_, _) =>
        {
            enteredNestedLoop = true;
            timer.Stop();
            foreach (Window child in window.OwnedWindows.Cast<Window>().ToArray()) child.Close();
        };
        try
        {
            TemplateJson.Save(path, template);
            Check(window.OpenPath(path, import: true), "Could not open mapping lifecycle fixture");
            var editor = Field<TemplateEditor>(window, "editor");
            host.Show();
            var hostHandle = new System.Windows.Interop.WindowInteropHelper(host).Handle;
            new System.Windows.Interop.WindowInteropHelper(window).Owner = hostHandle;
            window.Show();
            var tabs = (TabControl)window.FindName("EditorTabs");
            var tab = Tabs(window)[4]; tabs.SelectedItem = tab;
            var tree = Field<TreeView>(window, "mappings");
            FindMappingTreeItem(tree, "bgk:44").IsExpanded = true;
            FindMappingTreeItem(tree, "bgk:44/typ:110").IsExpanded = true;
            var destination = FindMappingTreeItem(tree, "bgk:90-01/typ:110");
            FindMappingTreeItem(tree, "bgk:90").IsExpanded = true;
            FindMappingTreeItem(tree, "bgk:90-01").IsExpanded = true;
            destination.IsSelected = true;
            Pump(window);

            timer.Start();
            ClickInTab(tab, "Zuordnung hinzufügen…");
            timer.Stop();
            Check(!enteredNestedLoop, "Add must return before its owned mapping editor closes");
            var child = window.OwnedWindows.OfType<MappingEditorWindow>().Single();
            Check(child.IsVisible && ReferenceEquals(child.Owner, window) && IsWindowEnabled(hostHandle), "Mapping editor disabled Revit's native owner or lost WPF ownership");
            ClickInTab(tab, "Zuordnung hinzufügen…");
            Check(window.OwnedWindows.Count == 1, "A second mapping editor overlapped the first");

            // Change the selected root row and collapse the target while the child is open.
            FindMappingTreeItem(tree, "bgk:44").IsSelected = true;
            FindMappingTreeItem(tree, "bgk:90").IsExpanded = false;
            Field<TextBox>(window, "bgkCatalogSearch").Text = "no matching BGK catalog entry";
            tabs.SelectedIndex = 0;
            var targetTab = Tabs(child)[1]; targetTab.IsSelected = true;
            ClickInTab(targetTab, "Leistungsposition hinzufügen…");
            var position = child.OwnedWindows.OfType<PositionEditorWindow>().Single();
            Check(position.IsVisible && IsWindowEnabled(hostHandle), "Nested position editor disabled host interaction");
            position.SelectLvEntry("position");
            Pump(position);
            CheckDetail(position);
            ClickFooter(position, "Position übernehmen");
            Pump(child);
            CheckDetail(child);
            ClickFooter(child, "Zuordnung übernehmen");
            Pump(window);
            var addedRule = editor.Document.Mappings.Single(m => m.BgkKey == "90-01");
            var selected = (TreeViewItem)tree.SelectedItem;
            var scroll = VisualChildren<ScrollViewer>(tree).First();
            var viewport = VisualChildren<ScrollContentPresenter>(scroll).First();
            var header = (TextBlock)selected.Header;
            var top = header.TranslatePoint(new Point(), viewport).Y;
            Check(tabs.SelectedItem == tab && ((MappingTreeNode)selected.Tag).Rule?.Id == addedRule.Id
                && FindMappingTreeItem(tree, "bgk:90").IsExpanded && FindMappingTreeItem(tree, "bgk:90-01").IsExpanded
                && FindMappingTreeItem(tree, "bgk:90-01/typ:110").IsExpanded, "Commit did not select the exact new rule and expand its parents on tab 5");
            Check(scroll.VerticalOffset > 0 && top >= 0 && top + header.ActualHeight <= viewport.ActualHeight + 1,
                $"Committed mapping is offscreen (offset {scroll.VerticalOffset}, top {top}, viewport {viewport.ActualHeight})");
            Check(ReferenceEquals(FocusManager.GetFocusedElement(window), selected), "New mapping did not receive logical focus");
        }
        finally { timer.Stop(); window.Close(); host.Close(); File.Delete(path); }
        Console.WriteLine("PASS owning an AVA mapping and nested position leaves the native host enabled; accepted mapping is focused and scrolled into tab 5");

        static void CheckDetail(Window editorWindow)
        {
            var detail = VisualChildren<RichTextBox>(editorWindow).SingleOrDefault();
            Check(detail is { IsReadOnly: true }, "LV position detail must have a formatted, read-only heading and long text");
            var range = new System.Windows.Documents.TextRange(detail!.Document.ContentStart, detail.Document.ContentEnd);
            var runs = detail.Document.Blocks.OfType<System.Windows.Documents.Paragraph>()
                .SelectMany(p => p.Inlines.OfType<System.Windows.Documents.Run>()).ToArray();
            Check(runs[0].Text == "01 Position (0,00 €/St; EP fehlt)" && runs[0].FontWeight == FontWeights.Bold
                && runs.Skip(1).All(run => run.FontWeight == FontWeights.Normal)
                && range.Text.ReplaceLineEndings("\n").TrimEnd('\n') == "01 Position (0,00 €/St; EP fehlt)\n\nErste Zeile\n\n  < 5 und vollständig",
                "LV-EP heading must be bold without applying formatting to the exact long text");
        }
    }

    private static void TestModelessBgkCompletionLifetime()
    {
        var (template, _) = ConditionFixture();
        var path = Path.Combine(Path.GetTempPath(), "ava-modeless-bgk-" + Guid.NewGuid() + ".json");
        var window = new AvaTemplateWindow { ShowInTaskbar = false, PendingPrompt = () => MessageBoxResult.No };
        TemplateJson.Save(path, template);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        bool enteredNestedLoop = false;
        timer.Tick += (_, _) =>
        {
            enteredNestedLoop = true;
            timer.Stop();
            foreach (Window child in window.OwnedWindows.Cast<Window>().ToArray()) child.Close();
        };
        try
        {
            Check(window.OpenPath(path, import: true), "Could not open BGK lifecycle fixture");
            window.Show();
            var tab = Tabs(window)[1]; tab.IsSelected = true;
            var editor = Field<TemplateEditor>(window, "editor");
            var original = TemplateJson.Serialize(editor.Document);
            var draft = OpenDraft();
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(draft), Environment.TickCount, Key.Escape)
                { RoutedEvent = Keyboard.KeyDownEvent };
            draft.RaiseEvent(escape); Pump(window);
            Check(!draft.IsVisible && TemplateJson.Serialize(editor.Document) == original, "Cancelling BGK modified the template");

            draft = OpenDraft();
            Field<TextBox>(draft, "typeNumber").Text = "110:120";
            Field<TextBox>(draft, "typeDescription").Text = "Ursprünglicher Typ";
            window.PendingPrompt = () => MessageBoxResult.Cancel;
            window.Close();
            Check(window.IsVisible && draft.IsVisible, "Cancelling the root close must keep its draft editor open");
            window.PendingPrompt = () => MessageBoxResult.No;
            Accept(draft, "45"); Pump(window);
            Check(editor.Document.BgkCatalog.Entries.Single(entry => entry.Key == "45").Description == "Neuer Eintrag", "Owned BGK editor did not commit its typed result");

            var bgkTree = (TreeView)window.FindName("CatalogTree");
            var exactBgk = bgkTree.Items.Cast<TreeViewItem>().Single(row => row.Tag is CatalogTreeNode { SourceId: "45" });
            exactBgk.IsExpanded = true;
            ((TreeViewItem)exactBgk.Items[0]).IsSelected = true;
            ClickInTab(tab, "BGK bearbeiten…");
            var edit = window.OwnedWindows.OfType<BgkEntryEditorWindow>().SingleOrDefault();
            Check(edit != null && Field<TextBox>(edit, "typeNumber").Text == "110:120", "Catalog type edit lost the exact BGK/type pair at a delimiter");
            Field<TextBox>(edit!, "typeDescription").Text = "Exakter Typ aktualisiert";
            ClickFooter(edit!, "Übernehmen"); Pump(window);
            Check(editor.Document.BgkCatalog.Entries.Single(entry => entry.Key == "45").Types.Single().Description == "Exakter Typ aktualisiert",
                "Modeless BGK type edit did not commit the correct type back to the catalog");

            draft = OpenDraft();
            Accept(draft, "46");
            Check(window.OpenPath(path, import: true), "Could not replace the current template");
            Pump(window);
            editor = Field<TemplateEditor>(window, "editor");
            Check(TemplateJson.Serialize(editor.Document) == original && window.OwnedWindows.Count == 0, "A queued result reached a replaced template");

            draft = OpenDraft();
            Accept(draft, "47");
            window.CloseForShutdown(); Pump(window);
            Check(!window.IsVisible && TemplateJson.Serialize(editor.Document) == original, "A queued result reached a closing template");

            BgkEntryEditorWindow OpenDraft()
            {
                timer.Start(); ClickInTab(tab, "BGK hinzufügen…"); timer.Stop();
                Check(!enteredNestedLoop, "BGK Add waited in a nested dispatcher loop");
                return window.OwnedWindows.OfType<BgkEntryEditorWindow>().Single();
            }
            static void Accept(BgkEntryEditorWindow draft, string key)
            {
                Field<TextBox>(draft, "key").Text = key;
                Field<TextBox>(draft, "description").Text = "Neuer Eintrag";
                ClickFooter(draft, "Übernehmen");
                Check(!draft.IsVisible && draft.Result?.Key == key, "BGK accept did not close with a typed result");
            }
        }
        finally { timer.Stop(); window.Close(); File.Delete(path); }
        Console.WriteLine("PASS modeless BGK cancel and commit; queued results discarded on template replacement or shutdown");
    }

    private static void ClickFooter(Window window, string name) => ((DockPanel)window.Content).Children.OfType<WrapPanel>()
        .SelectMany(panel => panel.Children.OfType<Button>()).Single(button => Equals(button.Content, name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Pump(Window window)
    {
        window.UpdateLayout();
        var frame = new DispatcherFrame();
        window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
        window.UpdateLayout();
    }

    private static IEnumerable<T> VisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in VisualChildren<T>(child)) yield return nested;
        }
    }
    private static void TestSavedConditionUnit(AvaTemplate template)
    {
        foreach (var (spec, savedUnit) in new[] { ("LENGTH", "mm"), ("AREA", "m²"), ("ANGLE", "deg"), ("NUMBER", "1") })
        {
            var condition = new RuleCondition
            {
                Source = new() { Kind = ParameterKind.ByName, Name = "Messwert", Spec = spec, Scope = ParameterScope.Instance },
                Operator = ConditionOperator.Greater, Operand = OperandKind.Numeric, Unit = savedUnit, Number = 12.5m
            };
            var dialog = new ConditionEditorWindow(template, condition, ConditionJoin.Or, false);
            try
            {
                Layout(dialog);
                Check(Field<ComboBox>(dialog, "unit").SelectedItem is string unit && unit == savedUnit,
                    $"Reopening a {spec} condition did not select its saved unit {savedUnit}");
                var source = ((StackPanel)((ScrollViewer)((DockPanel)dialog.Content).Children.OfType<ScrollViewer>().Single()).Content)
                    .Children.OfType<ParameterSourceEditor>().Single();
                Field<TextBox>(source, "name").Text = "";
                Field<TextBox>(source, "name").Text = "Geänderter Messwert";
                Check(Equals(Field<ComboBox>(dialog, "unit").SelectedItem, savedUnit),
                    "Changing the name without changing the physical spec discarded the saved unit");
                dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(new Action(() =>
                    ((DockPanel)dialog.Content).Children.OfType<WrapPanel>().Single().Children.OfType<Button>()
                        .Single(button => Equals(button.Content, "Übernehmen")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
                dialog.Show(); Pump(dialog);
                Check(!dialog.IsVisible && dialog.Result is { Number: 12.5m, JoinWithPrevious: ConditionJoin.Or, Source.Name: "Geänderter Messwert" }
                    && dialog.Result.Unit == savedUnit, "Accepting the edit lost the numeric value, unit, or OR connector");
            }
            finally { dialog.Close(); }
        }
        Console.WriteLine("PASS reopening and accepting numeric conditions preserves the exact saved unit and OR connector");
    }
    private static void TestConditionLabelsMatchMappingTree()
    {
        var (template, rule) = ConditionFixture();
        rule.Conditions.RemoveAt(2);
        rule.Conditions[1].Number = rule.Conditions[0].Number;
        rule.Conditions[1].JoinWithPrevious = ConditionJoin.And;
        rule.Conditions[1].Source.Scope = ParameterScope.Type;
        var treeLabel = MappingTreeModel.Build(template).Single().Children.Single().Children.Single().Label;
        string instance = "UND: DN (Instanz) Equal 100 mm", type = "UND: DN (Typ) Equal 100 mm";
        Check(treeLabel.Contains(instance) && treeLabel.Contains(type), "The mapping tree must distinguish identical condition names by scope.");
        var window = new MappingEditorWindow(template, rule) { ShowInTaskbar = false };
        try
        {
            var tab = Tabs(window)[1];
            var list = ((DockPanel)tab.Content).Children.OfType<ListBox>().Single();
            window.Show();
            tab.IsSelected = true;
            Expect(instance, type);
            list.SelectedIndex = 1;
            ClickInTab(tab, "Duplizieren");
            Expect(instance, type, type);
            ClickInTab(tab, "Nach oben");
            ClickInTab(tab, "Nach oben");
            Expect(type, instance, type);
            ClickInTab(tab, "Entfernen");
            Expect(instance, type);

            void Expect(params string[] labels)
            {
                Pump(window); Layout(window);
                var rendered = Enumerable.Range(0, list.Items.Count)
                    .Select(index => VisualChildren<TextBlock>((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index)).Single().Text);
                Check(rendered.SequenceEqual(labels), "The condition list must render the mapping tree's scoped labels initially and after refreshing the draft.");
            }
        }
        finally { window.Close(); }
        Console.WriteLine("PASS mapping condition list preserves scoped labels across draft changes");
    }

    private static void TestConditionOrderingAndDuplication()
    {
        var (template, rule) = ConditionFixture();
        var window = new MappingEditorWindow(template, rule);
        try
        {
            var tab = Tabs(window)[1];
            var list = ((DockPanel)tab.Content).Children.OfType<ListBox>().Single();
            list.SelectedIndex = 0;
            ClickInTab(tab, "Nach oben");
            Check(Order() == "100,200,300" && list.SelectedIndex == 0, "Moving the first condition up should be a no-op");
            list.SelectedIndex = 1;
            ClickInTab(tab, "Nach oben");
            Check(Order() == "200,100,300" && list.SelectedIndex == 0
                && Conditions()[0].JoinWithPrevious == ConditionJoin.And && Conditions()[1].JoinWithPrevious == ConditionJoin.Or,
                "Moving a condition to first must keep the selection and preserve the OR boundary without a first join");
            ClickInTab(tab, "Nach unten");
            Check(Order() == "100,200,300" && list.SelectedIndex == 1 && Conditions()[1].JoinWithPrevious == ConditionJoin.Or,
                "Moving down did not restore the original OR group and selection");
            ClickInTab(tab, "Duplizieren");
            var saved = window.BuildRule();
            var duplicate = (RuleCondition)list.SelectedItem;
            var original = (RuleCondition)list.Items[1];
            Check(Order() == "100,200,200,300" && list.SelectedIndex == 2, "Duplicate is not inserted after and selected independently of the original");
            Check(!ReferenceEquals(duplicate.Source, original.Source) && duplicate is { Number: 200, Unit: "mm", JoinWithPrevious: ConditionJoin.Or },
                "The duplicate did not independently preserve its parameter, operand, unit and join");
            duplicate.Source.Name = "Nur Kopie";
            Check(original.Source.Name == "DN" && rule.Conditions.Count == 3, "Editing the duplicated source mutated the original or committed the draft");
            template.Mappings = [saved];
            var json = TemplateJson.Serialize(template);
            var wire = JsonNode.Parse(json)!["Mappings"]![0]!["Conditions"]!.AsArray();
            var copyId = wire[2]!["Id"]?.GetValue<Guid>();
            Check(copyId.HasValue && copyId.Value != Guid.Empty && copyId != wire[1]!["Id"]?.GetValue<Guid>()
                && TemplateJson.Serialize(TemplateJson.Deserialize(json)) == json, "The duplicate did not receive an independent, persistent ID");
            TemplateEditor.EnsureValid(TemplateJson.Deserialize(json));

            string Order() => string.Join(',', Conditions().Select(c => c.Number));
            List<RuleCondition> Conditions() => window.BuildRule().Conditions;
        }
        finally { window.Close(); }
        Console.WriteLine("PASS condition reordering, OR boundaries, independent duplicate identity and selected row");
    }
    private static (AvaTemplate Template, MappingRule Rule) ConditionFixture()
    {
        var template = new AvaTemplate();
        template.BgkCatalog.Entries.Add(new("44", "BGK", "", [new("110", "Typ")]));
        template.LvCatalog.Entries.Add(new("position", "b", ["01"], "01", "Position", "", "St"));
        var rule = new MappingRule { BgkKey = "44", TypeNumber = "110", Positions = [new() { LvItemId = "position" }],
            Conditions = [Condition(100, ConditionJoin.And), Condition(200, ConditionJoin.Or), Condition(300, ConditionJoin.And)] };
        template.Mappings.Add(rule);
        return (template, rule);
        static RuleCondition Condition(decimal number, ConditionJoin join) => new()
        {
            Source = new() { Kind = ParameterKind.ByName, Name = "DN", Spec = "LENGTH", Scope = ParameterScope.Instance },
            Operator = ConditionOperator.Equal, Operand = OperandKind.Numeric, Number = number, Unit = "mm", JoinWithPrevious = join
        };
    }
    private static TabItem[] Tabs(Window window) => ((DockPanel)window.Content).Children.OfType<TabControl>()
        .Single().Items.OfType<TabItem>().ToArray();
    private static void TestRowDoubleClick()
    {
        var (template, rule) = ConditionFixture();
        rule.Positions[0].Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 7, Unit = "St" };
        var group = new MappingEditorWindow(template, rule) { ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        var tabs = (TabControl)((DockPanel)group.Content).Children.OfType<TabControl>().Single();
        var conditionTab = (TabItem)tabs.Items[1]; var positionTab = (TabItem)tabs.Items[2];
        var list = ((DockPanel)conditionTab.Content).Children.OfType<ListBox>().Single();
        var grid = ((DockPanel)positionTab.Content).Children.OfType<DataGrid>().Single();
        var seen = new List<string>();
        void ObserveAndClose()
        {
            if (group.OwnedWindows.OfType<ConditionEditorWindow>().FirstOrDefault() is { } condition)
            {
                var panel = (StackPanel)((DockPanel)condition.Content).Children.OfType<ScrollViewer>().Single().Content;
                seen.Add($"condition:{panel.Children.OfType<TextBox>().Single().Text}:{Field<ComboBox>(condition, "unit").SelectedItem}");
                condition.Close();
            }
            if (group.OwnedWindows.OfType<PositionEditorWindow>().FirstOrDefault() is { } position)
            {
                var opened = position.BuildPosition();
                seen.Add($"position:{opened.Id}:{opened.Quantity?.ConstantValue}");
                position.Close();
            }
            Pump(group);
        }
        try
        {
            group.Show();
            tabs.SelectedIndex = 1; list.SelectedIndex = 1; Layout(group);
            var conditionRow = list.ItemContainerGenerator.ContainerFromIndex(1) as ListBoxItem;
            Check(conditionRow != null, "Condition row was not realized");
            ClickInTab(conditionTab, "Bearbeiten");
            ObserveAndClose();
            DoubleClick(list, list); DoubleClick(list, conditionRow!, MouseButton.Right);
            ObserveAndClose();
            Check(seen.SequenceEqual(["condition:200:mm"]), "A blank or right double-click opened the selected condition editor");
            DoubleClick(list, conditionRow!);
            ObserveAndClose();
            Check(seen.SequenceEqual(["condition:200:mm", "condition:200:mm"]), "Condition row double-click did not reuse the selected Edit action");

            tabs.SelectedIndex = 2; grid.SelectedIndex = 0; Layout(group);
            var positionRow = grid.ItemContainerGenerator.ContainerFromIndex(0) as DataGridRow;
            Check(positionRow != null, "Position row was not realized");
            seen.Clear();
            string expected = $"position:{rule.Positions[0].Id}:7";
            ClickInTab(positionTab, "Position / Menge bearbeiten…");
            ObserveAndClose();
            DoubleClick(grid, grid); DoubleClick(grid, positionRow!, MouseButton.Right);
            ObserveAndClose();
            Check(seen.SequenceEqual([expected]), "A blank or right double-click opened the selected position editor");
            DoubleClick(grid, positionRow!);
            ObserveAndClose();
            Check(seen.SequenceEqual([expected, expected]), "Position row double-click did not reuse the selected Edit action");
        }
        finally { group.Close(); }
        Console.WriteLine("PASS double-click edits exact condition/LV rows; blank space and right button do not edit");
        static void DoubleClick(Control list, DependencyObject origin, MouseButton mouseButton = MouseButton.Left) =>
            list.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, mouseButton)
                { RoutedEvent = Control.MouseDoubleClickEvent, Source = origin });
    }
    private static void ClickInTab(TabItem tab, string label) => ((DockPanel)tab.Content).Children.OfType<WrapPanel>()
        .SelectMany(panel => panel.Children.OfType<Button>()).FirstOrDefault(button => Equals(button.Content, label))
        ?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void TestValidationNavigation()
    {
        var template = new AvaTemplate { ReviewScope = "Flansche" };
        template.BgkCatalog.Entries.Add(new("44-40", "Flansche", "", [new("110", "Losflansch")]));
        template.LvCatalog.Entries.Add(new("unquantified", "b", ["01"], "01", "Flansch", "", "St"));
        var rule = new MappingRule { BgkKey = "44-40", TypeNumber = "110", Positions = [new MappingPosition { LvItemId = "unquantified" }] };
        RuleCondition Switch(bool value) => new() { Source = new() { Kind = ParameterKind.ByName, Name = "AVA_EinhaeuptigeSchalung", Spec = "YESNO", Scope = ParameterScope.Instance },
            Operand = OperandKind.Boolean, Operator = ConditionOperator.Equal, Boolean = value };
        var unrelated = TemplateJson.Copy(rule);
        unrelated.Id = Guid.NewGuid(); unrelated.Positions[0].Id = Guid.NewGuid();
        unrelated.Conditions.Add(Switch(false));
        unrelated.Positions[0].Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 1, Unit = "St" };
        template.Mappings.Add(unrelated);
        rule.Conditions.Add(Switch(true));
        template.Mappings.Add(rule);
        var second = new MappingRule { BgkKey = "44-40", TypeNumber = "110", Conditions = [Switch(true)], Positions =
            [new MappingPosition { LvItemId = "unquantified", Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 1, Unit = "St" } }] };
        template.Mappings.Add(second);
        TemplateEditor.EnsureValid(template);
        var path = Path.Combine(Path.GetTempPath(), "ava-validation-ui-" + Guid.NewGuid() + ".json");
        try
        {
            TemplateJson.Save(path, template);
            var window = new AvaTemplateWindow { PendingPrompt = () => MessageBoxResult.No };
            Field<TemplateEditor>(window, "editor").Open(path);
            window.GetType().GetMethod("Refresh", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            Layout(window);
            var diagnostics = Field<DataGrid>(window, "diagnostics");
            var warning = diagnostics.ItemsSource.Cast<Diagnostic>().Single(d => d.Code == "QUANTITY_MISSING");
            MappingRule? opened = null;
            var editorHook = typeof(AvaTemplateWindow).GetProperty("DiagnosticMappingEditor", BindingFlags.NonPublic | BindingFlags.Instance)!;
            editorHook.SetValue(window, (Func<MappingRule, MappingRule?>)(selected => { opened = selected; return TemplateJson.Copy(selected); }));
            void DoubleClick(Diagnostic selected)
            {
                diagnostics.SelectedItem = selected;
                diagnostics.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = Control.MouseDoubleClickEvent });
            }
            DoubleClick(warning);
            Check(opened?.Id == rule.Id && diagnostics.ItemsSource.Cast<Diagnostic>().Any(d => d.Code == "QUANTITY_MISSING"),
                "Validation warning double-click did not open its exact mapping or retain an unresolved warning");
            editorHook.SetValue(window, (Func<MappingRule, MappingRule?>)(selected =>
            {
                var corrected = TemplateJson.Copy(selected);
                corrected.Positions[0].Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 1, Unit = "St" };
                return corrected;
            }));
            DoubleClick(diagnostics.ItemsSource.Cast<Diagnostic>().Single(d => d.Code == "QUANTITY_MISSING"));
            Check(!diagnostics.ItemsSource.Cast<Diagnostic>().Any(d => d.Code == "QUANTITY_MISSING"),
                "Validation warning remained after its mapping was corrected and accepted");
            editorHook.SetValue(window, (Func<MappingRule, MappingRule?>)(selected => { opened = selected; return TemplateJson.Copy(selected); }));
            opened = null;
            var duplicate = diagnostics.ItemsSource.Cast<Diagnostic>().Single(d => d.Code == "MULTIPLE_RULES");
            DoubleClick(duplicate);
            Check(opened?.Id == rule.Id, "Duplicate-rule warning opened an unrelated earlier rule of the same BGK/type");
            ((TabControl)window.FindName("EditorTabs")).SelectedIndex = 6;
            diagnostics.SelectedItem = diagnostics.ItemsSource.Cast<Diagnostic>().Single(d => d.Code == "MULTIPLE_RULES");
            Layout(window);
            var details = (TextBox)window.FindName("ValidationDetails");
            Check(details.IsReadOnly && details.TextWrapping == TextWrapping.Wrap && details.Text == duplicate.Message
                && details.Text.Contains("AVA_EinhaeuptigeSchalung (Instanz) = Ja"), "Selected diagnostic must expose its full readable details");
            ((Button)window.FindName("ValidationSecondRule")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(opened?.Id == second.Id, "Second rule action must open the other exact rule of the warning");
            window.Close();
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static void TestBgkSubtreeRemoval()
    {
        var template = new AvaTemplate();
        template.BgkCatalog.Entries.Add(new("44", "Rohrleitungsbau", "", []));
        template.BgkCatalog.Entries.Add(new("44-20", "Rohranschlüsse", "", [new("100", "Standard") ]));
        template.BgkCatalog.Entries.Add(new("44-30", "Sonderanschlüsse", "", [new("110", "Sonder") ]));
        template.LvCatalog.Entries.Add(new("delete-lv", "boq", ["01"], "01", "Leistung", "", "St"));
        foreach (var (key, number) in new[] { ("44-20", "100"), ("44-30", "110") })
            template.Mappings.Add(new MappingRule { BgkKey = key, TypeNumber = number,
                Conditions = key == "44-30" ? [new RuleCondition { Source = new ParameterSource
                { Kind = ParameterKind.BuiltIn, Name = "Baugruppenkennzeichen", Spec = "TEXT", Scope = ParameterScope.Type, BuiltInId = "ASSEMBLY_CODE" },
                    Operator = ConditionOperator.Equal, Operand = OperandKind.Text, Text = "x" }] : [],
                Positions = [new MappingPosition { LvItemId = "delete-lv", Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 1, Unit = "St" } }] });
        TemplateEditor.EnsureValid(template);
        var path = Path.Combine(Path.GetTempPath(), "ava-delete-ui-" + Guid.NewGuid() + ".json");
        try
        {
            TemplateJson.Save(path, template);
            var window = new AvaTemplateWindow { PendingPrompt = () => MessageBoxResult.No };
            var editor = Field<TemplateEditor>(window, "editor"); editor.Open(path);
            string originalCatalog = System.Text.Json.JsonSerializer.Serialize(editor.Document.BgkCatalog);
            window.RefreshMappings(); Layout(window);
            var tree = Field<TreeView>(window, "mappings");
            var mappingTab = Tabs(window).Single(x => x.Header.ToString()!.Contains("Zuordnungen", StringComparison.Ordinal));
            ClickInTab(mappingTab, "Alle aufklappen");
            var lastRule = template.Mappings.Single(rule => rule.BgkKey == "44-30");
            var lastPosition = lastRule.Positions.Single();
            var positionNode = FindMappingTreeItem(tree, $"position:{lastRule.Id}:{lastPosition.Id}"); positionNode.IsSelected = true;
            string positionPrompt = "";
            var removalPrompt = typeof(AvaTemplateWindow).GetProperty("RemovalPrompt", BindingFlags.NonPublic | BindingFlags.Instance)!;
            removalPrompt.SetValue(window, (Func<string, bool>)(text => { positionPrompt = text; return false; }));
            typeof(AvaTemplateWindow).GetMethod("RemoveSelectedMapping", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            Check(positionPrompt.Contains("gesamte Zuordnung", StringComparison.Ordinal) && positionPrompt.Contains("1 Bedingung", StringComparison.Ordinal)
                && Field<TemplateEditor>(window, "editor").Document.Mappings.Single(rule => rule.Id == lastRule.Id).Positions.Count == 1,
                "Deleting a rule's last position did not disclose that its conditions/rule would also be deleted or honor cancellation");
            Check(positionPrompt.Contains("Mengenangabe", StringComparison.Ordinal),
                "Deleting the last position did not identify its associated quantity data");
            var root = FindMappingTreeItem(tree, "bgk:44"); root.IsSelected = true;
            string prompt = "";
            removalPrompt.SetValue(window, (Func<string, bool>)(text => { prompt = text; return false; }));
            typeof(AvaTemplateWindow).GetMethod("RemoveSelectedMapping", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            Check(Field<TemplateEditor>(window, "editor").Document.Mappings.Count == 2
                && prompt.Contains("2 Zuordnungen", StringComparison.Ordinal) && prompt.Contains("2 Leistungspositionen", StringComparison.Ordinal),
                "BGK-subtree deletion did not ask a counted confirmation or respect cancellation");
            positionNode = FindMappingTreeItem(tree, $"position:{lastRule.Id}:{lastPosition.Id}"); positionNode.IsSelected = true;
            string confirmedPrompt = "";
            removalPrompt.SetValue(window, (Func<string, bool>)(text => { confirmedPrompt = text; return true; }));
            typeof(AvaTemplateWindow).GetMethod("RemoveSelectedMapping", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            Check(confirmedPrompt.Contains("gesamte Zuordnung", StringComparison.Ordinal)
                && confirmedPrompt.Contains("Mengenangabe", StringComparison.Ordinal)
                && confirmedPrompt.Contains("1 Bedingung", StringComparison.Ordinal)
                && Field<TemplateEditor>(window, "editor").Document.Mappings.Count == 1
                && Field<TemplateEditor>(window, "editor").Document.Mappings.Single().BgkKey == "44-20",
                "Confirming last-position deletion did not remove exactly its rule, conditions and quantity mapping");
            var unusedType = FindMappingTreeItem(tree, "bgk:44-30/typ:110"); unusedType.IsSelected = true;
            ClickInTab(mappingTab, "Ausgewählte entfernen");
            var unusedBgk = FindMappingTreeItem(tree, "bgk:44-30");
            Check(unusedBgk.Items.Count == 1 && editor.Document.Mappings.Single().BgkKey == "44-20",
                "Removing an empty type must leave it available for future mappings");
            unusedBgk.IsSelected = true;
            ClickInTab(mappingTab, "Ausgewählte entfernen");
            Check(HasNode("bgk:44-30") && HasNode("bgk:44-20")
                && System.Text.Json.JsonSerializer.Serialize(editor.Document.BgkCatalog) == originalCatalog,
                "Removing an empty BGK must leave the catalog and both branches available");
            editor.Document.HiddenMappingGroups = ["bgk:44-30", "bgk:44-30/typ:110"];
            editor.SaveAs(path, AvaTemplateDestination.Choose(path, editor.Document, [], _ => true), []);
            var reopened = new AvaTemplateWindow { PendingPrompt = () => MessageBoxResult.No };
            try
            {
                Field<TemplateEditor>(reopened, "editor").Open(path);
                reopened.RefreshMappings();
                var reopenedTree = Field<TreeView>(reopened, "mappings");
                var reopenedRoot = FindMappingTreeItem(reopenedTree, "bgk:44");
                var childKeys = reopenedRoot.Items.Cast<TreeViewItem>().Select(item => ((MappingTreeNode)item.Tag).Key).ToArray();
                Check(childKeys.Contains("bgk:44-30") && childKeys.Contains("bgk:44-20")
                    && FindMappingTreeItem(reopenedTree, "bgk:44-30/typ:110") != null,
                    "Older templates with view-only hidden groups must not make BGK/types unavailable");
            }
            finally { reopened.Close(); }
            editor.UpsertMapping(lastRule); window.RefreshMappings();
            Check(HasNode("bgk:44-30/typ:110") && HasNode("rule:" + lastRule.Id),
                "Adding a mapping to a hidden branch did not make its BGK and type visible again");
            editor.RemoveMapping(lastRule.Id); window.RefreshMappings();
            root = FindMappingTreeItem(tree, "bgk:44"); root.IsSelected = true;
            removalPrompt.SetValue(window, (Func<string, bool>)(_ => true));
            typeof(AvaTemplateWindow).GetMethod("RemoveSelectedMapping", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            Check(Field<TemplateEditor>(window, "editor").Document.Mappings.Count == 0,
                "Confirmed parent-BGK deletion did not remove every descendant mapping");
            Check(HasNode("bgk:44-30/typ:110") && HasNode("bgk:44-20/typ:100")
                && System.Text.Json.JsonSerializer.Serialize(editor.Document.BgkCatalog) == originalCatalog,
                "Deleting all rules must keep the original catalog and assignments' target nodes");
            Check(!((DockPanel)mappingTab.Content).Children.OfType<WrapPanel>()
                .SelectMany(panel => panel.Children.OfType<Button>()).Any(button => Equals(button.Content, "Ausgeblendete BGK / Typen anzeigen")),
                "The obsolete hidden-groups button is still visible");
            window.Close();
            Console.WriteLine("PASS counted mapping removal; BGK/types stay available even when hidden in older templates");

            bool HasNode(string key)
            {
                try { return FindMappingTreeItem(tree, key) != null; }
                catch (InvalidOperationException) { return false; }
            }
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
    private static void TestMappingMove()
    {
        var template = new AvaTemplate();
        template.BgkCatalog.Entries.Add(new("44-40", "Flansche", "", [new("110", "Losflansch"), new("120", "Festflansch")]));
        template.LvCatalog.Entries.Add(new("move-lv", "boq", ["01"], "01", "Leistung", "", "St"));
        var first = new MappingRule { BgkKey = "44-40", TypeNumber = "110",
            Conditions = [new RuleCondition { Source = new ParameterSource { Kind = ParameterKind.LocalFamily, Name = "DN", Spec = "TEXT", Scope = ParameterScope.Type }, Operator = ConditionOperator.Equal, Operand = OperandKind.Text, Text = "100" }],
            Positions = [new MappingPosition { LvItemId = "move-lv" }] };
        var second = new MappingRule { BgkKey = "44-40", TypeNumber = "110", Positions = [new MappingPosition { LvItemId = "move-lv" }] };
        var otherType = new MappingRule { BgkKey = "44-40", TypeNumber = "120", Positions = [new MappingPosition { LvItemId = "move-lv" }] };
        template.Mappings.AddRange([first, otherType, second]);
        template.BgkCatalog.Entries.Add(new("45", "Original", "", [new("110/typ:120", "Originaltyp")]));
        template.BgkCatalog.Entries.Add(new("45/typ:110", "Andere BGK", "", [new("120", "Anderer Typ")]));
        var path = Path.Combine(Path.GetTempPath(), "ava-move-ui-" + Guid.NewGuid() + ".json");
        try
        {
            TemplateJson.Save(path, template);
            var window = new AvaTemplateWindow(new AvaWorkspace(path + ".workspace.json"));
            Field<TemplateEditor>(window, "editor").Open(path); window.RefreshMappings(); Layout(window);
            var tree = Field<TreeView>(window, "mappings");
            var mappingTab = Tabs(window).Single(x => x.Header.ToString()!.Contains("Zuordnungen"));
            mappingTab.IsSelected = true;
            ClickInTab(mappingTab, "Alle aufklappen");
            var add = ((DockPanel)mappingTab.Content).Children.OfType<WrapPanel>()
                .SelectMany(panel => panel.Children.OfType<Button>()).Single(button => Equals(button.Content, "Zuordnung hinzufügen…"));
            Check(!add.IsEnabled, "Adding requires an explicitly selected BGK or type");
            FindMappingTreeItem(tree, "bgk:44-40").IsSelected = true;
            Check(add.IsEnabled, "A selected BGK with types should enable adding");
            var parentDialog = new MappingEditorWindow(template, null, bgkKey: "44-40");
            try
            {
                var type = ((DockPanel)parentDialog.Content).Children.OfType<StackPanel>().Single()
                    .Children.OfType<ComboBox>().Single();
                Check(type.SelectedIndex == -1 && type.Items.Count == 2, "BGK-only selection should ask only for a type of that BGK");
                type.SelectedIndex = 1;
                parentDialog.UpsertPosition(new MappingPosition { LvItemId = "move-lv" });
                Check(parentDialog.BuildRule() is { BgkKey: "44-40", TypeNumber: "120" }, "Type selection must keep the original BGK fixed");
            }
            finally { parentDialog.Close(); }
            FindMappingTreeItem(tree, "bgk:45").Items.Cast<TreeViewItem>().Single().IsSelected = true;
            Check(add.IsEnabled, "A selected BGK/type should enable adding");
            bool sawAddDialog = false;
            var failure = new List<Exception>();
            window.Show(); Layout(window);
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var dialog = window.OwnedWindows.OfType<MappingEditorWindow>().SingleOrDefault();
                try
                {
                    Check(dialog != null, "Adding from a type must open the mapping dialog");
                    var tabs = ((DockPanel)dialog!.Content).Children.OfType<TabControl>().Single();
                    Check(tabs.Items.Count == 2 && !tabs.Items.OfType<TabItem>().Any(item => item.Header.ToString()!.Contains("BGK")),
                        "Adding must not ask for BGK again in a separate tab");
                    dialog.UpsertPosition(new MappingPosition { LvItemId = "move-lv" });
                    Check(dialog.BuildRule() is { BgkKey: "45", TypeNumber: "110/typ:120" },
                        "Adding must keep the selected BGK and type even if they contain the tree key delimiter");
                    sawAddDialog = true;
                }
                catch (Exception ex) { failure.Add(ex); }
                finally { dialog?.Close(); }
            }));
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(window);
            if (failure.Count > 0) throw failure[0];
            Check(sawAddDialog, "The add editor was not shown modelessly");
            var up = (Button)window.FindName("MoveMappingUp")!; var down = (Button)window.FindName("MoveMappingDown")!;
            var firstNode = "rule:" + first.Id;
            var rules = Field<TemplateEditor>(window, "editor").Document.Mappings;
            var conditionBefore = rules.Single(rule => rule.Id == first.Id).Conditions.Single();
            var positionIdBefore = rules.Single(rule => rule.Id == first.Id).Positions.Single().Id;
            FindMappingTreeItem(tree, firstNode).IsSelected = true;
            down.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(rules.Select(rule => rule.Id).SequenceEqual([second.Id, otherType.Id, first.Id])
                && ReferenceEquals(rules.Single(rule => rule.Id == first.Id).Conditions.Single(), conditionBefore)
                && rules.Single(rule => rule.Id == first.Id).Positions.Single().Id == positionIdBefore,
                "moving a mapping down did not reorder only its same-type sibling or preserve condition/position IDs");
            down.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(rules.Select(rule => rule.Id).SequenceEqual([second.Id, otherType.Id, first.Id]),
                "moving a mapping crossed its BGK/type sibling boundary");
            FindMappingTreeItem(tree, firstNode).IsSelected = true;
            up.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(rules.Select(rule => rule.Id).SequenceEqual([first.Id, otherType.Id, second.Id]),
                "moving a mapping up did not restore its original same-type order");
            FindMappingTreeItem(tree, firstNode).IsSelected = true;
            up.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(rules.Select(rule => rule.Id).SequenceEqual([first.Id, otherType.Id, second.Id]),
                "moving the first mapping above its sibling range changed order");
            window.Close();
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
    private static void TestMappingTreeOpenAndDuplicate()
    {
        var (template, rule) = ConditionFixture();
        rule.Conditions[1].Id = Guid.NewGuid();
        template.BgkCatalog.Entries.Add(new("45", "Andere BGK", "", [new("120", "Typ")]));
        template.LvCatalog.Entries.Add(new("area", "b", ["02"], "02", "Fläche", "", "m²"));
        rule.Positions[0].Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 7, Unit = "St" };
        rule.Positions.Add(new() { LvItemId = "area", Quantity = new() { Kind = QuantityKind.Formula, Source = null,
            Unit = "m²", Expression = "B * H", Variables = [Binding("B"), Binding("H")] } });
        var path = Path.Combine(Path.GetTempPath(), "ava-open-duplicate-" + Guid.NewGuid() + ".json");
        var window = new AvaTemplateWindow(new AvaWorkspace(path + ".workspace.json")) { PendingPrompt = () => MessageBoxResult.No, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        int mappingEditors = 0;
        var openedPositions = new List<Guid>();
        void CollectEditors()
        {
            foreach (var dialog in window.OwnedWindows.OfType<MappingEditorWindow>().ToArray()) { mappingEditors++; dialog.Close(); }
            foreach (var dialog in window.OwnedWindows.OfType<PositionEditorWindow>().ToArray())
            {
                openedPositions.Add(dialog.BuildPosition().Id);
                dialog.Close();
            }
            Pump(window);
        }
        try
        {
            TemplateJson.Save(path, template);
            var editor = Field<TemplateEditor>(window, "editor"); editor.Open(path); window.RefreshMappings();
            var tabs = (TabControl)window.FindName("EditorTabs"); var tab = Tabs(window).Single(x => x.Header.ToString()!.Contains("Zuordnungen"));
            tabs.SelectedItem = tab; window.Show(); Layout(window);
            var tree = (TreeView)window.FindName("MappingsTree");
            var root = FindMappingTreeItem(tree, "bgk:44"); var type = FindMappingTreeItem(tree, "bgk:44/typ:110");
            var source = FindMappingTreeItem(tree, "rule:" + rule.Id);
            var unrelated = FindMappingTreeItem(tree, "bgk:45");
            Check(!root.IsExpanded && !type.IsExpanded && !source.IsExpanded && !unrelated.IsExpanded,
                "The mapping tree should open with all branches collapsed");
            root.IsExpanded = true; type.IsExpanded = true; source.IsExpanded = true; source.IsSelected = true; Layout(window);
            var positionNode = FindMappingTreeItem(tree, $"position:{rule.Id}:{rule.Positions[0].Id}");
            positionNode.IsSelected = true;
            ClickInTab(tab, "Ausgewählte bearbeiten…");
            CollectEditors();
            tree.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent });
            CollectEditors();
            Check(openedPositions.SequenceEqual([rule.Positions[0].Id]), "A blank click in the main mapping tree opened the selected position");
            tree.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = Control.MouseDoubleClickEvent, Source = positionNode });
            CollectEditors();
            Check(openedPositions.SequenceEqual([rule.Positions[0].Id, rule.Positions[0].Id]),
                "Double-click in the main mapping tree did not use the position's Edit action");
            source.IsSelected = true;
            var duplicateButton = ((DockPanel)tab.Content).Children.OfType<WrapPanel>().First().Children.OfType<Button>()
                .Single(button => button.Content.ToString()!.StartsWith("Zuordnung duplizieren", StringComparison.Ordinal));
            duplicateButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CollectEditors();
            Layout(window);
            Check(mappingEditors == 0 && editor.Document.Mappings.Count == 2, "Duplicate should immediately add a mapping without opening an editor");
            var clone = editor.Document.Mappings.Single(m => m.Id != rule.Id);
            var original = editor.Document.Mappings.Single(m => m.Id == rule.Id);
            var conditionIds = clone.Conditions.Select(c => c.Id).ToArray();
            Check(conditionIds.All(id => id != Guid.Empty) && conditionIds.Distinct().Count() == conditionIds.Length
                && !conditionIds.Intersect(original.Conditions.Select(c => c.Id)).Any()
                && clone.Conditions.Select(c => c.ToString()).SequenceEqual(original.Conditions.Select(c => c.ToString())),
                "Duplicate lost the original conditions/joins or reused their IDs");
            Check(!clone.Positions.Select(p => p.Id).Intersect(original.Positions.Select(p => p.Id)).Any()
                && clone.Positions.Select(p => p.LvItemId).SequenceEqual(original.Positions.Select(p => p.LvItemId))
                && clone.Positions[0].Quantity is { ConstantValue: 7, Unit: "St" }
                && clone.Positions[1].Quantity is { Expression: "B * H", Unit: "m²", Variables.Count: 2 }, "Duplicate lost or reused its independent positions or quantities");
            clone.Positions[1].Quantity!.Variables[0].Source.Name = "Nur Kopie";
            Check(original.Positions[1].Quantity!.Variables[0].Source.Name == "B", "Duplicate shares a nested formula binding with the original");
            Check((tree.SelectedItem as TreeViewItem)?.Tag is MappingTreeNode node && node.Rule?.Id == clone.Id
                && FindMappingTreeItem(tree, "bgk:44").IsExpanded && FindMappingTreeItem(tree, "bgk:44/typ:110").IsExpanded
                && FindMappingTreeItem(tree, "rule:" + original.Id).IsExpanded && !FindMappingTreeItem(tree, "bgk:45").IsExpanded,
                "Duplicate should be selected without resetting any existing expansion state");
            Check(window.OpenPath(path, false) && !FindMappingTreeItem(tree, "bgk:44").IsExpanded && tree.SelectedItem == null,
                "Opening a template should reset the mapping tree to a collapsed, unselected state");
        }
        finally { window.Close(); File.Delete(path); File.Delete(path + ".workspace.json"); }
        Console.WriteLine("PASS collapsed mapping tree on open, direct independent duplicate and preserved expansion/selection");
        static FormulaVariable Binding(string name) => new() { Name = name, Unit = "m", Source = new()
        { Kind = ParameterKind.ByName, Name = name, Spec = "LENGTH", Scope = ParameterScope.Instance } };
    }
    private static TreeViewItem FindMappingTreeItem(ItemsControl parent, string key)
    {
        foreach (TreeViewItem item in parent.Items)
        {
            if (item.Tag is MappingTreeNode node && node.Key == key) return item;
            var nested = TryFind(item, key); if (nested != null) return nested;
        }
        throw new InvalidOperationException("Mapping tree item not found: " + key);
        static TreeViewItem? TryFind(ItemsControl current, string target)
        {
            foreach (TreeViewItem item in current.Items)
            {
                if (item.Tag is MappingTreeNode node && node.Key == target) return item;
                var nested = TryFind(item, target); if (nested != null) return nested;
            }
            return null;
        }
    }
    private static void Render(Window w, string directory, string name, int tab)
    {
        Directory.CreateDirectory(directory);
        var root = (DockPanel)w.Content; root.Children.OfType<TabControl>().Single().SelectedIndex = tab;
        Layout(w); root.Measure(new Size(1200, 850)); root.Arrange(new Rect(0, 0, 1200, 850)); root.UpdateLayout();
        var visual = new System.Windows.Media.DrawingVisual();
        using (var drawing = visual.RenderOpen()) { drawing.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(0, 0, 1200, 850)); drawing.DrawRectangle(new System.Windows.Media.VisualBrush(root), null, new Rect(0, 0, 1200, 850)); }
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(1200, 850, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); bitmap.Render(visual);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(directory, name)); png.Save(file);
    }
    private static void RenderContent(Window w, string directory, string name, int width, int height)
    {
        Directory.CreateDirectory(directory);
        var content = (UIElement)w.Content;
        content.Measure(new Size(width, height)); content.Arrange(new Rect(0, 0, width, height)); content.UpdateLayout();
        var visual = new System.Windows.Media.DrawingVisual();
        using (var drawing = visual.RenderOpen()) { drawing.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(0, 0, width, height)); drawing.DrawRectangle(new System.Windows.Media.VisualBrush(content), null, new Rect(0, 0, width, height)); }
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); bitmap.Render(visual);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(directory, name)); png.Save(file);
    }
    private static T Field<T>(object o, string name) => (T)(o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(o) ?? throw new Exception("Missing UI field: " + name));
    private static Catalog<LvEntry> CatalogWithTitleSnapshot(List<LvEntry> entries)
    {
        const string xml = "<GAEB xmlns=\"http://www.gaeb.de/GAEB_DA_XML/DA82/3.3\"><BoQ ID=\"b\"><BoQInfo><Name>Test-LV</Name></BoQInfo><BoQBody><BoQCtgy ID=\"title01\" RNoPart=\"01\"><LblTx><p>Baustelleneinrichtung</p></LblTx><BoQBody><Itemlist><Item ID=\"pieces\" RNoPart=\"01\"/></Itemlist><BoQCtgy ID=\"title10\" RNoPart=\"10\"><LblTx><div>Unter</div><br/><div>titel</div></LblTx><BoQBody><Itemlist><Item ID=\"nested\" RNoPart=\"010\"/></Itemlist></BoQBody></BoQCtgy></BoQBody></BoQCtgy><BoQCtgy ID=\"title02\" RNoPart=\"02\"><LblTx><p>Weitere Leistungen</p></LblTx><BoQBody><Itemlist><Item ID=\"length\" RNoPart=\"02\"/></Itemlist></BoQBody></BoQCtgy></BoQBody></BoQ></GAEB>";
        var bytes = System.Text.Encoding.UTF8.GetBytes(xml);
        return new(new("test.x82", "GAEB DA82/3.3", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), Convert.ToBase64String(bytes)), entries);
    }
    private static TreeViewItem FindTreeItem(ItemsControl parent, string label)
    {
        TreeViewItem? Search(ItemsControl current)
        {
            foreach (TreeViewItem item in current.Items)
            {
                if (item.Tag is CatalogTreeNode node && node.Label == label) return item;
                var nested = Search(item);
                if (nested != null) return nested;
            }
            return null;
        }
        return Search(parent) ?? throw new InvalidOperationException("Tree item not found: " + label);
    }
    private static void Check(bool result, string message) { if (!result) throw new Exception(message); }
    private static void Reject(Action action) { try { action(); } catch (InvalidDataException) { return; } throw new Exception("Invalid formula accepted"); }
}
