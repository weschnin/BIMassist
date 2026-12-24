using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BIMassist.Ava.Core;
using BIMassist.Ava.Views;
using BIMassist.UI.Services;

internal static class CatalogInteractionSpecs
{
    internal static void Run()
    {
        QuantityRowOpensExactPositionEditor();
        ThemeSelectorIsAtTopRight();
        WorkTabHeadersAreLargeAndBoldAtMinimumWidth();
        NewBgkIsCommittedAndRevealedThroughActiveFilter();
        CatalogRowsUseCompactLeftPaddingAndKeepExpanders();
        CatalogMappingActionRevealsExactTypeWithMultipleRules();
        CatalogMappingActionUsesInlineTypeChoiceForBgk();
        CatalogTypesAreSortedAfterAdding();
        LvActionsUsePlainNames();
        TemplateButtonStylesReserveRedForDestructiveActions();
        DeleteKeyRemovesTheSelectedMapping();
        ValidationShowsReadableWarningsAtMinimumSize();
        MappingMoveButtonsUseAccessibleArrows();
        MappingConditionLabelsShowSavedScope();
        MappingSearchFiltersExactPaths();
        OnlyBgkCatalogSourceRowIsRemoved();
        LvPriceLabelsDistinguishMissingFromZero();
        DuplicateMappingIsRevealed();
        SavedScrollSnapshotRestoresBothOffsets();
        RefreshKeepsCatalogViewport();
        RefreshKeepsInactiveCatalogViewport();
        RepeatedBgkEditReturnsKeyboardAndViewport();
        ChangedRowHeightKeepsSelectedRowVisible();
    }

    private static void DeleteKeyRemovesTheSelectedMapping()
    {
        var fixture = Fixture();
        fixture.LvCatalog.Entries.Add(new("delete-lv", "boq", ["01", "001"], "01.001", "Leistung", "", "St"));
        var mapping = new MappingRule { BgkKey = "03", TypeNumber = "110",
            Positions = [new() { LvItemId = "delete-lv", Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 1, Unit = "St" } }] };
        fixture.Mappings.Add(mapping);
        var w = Window(fixture);
        try
        {
            w.RemovalPrompt = _ => true;
            w.Show(); Tabs(w).SelectedIndex = 2; Pump(w);
            var tree = Field<TreeView>(w, "mappings");
            var row = Find(tree, "rule:" + mapping.Id);
            row.IsSelected = true; tree.Focus(); row.Focus(); Pump(w);
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w), Environment.TickCount, Key.Delete)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = row };
            row.RaiseEvent(key); Pump(w);
            Check(key.Handled && Field<TemplateEditor>(w, "editor").Document.Mappings.Count == 0,
                "Delete on the selected Zuordnung must invoke the same confirmed removal as its button.");
        }
        finally { w.Close(); }
    }

    private static void QuantityRowOpensExactPositionEditor()
    {
        var fixture = Fixture();
        fixture.LvCatalog.Entries.Add(new("same-lv", "b", ["01"], "01", "Gleicher Kurztext", "", "St"));
        MappingRule Rule(decimal value) => new() { BgkKey = "03", TypeNumber = "110", Positions =
            [new() { LvItemId = "same-lv", Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = value, Unit = "St" } }] };
        var other = Rule(1);
        var target = Rule(2);
        fixture.Mappings.AddRange([other, target]);
        AvaQuantityRecord Row(MappingRule rule, int n) => new(Guid.NewGuid(), AvaQuantityRunCodec.CreateBimassistId(n),
            "same-lv", "01", "Gleicher Kurztext", "St", "42", "", "", "", "", "", "", 1)
            { MatchedRuleId = rule.Id, MatchedPositionId = rule.Positions[0].Id };
        var run = new AvaQuantityRun(1, Guid.NewGuid(), DateTimeOffset.UtcNow, "Probe", "", "", TemplateJson.Serialize(fixture),
            [Row(other, 1), Row(target, 2), Row(target, 3) with { MatchedPositionId = other.Positions[0].Id },
                Row(target, 4) with { MatchedRuleId = null, MatchedPositionId = null }]);
        var pane = new AvaQuantityRunWindow(run, [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => { });
        var w = Window(fixture);
        try
        {
            w.SetQuantityContent(pane);
            w.Show(); w.ShowQuantityTab(); Pump(w);
            var grid = Visual<DataGrid>(pane).Single();
            grid.SelectedIndex = 0;
            var column = grid.Columns.Single(c => Equals(c.Header, "OZ"));
            UIElement Cell(int index) => column.GetCellContent(grid.Items[index]);
            void MouseDown(UIElement source, int count)
            {
                var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent };
                typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(args, count);
                source.RaiseEvent(args);
                Pump(w);
            }
            MouseDown(Visual<DataGridColumnHeader>(grid).First(h => Equals(h.Content, "OZ")), 2);
            MouseDown(grid, 2);
            MouseDown(Cell(1), 1);
            MouseDown(Cell(1), 3);
            MouseDown(Cell(2), 2);
            MouseDown(Cell(3), 2);
            Check(w.OwnedWindows.Count == 0, "Headers, background, other click counts and unresolvable provenance must never open an editor.");
            MouseDown(Cell(1), 2);
            var positionEditor = w.OwnedWindows.OfType<PositionEditorWindow>().SingleOrDefault();
            Check(positionEditor != null, "Double-clicking the realized quantity row must open the existing position editor.");
            var draft = Field<MappingPosition>(positionEditor!, "draft");
            Check(draft.Id == target.Positions[0].Id && draft.Quantity?.ConstantValue == 2,
                "A matching LV ID, text, OZ and Revit ID must not take precedence over the clicked rule and position IDs.");
            MouseDown(Cell(0), 2);
            Check(w.OwnedWindows.OfType<PositionEditorWindow>().Single() == positionEditor, "Only one position editor may be pending.");
            positionEditor!.Close(); Pump(w);
            Check(Field<TemplateEditor>(w, "editor").Document.Mappings[0].Positions[0].Quantity?.ConstantValue == 1,
                "Cancelling the row editor must not change its sibling mapping.");
            Console.WriteLine("PASS: realized quantity cell opens the exact existing mapping position, rejects false targets and opens only one editor.");
        }
        finally { pane.ClosePresentation(); w.Close(); }
    }

    private static void ThemeSelectorIsAtTopRight()
    {
        Check(ThemeService.Current == UiTheme.Light, "Default appearance must be Light.");
        var w = Window(new AvaTemplate());
        var old = ThemeService.Current;
        int saves = 0;
        ThemeService.Configure(() => old, _ => saves++);
        try
        {
            w.Show(); Pump(w);
            var selector = w.FindName("AvaThemeSelector") as ComboBox;
            Check(selector != null, "AVA editor lacks its top-right theme selector.");
            Check(selector!.SelectedItem is ComboBoxItem { Tag: UiTheme.Light }, "Theme selector must display the active Light theme.");
            var root = (DockPanel)w.Content;
            var top = selector.TranslatePoint(new Point(), root);
            Check(top.Y < 45 && top.X > root.ActualWidth / 2, "Theme selector must be at the top right.");
            selector.SelectedItem = selector.Items.OfType<ComboBoxItem>().Single(x => Equals(x.Tag, UiTheme.Dark));
            Pump(w);
            Check(ThemeService.Current == UiTheme.Dark && saves == 1, "AVA selector must apply and persist the theme once.");
            ThemeService.SetTheme(UiTheme.Light);
            w.Hide(); w.Show();
            Pump(w);
            Check(selector.SelectedItem is ComboBoxItem { Tag: UiTheme.Light }, "Theme selector must follow external theme changes.");
        }
        finally { ThemeService.Configure(() => old, _ => { }); w.Close(); }
    }

    private static void NewBgkIsCommittedAndRevealedThroughActiveFilter()
    {
        var t = Fixture();
        var w = Window(t);
        try
        {
            w.Show(); Tabs(w).SelectedIndex = 0; Pump(w);
            Field<TextBox>(w, "bgkCatalogSearch").Text = "not present";
            Click(w, "BGK hinzufügen…");
            var child = w.OwnedWindows.OfType<BgkEntryEditorWindow>().Single();
            Field<TextBox>(child, "key").Text = "03-05";
            Field<TextBox>(child, "description").Text = "New nested group";
            Field<TextBox>(child, "typeNumber").Text = "120";
            Field<TextBox>(child, "typeDescription").Text = "Added type";
            Click(child, "Übernehmen"); Pump(w);
            Check(Field<TemplateEditor>(w, "editor").Document.BgkCatalog.Entries.Any(e => e.Key == "03-05"),
                "Accept did not commit a new BGK to the actual catalog.");
            var tree = Field<TreeView>(w, "bgkCatalogTree");
            Check(tree.SelectedItem is TreeViewItem { Tag: CatalogTreeNode { SourceId: "03-05" } },
                "The accepted BGK is not selected/revealed through a stale search filter.");
            Check(Find(tree, "bgk:03").IsExpanded, "New nested BGK must expand its existing parent.");
            InViewport(tree, (TreeViewItem)tree.SelectedItem);
        }
        finally { w.Close(); }
    }

    private static void CatalogRowsUseCompactLeftPaddingAndKeepExpanders()
    {
        var fixture = Fixture();
        fixture.LvCatalog.Entries.Add(new("lv", "b", ["01", "001"], "01.001", "Service", "", "St"));
        var w = Window(fixture);
        try
        {
            w.Show();
            w.Width = 1400; // A capped, stretched header would center in the spare width.
            foreach (var (index, treeName) in new[] { (0, "bgkCatalogTree"), (1, "lvCatalogTree"), (2, "mappings") })
            {
                Tabs(w).SelectedIndex = index; Pump(w);
                var pane = (FrameworkElement)Tabs(w).SelectedContent;
                var tree = Field<TreeView>(w, treeName);
                var root = tree.Items.OfType<TreeViewItem>().First();
                double Left(TreeViewItem row) => ((FrameworkElement)row.Header).TranslatePoint(new Point(), pane).X;
                double rootLeft = Left(root);
                Check(rootLeft is >= 57 and <= 65, $"{treeName}: expected approximately 1 cm more left inset ({rootLeft} DIP).");
                var expander = (ToggleButton)root.Template.FindName("Expander", root);
                Check(expander.IsVisible && expander.ActualWidth >= 16, $"{treeName}: root lost its expander.");
                expander.IsChecked = false; Pump(w);
                Check(!root.IsExpanded, $"{treeName}: expander did not collapse its branch.");
                expander.IsChecked = true; Pump(w);
                var child = root.Items.OfType<TreeViewItem>().First();
                Check(root.IsExpanded && Left(child) - rootLeft is >= 18 and <= 22,
                    $"{treeName}: expander did not reveal the child at one indentation level.");
                if (treeName is "bgkCatalogTree" or "mappings")
                    Check(((TextBlock)root.Header).FontWeight == FontWeights.SemiBold && ((TextBlock)child.Header).FontWeight == FontWeights.SemiBold,
                        "BGK and type labels must have the same emphasis in the catalog and mappings.");
            }
        }
        finally { w.Close(); }
    }

    private static void CatalogMappingActionRevealsExactTypeWithMultipleRules()
    {
        var fixture = Fixture();
        fixture.BgkCatalog.Entries.Add(new("98", "Parent", "", [new("110", "Unrelated type")]));
        fixture.BgkCatalog.Entries.Add(new("98-01", "Target", "", [new("110", "Exact type")]));
        for (int i = 10; i < 98; i++) fixture.BgkCatalog.Entries.Add(new(i.ToString(), "Other " + i, "", []));
        fixture.LvCatalog.Entries.Add(new("lv", "b", ["01", "001"], "01.001", "Service", "", "St"));
        for (int i = 0; i < 2; i++)
            fixture.Mappings.Add(new() { BgkKey = "98-01", TypeNumber = "110", Positions = [new() { LvItemId = "lv" }] });
        var w = Window(fixture);
        try
        {
            w.Show(); Tabs(w).SelectedIndex = 2; Pump(w);
            var mappings = (TreeView)w.FindName("MappingsTree");
            var search = (TextBox)w.FindName("MappingSearch");
            search.Text = "Unrelated type"; Pump(w);
            Find(mappings, "bgk:98/typ:110").IsSelected = true;
            Tabs(w).SelectedIndex = 0; Pump(w);
            var catalog = Field<TreeView>(w, "bgkCatalogTree");
            Find(catalog, "bgk:98").IsExpanded = true;
            Find(catalog, "bgk:98-01").IsExpanded = true; Pump(w);
            Find(catalog, "typ:98-01:110").IsSelected = true;
            var action = (Button)w.FindName("BgkCatalogMappingButton");
            Check(action.IsEnabled, "Exact type must enable the catalog assignment action.");
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(w);
            var target = mappings.SelectedItem as TreeViewItem;
            Check(Tabs(w).SelectedIndex == 2 && search.Text == ""
                && target is { IsExpanded: true, Tag: MappingTreeNode { Kind: "Typ", BgkKey: "98-01", TypeNumber: "110" } }
                && target.Items.OfType<TreeViewItem>().Select(row => ((MappingTreeNode)row.Tag).Rule!.Id)
                    .SequenceEqual(fixture.Mappings.Select(rule => rule.Id))
                && w.OwnedWindows.Count == 0,
                "Multiple rules must reveal the exact expanded type through a stale filter without opening an arbitrary rule.");
            InViewport(mappings, target!);
        }
        finally { w.Close(); }
    }

    private static void CatalogMappingActionUsesInlineTypeChoiceForBgk()
    {
        var fixture = Fixture();
        fixture.BgkCatalog.Entries[0].Types.Add(new("120", "Other type"));
        fixture.LvCatalog.Entries.Add(new("lv", "b", ["01", "001"], "01.001", "Service", "", "St"));
        var w = Window(fixture);
        try
        {
            w.Show(); Tabs(w).SelectedIndex = 2; Pump(w);
            var mappings = (TreeView)w.FindName("MappingsTree");
            var search = (TextBox)w.FindName("MappingSearch");
            search.Text = "not present";
            Tabs(w).SelectedIndex = 0; Pump(w);
            var catalog = Field<TreeView>(w, "bgkCatalogTree");
            Find(catalog, "bgk:03").IsSelected = true;
            var action = (Button)w.FindName("BgkCatalogMappingButton");
            Check(action.IsEnabled, "BGK without a selected type must enable the catalog assignment action.");
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(w);
            var child = w.OwnedWindows.OfType<MappingEditorWindow>().Single();
            var typeChoice = Visual<ComboBox>(child).Single();
            Check(typeChoice.SelectedItem == null && typeChoice.Items.Count == 2,
                "New assignment must offer only the selected BGK's own types and not guess one.");
            Check(Tabs(w).SelectedIndex == 2 && search.Text == ""
                && mappings.SelectedItem is TreeViewItem { Tag: MappingTreeNode { Kind: "BGK", BgkKey: "03", TypeNumber: null } },
                "BGK-only catalog action must reveal the exact BGK before editing.");
            typeChoice.SelectedIndex = 1;
            child.UpsertPosition(new() { LvItemId = "lv" });
            Click(child, "Zuordnung übernehmen"); Pump(w);
            var saved = Field<TemplateEditor>(w, "editor").Document.Mappings.Single();
            Check(saved is { BgkKey: "03", TypeNumber: "120" }
                && mappings.SelectedItem is TreeViewItem { Tag: MappingTreeNode { Kind: "Zuordnung", Rule: { } rule } } && rule.Id == saved.Id,
                "Accepting the existing workflow must commit the selected type and reveal the exact rule.");
            InViewport(mappings, (TreeViewItem)mappings.SelectedItem);
        }
        finally { w.Close(); }
    }

    private static void CatalogTypesAreSortedAfterAdding()
    {
        var t = Fixture();
        t.BgkCatalog.Entries[0] = t.BgkCatalog.Entries[0] with { Types = [new("120", "Later"), new("110", "Earlier")] };
        var types = CatalogTreeModel.BuildBgk(t).Single(n => n.SourceId == "03").Children
            .Where(n => n.Key.StartsWith("typ:", StringComparison.Ordinal)).Select(n => n.SourceId);
        Check(types.SequenceEqual(["110", "120"]), "BGK types must be sorted by their exact keys, not appended in creation order.");
    }

    private static void LvActionsUsePlainNames()
    {
        var w = Window(Fixture());
        try
        {
            w.Show(); Tabs(w).SelectedIndex = 1; Pump(w);
            foreach (var (name, label) in new[]
            {
                ("LvTitleAdd", "Titel hinzufügen…"), ("LvSupplementAdd", "Position hinzufügen…"),
                ("LvTitleEdit", "Titel bearbeiten…"), ("LvTitleRemove", "Titel löschen…"),
                ("LvSupplementEdit", "Position bearbeiten…"), ("LvSupplementRemove", "Position löschen…"),
                ("LvSupplementDuplicate", "Position duplizieren…"),
                ("LvSupplementUp", "↑"), ("LvSupplementDown", "↓")
            }) Check(w.FindName(name) is Button b && Equals(b.Content, label), "Wrong LV action caption: " + name);
            foreach (var (name, label) in new[]
            {
                ("LvSupplementUp", "LV-Position nach oben"), ("LvSupplementDown", "LV-Position nach unten")
            })
            {
                var button = (Button)w.FindName(name);
                var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(button);
                Check(peer.GetName() == label, "Wrong accessible name for " + name + ": " + peer.GetName());
            }
            var groups = Visual<DockPanel>(w).Where(group => group.Name.StartsWith("LvActions", StringComparison.Ordinal))
                .ToDictionary(group => group.Name);
            Check(groups.ContainsKey("LvActionsFiles") && groups.ContainsKey("LvActionsTitles") && groups.ContainsKey("LvActionsPositions"),
                "LV toolbar must separate file transfer, title edits, and position edits.");
            Check(groups["LvActionsFiles"].Children.OfType<TextBlock>().Any(label => label.Text == "LV-Dateien")
                && groups["LvActionsTitles"].Children.OfType<TextBlock>().Any(label => label.Text == "LV-Titel")
                && groups["LvActionsPositions"].Children.OfType<TextBlock>().Any(label => label.Text == "LV-Positionen")
                && Visual<Button>(groups["LvActionsFiles"]).Select(button => button.Name).SequenceEqual(
                    ["LvImportSource", "LvImportSupplements", "LvExportSupplements", "LvExportComplete"])
                && Visual<Button>(groups["LvActionsTitles"]).Count() == 3
                && Visual<Button>(groups["LvActionsPositions"]).Count() == 6,
                "LV title and position actions must be grouped with their related operations.");
            var tree = Field<TreeView>(w, "lvCatalogTree");
            var editPosition = (Button)w.FindName("LvSupplementEdit");
            var duplicatePosition = (Button)w.FindName("LvSupplementDuplicate");
            var editLocation = editPosition.TranslatePoint(new Point(), groups["LvActionsPositions"]);
            var duplicateLocation = duplicatePosition.TranslatePoint(new Point(), groups["LvActionsPositions"]);
            Check(duplicateLocation.X >= editLocation.X + editPosition.ActualWidth && Math.Abs(duplicateLocation.Y - editLocation.Y) < 1,
                "Position duplizieren must render directly right of Position bearbeiten at minimum window width.");
            Check(tree.ActualHeight > 100, $"Grouped toolbar must leave a usable LV tree at minimum window size: {tree.ActualWidth}x{tree.ActualHeight}.");
        }
        finally { w.Close(); }
    }

    private static void WorkTabHeadersAreLargeAndBoldAtMinimumWidth()
    {
        var oldTheme = ThemeService.Current;
        var w = Window(Fixture());
        try
        {
            w.Width = w.MinWidth; w.Height = w.MinHeight;
            w.Show(); Pump(w);
            var tabs = Tabs(w);
            var items = tabs.Items.Cast<TabItem>().ToArray();
            Check(items.Select(tab => tab.Header).SequenceEqual(
                new[] { "BGK-Katalog", "LV-Katalog", "Zuordnungen", "Mengenermittlung" }),
                "The four work tabs must keep their exact string headers and order.");
            var bodySize = (double)w.FindResource("FontSize.Body");
            var headingSize = (double)w.FindResource("FontSize.Heading");
            var family = (FontFamily)w.FindResource("Font.Family");
            foreach (var theme in new[] { UiTheme.Light, UiTheme.Dark })
            {
                ThemeService.SetTheme(theme);
                foreach (var selected in items)
                {
                    tabs.SelectedItem = selected; Pump(w);
                    var body = (FrameworkElement)tabs.SelectedContent;
                    Check(body.IsVisible && TextElement.GetFontSize(body) == bodySize
                        && TextElement.GetFontWeight(body) == FontWeights.Normal,
                        $"'{selected.Header}' selected content must keep its normal body typography in {theme}.");
                    double right = 0;
                    foreach (var item in items)
                    {
                        var label = Visual<TextBlock>(item).Single(text => Equals(text.Text, item.Header));
                        var state = $"{theme}, {(item.IsSelected ? "selected" : "unselected")}, '{item.Header}'";
                        Check(label.FontSize == headingSize && label.FontWeight == FontWeights.Bold && Equals(label.FontFamily, family),
                            $"{state}: expected rendered {family} {headingSize} DIP Bold; got {label.FontFamily} {label.FontSize} DIP {label.FontWeight}.");
                        Check(Equals(label.Foreground, w.FindResource("Brush.TextPrimary")), $"{state}: header must keep the theme foreground.");
                        var bounds = label.TransformToAncestor(tabs).TransformBounds(new Rect(label.RenderSize));
                        Check(label.IsVisible && label.ActualWidth >= label.DesiredSize.Width - 1
                            && bounds.Left >= right - 1 && bounds.Right <= tabs.ActualWidth + 1,
                            $"{state}: the header must fit in order without clipping at minimum width.");
                        right = bounds.Right;
                    }
                }
            }
        }
        finally { w.Close(); ThemeService.SetTheme(oldTheme); }
    }

    private static void TemplateButtonStylesReserveRedForDestructiveActions()
    {
        var remainingDangerActions = new HashSet<string>
        {
            "BGK / Typ entfernen…", "BGK-Daten löschen", "Titel löschen…", "Position löschen…", "Zuordnung löschen"
        };
        var w = Window(Fixture());
        try
        {
            w.Show(); Pump(w);
            var buttons = Visual<Button>(w).ToArray();
            var captions = buttons.Select(b => b.Content?.ToString()).ToArray();
            Check(new[] { "Öffnen…", "Speichern", "Speichern unter…" }.All(captions.Contains)
                && !captions.Any(caption => caption is "AVA-Vorlage importieren…" or "AVA-Vorlage exportieren…"),
                "Only ordinary open and save actions must be offered for template files.");
            Check(Tabs(w).Items.Cast<TabItem>().Select(tab => tab.Header).SequenceEqual(
                new[] { "BGK-Katalog", "LV-Katalog", "Zuordnungen", "Mengenermittlung" }),
                "Only the four unnumbered work tabs must remain.");
            var outlineStyle = w.FindResource("OutlineButton");
            var dangerStyle = w.FindResource("DangerButton");
            var accent = w.FindResource("Brush.Accent");
            var error = w.FindResource("Brush.Error");
            var seen = new HashSet<Button>();
            var tabs = Tabs(w);
            for (int i = 0; i < tabs.Items.Count; i++)
            {
                tabs.SelectedIndex = i; Pump(w);
                foreach (var button in Visual<Button>(w).Where(b => b.Content is string && seen.Add(b)))
                {
                    var caption = (string)button.Content;
                    bool destructive = remainingDangerActions.Remove(caption);
                    var expectedBorder = destructive ? error
                        : button.Name == "ShowValidation" && !Equals(button.Content, "Validierung") ? w.FindResource("Brush.Warning")
                        : button.IsEnabled ? accent : w.FindResource("Brush.Border");
                    Check(ReferenceEquals(button.Style, destructive ? dangerStyle : outlineStyle)
                        && Equals(button.BorderBrush, expectedBorder),
                        $"'{caption}' must use the {(destructive ? "danger" : "blue outline")} style and palette.");
                    Check(destructive ? button.ReadLocalValue(FrameworkElement.StyleProperty) != DependencyProperty.UnsetValue
                        : button.ReadLocalValue(FrameworkElement.StyleProperty) == DependencyProperty.UnsetValue,
                        $"'{caption}' must use {(destructive ? "an explicit" : "the implicit")} button style.");
                }
            }
            Check(remainingDangerActions.Count == 0, "Destructive actions missing: " + string.Join(", ", remainingDangerActions));
            foreach (var (name, title) in new[] { ("ShowValidation", "Validierung"), ("ShowProfile", "Profil / Prüfumfang"),
                ("ShowParameterCatalog", "Parameter-Katalog"), ("ShowChecklist", "Abgeleitete Prüfliste") })
            {
                var button = (Button)w.FindName(name);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var owned = w.OwnedWindows.Cast<Window>().Single();
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(w.OwnedWindows.Cast<Window>().Single() == owned && owned.IsVisible && owned.Title == title,
                    "Each auxiliary area must open exactly one modeless owned window.");
                owned.Close();
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(w.OwnedWindows.Cast<Window>().Single() != owned, "A closed auxiliary area must reopen with its content.");
                w.OwnedWindows.Cast<Window>().Single().Close();
            }
        }
        finally { w.Close(); }
    }

    private static void ValidationShowsReadableWarningsAtMinimumSize()
    {
        var fixture = Fixture();
        fixture.BgkCatalog.Entries.Add(new("44-65", "Duplicate fixture", "", [new("130", "Type")]));
        fixture.BgkCatalog.Entries.Add(new("09-20", "Overlap fixture", "", [new("550", "Type")]));
        fixture.LvCatalog.Entries.Add(new("pos-a", "b", ["01", "001"], "01.001", "Beton", "", "m³"));
        fixture.LvCatalog.Entries.Add(new("pos-b", "b", ["01", "002"], "01.002", "Schalung", "", "m²"));
        MappingRule Rule(string bgk, string type, string item, string unit, ParameterScope scope, bool value) => new()
        {
            BgkKey = bgk, TypeNumber = type,
            Conditions = [new() { Source = new() { Kind = ParameterKind.ByName, Name = "Freigabe", Spec = "YESNO", Scope = scope },
                Operand = OperandKind.Boolean, Boolean = value }],
            Positions = [new() { LvItemId = item, Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 1, Unit = unit } }]
        };
        var exactA = Rule("44-65", "130", "pos-a", "m³", ParameterScope.Instance, true);
        var exactB = Rule("44-65", "130", "pos-a", "m³", ParameterScope.Instance, true);
        var possibleA = Rule("09-20", "550", "pos-a", "m³", ParameterScope.Instance, true);
        var possibleB = Rule("09-20", "550", "pos-b", "m²", ParameterScope.Type, false);
        fixture.Mappings.AddRange([exactA, exactB, possibleA, possibleB]);
        var w = Window(fixture);
        try
        {
            w.Width = w.MinWidth; w.Height = w.MinHeight;
            w.Show(); Pump(w);
            var validationButton = (Button)w.FindName("ShowValidation");
            Check(Equals(validationButton.Content, "Validierung (2)") && Equals(validationButton.BorderBrush, w.FindResource("Brush.Warning")),
                "Diagnostic counts and the amber border must be visible before opening the window.");
            validationButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var validation = w.OwnedWindows.Cast<Window>().Single();
            validation.Width = validation.MinWidth; validation.Height = w.MinHeight; Pump(validation);
            var grid = Visual<DataGrid>(validation).Single();
            var details = (TextBox)w.FindName("ValidationDetails");
            var editor = Field<TemplateEditor>(w, "editor");
            string before = TemplateJson.Serialize(editor.Document);
            var findings = grid.Items.Cast<Diagnostic>().ToArray();
            Check(findings.Length == 2 && findings.All(d => d.Code == "MULTIPLE_RULES"), "Fixture must produce only the two overlap findings.");

            void Expect(string bgk, string type, string title, MappingRule first, MappingRule second, string conditionB, string positionB)
            {
                var finding = findings.Single(d => d.Path == $"({bgk}, {type})");
                grid.SelectedItem = finding; Pump(validation);
                var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(finding);
                var visible = Visual<DataGridCell>(row).SelectMany(Visual<TextBlock>).ToArray();
                var summary = visible.SingleOrDefault(text => text.Text.StartsWith(title, StringComparison.Ordinal));
                Check(visible.Any(text => text.Text == "Warnung") && visible.Any(text => text.Text == finding.Path)
                    && visible.All(text => text.Text != "MULTIPLE_RULES"), "Validation rows must show German warning labels and the affected BGK/type, not the technical code.");
                Check(summary is { TextWrapping: TextWrapping.Wrap, IsVisible: true }
                    && summary.TranslatePoint(new Point(), grid).X + summary.ActualWidth <= grid.ActualWidth + 1,
                    "Readable diagnosis summary does not fit the grid viewport at minimum window width.");
                Check(details.IsReadOnly && details.TextWrapping == TextWrapping.Wrap && details.ActualHeight >= 150
                    && details.VerticalScrollBarVisibility == ScrollBarVisibility.Auto, "Full diagnosis needs a usable selectable, wrapped and scrollable pane.");
                details.SelectAll();
                Check(details.SelectedText == finding.Message && details.Text.StartsWith(title, StringComparison.Ordinal), "The complete diagnosis must be selectable without opening another window.");
                var firstStart = details.Text.IndexOf(first.Id.ToString(), StringComparison.Ordinal);
                var secondStart = details.Text.IndexOf(second.Id.ToString(), StringComparison.Ordinal);
                Check(firstStart >= 0 && secondStart > firstStart, "Details must name the exact first and second rule IDs in order.");
                var firstBlock = details.Text[firstStart..secondStart];
                var secondBlock = details.Text[secondStart..];
                Check(firstBlock.Contains("Freigabe (Instanz) = Ja") && firstBlock.Contains("OZ 01.001 – Beton (m³)")
                    && secondBlock.Contains(conditionB) && secondBlock.Contains(positionB), "Each rule must identify its own conditions and LV positions.");
                Check(details.Text.Contains("je LV-Position addiert") && details.Text.Contains("keine Priorität"), "Details must explain the additive consequence rather than a priority or else rule.");
            }
            Expect("44-65", "130", "Exaktes Duplikat", exactA, exactB, "Freigabe (Instanz) = Ja", "OZ 01.001 – Beton (m³)");
            Expect("09-20", "550", "Mögliche Überlappung", possibleA, possibleB, "Freigabe (Typ) = Nein", "OZ 01.002 – Schalung (m²)");
            Check(before == TemplateJson.Serialize(editor.Document), "Displaying and selecting findings must not change user rules.");
        }
        finally { w.Close(); }
    }

    private static void MappingMoveButtonsUseAccessibleArrows()
    {
        var w = Window(Fixture());
        try
        {
            w.Show(); Tabs(w).SelectedIndex = 2; Pump(w);
            foreach (var (name, glyph, actionName) in new[]
            {
                ("MoveMappingUp", "↑", "Zuordnung nach oben"),
                ("MoveMappingDown", "↓", "Zuordnung nach unten")
            })
            {
                var button = (Button)w.FindName(name);
                Check(button.IsVisible && Equals(button.Content, glyph), $"{name} must show the '{glyph}' arrow.");
                var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(button);
                Check(peer.GetName() == actionName && Equals(button.ToolTip, actionName),
                    $"{name} must expose '{actionName}' as its accessible name and tooltip.");
            }
        }
        finally { w.Close(); }
    }

    private static void MappingConditionLabelsShowSavedScope()
    {
        var fixture = Fixture();
        fixture.LvCatalog.Entries.Add(new("lv", "b", ["01"], "01", "Service", "", "St"));
        RuleCondition Condition(string name, ParameterScope scope) => new()
        {
            Source = new() { Kind = ParameterKind.ByName, Name = name, Scope = scope, Spec = "YESNO" },
            Operand = OperandKind.Boolean, Boolean = true
        };
        var rule = new MappingRule
        {
            BgkKey = "03", TypeNumber = "110", Positions = [new() { LvItemId = "lv" }],
            Conditions = [Condition("Typ-Schalter", ParameterScope.Instance), Condition("Instanz-Schalter", ParameterScope.Type),
                Condition("Gleichnamig", ParameterScope.Instance), Condition("Gleichnamig", ParameterScope.Type)]
        };
        fixture.Mappings.Add(rule);
        var w = Window(fixture);
        try
        {
            w.Show(); Tabs(w).SelectedIndex = 2; Pump(w);
            ((Button)w.FindName("MappingExpandAll")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(w);
            var row = Find(Field<TreeView>(w, "mappings"), "rule:" + rule.Id);
            var label = ((TextBlock)row.Header).Text;
            Check(row.IsVisible && new[] { "Typ-Schalter (Instanz)", "Instanz-Schalter (Typ)", "Gleichnamig (Instanz)", "Gleichnamig (Typ)" }
                .All(label.Contains), "Zuordnungen must put each saved scope immediately after its parameter name. Got: " + label);
        }
        finally { w.Close(); }
    }

    private static void MappingSearchFiltersExactPaths()
    {
        var fixture = Fixture();
        fixture.LvCatalog.Entries.AddRange([new("target", "b", ["01"], "01", "Dichtungsbahn", "", "m²"),
            new("sibling", "b", ["02"], "02", "Verschraubung", "", "St")]);
        fixture.Mappings.Add(new() { BgkKey = "03", TypeNumber = "110", Positions = [new() { LvItemId = "target" }, new() { LvItemId = "sibling" }] });
        var rule = fixture.Mappings.Single();
        string targetKey = "position:" + rule.Id + ":" + rule.Positions[0].Id;
        string siblingKey = "position:" + rule.Id + ":" + rule.Positions[1].Id;
        var w = Window(fixture);
        try
        {
            w.Show(); Tabs(w).SelectedIndex = 2; Pump(w);
            var search = w.FindName("MappingSearch") as TextBox;
            Check(search?.Parent is DockPanel row && row.Children.OfType<TextBlock>().Any(label => label.Text == "Zuordnungen durchsuchen")
                && System.Windows.Automation.AutomationProperties.GetName(search) == "Zuordnungen durchsuchen"
                && w.FindName("MappingExpandAll") is Button expand && expand.Parent is WrapPanel controls && ReferenceEquals(controls.Parent, row),
                "Zuordnungen must have an accessible search field beside the expand controls, like the catalogs");
            var tree = (TreeView)w.FindName("MappingsTree");
            var editor = Field<TemplateEditor>(w, "editor");
            string before = TemplateJson.Serialize(editor.Document);
            Check(!Find(tree, "bgk:03").IsExpanded, "Unfiltered mapping tree starts collapsed");
            search!.Text = "  THIRD   110 dichtungsBAHN "; Pump(w);
            var target = Find(tree, targetKey);
            Check(target.IsVisible && Find(tree, "bgk:03/typ:110").IsExpanded && Rows(tree).Count() == 4,
                "Search terms must match case-insensitively across ancestors and show only the exact path to the match");
            search.Text = "third verschraubung"; Pump(w);
            Check(Find(tree, siblingKey).IsVisible && !Rows(tree).Any(item => ((MappingTreeNode)item.Tag).Key == targetKey),
                "Changing the search must filter from the complete mapping tree, not the previous results");
            search.Text = "kein Treffer"; Pump(w);
            Check(tree.Items.Count == 0, "An unmatched search must show no stale rows");
            search.Clear(); Pump(w);
            Check(!Find(tree, "bgk:03").IsExpanded && Rows(tree).Count() == 7,
                "Clearing search must restore all rows and the prior unfiltered expansion state");
            search.Text = "kein Treffer"; Pump(w);
            w.RefreshMappings("rule:" + rule.Id, reveal: true); Pump(w);
            Check(search.Text == "" && tree.SelectedItem is TreeViewItem { Tag: MappingTreeNode node } && node.Rule?.Id == rule.Id,
                "Revealing a committed rule must not leave it hidden under an incompatible query");
            Check(TemplateJson.Serialize(editor.Document) == before, "Filtering and revealing must not rewrite mappings or catalogs");
        }
        finally { w.Close(); }
    }

    private static void OnlyBgkCatalogSourceRowIsRemoved()
    {
        var fixture = Fixture();
        var bgkStamp = new SourceStamp("bgk-fixture.xml", "BGK XML", new string('A', 64));
        fixture.BgkCatalog = fixture.BgkCatalog with { Source = bgkStamp };
        fixture.LvCatalog = fixture.LvCatalog with { Source = new("lv-fixture.x82", "GAEB", new string('B', 64)) };
        fixture.ParameterCatalog = fixture.ParameterCatalog with { Source = new("parameter-fixture.txt", "Revit TXT", new string('C', 64)) };
        var w = Window(fixture);
        try
        {
            w.Width = w.MinWidth; w.Height = w.MinHeight;
            w.Show(); Pump(w);
            ((Button)w.FindName("ShowProfile")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var profile = w.OwnedWindows.Cast<Window>().Single();
            Pump(profile);
            Check(Visual<TextBlock>(profile).Any(text => text.Text.StartsWith("Profil-ID: ", StringComparison.Ordinal))
                && Visual<Button>(profile).Any(button => Equals(button.Content, "BGK-Identifikationsquelle bearbeiten…"))
                && Visual<Button>(profile).Any(button => Equals(button.Content, "Typnummer-Identifikationsquelle bearbeiten…")),
                "Profile identity and identification sources must stay visible.");

            profile.Close(); Tabs(w).SelectedIndex = 0; Pump(w);
            Check(!Visual<TextBlock>(w).Any(text => text.Text.Contains("BGK-Quelle", StringComparison.Ordinal)
                || text.Text.Contains(bgkStamp.FileName, StringComparison.Ordinal)), "The BGK catalog source row must not be visible.");
            Check(w.FindName("CatalogTree") is TreeView { ActualHeight: > 100 }, "BGK catalog must retain a usable minimum-size viewport.");
            Check(Field<TemplateEditor>(w, "editor").Document.BgkCatalog.Source == bgkStamp,
                "Removing the display row must not remove the persisted source stamp.");

            Tabs(w).SelectedIndex = 1; Pump(w);
            Check(Visual<TextBlock>(w).Any(text => text.Text.StartsWith("LV-Quelle:", StringComparison.Ordinal)
                && text.Text.Contains("lv-fixture.x82", StringComparison.Ordinal)), "The LV source row must stay visible.");
            ((Button)w.FindName("ShowParameterCatalog")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var parameters = w.OwnedWindows.Cast<Window>().Single(); Pump(parameters);
            Check(Visual<TextBlock>(parameters).Any(text => text.Text.StartsWith("Parameter-Quelle:", StringComparison.Ordinal)
                && text.Text.Contains("parameter-fixture.txt", StringComparison.Ordinal)), "The parameter source row must stay visible.");
        }
        finally { w.Close(); }
    }

    private static void LvPriceLabelsDistinguishMissingFromZero()
    {
        var missing = new LvEntry("missing", "b", ["01"], "01", "Missing", "", "St");
        var zero = missing with { Id = "zero", NumberParts = ["02"], Ordinal = "02", Text = "Zero", UnitPrice = 0m };
        var priced = missing with { Id = "priced", NumberParts = ["03"], Ordinal = "03", Text = "Priced", UnitPrice = 12.5m };
        Check(LvPositionDisplay.Heading(missing) == "01 Missing (0,00 €/St; EP fehlt)", "The fallback amount must be explicitly marked as a missing EP.");
        Check(LvPositionDisplay.Heading(zero) == "02 Zero (0,00 €/St)", "An explicit zero EP must remain visibly zero.");
        Check(LvPositionDisplay.Heading(priced) == "03 Priced (12,50 €/St)", "A positive EP must retain its localized price display.");
    }

    private static void DuplicateMappingIsRevealed()
    {
        var t = Fixture();
        t.LvCatalog.Entries.Add(new("lv", "b", ["01"], "01", "Service", "", "St"));
        var source = new MappingRule { BgkKey = "03", TypeNumber = "110", Positions = [new() { LvItemId = "lv" }] };
        t.Mappings.Add(source);
        var w = Window(t);
        try
        {
            w.Show(); Tabs(w).SelectedIndex = 2; Pump(w);
            var tree = Field<TreeView>(w, "mappings");
            Find(tree, "bgk:03").IsExpanded = true;
            Find(tree, "bgk:03/typ:110").IsExpanded = true;
            var row = Find(tree, "rule:" + source.Id); row.IsSelected = true;
            Pump(w);
            Click(w, "Zuordnung duplizieren"); Pump(w);
            var clone = Field<TemplateEditor>(w, "editor").Document.Mappings.Single(m => m.Id != source.Id);
            Check(tree.SelectedItem is TreeViewItem { Tag: MappingTreeNode node } && node.Rule?.Id == clone.Id,
                "Duplicate must select the exact newly created mapping.");
            InViewport(tree, (TreeViewItem)tree.SelectedItem);
            Check(ReferenceEquals(FocusManager.GetFocusedElement(w), tree.SelectedItem), "Duplicate must focus its visible row.");
        }
        finally { w.Close(); }
    }

    private static void SavedScrollSnapshotRestoresBothOffsets()
    {
        var method = typeof(EditorUi).GetMethod("RememberTreeScroll", BindingFlags.Static | BindingFlags.NonPublic);
        Check(method != null, "Tree actions need an explicit reusable scroll snapshot.");
        var tree = new TreeView();
        for (int i = 0; i < 80; i++) tree.Items.Add(new TreeViewItem { Header = new string('W', 200) + i });
        var host = new Window { Content = tree, Width = 400, Height = 300, ShowInTaskbar = false };
        ThemeService.Apply(host);
        try
        {
            host.Show(); Pump(host);
            var scroll = Visual<ScrollViewer>(tree).First();
            scroll.ScrollToVerticalOffset(20); scroll.ScrollToHorizontalOffset(100); Pump(host);
            var top = scroll.VerticalOffset; var left = scroll.HorizontalOffset;
            Check(top > 0 && left > 0, "Scroll snapshot fixture must scroll on both axes.");
            var restore = (Action)method!.Invoke(null, [tree])!;
            scroll.ScrollToTop(); scroll.ScrollToLeftEnd(); Pump(host);
            restore(); Pump(host);
            Check(Math.Abs(scroll.VerticalOffset - top) < .6 && Math.Abs(scroll.HorizontalOffset - left) < .6,
                "Saved tree scroll must restore the captured offsets, not the current offsets.");
        }
        finally { host.Close(); }
    }

    private static void RefreshKeepsCatalogViewport()
    {
        var t = Fixture();
        for (int i = 10; i < 150; i++)
        {
            t.BgkCatalog.Entries.Add(new(i.ToString("000"), "Long BGK entry " + i, "", [new("110", "Type")]));
            t.LvCatalog.Entries.Add(new("lv" + i, "b", [i.ToString("000")], i.ToString("000"), "Long LV position " + i, "", "St"));
        }
        var w = Window(t);
        try
        {
            w.Show();
            foreach (var (index, field) in new[] { (0, "bgkCatalogTree"), (1, "lvCatalogTree"), (2, "mappings") })
            {
                Tabs(w).SelectedIndex = index; Pump(w);
                var tree = Field<TreeView>(w, field);
                tree.Items.OfType<TreeViewItem>().First().IsExpanded = true;
                Pump(w);
                var scroll = Visual<ScrollViewer>(tree).First();
                scroll.ScrollToVerticalOffset(Math.Min(60, scroll.ScrollableHeight / 2)); Pump(w);
                var visibleSelection = Rows(tree).First(row => AvaTreeNavigation.Identity(row).Equals(VisibleAnchor(tree).Identity));
                visibleSelection.IsSelected = true;
                visibleSelection.Focus();
                Pump(w);
                double before = scroll.VerticalOffset;
                Check(before > 0, "Fixture must have a nonzero scroll position: " + field);
                typeof(AvaTemplateWindow).GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null);
                Pump(w);
                Check(Math.Abs(scroll.VerticalOffset - before) < 0.6,
                    $"Refresh changed {field} viewport from {before} to {scroll.VerticalOffset}.");
            }
        }
        finally { w.Close(); }
    }

    private static void RefreshKeepsInactiveCatalogViewport()
    {
        var t = Fixture();
        string wideLabel = new('W', 220);
        for (int i = 10; i < 150; i++)
        {
            t.BgkCatalog.Entries.Add(new(i.ToString("000"), wideLabel + i, "", [new("110", "Type")]));
            t.LvCatalog.Entries.Add(new("lv" + i, "b", [i.ToString("000")], i.ToString("000"), wideLabel + i, "", "St"));
        }
        var w = Window(t);
        try
        {
            w.Show();
            foreach (var (index, other, field) in new[] { (0, 1, "bgkCatalogTree"), (1, 0, "lvCatalogTree") })
            {
                Tabs(w).SelectedIndex = index; Pump(w);
                var tree = Field<TreeView>(w, field);
                tree.MaxWidth = 850; // The unified window is wider than the wrapped catalog headers.
                var row = tree.Items.OfType<TreeViewItem>().First();
                row.IsExpanded = true;
                Pump(w);
                var scroll = Visual<ScrollViewer>(tree).First();
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight / 2);
                Pump(w);
                var anchor = VisibleAnchor(tree).Identity;
                var selected = Rows(tree).First(item => AvaTreeNavigation.Identity(item).Equals(anchor));
                var selectedKey = ((CatalogTreeNode)selected.Tag).Key;
                selected.IsSelected = true;
                EditorUi.RevealTreeRow(tree, selected);
                Pump(w);
                // Keep the selected row in the viewport while testing both offsets.
                scroll.ScrollToHorizontalOffset(Math.Min(50, scroll.ScrollableWidth / 2)); Pump(w);
                double top = scroll.VerticalOffset, left = scroll.HorizontalOffset;
                Check(top > 0 && left > 0, $"Inactive-tab fixture must scroll on both axes: {field} ({top}, {left}).");
                InViewport(tree, selected);
                Tabs(w).SelectedIndex = other; Pump(w);
                Tabs(w).SelectedIndex = index; Pump(w);
                CheckViewport("Tab switch alone");
                Tabs(w).SelectedIndex = other; Pump(w);
                typeof(AvaTemplateWindow).GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null);
                Pump(w);
                Tabs(w).SelectedIndex = index; Pump(w);
                CheckViewport("Inactive refresh");

                void CheckViewport(string operation)
                {
                    var restored = Visual<ScrollViewer>(tree).First();
                    Check(Math.Abs(restored.VerticalOffset - top) < .6 && Math.Abs(restored.HorizontalOffset - left) < .6
                        && tree.SelectedItem is TreeViewItem { Tag: CatalogTreeNode node } && node.Key == selectedKey
                        && tree.Items.OfType<TreeViewItem>().First().IsExpanded,
                        $"{operation} changed {field} offsets, selection or expansion: ({top}, {left}) -> ({restored.VerticalOffset}, {restored.HorizontalOffset}).");
                }
            }
        }
        finally { w.Close(); }
    }

    private static void RepeatedBgkEditReturnsKeyboardAndViewport()
    {
        var t = Fixture();
        for (int i = 10; i < 120; i++)
            t.BgkCatalog.Entries.Add(new(i.ToString("000"), new string('W', 220), "", [new("110", "Type " + i)]));
        var w = Window(t);
        try
        {
            w.Show(); Tabs(w).SelectedIndex = 0; Pump(w);
            var tree = Field<TreeView>(w, "bgkCatalogTree");
            var button = Visual<Button>(w).Single(b => Equals(b.Content, "BGK bearbeiten…"));
            tree.MaxWidth = 850;
            Find(tree, "bgk:042").IsExpanded = true;
            var row = Find(tree, "typ:042:110");
            row.IsSelected = true;
            EditorUi.RevealTreeRow(tree, row); Pump(w);
            var scroll = Visual<ScrollViewer>(tree).First();
            scroll.ScrollToHorizontalOffset(45); Pump(w);
            double top = scroll.VerticalOffset, left = scroll.HorizontalOffset;
            Check(top > 0 && left > 0, "BGK edit fixture must scroll on both axes.");
            Check(ReferenceEquals(Keyboard.FocusedElement, row), "BGK fixture did not acquire actual keyboard focus.");
            InViewport(tree, row);

            double selectedTop = RowTop(tree, row);
            double unchangedOffset = top;
            for (int i = 0; i < 3; i++)
            {
                Check(button.Focus(), "BGK edit button did not receive keyboard focus.");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var child = w.OwnedWindows.OfType<BgkEntryEditorWindow>().Single();
                Pump(child);
                Check(Keyboard.FocusedElement is DependencyObject childFocus && System.Windows.Window.GetWindow(childFocus) == child,
                    "Focus was stolen from the open BGK editor.");
                if (i == 1) child.Close();
                else Click(child, "Übernehmen");
                Pump(w);
                row = Find(tree, "typ:042:110");
                scroll = Visual<ScrollViewer>(tree).First();
                Check(ReferenceEquals(tree.SelectedItem, row) && Find(tree, "bgk:042").IsExpanded,
                    "BGK edit lost the exact selected type or its expanded parent.");
                try { InViewport(tree, row); }
                catch (Exception ex)
                {
                    throw new Exception($"After BGK edit {i}, offsets=({scroll.VerticalOffset},{scroll.HorizontalOffset}); "
                        + $"selected row {AvaTreeNavigation.Identity(row)} was at {selectedTop}.", ex);
                }
                double restoredTop = RowTop(tree, row);
                Check(Math.Abs(restoredTop - selectedTop) < .6,
                    $"BGK edit moved selected row from viewport Y={selectedTop} to Y={restoredTop}.");
                if (i == 1)
                    Check(Math.Abs(scroll.VerticalOffset - unchangedOffset) < .6,
                        $"Canceled BGK edit changed the unchanged viewport offset: {unchangedOffset} -> {scroll.VerticalOffset}.");
                selectedTop = restoredTop;
                unchangedOffset = scroll.VerticalOffset;
                var focused = Keyboard.FocusedElement as DependencyObject;
                string focusInfo = focused == null ? "<none>" : $"{focused.GetType().FullName}; name={(focused as FrameworkElement)?.Name}; window={System.Windows.Window.GetWindow(focused)?.Title}";
                Check(ReferenceEquals(focused, row), $"BGK edit return {i} did not focus the selected row; current={focusInfo}; ownerFocus={FocusManager.GetFocusedElement(w)?.GetType().FullName}; ownerActive={w.IsActive}; rowVisible={row.IsVisible}; rowEnabled={row.IsEnabled}; rowFocusable={row.Focusable}; ownerContentEnabled={((UIElement)w.Content).IsEnabled}.");
            }
        }
        finally { w.Close(); }
    }

    private static void ChangedRowHeightKeepsSelectedRowVisible()
    {
        var t = Fixture();
        for (int i = 10; i < 100; i++)
            t.BgkCatalog.Entries.Add(new(i.ToString("000"), "Compact " + i, "", [new("110", "Type " + i)]));
        var w = Window(t);
        try
        {
            w.Show(); Tabs(w).SelectedIndex = 0; Pump(w);
            var tree = Field<TreeView>(w, "bgkCatalogTree");
            var target = Find(tree, "bgk:042");
            target.IsSelected = true;
            EditorUi.RevealTreeRow(tree, target); Pump(w);
            var scroll = Visual<ScrollViewer>(tree).First();
            scroll.ScrollToHorizontalOffset(Math.Min(40, scroll.ScrollableWidth)); Pump(w);
            double anchorTop = RowTop(tree, target);
            double oldHeight = target.ActualHeight;
            var entry = t.BgkCatalog.Entries.Single(item => item.Key == "042");
            w.BgkEditPrompt = current => current with { Description = current.Description + " " + new string('W', 300) };
            var button = Visual<Button>(w).Single(b => Equals(b.Content, "BGK bearbeiten…"));
            Check(button.Focus(), "BGK edit button did not receive focus for geometry-change test.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(w);
            target = Find(tree, "bgk:042");
            scroll = Visual<ScrollViewer>(tree).First();
            Check(target.ActualHeight > oldHeight + 20,
                $"Edit fixture did not change row geometry: {oldHeight} -> {target.ActualHeight}.");
            Check(ReferenceEquals(tree.SelectedItem, target), "Geometry-changing edit lost its exact selected BGK header.");
            InViewport(tree, target);
            double restoredTop = RowTop(tree, target);
            Check(restoredTop < anchorTop,
                $"Growing the selected row must move it upward enough to remain visible: {anchorTop} -> {restoredTop}; offsets={scroll.VerticalOffset}.");
            Check(ReferenceEquals(Keyboard.FocusedElement, target), "Geometry-changing edit did not return keyboard focus to the selected header.");
        }
        finally { w.Close(); }
    }

    private static (object Identity, double Top) VisibleAnchor(TreeView tree)
    {
        var viewport = Visual<ScrollContentPresenter>(tree).First();
        return Rows(tree)
            .Select(row => (Row: row, Header: row.Header as FrameworkElement))
            .Where(item => item.Header != null && PresentationSource.FromVisual(item.Header) != null)
            .Select(item => (item.Row, Header: item.Header!, Top: item.Header!.TranslatePoint(new Point(), viewport).Y))
            .Where(item => item.Top + item.Header.ActualHeight > 0 && item.Top < viewport.ActualHeight)
            .OrderBy(item => item.Top)
            .Select(item => (AvaTreeNavigation.Identity(item.Row), item.Top))
            .First();
    }

    private static double RowTop(TreeView tree, TreeViewItem row)
    {
        var viewport = Visual<ScrollContentPresenter>(tree).First();
        return ((FrameworkElement)row.Header).TranslatePoint(new Point(), viewport).Y;
    }

    private static AvaTemplate Fixture()
    {
        var t = new AvaTemplate { ReviewScope = "Catalog interaction" };
        t.BgkCatalog.Entries.AddRange([new("03", "Third", "", [new("110", "Type")]), new("03-01", "First child", "", []), new("03-10", "Last child", "", [])]);
        return t;
    }
    private static AvaTemplateWindow Window(AvaTemplate t)
    {
        var p = Path.Combine(Path.GetTempPath(), "catalog-interaction-" + Guid.NewGuid() + ".json");
        TemplateJson.Save(p, t);
        var w = new AvaTemplateWindow(new AvaWorkspace(p + ".workspace")) { Width = 900, Height = 620, ShowInTaskbar = false, PendingPrompt = () => MessageBoxResult.No,
            ErrorReporter = error => throw new Exception("Unexpected editor error", error) };
        Check(w.OpenPath(p, true), "Fixture did not open.");
        File.Delete(p);
        return w;
    }
    private static TabControl Tabs(AvaTemplateWindow w) => (TabControl)w.FindName("EditorTabs");
    private static T Field<T>(object o, string name) => (T)o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(o)!;
    private static IEnumerable<T> Visual<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var nested in Visual<T>(child)) yield return nested;
        }
    }
    private static IEnumerable<TreeViewItem> Rows(ItemsControl parent) => parent.Items.OfType<TreeViewItem>().SelectMany(r => new[] { r }.Concat(Rows(r)));
    private static TreeViewItem Find(TreeView tree, string key) => Rows(tree).Single(r => r.Tag switch { CatalogTreeNode n => n.Key == key, MappingTreeNode m => m.Key == key, _ => false });
    private static void InViewport(TreeView tree, TreeViewItem row)
    {
        var presenters = Visual<ScrollContentPresenter>(tree).ToArray();
        var viewport = presenters.First();
        var header = (FrameworkElement)row.Header;
        var top = header.TranslatePoint(new Point(), viewport).Y;
        var owner = System.Windows.Window.GetWindow(tree)!;
        var tabs = (TabControl)owner.FindName("EditorTabs");
        var content = (FrameworkElement)tabs.SelectedContent;
        Check(top >= -1 && top + header.ActualHeight <= viewport.ActualHeight + 1,
            $"Selected header outside viewport: {top}/{header.ActualHeight}/{viewport.ActualHeight}; tree={tree.ActualWidth}x{tree.ActualHeight}; content={content.ActualWidth}x{content.ActualHeight}; tabs={tabs.ActualWidth}x{tabs.ActualHeight}; window={owner.ActualWidth}x{owner.ActualHeight}; presenters={string.Join(";", presenters.Select(p => $"{p.ActualWidth}x{p.ActualHeight}"))}.");
    }
    private static void Click(DependencyObject root, string caption)
    {
        var b = Visual<Button>(root).Single(b => Equals(b.Content, caption));
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static void Pump(Window w) => w.Dispatcher.Invoke(() => { w.UpdateLayout(); }, DispatcherPriority.ApplicationIdle);
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
