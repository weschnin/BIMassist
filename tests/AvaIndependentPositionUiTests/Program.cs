using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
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
            CumulativeLvPickerReturnsExactIdentityAndUnit();
            Console.WriteLine("PASS cumulative LV picker starts at the first title level, displays the position fields and accepts the selected identity and unit");
            SavedCumulativeLvPickerRevealsOnlyItsExactPath();
            Console.WriteLine("PASS cumulative LV picker reveals only the exact saved path and accepts only a position double-click");
            CumulativeLvPickerUsesSourceTitlesAndEffectiveProjectEntries();
            Console.WriteLine("PASS cumulative LV picker uses source title text, placed project positions and overridden prices");
            DirectCumulativeSourceIsVisibleAsAnLvParameter();
            Console.WriteLine("PASS direct cumulative quantity source is shown as a bracketed LV parameter and keeps its unit");
            CumulativeFormulaSelectionInsertsAUsableToken();
            Console.WriteLine("PASS selecting a cumulative LV source creates its formula token at the insertion point");
            ReplacingAFormulaOmitsOnlyUnreferencedBindingsFromTheResult();
            Console.WriteLine("PASS editing an existing formula previews and saves only referenced bindings without losing the open draft");
            EditingAnLvBindingKeepsItsFormulaAlias();
            Console.WriteLine("PASS accepting the same LV source again preserves its custom formula alias");
            CumulativeFormulaSourceCanBeReplacedByRevitParameter();
            Console.WriteLine("PASS replacing a cumulative formula source with a Revit parameter discards the old LV source");
            MappedPositionOpensOnlyItsSavedPath();
            Console.WriteLine("PASS mapped position button and row double-click reveal only the saved LV path and scroll to the selected row");
            CollapseAllLeavesFirstLvLevelVisible();
            Console.WriteLine("PASS collapsing the single-position editor leaves LV roots open and all titles closed");
            DoubleClickAcceptsOnlyAnLvPosition();
            Console.WriteLine("PASS LV position double-click validates the current quantity and accepts the clicked row with the saved mapping identity");
            FormulaRowsShowActualBindingMetadata();
            Console.WriteLine("PASS formula binding and test-value rows render alias, parameter name, scope and unit");
            FormulaBindingCompletesWithItsOwningPosition();
            Console.WriteLine("PASS formula binding belongs to a single live position draft and only changes on acceptance");
            var t = new AvaTemplate { ReviewScope = "Technical mixed-unit regression fixture" };
            t.BgkCatalog.Entries.Add(new("01-10", "BGK", "", [new("100", "Type")]));
            t.LvCatalog.Entries.AddRange([
                new("piece", "b", ["01"], "01", "Piece", "", "St"),
                new("GW_8862428", "b", ["01", "20", "0210"], "01.20.0210", "Container vorhalten", "", "psch"),
                new("month", "b", ["03"], "03", "Month", "", "Mt"),
                new("custom", "b", ["04"], "04", "Custom", "", "Gerät·Monat")]);
            var saved = new MappingPosition { LvItemId = "piece", Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 1, Unit = "St" } };
            var rule = new MappingRule { BgkKey = "01-10", TypeNumber = "100", Positions = [saved] }; t.Mappings.Add(rule);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var untouched = new PositionEditorWindow(t, null);
                untouched.SelectLvEntry(t.LvCatalog.Entries[0].Id);
                Field<CheckBox>(untouched, "hasQuantity").IsChecked = true;
                WithRealizedQuantity(untouched, inner => {
                    Check(inner.Text == "St", "Realized quantity editor did not synchronize its default unit");
                    untouched.SelectLvEntry(t.LvCatalog.Entries[1].Id);
                    DrainDispatcher(untouched);
                    var quantity = untouched.BuildPosition().Quantity;
                    Check(quantity is { Unit: "psch", ConstantValue: 1 }, $"Untouched realized default should follow LV St→psch; got {quantity?.Unit}");
                });
            }
            Console.WriteLine("PASS untouched realized quantity default follows LV St→psch (twice)");
            var realizedTyped = new PositionEditorWindow(t, null);
            realizedTyped.SelectLvEntry(t.LvCatalog.Entries[0].Id);
            Field<CheckBox>(realizedTyped, "hasQuantity").IsChecked = true;
            WithRealizedQuantity(realizedTyped, inner => {
                Field<TextBlock>(realizedTyped, "preview").Text = "stale preview";
                inner.Focus(); inner.SelectAll();
                inner.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, inner, "Leistungsmonat")) { RoutedEvent = TextCompositionManager.TextInputEvent });
                DrainDispatcher(realizedTyped);
                Check(Field<TextBlock>(realizedTyped, "preview").Text == "", "Typing in the realized unit TextBox did not clear preview");
                Check(realizedTyped.BuildPosition().Quantity!.Unit == "Leistungsmonat", "Realized unit typing did not reach the quantity");
                SelectKind(realizedTyped, "Formula"); SelectKind(realizedTyped, "Constant");
                realizedTyped.SelectLvEntry(t.LvCatalog.Entries[1].Id);
                var tabs = ((DockPanel)realizedTyped.Content).Children.OfType<TabControl>().Single();
                tabs.SelectedIndex = 0; DrainDispatcher(realizedTyped);
                tabs.SelectedIndex = 1; DrainDispatcher(realizedTyped);
                Check(realizedTyped.BuildPosition().Quantity is { Unit: "Leistungsmonat", ConstantValue: 1 }, "Realized typed unit was relabelled by mode/LV/tab browsing");
            });
            foreach (bool useFormula in new[] { false, true })
            {
                var entered = new PositionEditorWindow(t, null);
                entered.SelectLvEntry(t.LvCatalog.Entries[0].Id);
                Field<CheckBox>(entered, "hasQuantity").IsChecked = true;
                WithRealizedQuantity(entered, _ => {
                    if (useFormula) SelectKind(entered, "Formula");
                    Field<TextBlock>(entered, "preview").Text = "stale preview";
                    Field<TextBox>(entered, useFormula ? "expression" : "constantValue").Text = useFormula ? "2 * 3" : "2";
                    Check(Field<TextBlock>(entered, "preview").Text == "", "Numeric/formula edit did not clear preview");
                    entered.SelectLvEntry(t.LvCatalog.Entries[1].Id);
                    SelectKind(entered, useFormula ? "Constant" : "Formula");
                    SelectKind(entered, useFormula ? "Formula" : "Constant"); DrainDispatcher(entered);
                    var value = entered.BuildPosition().Quantity!;
                    Check(value.Unit == "St" && (useFormula ? value.Expression == "2 * 3" : value.ConstantValue == 2), "Numeric/formula edit did not preserve its entered value and declared default unit");
                });
            }
            var realizedSaved = new PositionEditorWindow(t, saved);
            WithRealizedQuantity(realizedSaved, _ => {
                realizedSaved.SelectLvEntry(t.LvCatalog.Entries[1].Id);
                SelectKind(realizedSaved, "Formula"); SelectKind(realizedSaved, "Constant"); DrainDispatcher(realizedSaved);
                Check(realizedSaved.BuildPosition().Quantity is { Unit: "St", ConstantValue: 1 }, "Realized saved quantity was relabelled");
            });
            Console.WriteLine("PASS realized inner-TextBox edits, preview invalidation, mode/LV/tab browsing, numeric/formula values and saved units");
            var edit = new PositionEditorWindow(t, saved);
            Check(Field<ComboBox>(edit, "quantityUnit").IsEditable, "Quantity units are still restricted to a fixed picker");
            edit.SelectLvEntry(t.LvCatalog.Entries[1].Id);
            Check(edit.BuildPosition().Quantity is { Unit: "St", ConstantValue: 1 }, "Changing the LV relabelled the saved quantity");
            var accepted = Accept(edit);
            Check(accepted.Id == saved.Id && accepted.LvItemId == "GW_8862428", "Screenshot edit was not accepted with its original position identity");
            var group = new MappingEditorWindow(t, rule); group.UpsertPosition(accepted);
            var month = new PositionEditorWindow(t, null);
            month.SelectLvEntry(t.LvCatalog.Entries[2].Id);
            Field<CheckBox>(month, "hasQuantity").IsChecked = true;
            Check(month.BuildPosition().Quantity!.Unit == "Mt", "New LV unit Mt was dropped");
            Field<TextBox>(month, "constantValue").Text = "2";
            group.UpsertPosition(Accept(month));
            var formula = new PositionEditorWindow(t, null);
            formula.SelectLvEntry(t.LvCatalog.Entries[3].Id);
            Field<CheckBox>(formula, "hasQuantity").IsChecked = true;
            SelectKind(formula, "Formula");
            Field<TextBox>(formula, "expression").Text = "Length * 2";
            formula.UpsertVariable(new() { Name = "Length", Source = new() { Kind = ParameterKind.LocalFamily, Name = "Length", Spec = "LENGTH", Scope = ParameterScope.Instance }, Unit = "m" });
            Field<ComboBox>(formula, "quantityUnit").Text = "Leistungsmonat";
            Check(formula.BuildPosition().Quantity!.Unit == "Leistungsmonat", "Typed independent formula unit was lost");
            try
            {
                formula.EvaluatePreview(new Dictionary<string, decimal> { ["Length"] = 3 });
                throw new Exception("Physical LENGTH was silently relabeled as an arbitrary formula result unit");
            }
            catch (InvalidDataException ex) when (ex.Message.Contains("Formelergebniseinheit", StringComparison.Ordinal)) { }
            group.UpsertPosition(Accept(formula));
            var parameter = new MappingPosition { LvItemId = "month", Quantity = new() { Source = new() { Kind = ParameterKind.LocalFamily, Name = "Count", Spec = "INTEGER", Scope = ParameterScope.Type }, Unit = "St" } };
            group.UpsertPosition(Accept(new PositionEditorWindow(t, parameter)));
            var typed = new PositionEditorWindow(t, null);
            typed.SelectLvEntry(t.LvCatalog.Entries[3].Id); Field<CheckBox>(typed, "hasQuantity").IsChecked = true;
            var units = Field<ComboBox>(typed, "quantityUnit"); units.Text = "freie Einheit";
            SelectKind(typed, "Formula"); SelectKind(typed, "Constant");
            Check(typed.BuildPosition().Quantity!.Unit == "freie Einheit", "Typed unit was lost when quantity mode changed");
            group.UpsertPosition(Accept(typed));
            t.Mappings = [group.BuildRule()]; group.Close(); TemplateEditor.EnsureValid(t);
            Check(t.Mappings[0].Positions.Count == 5 && rule.Positions.Count == 1, "Independent edits changed the original group or lost children");
            Check(t.Mappings[0].Positions[0].Quantity is { ConstantValue: 1, Unit: "St" } && t.Mappings[0].Positions[1].Quantity is { ConstantValue: 2, Unit: "Mt" }, "Sibling quantities were coupled");
            Check(TemplateValidator.Validate(t).Where(d => d.Code == "LV_UNIT").All(d => d.Severity == DiagnosticSeverity.Warning), "LV units still block saving");
            foreach (var item in t.Mappings[0].Positions)
            {
                var reopened = new PositionEditorWindow(t, item); var restored = reopened.BuildPosition(); reopened.Close();
                Check(TemplateJson.Serialize(t) == TemplateJson.Serialize(TemplateJson.Copy(t)), "Copy changed independent template");
                Check(restored.Quantity!.Unit == item.Quantity!.Unit && restored.Quantity.Expression == item.Quantity.Expression && restored.Quantity.ConstantValue == item.Quantity.ConstantValue, "Mixed-unit edit roundtrip changed a quantity");
            }
            var path = Path.Combine(Environment.GetEnvironmentVariable("TMPDIR")!, "ava-independent-ui-" + Guid.NewGuid() + ".json");
            try { TemplateJson.Save(path, t); Check(TemplateJson.Serialize(TemplateJson.Load(path)) == TemplateJson.Serialize(t), "Mixed-unit file roundtrip changed data"); }
            finally { if (File.Exists(path)) File.Delete(path); }
            if (args.Length > 0)
            {
                var actual = TemplateJson.Load(args[0]); var before = TemplateJson.Serialize(actual);
                var actualLv = actual.LvCatalog.Entries.Single(l => l.Id == "GW_8862428");
                var child = new PositionEditorWindow(actual, actual.Mappings[0].Positions[0]);
                child.SelectLvEntry(actualLv.Id);
                var newChild = Accept(child);
                var actualGroup = new MappingEditorWindow(actual, actual.Mappings[0]); actualGroup.UpsertPosition(newChild);
                var updated = actualGroup.BuildRule(); actualGroup.Close();
                Check(updated.Positions[0].Quantity is { ConstantValue: 1, Unit: "St" } && actualLv.Unit == "psch", "Actual catalog screenshot pair was changed instead of accepted");
                Check(TemplateJson.Serialize(actual) == before, "Dialog changed supplied template without acceptance at parent level");
                var copy = TemplateJson.Copy(actual); copy.Mappings[0] = updated; TemplateEditor.EnsureValid(copy);
                Console.WriteLine("PASS actual supplied LV GW_8862428 with independent saved 1 St quantity");
            }
            Console.WriteLine("PASS modeless acceptance of saved St→psch edit, mixed-unit siblings, free constant/formula units, parameter reads and file/edit roundtrip"); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    private static AvaTemplate HierarchicalLvFixture()
    {
        var template = new AvaTemplate { ReviewScope = "Hierarchical position editor" };
        template.BgkCatalog.Entries.Add(new("01-10", "BGK", "", [new("100", "Type")]));
        for (int i = 1; i <= 40; i++)
        {
            string number = i.ToString("00");
            template.LvCatalog.Entries.Add(new("preceding-" + number, "boq", ["10", "20", number], "10.20." + number, "Preceding position", "", "St"));
        }
        template.LvCatalog.Entries.AddRange([
            new("saved", "boq", ["10", "20", "90"], "10.20.90", "Saved", "", "St"),
            new("target", "boq", ["10", "20", "91"], "10.20.91", "Alternate", "", "St"),
            new("sibling", "boq", ["10", "30", "01"], "10.30.01", "Sibling title", "", "St"),
            new("other-title", "boq", ["20", "10", "01"], "20.10.01", "Other title", "", "St"),
            new("other-lv", "independent-boq", ["10", "01"], "10.01", "Other LV", "", "St")]);
        return template;
    }

    private static void CumulativeLvPickerReturnsExactIdentityAndUnit()
    {
        var template = new AvaTemplate();
        template.LvCatalog.Entries.AddRange([
            new("exact-lv-id", "boq", ["13", "07", "0200"], "13.07.0200", "Bodenbelag", "Langtext", "m²") { UnitPrice = 0m },
            new("no-price", "boq", ["13", "07", "0300"], "13.07.0300", "Sockel", "", "m"),
            new("other-title", "boq", ["14", "0500"], "14.0500", "Decke", "", "m²")]);
        var picker = new CumulativeLvQuantityPickerWindow(template) { ShowInTaskbar = false };
        try
        {
            picker.Show(); DrainDispatcher(picker);
            Check(VisualDescendants<TextBlock>(picker).Any(label => label.IsVisible
                && label.Text.Contains("3 Nachkommastellen", StringComparison.Ordinal)
                && label.Text.Contains("Ohne gespeicherte Mengenzeile wird 0 angesetzt", StringComparison.Ordinal)),
                "The cumulative source picker must explain both rounding and the zero fallback.");
            var tree = CumulativeTree(picker);
            var root = tree.Items.OfType<TreeViewItem>().Single();
            var titles = root.Items.OfType<TreeViewItem>().ToArray();
            var leaf = CumulativeRow(tree, "exact-lv-id");
            var accept = CumulativeAcceptButton(picker);
            Check(root.IsExpanded && titles.Length == 2 && titles.All(row => row.IsVisible && !row.IsExpanded)
                && TreeRows(root).All(row => !row.IsExpanded) && !leaf.IsVisible,
                "Only the BoQ and its first level should be visible before expansion.");
            Check(tree.SelectedItem == null && !accept.IsEnabled, "Opening the picker must not select a default position.");
            titles[0].IsSelected = true;
            Check(!accept.IsEnabled, "Selecting a title must not enable acceptance.");
            accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(picker.IsVisible && picker.Result == null, "The accept handler must reject a title.");

            titles[0].IsExpanded = true;
            DrainDispatcher(picker);
            var subtitle = titles[0].Items.OfType<TreeViewItem>().Single();
            Check(subtitle.IsVisible && !subtitle.IsExpanded && !leaf.IsVisible, "Expansion must reveal only the next level.");
            subtitle.IsExpanded = true;
            DrainDispatcher(picker);
            Check(leaf.IsVisible && RenderedRowText(leaf).Contains("13.07.0200 Bodenbelag (m²)", StringComparison.Ordinal)
                && RenderedRowText(leaf).Contains("EP: 0,00", StringComparison.Ordinal), "The realized leaf must retain the OZ, short text, unit and explicit zero EP.");
            var withoutPrice = RenderedRowText(CumulativeRow(tree, "no-price"));
            Check(withoutPrice.Contains("13.07.0300 Sockel (m)", StringComparison.Ordinal) && !withoutPrice.Contains("EP:", StringComparison.Ordinal),
                "A missing EP must stay absent, not display as zero.");
            leaf.IsSelected = true;
            Check(accept.IsEnabled, "The selected position should enable acceptance.");
            accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(picker.Result is { Kind: ParameterKind.CumulativeLvQuantity, LvItemId: "exact-lv-id", Name: "13.07.0200", LvUnit: "m²", Spec: "AREA" },
                "Accept must preserve the exact LV ID and selected unit.");
        }
        finally { if (picker.IsVisible) picker.Close(); }
    }

    private static void SavedCumulativeLvPickerRevealsOnlyItsExactPath()
    {
        var template = HierarchicalLvFixture();
        template.LvCatalog.Entries.Add(new("similar-id", "independent-boq", ["10", "20", "90"], "10.20.90", "Saved", "", "St"));
        var picker = new CumulativeLvQuantityPickerWindow(template, "saved") { ShowInTaskbar = false, Height = 420, Width = 760 };
        try
        {
            picker.Show(); DrainDispatcher(picker);
            var tree = CumulativeTree(picker);
            var selected = CumulativeRow(tree, "saved");
            var root = (TreeViewItem)tree.Items[0];
            var title = (TreeViewItem)root.Items[0];
            var subtitle = (TreeViewItem)title.Items[0];
            Check(ReferenceEquals(tree.SelectedItem, selected) && selected.IsVisible && CumulativeAcceptButton(picker).IsEnabled,
                "The exact saved ID must be selected and enabled, even with an identical OZ and short text in another BoQ.");
            Check(TreeRows(tree).Where(row => row.IsExpanded).SequenceEqual([root, title, subtitle]),
                "Only ancestors of the saved leaf should be expanded.");
            var header = (FrameworkElement)selected.Header;
            var viewport = VisualDescendants<ScrollContentPresenter>(tree).First();
            double top = header.TranslatePoint(new Point(), viewport).Y;
            Check(top >= -1 && top + header.ActualHeight <= viewport.ActualHeight + 1,
                "The selected leaf must be scrolled into the visible viewport at minimum window height.");

            // Return to the top so these non-position click targets are really in view.
            VisualDescendants<ScrollViewer>(tree).First().ScrollToTop();
            DrainDispatcher(picker);
            var expander = VisualDescendants<ToggleButton>(root).First();
            Check(expander.IsVisible, "The BoQ expander must be realized for the regression.");
            foreach (var target in new UIElement[] { viewport, (UIElement)root.Header, expander })
            {
                selected.IsSelected = true;
                DoubleClick(target);
                Check(picker.IsVisible && picker.Result == null, "A blank, title or expander double-click must not accept the previous selection.");
            }
            root.IsExpanded = true; title.IsExpanded = true; subtitle.IsExpanded = true;
            var clicked = CumulativeRow(tree, "target");
            var clickedHeader = (FrameworkElement)clicked.Header;
            DrainDispatcher(picker);
            clickedHeader.BringIntoView();
            DrainDispatcher(picker);
            DoubleClick(clickedHeader);
            Check(!picker.IsVisible && picker.Result is { LvItemId: "target", Name: "10.20.91", LvUnit: "St" },
                "Double-click must accept the position under the mouse, not the previously selected one.");
        }
        finally { if (picker.IsVisible) picker.Close(); }

        foreach (var id in new[] { "SAVED", "10.20.90", "missing" })
        {
            var unresolved = new CumulativeLvQuantityPickerWindow(template, id) { ShowInTaskbar = false };
            try
            {
                unresolved.Show(); DrainDispatcher(unresolved);
                var tree = CumulativeTree(unresolved);
                var accept = CumulativeAcceptButton(unresolved);
                Check(tree.SelectedItem == null && !accept.IsEnabled && tree.Items.OfType<TreeViewItem>().All(row => row.IsExpanded)
                    && tree.Items.OfType<TreeViewItem>().SelectMany(TreeRows).All(row => !row.IsExpanded),
                    $"An unmatched saved ID '{id}' must open the default tree without a substitute selection.");
                accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(unresolved.IsVisible && unresolved.Result == null, "Accept without a leaf must not close or return a result.");
            }
            finally { if (unresolved.IsVisible) unresolved.Close(); }
        }
    }

    private static TreeView CumulativeTree(CumulativeLvQuantityPickerWindow picker) =>
        VisualDescendants<TreeView>(picker).SingleOrDefault() ?? throw new Exception("The cumulative LV picker must present the catalog as a hierarchy, not a flat list.");

    private static TreeViewItem CumulativeRow(TreeView tree, string id) => TreeRows(tree)
        .Single(row => row.Tag is CatalogTreeNode node && node.Key == "item:" + id);

    private static Button CumulativeAcceptButton(CumulativeLvQuantityPickerWindow picker) =>
        VisualDescendants<Button>(picker).Single(button => Equals(button.Content, "Übernehmen"));

    private static string RenderedRowText(TreeViewItem row) => string.Join(" ", VisualDescendants<TextBlock>(row).Where(text => text.IsVisible).Select(text => text.Text));

    private static void CumulativeLvPickerUsesSourceTitlesAndEffectiveProjectEntries()
    {
        const string x82 = """
            <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3">
              <BoQ ID="boq">
                <BoQInfo><Name>Innenausbau</Name>
                  <BoQBkdn><Type>BoQLevel</Type><Length>2</Length><Num>Yes</Num></BoQBkdn>
                  <BoQBkdn><Type>Item</Type><Length>4</Length><Num>Yes</Num></BoQBkdn>
                </BoQInfo>
                <BoQBody><BoQCtgy ID="flooring" RNoPart="13"><LblTx><p>Bodenarbeiten</p></LblTx>
                  <BoQBody><Itemlist><Item ID="master" RNoPart="0200"><QU>m²</QU><UP>5.00</UP>
                    <Description><OutlineText><p>Bodenbelag</p></OutlineText></Description>
                  </Item></Itemlist></BoQBody>
                </BoQCtgy></BoQBody>
              </BoQ>
            </GAEB>
            """;
        using var source = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(x82));
        var catalog = CatalogReaders.ReadX82(source, "Innenausbau.x82");
        var template = new AvaTemplate
        {
            LvCatalog = catalog,
            LvPriceOverrides = [new(catalog.Source.Sha256, "boq", "master", 17.625m)],
            LvSupplements = [
                new("project", new("boq", "flooring", ["13"]), "master", "0300", "Sockel", "m", "") { UnitPrice = 3.50m },
                new("unresolved", new("boq", "missing", ["14"]), "", "0100", "Entwurf", "St", "") { IsUnresolved = true }]
        };
        Check(template.EffectiveLvEntries.Select(entry => entry.Id).SequenceEqual(["master", "project"]), "Invalid source/overlay test fixture.");
        var picker = new CumulativeLvQuantityPickerWindow(template, "project") { ShowInTaskbar = false };
        try
        {
            picker.Show(); DrainDispatcher(picker);
            var tree = CumulativeTree(picker);
            var boq = tree.Items.OfType<TreeViewItem>().Single();
            var title = boq.Items.OfType<TreeViewItem>().Single();
            var positions = title.Items.OfType<TreeViewItem>().ToArray();
            Check(((TextBlock)boq.Header).Text == "LV Innenausbau" && ((TextBlock)title.Header).Text == "13 Bodenarbeiten",
                "The picker must show the imported BoQ and real title text, not labels reconstructed from the OZ.");
            Check(positions.Select(row => ((CatalogTreeNode)row.Tag).SourceId).SequenceEqual(["master", "project"]),
                "Placed project entries must follow their source anchor and unresolved drafts must not be selectable.");
            Check(RenderedRowText(positions[0]).Contains("13.0200 Bodenbelag (m²)  |  EP: 17,625", StringComparison.Ordinal)
                && RenderedRowText(positions[1]).Contains("13.0300 Sockel (m)  |  EP: 3,50", StringComparison.Ordinal)
                && catalog.Entries.Single().UnitPrice == 5m, "Render effective units and prices without changing the source entry.");
            Check(tree.SelectedItem == positions[1], "Reopening a placed project entry must select its exact ID.");
            CumulativeAcceptButton(picker).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(picker.Result is { LvItemId: "project", Name: "13.0300", LvUnit: "m", Spec: "LENGTH" },
                "The project position must return its own exact identity and unit.");
        }
        finally { if (picker.IsVisible) picker.Close(); }
    }

    private static void DirectCumulativeSourceIsVisibleAsAnLvParameter()
    {
        var template = HierarchicalLvFixture();
        var saved = new MappingPosition
        {
            LvItemId = "saved",
            Quantity = new()
            {
                Kind = QuantityKind.Parameter, Unit = "St",
                Source = new() { Kind = ParameterKind.ByName, Name = "Anzahl", Spec = "NUMBER" }
            }
        };
        var editor = new PositionEditorWindow(template, saved) { ShowInTaskbar = false };
        try
        {
            editor.Show(); Tabs(editor).SelectedIndex = 1; DrainDispatcher(editor);
            var button = VisualDescendants<Button>(editor).Single(item => item.IsVisible && Equals(item.Content, "Kumulierte LV-Menge auswählen…"));
            AcceptCumulativePicker(editor, button, "target", "10.20.91");
            Check(button.Content?.ToString() == "Kumulierte LV-Menge: [10.20.91]"
                && editor.BuildPosition().Quantity is { Unit: "St", Source.Kind: ParameterKind.CumulativeLvQuantity, Source.LvItemId: "target" },
                "A cumulative direct source must be visible like a parameter and retain the selected LV unit.");
        }
        finally { if (editor.IsVisible) editor.Close(); }
    }

    private static void CumulativeFormulaSelectionInsertsAUsableToken()
    {
        var template = new AvaTemplate { ReviewScope = "Cumulative LV formula" };
        template.BgkCatalog.Entries.Add(new("01-10", "BGK", "", [new("100", "Type")]));
        template.LvCatalog.Entries.Add(new("lv-source", "boq", ["19", "20", "0300"], "19.20.0300", "Vorleistung", "", "St"));
        template.LvCatalog.Entries.Add(new("lv-target", "boq", ["19", "20", "0400"], "19.20.0400", "Hauptleistung", "", "St"));
        foreach (var (draft, expected, total) in new[]
        {
            ("2*", "2*[19.20.0300]", 24m),
            ("2*[19.20.0300]", "2*[19.20.0300]", 24m),
            ("2*[19.20.0300] + 3*", "2*[19.20.0300] + 3*[19.20.0300]", 60m)
        }) VerifyDraft(draft, expected, total);

        void VerifyDraft(string draft, string expected, decimal total)
        {
            var editor = new PositionEditorWindow(template, new MappingPosition { LvItemId = "lv-target",
                Quantity = new() { Kind = QuantityKind.Formula, Source = null, Expression = "1", Unit = "St" } }) { ShowInTaskbar = false };
            try
            {
                editor.Show(); Tabs(editor).SelectedIndex = 1; DrainDispatcher(editor);
                var expression = Field<TextBox>(editor, "expression");
                expression.Text = draft; expression.CaretIndex = expression.Text.Length;
                var tools = Field<StackPanel>(editor, "formulaPanel").Children.OfType<WrapPanel>().Single();
                var button = tools.Children.OfType<Button>().Single(item => Equals(item.Content, "Kumulierte LV-Menge auswählen…"));
                AcceptCumulativePicker(editor, button, "lv-source", "19.20.0300");

                var quantity = editor.BuildPosition().Quantity!;
                Check(quantity.Expression == expected
                    && quantity.Variables.Single() is { Name: "19.20.0300", Unit: "St", Source.Kind: ParameterKind.CumulativeLvQuantity, Source.LvItemId: "lv-source" },
                    $"Selected LV quantity must become a bound bracketed formula input in '{draft}'.");
                Check(editor.EvaluatePreview(new Dictionary<string, decimal> { ["19.20.0300"] = 12m }) == total,
                    "The inserted LV token must work as a number in a multiplication.");

                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var cancelled = editor.OwnedWindows.OfType<CumulativeLvQuantityPickerWindow>().Single();
                Check(cancelled.IsVisible && !((UIElement)editor.Content).IsEnabled, "The picker should open modelessly and own the draft surface.");
                Click(((DockPanel)cancelled.Content).Children.OfType<WrapPanel>().Single(), "Abbrechen");
                DrainDispatcher(editor);
                Check(((UIElement)editor.Content).IsEnabled && editor.BuildPosition().Quantity is { Variables.Count: 1 } unchanged && unchanged.Expression == expected,
                    "Cancelling the picker must leave the expression and bindings untouched.");
            }
            finally { if (editor.IsVisible) editor.Close(); }
        }
    }

    private static void ReplacingAFormulaOmitsOnlyUnreferencedBindingsFromTheResult()
    {
        foreach (bool cumulative in new[] { false, true })
        {
            var template = new AvaTemplate { ReviewScope = "Formula source replacement" };
            template.BgkCatalog.Entries.Add(new("01-10", "BGK", "", [new("100", "Type")]));
            template.LvCatalog.Entries.Add(new("volume", "boq", ["02", "10", "0120"], "02.10.0120", "Vorleistung", "", "m3"));
            template.LvCatalog.Entries.Add(new("target", "boq", ["19", "20", "0160"], "19.20.0160", "Zielposition", "", "m3"));
            var saved = new MappingPosition { LvItemId = "target", Quantity = new() { Kind = QuantityKind.Formula, Source = null,
                Expression = "[Volumen]*A", Unit = "m3", Variables = [
                    new() { Name = "Volumen", Unit = "m3", Source = new() { Kind = ParameterKind.ByName, Name = "Vol", Spec = "VOLUME" } },
                    new() { Name = "A", Unit = "1", Source = new() { Kind = ParameterKind.ByName, Name = "AVA_Anzahl", Spec = "NUMBER" } }
                ] } };
            var errors = new List<Exception>();
            var editor = new PositionEditorWindow(template, saved) { ShowInTaskbar = false, ErrorReporter = errors.Add };
            try
            {
                editor.Show(); Tabs(editor).SelectedIndex = 1; DrainDispatcher(editor);
                var panel = Field<StackPanel>(editor, "formulaPanel");
                var actions = panel.Children.OfType<WrapPanel>().Single();
                var expression = Field<TextBox>(editor, "expression");
                if (cumulative)
                {
                    expression.SelectAll();
                    AcceptCumulativePicker(editor, actions.Children.OfType<Button>().Single(b => Equals(b.Content, "Kumulierte LV-Menge auswählen…")), "volume", "02.10.0120");
                    Check(expression.Text == "[02.10.0120]", "Picking a cumulative source did not replace the selected expression");
                    expression.Text += "*1,1";
                }
                else
                {
                    editor.UpsertVariable(new() { Name = "02.10.0120", Unit = "m3", Source = new()
                        { Kind = ParameterKind.ByName, Name = "Vol", Spec = "VOLUME" } });
                    expression.Text = "[02.10.0120]*1,1";
                }
                var footer = ((DockPanel)editor.Content).Children.OfType<WrapPanel>().Single();
                Check(editor.EvaluatePreview(new Dictionary<string, decimal> { ["02.10.0120"] = 10.12345m }) == 11.1353m,
                    "Preview must round a formula input to three decimals before evaluating the screenshot formula.");
                expression.Text += "+[Fehlt]";
                Click(footer, "Position übernehmen");
                Check(editor.Result == null && editor.IsVisible && errors.Count == 1 && errors[0].Message.Contains("Fehlt", StringComparison.Ordinal),
                    "An actually missing binding must still block acceptance: " + errors.FirstOrDefault()?.Message);
                errors.Clear();
                expression.Text = "[02.10.0120]*1,1";
                var rows = Field<DataGrid>(editor, "testValues").Items.Cast<object>();
                foreach (var row in rows)
                {
                    string? name = (string?)row.GetType().GetProperty("Name")!.GetValue(row);
                    row.GetType().GetProperty("Value")!.SetValue(row, name == "02.10.0120" ? "10.12345" : "kein Testwert");
                }
                Click(panel, "Mit Testwerten berechnen");
                Check(Field<TextBlock>(editor, "preview").Text.StartsWith("Testrechnung: 11,1353", StringComparison.Ordinal)
                    && Field<ListBox>(editor, "variables").Items.Count == 3, "Preview must skip unused test values without discarding draft bindings");
                Click(footer, "Position übernehmen");
                Check(!editor.IsVisible && errors.Count == 0 && editor.Result?.Quantity is { Expression: "[02.10.0120]*1,1", Unit: "m3" } quantity
                    && quantity.Variables.Single() is { Name: "02.10.0120", Unit: "m3" } binding
                    && binding.Source.Kind == (cumulative ? ParameterKind.CumulativeLvQuantity : ParameterKind.ByName)
                    && saved.Quantity.Variables.Count == 2, "Only the referenced source should be saved, without mutating the original position");
            }
            finally { if (editor.IsVisible) editor.Close(); }
        }
    }

    private static void EditingAnLvBindingKeepsItsFormulaAlias()
    {
        var template = HierarchicalLvFixture();
        var saved = new MappingPosition { LvItemId = "saved", Quantity = new() { Kind = QuantityKind.Formula, Source = null,
            Unit = "St", Expression = "[Vorleistung] * 2", Variables = [new() { Name = "Vorleistung", Unit = "St",
                Source = new() { Kind = ParameterKind.CumulativeLvQuantity, LvItemId = "target", Name = "10.20.91", LvUnit = "St", Spec = "NUMBER" } }] } };
        var editor = new PositionEditorWindow(template, saved) { ShowInTaskbar = false };
        try
        {
            editor.Show(); Tabs(editor).SelectedIndex = 1; DrainDispatcher(editor);
            Field<ListBox>(editor, "variables").SelectedIndex = 0;
            Click(Field<StackPanel>(editor, "formulaPanel").Children.OfType<WrapPanel>().Single(), "Bearbeiten…");
            var child = editor.OwnedWindows.OfType<FormulaVariableWindow>().Single();
            AcceptCumulativePicker(child, VisualDescendants<Button>(child).Single(item => Equals(item.Content, "Kumulierte LV-Menge auswählen…")), "target", "10.20.91", alreadySelected: true);
            Click(((DockPanel)child.Content).Children.OfType<WrapPanel>().Single(), "Übernehmen");
            DrainDispatcher(editor);
            var quantity = editor.BuildPosition().Quantity!;
            Check(quantity.Expression == "[Vorleistung] * 2" && quantity.Variables.Single() is { Name: "Vorleistung", Source.LvItemId: "target" },
                "Reaccepting an LV source must not silently rename a variable used by the existing formula.");
            Check(editor.EvaluatePreview(new Dictionary<string, decimal> { ["Vorleistung"] = 3m }) == 6m,
                "The existing alias must still evaluate after reaccepting its source.");
        }
        finally { if (editor.IsVisible) editor.Close(); }
    }

    private static void AcceptCumulativePicker(Window owner, Button action, string id, string ordinal, bool alreadySelected = false)
    {
        action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var picker = owner.OwnedWindows.OfType<CumulativeLvQuantityPickerWindow>().Single();
        try
        {
            DrainDispatcher(picker);
            var tree = CumulativeTree(picker);
            var row = CumulativeRow(tree, id);
            Check(picker.Owner == owner && !((UIElement)owner.Content).IsEnabled, "The picker must remain modeless and lock only its owner's editing surface.");
            if (alreadySelected)
                Check(tree.SelectedItem == row && row.IsVisible, "Reopening a saved formula source must preselect its exact LV position.");
            else
            {
                for (var parent = ItemsControl.ItemsControlFromItemContainer(row) as TreeViewItem;
                     parent != null; parent = ItemsControl.ItemsControlFromItemContainer(parent) as TreeViewItem)
                    parent.IsExpanded = true;
                row.IsSelected = true;
                DrainDispatcher(picker);
            }
            CumulativeAcceptButton(picker).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!picker.IsVisible && picker.Result?.LvItemId == id && picker.Result.Name == ordinal, "Picker did not accept the requested LV ID and OZ.");
        }
        finally { if (picker.IsVisible) picker.Close(); }
        DrainDispatcher(owner);
    }

    private static void CumulativeFormulaSourceCanBeReplacedByRevitParameter()
    {
        var template = new AvaTemplate();
        template.LvCatalog.Entries.Add(new("cumulative-item", "boq", ["13", "07", "0200"], "13.07.0200", "Vorleistung", "", "St"));
        var window = new FormulaVariableWindow(template, new FormulaVariable
        {
            Name = "Menge", Unit = "1", Source = new()
            {
                Kind = ParameterKind.ByName, Name = "Alte Revit-Menge", Spec = "NUMBER"
            }
        }) { ShowInTaskbar = false };
        try
        {
            window.Show(); DrainDispatcher(window);
            AcceptCumulativePicker(window, VisualDescendants<Button>(window).Single(item => Equals(item.Content, "Kumulierte LV-Menge auswählen…")), "cumulative-item", "13.07.0200");
            Check(VisualDescendants<TextBox>(window).Any(item => item.Text == "Menge")
                && VisualDescendants<TextBlock>(window).Any(item => item.Text == "LV-Quelle: [13.07.0200] (St)"),
                "Selecting an LV position for an existing formula parameter must keep the alias and show the selected source and unit.");
            var source = FormulaSource(window);
            Field<TextBox>(source, "name").Text = "Neue Revit-Menge";
            Field<ComboBox>(source, "spec").SelectedItem = "NUMBER";
            var unit = VisualDescendants<ComboBox>(window).Single(combo => combo.Items.Cast<object>().Any(value => Equals(value, "1")));
            unit.SelectedItem = "1";
            var buttons = ((DockPanel)window.Content).Children.OfType<WrapPanel>().Single();
            Click(buttons, "Übernehmen");
            Check(window.Result is { Name: "Menge", Source.Kind: ParameterKind.ByName, Source.Name: "Neue Revit-Menge", Source.Spec: "NUMBER", Unit: "1" },
                "A later Revit-source edit must replace, not silently retain, the previous cumulative LV source.");
        }
        finally { if (window.IsVisible) window.Close(); }

        static ParameterSourceEditor FormulaSource(FormulaVariableWindow child) =>
            VisualDescendants<ParameterSourceEditor>(child).Single();
    }

    private static void MappedPositionOpensOnlyItsSavedPath()
    {
        var template = HierarchicalLvFixture();
        var saved = new MappingPosition { LvItemId = "saved" };
        template.Mappings.Add(new() { BgkKey = "01-10", TypeNumber = "100", Positions = [saved] });
        var path = Path.Combine(Path.GetTempPath(), "ava-mapped-path-" + Guid.NewGuid() + ".json");
        var window = new AvaTemplateWindow(new AvaWorkspace(path + ".workspace.json")) { PendingPrompt = () => MessageBoxResult.No, ShowInTaskbar = false };
        int opened = 0;
        Exception? failure = null;
        void CheckChild()
        {
            var child = window.OwnedWindows.OfType<PositionEditorWindow>().Single();
            DrainDispatcher(child);
            opened++;
            try
            {
                child.UpdateLayout();
                var tree = Field<TreeView>(child, "lvTree");
                var expanded = TreeRows(tree).Where(row => row.IsExpanded).Select(row => ((CatalogTreeNode)row.Tag).Key);
                Check(expanded.SequenceEqual(["boq:boq", "section:boq\0" + "10", "section:boq\0" + "10.20"]),
                    "Existing position editor did not open exactly the saved LV ancestor chain");
                var selected = tree.SelectedItem as TreeViewItem;
                Check(selected is { Tag: CatalogTreeNode { SourceId: "saved" }, IsVisible: true }
                    && child.BuildPosition().Id == saved.Id,
                    $"Saved position row was not selected and visible (selected={selected?.Tag}, visible={selected?.IsVisible}, result={child.BuildPosition().Id}, expected={saved.Id})");
                var header = (TextBlock)selected!.Header;
                var viewport = VisualDescendants<ScrollContentPresenter>(tree).First();
                var location = header.TranslatePoint(new Point(0, 0), viewport);
                Check(location.Y >= 0 && location.Y + header.ActualHeight <= viewport.ActualHeight,
                    "Saved LV row was selected below the visible tree viewport");
            }
            catch (Exception ex) { failure = ex; }
            finally { child.Close(); DrainDispatcher(window); }
        }
        try
        {
            TemplateJson.Save(path, template);
            Check(window.OpenPath(path, import: true), "Could not open mapping test fixture");
            var tabs = (TabControl)window.FindName("EditorTabs");
            var tab = tabs.Items.OfType<TabItem>().Single(item => item.Header.ToString()!.Contains("Zuordnungen", StringComparison.Ordinal));
            tabs.SelectedItem = tab;
            window.Show();
            var tree = (TreeView)window.FindName("MappingsTree");
            foreach (var row in TreeRows(tree)) if (row.HasItems) row.IsExpanded = true;
            DrainDispatcher(window);
            var mappedRow = TreeRows(tree).Single(row => row.Tag is MappingTreeNode node && node.Position?.Id == saved.Id);
            Check(mappedRow.IsVisible, "Mapped row was not realized for the edit actions");
            mappedRow.IsSelected = true;
            ((DockPanel)tab.Content).Children.OfType<WrapPanel>().SelectMany(panel => panel.Children.OfType<Button>())
                .Single(button => Equals(button.Content, "Ausgewählte bearbeiten…")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CheckChild();
            if (failure != null) throw failure;
            Check(opened == 1, "Edit button did not open the saved position editor");
            mappedRow.IsSelected = false;
            DoubleClick((TextBlock)mappedRow.Header);
            CheckChild();
            if (failure != null) throw failure;
            Check(opened == 2, "Double-click on the mapped position header did not open the saved position editor");
        }
        finally { window.Close(); File.Delete(path); }
    }

    private static void CollapseAllLeavesFirstLvLevelVisible()
    {
        var editor = new PositionEditorWindow(HierarchicalLvFixture(), new() { LvItemId = "saved" }) { ShowInTaskbar = false };
        try
        {
            editor.Show(); DrainDispatcher(editor);
            var tree = Field<TreeView>(editor, "lvTree");
            var tab = Tabs(editor).Items.OfType<TabItem>().First();
            var toolbar = ((DockPanel)tab.Content).Children.OfType<WrapPanel>().Single();
            Click(toolbar, "Alles aufklappen");
            Check(TreeRows(tree).Where(row => row.HasItems).All(row => row.IsExpanded), "Expand-all did not open the fixture's sibling titles");
            Click(toolbar, "Alles zuklappen"); DrainDispatcher(editor);
            Check(tree.Items.OfType<TreeViewItem>().All(root => root.IsExpanded && root.Items.OfType<TreeViewItem>().All(row => row.IsVisible)
                && TreeRows(root).All(row => !row.IsExpanded)), "Collapse-all must leave the LV roots open without expanding child titles");
        }
        finally { editor.Close(); }
    }

    private static void DoubleClickAcceptsOnlyAnLvPosition()
    {
        var saved = new MappingPosition { LvItemId = "saved", Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 2, Unit = "St" } };
        var errors = new List<Exception>();
        var editor = new PositionEditorWindow(HierarchicalLvFixture(), saved) { ShowInTaskbar = false, ErrorReporter = errors.Add };
        Exception? failure = null;
        editor.Loaded += (_, _) => editor.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            try
            {
                var tree = Field<TreeView>(editor, "lvTree");
                var root = (TreeViewItem)tree.Items[0];
                var selected = TreeRows(tree).Single(row => row.Tag is CatalogTreeNode { SourceId: "saved" });
                void Ignore(UIElement origin, string description)
                {
                    selected.IsSelected = true;
                    DoubleClick(origin);
                    Check(editor.IsVisible && editor.Result == null && errors.Count == 0, $"Double-click on {description} tried to accept a position");
                }
                Ignore(tree, "blank tree space");
                Ignore((TextBlock)root.Header, "LV title");
                root.IsExpanded = true;
                editor.UpdateLayout();
                var expander = VisualDescendants<ToggleButton>(root).First();
                Check(expander.IsVisible, "The LV expander was not realized");
                Ignore(expander, "LV expander");
                root.IsExpanded = true;
                editor.SelectLvEntry("target");
                var target = TreeRows(tree).Single(row => row.Tag is CatalogTreeNode { SourceId: "target" });
                var header = (TextBlock)target.Header;
                editor.UpdateLayout();
                Check(header.IsVisible, "The LV target position was not realized");
                var quantity = Field<TextBox>(editor, "constantValue");
                quantity.Text = "0";
                DoubleClick(header);
                Check(editor.IsVisible && editor.Result == null && tree.SelectedItem == target,
                    "Invalid double-click must select the clicked position but leave the editor open without a result");
                Check(errors.Count == 1 && errors[0] is InvalidDataException error && error.Message.Contains("QUANTITY_VALUE", StringComparison.Ordinal),
                    "Invalid double-click did not run the full current quantity validation");
                quantity.Text = "3";
                DoubleClick(header);
                Check(!editor.IsVisible, "Double-click on a real position did not close the editor");
            }
            catch (Exception ex) { failure = ex; }
            finally { if (editor.IsVisible) editor.Close(); }
        }));
        editor.Show(); DrainDispatcher(editor);
        if (failure != null) throw failure;
        Check(!editor.IsVisible && editor.Result is { LvItemId: "target", Quantity: { ConstantValue: 3, Unit: "St" } } result
            && result.Id == saved.Id && saved.LvItemId == "saved" && saved.Quantity.ConstantValue == 2,
            "LV position double-click did not accept the clicked row and current quantity under the original identity without mutating the saved draft");
    }

    private static void FormulaRowsShowActualBindingMetadata()
    {
        var fixture = HierarchicalLvFixture();
        var guid = Guid.NewGuid();
        fixture.ParameterCatalog.Entries.Add(new(guid, "Nennweite Revit", "LENGTH", "Geometrie"));
        var saved = new MappingPosition { LvItemId = "saved", Quantity = new() { Kind = QuantityKind.Formula, Source = null,
            Unit = "St", Expression = "L / DN", Variables = [
                new() { Name = "L", Unit = "m", Source = new() { Kind = ParameterKind.ByName, Name = "Schnittlänge", Scope = ParameterScope.Instance, Spec = "LENGTH" } },
                new() { Name = "DN", Unit = "mm", Source = new() { Kind = ParameterKind.SharedGuid, SharedGuid = guid, Name = "Alter Katalogname", Scope = ParameterScope.Type, Spec = "LENGTH" } }] } };
        var position = new PositionEditorWindow(fixture, saved) { ShowInTaskbar = false };
        try
        {
            position.Show(); Tabs(position).SelectedIndex = 1; DrainDispatcher(position);
            var variables = Field<ListBox>(position, "variables");
            var testValues = Field<DataGrid>(position, "testValues");
            string[] expected = ["L — Schnittlänge (Instanz) [m]", "DN — Nennweite Revit (Typ) [mm]"];
            for (int i = 0; i < expected.Length; i++)
            {
                variables.ScrollIntoView(variables.Items[i]); DrainDispatcher(position);
                var row = (ListBoxItem)variables.ItemContainerGenerator.ContainerFromIndex(i);
                Check(VisualDescendants<TextBlock>(row).Any(text => text.Text == expected[i]),
                    $"Formula list did not render '{expected[i]}'.");
                var testRow = testValues.Items[i];
                testValues.ScrollIntoView(testRow, testValues.Columns[0]); DrainDispatcher(position);
                Check(testValues.Columns[0].GetCellContent(testRow) is TextBlock text && text.Text == expected[i],
                    $"Test-value list did not render '{expected[i]}'.");
            }
            variables.SelectedIndex = 1;
            var expression = Field<TextBox>(position, "expression");
            expression.SelectAll();
            var tools = Field<StackPanel>(position, "formulaPanel").Children.OfType<WrapPanel>().Single();
            Click(tools, "Name in Formel einfügen");
            Check(expression.Text == "[DN]"
                && position.BuildPosition().Quantity!.Variables[1].Source is { Name: "Alter Katalogname", SharedGuid: var savedGuid } && savedGuid == guid,
                "Metadata is display-only and inserting a variable still uses its alias without changing its saved source.");
        }
        finally { position.Close(); }
    }

    private static void FormulaBindingCompletesWithItsOwningPosition()
    {
        var saved = new MappingPosition { LvItemId = "saved", Quantity = new() { Kind = QuantityKind.Formula, Source = null,
            Unit = "St", Expression = "Anzahl", Variables = [new() { Name = "Anzahl", Unit = "1", Source = new()
            { Kind = ParameterKind.ByName, Name = "Exakte Stückzahl", Scope = ParameterScope.Instance, Spec = "NUMBER" } }] } };
        var position = new PositionEditorWindow(HierarchicalLvFixture(), saved) { ShowInTaskbar = false };
        try
        {
            position.Show(); Tabs(position).SelectedIndex = 1; DrainDispatcher(position);
            var variables = Field<ListBox>(position, "variables");
            var tools = Field<StackPanel>(position, "formulaPanel").Children.OfType<WrapPanel>().Single();
            variables.SelectedIndex = 0;
            Click(tools, "Bearbeiten…");
            var child = position.OwnedWindows.OfType<FormulaVariableWindow>().Single();
            Check(child.IsVisible && !((UIElement)position.Content).IsEnabled, "Formula editor did not own the active edit surface");
            Click(tools, "Parameter hinzufügen…");
            Check(position.OwnedWindows.Count == 1, "A second formula editor overlapped the first");
            var source = FormulaSource(child);
            Field<TextBox>(source, "name").Text = "Nur verworfen";
            Click(((DockPanel)child.Content).Children.OfType<WrapPanel>().Single(), "Abbrechen");
            DrainDispatcher(position);
            Check(position.BuildPosition().Quantity!.Variables.Single().Source.Name == "Exakte Stückzahl", "Cancelled formula binding leaked into the position draft");

            Click(tools, "Bearbeiten…");
            child = position.OwnedWindows.OfType<FormulaVariableWindow>().Single();
            Field<TextBox>(FormulaSource(child), "name").Text = "Übernommene Stückzahl";
            Click(((DockPanel)child.Content).Children.OfType<WrapPanel>().Single(), "Übernehmen");
            DrainDispatcher(position);
            Check(!child.IsVisible && position.BuildPosition().Quantity!.Variables.Single().Source.Name == "Übernommene Stückzahl"
                && saved.Quantity.Variables.Single().Source.Name == "Exakte Stückzahl", "Formula acceptance did not apply only to its owning draft");

            variables.SelectedIndex = 0;
            Click(tools, "Bearbeiten…");
            child = position.OwnedWindows.OfType<FormulaVariableWindow>().Single();
            Field<TextBox>(FormulaSource(child), "name").Text = "Zu spät eingetroffen";
            Click(((DockPanel)child.Content).Children.OfType<WrapPanel>().Single(), "Übernehmen");
            position.Close(); DrainDispatcher(position);
            Check(position.BuildPosition().Quantity!.Variables.Single().Source.Name == "Übernommene Stückzahl", "Closed position accepted a queued formula callback");
        }
        finally { position.Close(); }

        static ParameterSourceEditor FormulaSource(FormulaVariableWindow child) =>
            ((StackPanel)((DockPanel)child.Content).Children.OfType<ScrollViewer>().Single().Content).Children.OfType<ParameterSourceEditor>().Single();
    }

    private static TabControl Tabs(Window window) => ((DockPanel)window.Content).Children.OfType<TabControl>().Single();

    private static void Click(Panel panel, string label) => panel.Children.OfType<Button>()
        .Single(button => Equals(button.Content, label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void DoubleClick(UIElement origin)
    {
        var input = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent };
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(input, 2);
        origin.RaiseEvent(input);
    }

    private static IEnumerable<TreeViewItem> TreeRows(ItemsControl parent)
    {
        foreach (var row in parent.Items.OfType<TreeViewItem>())
        {
            yield return row;
            foreach (var child in TreeRows(row)) yield return child;
        }
    }

    private static IEnumerable<T> VisualDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in VisualDescendants<T>(child)) yield return nested;
        }
    }

    private static void WithRealizedQuantity(PositionEditorWindow window, Action<TextBox> check)
    {
        window.ShowInTaskbar = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000; window.Top = -10000;
        try
        {
            window.Show(); DrainDispatcher(window);
            var tabs = ((DockPanel)window.Content).Children.OfType<TabControl>().Single();
            tabs.SelectedIndex = 1; DrainDispatcher(window);
            var units = Field<ComboBox>(window, "quantityUnit");
            var inner = units.Template.FindName("PART_EditableTextBox", units) as TextBox;
            Check(inner is { IsLoaded: true }, "Quantity tab did not realize its editable unit TextBox");
            check(inner!);
        }
        finally { window.Close(); }
    }
    private static void DrainDispatcher(Window window)
    {
        window.UpdateLayout();
        var frame = new DispatcherFrame();
        window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
        window.UpdateLayout();
    }
    private static MappingPosition Accept(PositionEditorWindow window)
    {
        // Fail before opening an editor if validation would produce an unexpected message box.
        try { typeof(PositionEditorWindow).GetMethod("EnsurePositionValid", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window.BuildPosition()]); }
        catch (TargetInvocationException ex) { throw ex.InnerException!; }
        window.ShowInTaskbar = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000; window.Top = -10000;
        window.Loaded += (_, _) => window.Dispatcher.BeginInvoke(new Action(() => {
            var root = (DockPanel)window.Content;
            root.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().Single(b => (string)b.Content == "Position übernehmen").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }));
        window.Show(); DrainDispatcher(window);
        Check(!window.IsVisible && window.Result != null, "Actual position acceptance button did not return a result");
        return window.Result!;
    }
    private static void SelectKind(object window, string name) { var c = Field<ComboBox>(window, "quantityKind"); c.SelectedItem = c.Items.Cast<ComboBoxItem>().Single(i => i.Tag.ToString() == name); }
    private static T Field<T>(object o, string name) => (T)(o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(o) ?? throw new Exception("Missing UI field: " + name));
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
