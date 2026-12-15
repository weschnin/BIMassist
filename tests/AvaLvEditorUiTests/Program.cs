using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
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
            // Even a direct executable invocation must never use the real workspace.
            var scratch = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "hermes", "cache", "scratch", "ava-lv-ui-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            Environment.SetEnvironmentVariable("BIMASSIST_AVA_WORKSPACE_SETTINGS", Path.Combine(scratch, "workspace.json"));
            Environment.SetEnvironmentVariable("BIMASSIST_AVA_PARAMETER_CHOICES", Path.Combine(scratch, "parameter-choices.json"));
            ManageProjectSupplementsThroughCatalog();
            Console.WriteLine("PASS catalog adds, edits, moves and explicitly removes only project supplements");
            DuplicateLvPositionsThroughCatalog();
            Console.WriteLine("PASS LV duplication: source/supplement fields, effective and zero prices, fresh IDs and OZ, no mapping copy, cancel and collision");
            ManageProjectTitleBranches();
            Console.WriteLine("PASS project title placement, renumbering and scoped deletion respect the original OZ hierarchy");
            ProjectTitlesInterleaveWithSourceTitles();
            Console.WriteLine("PASS project titles and subtitles interleave numerically with source title nodes");
            LvCatalogExportButtonsWriteOnlyNewQuantityFreeFiles();
            Console.WriteLine("PASS both LV catalog buttons save quantity-free exports without replacing protected or existing files");
            AddedSupplementRevealsAndFocusesExactRow();
            Console.WriteLine("PASS added supplement wins competing selection and is visible, in the viewport and focused");
            MasterReplacementPromptsPreserveDiscardOrCancelSupplements();
            Console.WriteLine("PASS master-LV replacement explicitly preserves, discards or cancels project supplements with mapping impact");
            ReassignUnresolvedSupplementThroughCatalog();
            Console.WriteLine("PASS explicit title selection reassigns a retained supplement without changing its mapping");
            TopLevelAddUsesPositionEditor();
            Console.WriteLine("PASS Zuordnungen add/edit share PositionEditorWindow, quantities, cancel and repeated actions");
            PositionDetailsUsePlainHeadingAndFullText();
            Console.WriteLine("PASS initial and changed position details use OZ Kurztext (Einheit), blank line, full plain text, no ID");
            CatalogLabelsAppendExactUnit();
            Console.WriteLine("PASS source-snapshot and legacy LV labels append exact source unit once");
            SnapshotMarkupDisplaysFullPlainText();
            Console.WriteLine("PASS source markup preserves paragraph/br boundaries, inline spacing, literal symbols and entire long text");
            CatalogDoubleClickOpensSeparateFullDetails();
            Console.WriteLine("PASS catalog double-click opens separate full plain details without closing or mutating parent");
            SnapshotKeepsInlineSpacesAndBlankParagraphs();
            Console.WriteLine("PASS inline-only spacing, blank paragraphs and explicit repeated line breaks survive plain display");
            PrettyPrintedParagraphsHaveNoXmlIndentation();
            Console.WriteLine("PASS pretty-printed source span indentation is not displayed as LV formatting");
            ParameterNameLabelExplainsSharedParametersWithoutChangingBinding();
            Console.WriteLine("PASS explicit parameter-name label and unchanged read-only source identity/scope");
            UnsafeOrUnmatchedSnapshotsFallBackToStoredPlainText();
            Console.WriteLine("PASS malformed/hash-mismatched/DTD/duplicate/missing/wrong-BoQ snapshots fall back to unchanged stored plain text");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void DuplicateLvPositionsThroughCatalog()
    {
        var fixture = SnapshotFixture("<p>First line</p><p>Second &lt; 5</p>", forSupplements: true);
        var window = new AvaTemplateWindow { PendingPrompt = () => MessageBoxResult.No, ShowInTaskbar = false, Left = -10000, Top = -10000 };
        var editor = Field<TemplateEditor>(window, "editor");
        editor.ImportJson(TemplateJson.Serialize(fixture));
        editor.SetLvUnitPrice("second", 12.5m);
        typeof(AvaTemplateWindow).GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
        window.Show();
        try
        {
            var edit = (Button)window.FindName("LvSupplementEdit");
            var duplicate = window.FindName("LvSupplementDuplicate") as Button;
            Check(Equals(duplicate?.Content, "Position duplizieren…") && edit.Parent is WrapPanel group
                && group.Children.IndexOf(duplicate) == group.Children.IndexOf(edit) + 1,
                "Position duplizieren must be directly right of Position bearbeiten in the LV toolbar");
            var tree = (TreeView)window.FindName("LvCatalogTree");
            Row(tree, "boq:boq").IsSelected = true;
            Check(!duplicate!.IsEnabled, "Titles are not positions and must not be duplicable here");
            Row(tree, "item:second").IsSelected = true;
            Check(duplicate.IsEnabled, "Placed source positions must be duplicable");
            void Duplicate() => duplicate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string serialized = TemplateJson.Serialize(editor.Document);
            var expected = editor.Document.EffectiveLvEntries.Single();
            void AssertDraft(LvSupplementEditorWindow child, string price)
            {
                string Text(string name) => ((TextBox)child.FindName(name)).Text;
                Check(Text("LvSupplementNumber") == "" && Text("LvSupplementText") == expected.Text
                    && Text("LvSupplementUnit") == expected.Unit && Text("LvSupplementPrice") == price
                    && Text("LvSupplementDescription").ReplaceLineEndings("\n") == "First line\nSecond < 5",
                    "Duplicate draft must copy displayable source fields and effective price, and require a new OZ");
            }
            DriveEditor(window, Duplicate, child => AssertDraft(child, "12,5"), cancel: true);
            Check(TemplateJson.Serialize(editor.Document) == serialized, "Cancel must not commit an LV draft or any mapping");
            DriveEditor(window, Duplicate, child =>
            {
                AssertDraft(child, "12,5");
                var number = (TextBox)child.FindName("LvSupplementNumber");
                number.Text = "0002"; // Numerically identical to the existing source OZ '02'.
                Click(child, "Position übernehmen");
                Check(child.IsVisible && TemplateJson.Serialize(editor.Document) == serialized,
                    "A colliding normalized OZ must be rejected before the template changes");
                number.Text = "0030";
                ((TextBox)child.FindName("LvSupplementPrice")).Text = "0";
            });
            var first = editor.Document.LvSupplements!.Single();
            Check(first.Id != "second" && first.Number == "0030" && first.AfterSourceItemId == "second" && first.UnitPrice == 0m,
                "Accepted source duplicate must be an editable project supplement with a new stable ID and OZ");
            var rule = TemplateJson.Copy(editor.Document.Mappings.Single());
            rule.Positions.Add(new() { LvItemId = first.Id });
            editor.UpsertMapping(rule);
            var beforeMapping = System.Text.Json.JsonSerializer.Serialize(editor.Document.Mappings);
            Row(tree, "item:" + first.Id).IsSelected = true;
            Check(duplicate.IsEnabled, "Placed project supplements must also be duplicable");
            DriveEditor(window, Duplicate, child =>
            {
                AssertDraft(child, "0");
                ((TextBox)child.FindName("LvSupplementNumber")).Text = "0035";
            });
            var roundTrip = TemplateJson.Deserialize(TemplateJson.Serialize(editor.Document));
            var second = roundTrip.LvSupplements!.Single(s => s.Id != first.Id);
            Check(second.Id != "second" && second.Title.Key == first.Title.Key && second.AfterSourceItemId == first.AfterSourceItemId
                && second.Number == "0035" && second.Text == first.Text && second.Unit == first.Unit && second.UnitPrice == first.UnitPrice
                && second.Description == first.Description, "The project copy must retain only supported fields/placement under a fresh stable ID");
            Check(System.Text.Json.JsonSerializer.Serialize(roundTrip.LvCatalog) == System.Text.Json.JsonSerializer.Serialize(fixture.LvCatalog)
                && roundTrip.EffectiveLvEntries.Single(entry => entry.Id == "second").UnitPrice == 12.5m
                && System.Text.Json.JsonSerializer.Serialize(roundTrip.Mappings) == beforeMapping && window.IsVisible,
                "Duplicating must leave source data, existing mappings and the editor intact");
        }
        finally { window.Close(); }
    }

    private static void ProjectTitlesInterleaveWithSourceTitles()
    {
        const string xml = """
            <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3"><BoQ ID="boq"><BoQInfo>
            <BoQBkdn><Type>BoQLevel</Type><Length>2</Length><Num>Yes</Num></BoQBkdn>
            <BoQBkdn><Type>BoQLevel</Type><Length>2</Length><Num>Yes</Num></BoQBkdn>
            <BoQBkdn><Type>Item</Type><Length>4</Length><Num>Yes</Num></BoQBkdn></BoQInfo><BoQBody>
            <BoQCtgy ID="first" RNoPart="01"><BoQBody>
              <BoQCtgy ID="subFirst" RNoPart="01"><BoQBody><Itemlist><Item ID="item" RNoPart="0001"><QU>St</QU></Item></Itemlist></BoQBody></BoQCtgy>
              <BoQCtgy ID="subTen" RNoPart="10"><LblTx><p><span>Sub ten</span></p></LblTx></BoQCtgy>
            </BoQBody></BoQCtgy>
            <BoQCtgy ID="ten" RNoPart="10"><LblTx><p><span>Ten</span></p></LblTx></BoQCtgy>
            </BoQBody></BoQ></GAEB>
            """;
        using var source = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml));
        var template = SnapshotFixture();
        template.LvCatalog = CatalogReaders.ReadX82(source, "source.x82");
        template.LvProjectTitles = [
            new("projectTwo", new("boq", "", []), "2", "Two"),
            new("projectSubTwo", new("boq", "first", ["01"]), "2", "Sub two")];
        var root = CatalogTreeModel.BuildLv(template).Single(node => node.Key == "boq:boq");
        Check(root.Children.Select(node => node.SourceId).SequenceEqual(["first", "projectTwo", "ten"]),
            "Project title 2 must appear between source titles 01 and 10 in the catalog tree.");
        var first = root.Children.Single(node => node.SourceId == "first");
        Check(first.Children.Select(node => node.SourceId).SequenceEqual(["subFirst", "projectSubTwo", "subTen"]),
            "Project subtitle 2 must appear between source subtitles 01 and 10 in the catalog tree.");
    }

    private static void ManageProjectSupplementsThroughCatalog()
    {
        var fixture = SnapshotFixture();
        const string xml = """
            <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3"><BoQ ID="boq"><BoQInfo>
            <BoQBkdn><Type>BoQLevel</Type><Length>2</Length><Num>Yes</Num></BoQBkdn>
            <BoQBkdn><Type>Item</Type><Length>4</Length><Num>Yes</Num></BoQBkdn></BoQInfo><BoQBody>
            <BoQCtgy ID="title1" RNoPart="01"><BoQBody><Itemlist><Item ID="second" RNoPart="0010"><QU>St</QU></Item><Item ID="third" RNoPart="0030"><QU>St</QU></Item></Itemlist></BoQBody></BoQCtgy>
            <BoQCtgy ID="empty-source" RNoPart="02"><LblTx><p><span>Leer</span></p></LblTx></BoQCtgy>
            </BoQBody></BoQ></GAEB>
            """;
        using var source = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml));
        fixture.LvCatalog = CatalogReaders.ReadX82(source, "source.x82");
        var window = new AvaTemplateWindow { PendingPrompt = () => MessageBoxResult.No, ShowInTaskbar = false, Left = -10000, Top = -10000 };
        var editor = Field<TemplateEditor>(window, "editor");
        editor.ImportJson(TemplateJson.Serialize(fixture));
        var refresh = typeof(AvaTemplateWindow).GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic)!;
        refresh.Invoke(window, null); window.Show();
        try
        {
            var tree = (TreeView)window.FindName("LvCatalogTree");
            ((Button)window.FindName("LvCatalogExpandAll")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((Button)window.FindName("LvCatalogCollapseAll")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var boqRoot = Row(tree, "boq:boq");
            Check(boqRoot.IsExpanded && !Row(boqRoot, "category:title1").IsExpanded,
                "Catalog collapse must leave the LV root open and close its descendants");
            boqRoot.IsSelected = true;
            Check(window.FindName("LvTitleAdd") is Button { IsEnabled: true }, "The LV root must offer project title creation when the breakdown allows it");
            var add = (Button?)window.FindName("LvSupplementAdd");
            var remove = (Button?)window.FindName("LvSupplementRemove");
            Check(add != null && remove != null, "Missing dedicated project supplement actions in the catalog");
            var before = TemplateJson.Copy(editor.Document.LvCatalog);
            Row(tree, "item:second").IsSelected = true;
            Check(add!.IsEnabled && !remove!.IsEnabled, "Source row must be addable after, never removable");
            Check(window.FindName("LvTitleAdd") is Button { IsEnabled: true },
                "A selected leaf position must offer creation alongside its containing title when the breakdown allows it");
            var beforeSubmission = TemplateJson.Serialize(editor.Document);
            // Escape hatch for a regression in the test driver itself, not a way to pass this check.
            var rescue = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            rescue.Tick += (_, _) =>
            {
                rescue.Stop();
                window.OwnedWindows.OfType<LvSupplementEditorWindow>().SingleOrDefault()?.Close();
            };
            bool reportedRejection = false;
            try
            {
                rescue.Start();
                DriveEditor(() => Click(window, "Position hinzufügen…"), "00015", "Ungültige Nummer");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("kept the supplement editor open"))
            {
                reportedRejection = true;
            }
            finally { rescue.Stop(); }
            Check(reportedRejection && !window.OwnedWindows.OfType<LvSupplementEditorWindow>().Any(),
                "A rejected submission must report failure and close the modal without the rescue timer");
            Check(TemplateJson.Serialize(editor.Document) == beforeSubmission, "Rejected submission should not change the template");

            DriveEditor(() => Click(window, "Position hinzufügen…"), "0020", "Zusatz A");
            var after = editor.Document.EffectiveLvEntries.Single(item => item.Text == "Zusatz A");
            Check(string.Join(",", editor.Document.EffectiveLvEntries.Select(p => p.Ordinal)) == "01.0010,01.0020,01.0030", "New supplement did not follow the exact source position");
            Row(tree, "category:title1").IsSelected = true;
            DriveEditor(() => Click(window, "Position hinzufügen…"), "0005", "Zusatz B");
            Check(editor.Document.EffectiveLvEntries[0].Text == "Zusatz B", "Direct title insertion did not precede the source positions");
            var addition = Row(tree, "item:" + after.Id);
            Check(addition.Header is TextBlock { FontWeight: var weight, Text: var label } && weight == FontWeights.Bold
                && label.Contains("Zusatz A") && !label.Contains("Projekt"),
                "Project supplement must be bold without a synthetic project label");
            DriveEditor(() => addition.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent }), "0025", "Zusatz geändert");
            Check(editor.Document.EffectiveLvEntries.Single(item => item.Id == after.Id).Description == "Langtext\n\nAbsatz 2", "Double-click edit lost stable identity or plain long text");
            Row(tree, "item:" + after.Id).IsSelected = true;
            ((Button)window.FindName("LvSupplementDown")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(editor.Document.EffectiveLvEntries.Last().Id == after.Id, "Move down could not move the supplement past the next source position");
            ((Button)window.FindName("LvSupplementUp")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(editor.Document.EffectiveLvEntries[2].Id == after.Id, "Move up did not restore the supplement placement");
            var mapping = TemplateJson.Copy(editor.Document.Mappings.Single());
            mapping.Positions.Add(new() { LvItemId = after.Id }); editor.UpsertMapping(mapping);
            string question = "";
            window.RemovalPrompt = prompt => { question = prompt; return false; };
            Click(window, "Position löschen…");
            Check(question.Contains("1 Leistungsposition") && editor.Document.Mappings.Single().Positions.Count == 2, "Cancellation did not disclose/preserve the exact mapping impact");
            window.RemovalPrompt = _ => true;
            Click(window, "Position löschen…");
            Check(editor.Document.Mappings.Single().Positions.Single().LvItemId == "second" && editor.Document.EffectiveLvEntries.All(entry => entry.Id != after.Id),
                "Confirmed deletion did not remove exactly the supplement and its mapped position");
            Check(editor.Document.LvCatalog.Source == before.Source && editor.Document.LvCatalog.Entries.Select(item => item.Id).SequenceEqual(before.Entries.Select(item => item.Id)) && window.IsVisible,
                "Supplement editing altered the source catalog or closed the parent");

            Row(tree, "item:second").IsSelected = true;
            DriveEditor(() => Click(window, "Position hinzufügen…"), "0020", "Anker-Ergänzung");
            var anchorSupplement = editor.Document.EffectiveLvEntries.Single(item => item.Text == "Anker-Ergänzung");
            Row(tree, "item:" + anchorSupplement.Id).IsSelected = true;
            DriveEditor(() => Click(window, "Position hinzufügen…"), "0025", "Ergänzung danach");
            var followingSupplement = editor.Document.LvSupplements?.SingleOrDefault(item => item.Text == "Ergänzung danach");
            Check(followingSupplement != null, "Adding a supplement after another supplement was rejected");
            var effectiveEntries = editor.Document.EffectiveLvEntries;
            int anchorIndex = Array.FindIndex(effectiveEntries.ToArray(), item => item.Id == anchorSupplement.Id);
            Check(followingSupplement!.AfterSourceItemId == "second"
                && anchorIndex >= 0 && anchorIndex + 1 < effectiveEntries.Count
                && effectiveEntries[anchorIndex + 1].Id == followingSupplement.Id,
                "Adding after a project supplement must preserve its source-item anchor and position order");

            Row(tree, "boq:boq").IsSelected = true;
            Check(!add.IsEnabled && add.ToolTip is string hint && hint.Contains("Untertitel"),
                "An intermediate level must explain why it needs a child title rather than accepting a position");
            Exception? titleFailure = null;
            window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                var child = window.OwnedWindows.OfType<LvProjectTitleEditorWindow>().SingleOrDefault();
                try
                {
                    Check(child != null, "Missing owned project title editor");
                    ((TextBox)child!.FindName("LvTitleNumber")).Text = "03";
                    ((TextBox)child.FindName("LvTitleText")).Text = "Projektabschnitt";
                    ((Button)child.FindName("LvTitleAccept")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(!child.IsVisible, "Valid project title did not close the editor");
                }
                catch (Exception ex) { titleFailure = ex; if (child?.IsVisible == true) child.Close(); }
            }));
            ((Button)window.FindName("LvTitleAdd")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            if (titleFailure != null) throw titleFailure;
            var title = editor.Document.LvProjectTitles!.Single();
            var projectRow = Row(Row(tree, "boq:boq"), "category:" + title.Id);
            projectRow.IsSelected = true;
            Check(add.IsEnabled && projectRow.Header is TextBlock heading && heading.FontWeight == FontWeights.Bold,
                "A project leaf must be visibly marked and open to position authoring");
            DriveEditor(() => Click(window, "Position hinzufügen…"), "0010", "Im Projekttitel");
            Row(tree, "category:empty-source").IsSelected = true;
            Check(add.IsEnabled, "Existing source leaf without a BoQBody must be actionable");
            DriveEditor(() => Click(window, "Position hinzufügen…"), "0010", "Im leeren Quelltitel");
            var reopened = TemplateJson.Deserialize(TemplateJson.Serialize(editor.Document));
            Check(reopened.LvProjectTitles?.Single().Id == title.Id && reopened.EffectiveLvEntries.Any(e => e.Ordinal == "03.0010")
                && reopened.EffectiveLvEntries.Any(e => e.Ordinal == "02.0010") && reopened.LvCatalog.Source == before.Source,
                "WPF additions must round-trip with the untouched master");

            void DriveEditor(Action action, string number, string text) => Program.DriveEditor(window, action, child =>
            {
                ((TextBox)child.FindName("LvSupplementNumber")).Text = number;
                ((TextBox)child.FindName("LvSupplementText")).Text = text;
                ((TextBox)child.FindName("LvSupplementUnit")).Text = "St";
                ((TextBox)child.FindName("LvSupplementDescription")).Text = "Langtext\n\nAbsatz 2";
            });
        }
        finally { window.Close(); }
    }

    private static void ManageProjectTitleBranches()
    {
        var fixture = SnapshotFixture();
        const string xml = """
            <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3"><BoQ ID="boq"><BoQInfo>
            <BoQBkdn><Type>BoQLevel</Type><Length>2</Length><Num>Yes</Num></BoQBkdn>
            <BoQBkdn><Type>BoQLevel</Type><Length>2</Length><Num>Yes</Num></BoQBkdn>
            <BoQBkdn><Type>Item</Type><Length>4</Length><Num>Yes</Num></BoQBkdn></BoQInfo><BoQBody>
            <BoQCtgy ID="outer" RNoPart="01"><BoQBody><BoQCtgy ID="leaf" RNoPart="02"><BoQBody><Itemlist>
            <Item ID="second" RNoPart="0010"><QU>St</QU></Item></Itemlist></BoQBody></BoQCtgy></BoQBody></BoQCtgy>
            </BoQBody></BoQ></GAEB>
            """;
        using var source = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml));
        fixture.LvCatalog = CatalogReaders.ReadX82(source, "source.x82");
        var window = new AvaTemplateWindow { PendingPrompt = () => MessageBoxResult.No, ShowInTaskbar = false, Left = -10000, Top = -10000 };
        var editor = Field<TemplateEditor>(window, "editor");
        editor.ImportJson(TemplateJson.Serialize(fixture));
        typeof(AvaTemplateWindow).GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
        window.Show();
        ((TabControl)window.FindName("EditorTabs")).SelectedIndex = 2;
        try
        {
            var tree = (TreeView)window.FindName("LvCatalogTree");
            var before = System.Text.Json.JsonSerializer.Serialize(editor.Document.LvCatalog);
            Button ButtonOf(string name) => (Button)window.FindName(name);
            void Invoke(string name) => ButtonOf(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Row(tree, "item:second").IsSelected = true;
            Check(!ButtonOf("LvTitleEdit").IsEnabled && !ButtonOf("LvTitleRemove").IsEnabled, "Master position cannot be edited or deleted");
            var parent = Author("LvTitleAdd", "03", "Projekthaupttitel", 2, "");
            Check(parent.Parent.NumberParts.Count == 0, "Adding from a position must offer the true root, not use the position path as a title");
            Check(tree.SelectedItem == Row(tree, "category:" + parent.Id), "New title must be revealed and selected");
            var child = Author("LvTitleAdd", "04", "Projektuntertitel", 2, parent.Id);
            Check(child.Parent.CategoryId == parent.Id && ButtonOf("LvSupplementAdd").IsEnabled,
                "A true child must go one OZ level deeper and the resulting leaf must accept positions");
            Check(Row(tree, "category:" + child.Id).Header is TextBlock subtitle
                && subtitle.Text == "04 Projektuntertitel",
                "A project subtitle must display only its own subtitle number, not the full parent.number path.");
            Row(tree, "category:leaf").IsSelected = true;
            Check(!ButtonOf("LvTitleEdit").IsEnabled && !ButtonOf("LvTitleRemove").IsEnabled, "Master title cannot be edited or deleted");
            var sibling = Author("LvTitleAdd", "07", "Nebentitel", 2, "outer");
            Check(sibling.Parent.CategoryId == "outer", "Leaf title sibling must use the exact containing source category");

            Row(tree, "category:" + child.Id).IsSelected = true;
            DriveEditor(window, () => Invoke("LvSupplementAdd"), position =>
            {
                ((TextBox)position.FindName("LvSupplementNumber")).Text = "0010";
                ((TextBox)position.FindName("LvSupplementText")).Text = "Projektleistung";
                ((TextBox)position.FindName("LvSupplementUnit")).Text = "St";
            });
            var position = editor.Document.LvSupplements!.Single();
            var rule = TemplateJson.Copy(editor.Document.Mappings.Single());
            rule.Positions.Add(new() { LvItemId = position.Id }); editor.UpsertMapping(rule);
            var mappings = System.Text.Json.JsonSerializer.Serialize(editor.Document.Mappings);

            Row(tree, "category:" + parent.Id).IsSelected = true;
            var changed = Author("LvTitleEdit", "05", "Geänderter Haupttitel", 1, "");
            Check(changed.Id == parent.Id && editor.Document.EffectiveLvEntries.Single(e => e.Id == position.Id) is { Ordinal: "05.04.0010", Unit: "St" }
                && System.Text.Json.JsonSerializer.Serialize(editor.Document.Mappings) == mappings, "Editing a parent must update exact descendant anchors and preserve all mapping identities and units");
            var snapshot = TemplateJson.Serialize(editor.Document);
            var errors = new List<string>();
            window.ErrorReporter = ex => errors.Add(ex.Message);
            int confirmations = 0;
            window.RemovalPrompt = _ => { confirmations++; return false; };
            Invoke("LvTitleRemove");
            Check(confirmations == 0 && errors.Single().Contains("Zuordnung") && TemplateJson.Serialize(editor.Document) == snapshot,
                "Referenced subtree must be blocked before a prompt without changing anything");

            rule.Positions.RemoveAll(p => p.LvItemId == position.Id); editor.UpsertMapping(rule);
            string question = "";
            window.RemovalPrompt = prompt => { question = prompt; return false; };
            Invoke("LvTitleRemove");
            Check(question.Contains("05") && question.Contains("2 Projekt-Titel") && question.Contains("1 Projekt-Position")
                && editor.Document.LvProjectTitles!.Count == 3 && editor.Document.LvSupplements!.Count == 1,
                "Cancellation must describe and preserve the exact subtree");
            window.RemovalPrompt = _ => true;
            Invoke("LvTitleRemove");
            Check(editor.Document.LvProjectTitles!.Single().Id == sibling.Id && editor.Document.LvSupplements is null
                && editor.Document.Mappings.Single().Positions.Single().LvItemId == "second"
                && System.Text.Json.JsonSerializer.Serialize(editor.Document.LvCatalog) == before,
                "Confirmed deletion removed anything outside the overlay subtree or altered the master");

            LvProjectTitle Author(string action, string number, string text, int choices, string category)
            {
                Invoke(action);
                var dialog = window.OwnedWindows.OfType<LvProjectTitleEditorWindow>().Single();
                try
                {
                    var placement = (ComboBox?)dialog.FindName("LvTitlePlacement");
                    var accept = (Button)dialog.FindName("LvTitleAccept");
                    Check((placement?.Items.Count ?? 1) == choices, "Wrong number of valid title choices");
                    ((TextBox)dialog.FindName("LvTitleNumber")).Text = number;
                    ((TextBox)dialog.FindName("LvTitleText")).Text = text;
                    if (placement != null)
                    {
                        var beforeAccept = TemplateJson.Serialize(editor.Document);
                        accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Check(placement.SelectedIndex < 0 && dialog.IsVisible && TemplateJson.Serialize(editor.Document) == beforeAccept,
                            "Multiple valid levels require an explicit choice without mutation");
                        placement.SelectedValuePath = "Parent.CategoryId";
                        placement.SelectedValue = category;
                    }
                    accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(!dialog.IsVisible, "Valid title was not accepted");
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    return editor.Document.LvProjectTitles!.Single(t => t.Text == text);
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }
        }
        finally { window.Close(); }
    }

    private static void AddedSupplementRevealsAndFocusesExactRow()
    {
        var fixture = SnapshotFixture();
        string neighbors = string.Concat(Enumerable.Range(1, 80).Select(i =>
            $"<Item ID=\"Neighbor{i}\" RNoPart=\"{i:0000}\"><QU>St</QU></Item>"));
        string xml = $"""
            <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3"><BoQ ID="deep"><BoQInfo>
            <BoQBkdn><Type>BoQLevel</Type><Length>2</Length><Num>Yes</Num></BoQBkdn>
            <BoQBkdn><Type>BoQLevel</Type><Length>2</Length><Num>Yes</Num></BoQBkdn>
            <BoQBkdn><Type>Item</Type><Length>4</Length><Num>Yes</Num></BoQBkdn></BoQInfo><BoQBody>
            <BoQCtgy ID="outer" RNoPart="01"><BoQBody><BoQCtgy ID="deep-title" RNoPart="02"><BoQBody><Itemlist>
            {neighbors}<Item ID="second" RNoPart="0081"><QU>St</QU></Item>
            </Itemlist></BoQBody></BoQCtgy></BoQBody></BoQCtgy></BoQBody></BoQ></GAEB>
            """;
        fixture.LvCatalog = CatalogReaders.ReadX82(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml)), "deep.x82");
        var window = new AvaTemplateWindow { PendingPrompt = () => MessageBoxResult.No, ShowInTaskbar = false, Width = 900, Height = 620 };
        try
        {
            var editor = Field<TemplateEditor>(window, "editor");
            editor.ImportJson(TemplateJson.Serialize(fixture));
            typeof(AvaTemplateWindow).GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
            var tree = (TreeView)window.FindName("LvCatalogTree");
            var tabs = ((DockPanel)window.Content).Children.OfType<TabControl>().Single();
            tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(tab => tab.Content is DockPanel panel && panel.Children.Contains(tree));
            window.Show();
            var filter = Field<TextBox>(window, "lvCatalogSearch");
            filter.Text = "0081"; // Visible anchor but hides the new item. Reveal must clear the filter, not lose the addition.
            var anchor = Row(tree, "item:second");
            anchor.IsSelected = true;
            var add = (Button)window.FindName("LvSupplementAdd");
            add.Focus();
            DriveEditor(window, () => add.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)), child =>
            {
                ((TextBox)child.FindName("LvSupplementNumber")).Text = "0082";
                ((TextBox)child.FindName("LvSupplementText")).Text = "Neu im tiefen Titel";
                ((TextBox)child.FindName("LvSupplementUnit")).Text = "St";
                Row(tree, "category:outer").IsSelected = true;
            });
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var id = editor.Document.LvSupplements!.Single().Id;
            Check(tree.SelectedItem is TreeViewItem selected && selected.Tag is CatalogTreeNode node && node.SourceId == id,
                "A competing selection, not the exact new supplement ID, remained selected");
            var row = Row(tree, "item:" + id);
            var header = (TextBlock)row.Header;
            var viewport = Descendant<ScrollContentPresenter>(tree);
            Check(row.IsVisible && header.IsVisible, "New supplement row was not visible");
            Check(row.IsKeyboardFocusWithin, $"New supplement row was not keyboard-focused (active={window.IsActive}; logical={FocusManager.GetFocusedElement(window)}; keyboard={Keyboard.FocusedElement})");
            var bounds = header.TransformToAncestor(viewport).TransformBounds(new Rect(header.RenderSize));
            string Sizes(Panel panel) => string.Join(" ", panel.Children.OfType<FrameworkElement>()
                .Select(e => $"{e.GetType().Name}:{e.ActualHeight:N0}"));
            Check(bounds.Top >= -1 && bounds.Bottom <= viewport.ActualHeight + 1,
                $"New row header remained outside the scroll viewport: row={bounds}; viewport={viewport.ActualHeight}; tree={tree.ActualHeight}; window={window.ActualHeight}; outer={Sizes((Panel)window.Content)}; tab={Sizes((Panel)((TabItem)tabs.SelectedItem).Content)}");
        }
        finally { window.Close(); }
    }

    private static T Descendant<T>(DependencyObject root) where T : DependencyObject
    {
        T? Find(DependencyObject node)
        {
            if (node is T found) return found;
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
                if (Find(System.Windows.Media.VisualTreeHelper.GetChild(node, i)) is { } child) return child;
            return null;
        }
        return Find(root) ?? throw new InvalidOperationException("Missing visual " + typeof(T).Name);
    }

    private static void LvCatalogExportButtonsWriteOnlyNewQuantityFreeFiles()
    {
        const string xml = """
            <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3">
            <GAEBInfo><Version>3.3</Version><VersDate>2021-05</VersDate><Date>2026-01-01</Date></GAEBInfo><Award><DP>82</DP><BoQ ID="boq">
            <BoQInfo><Name>Original</Name><LblBoQ>Original catalog</LblBoQ><OutlCompl>AllTxt</OutlCompl>
            <BoQBkdn><Type>Item</Type><Length>4</Length><Num>Yes</Num></BoQBkdn></BoQInfo><BoQBody><Itemlist>
            <Item ID="second" RNoPart="0010"><Qty>3</Qty><QU>m2</QU></Item>
            </Itemlist></BoQBody></BoQ></Award></GAEB>
            """;
        var fixture = SnapshotFixture();
        fixture.LvCatalog = CatalogReaders.ReadX82(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml)), "source.x82");
        fixture.LvSupplements = [new("Added", new("boq", "", []), "second", "0020", "Zusatz", "m²", "Geändert")];
        var dir = Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("BIMASSIST_AVA_WORKSPACE_SETTINGS"))!, "lv-exports");
        Directory.CreateDirectory(dir);
        var workspace = new AvaWorkspace(Path.Combine(dir, "workspace.json"));
        var window = new AvaTemplateWindow(workspace) { PendingPrompt = () => MessageBoxResult.No };
        try
        {
            var editor = Field<TemplateEditor>(window, "editor");
            editor.ImportJson(TemplateJson.Serialize(fixture));
            typeof(AvaTemplateWindow).GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
            var additions = window.FindName("LvExportSupplements") as Button;
            var complete = window.FindName("LvExportComplete") as Button;
            Check(additions is { IsEnabled: true } && complete is { IsEnabled: true }, "Missing enabled X82 catalog export buttons");
            Check(Equals(additions!.Content, "LV Ergänzungen exportieren")
                && Equals(complete!.Content, "Komplettes LV-Katalog exportieren"),
                $"Wrong X82 catalog export captions: '{additions?.Content}' and '{complete?.Content}'.");
            string? path = null;
            bool canceled = false;
            window.LvCatalogExportPathSelector = only => canceled ? null : path ?? Path.Combine(dir, only ? "additions.x82" : "full.x82");
            var failures = new List<Exception>();
            window.ErrorReporter = failures.Add;
            var before = TemplateJson.Serialize(editor.Document);
            canceled = true;
            additions!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(failures.Count == 0 && !Directory.EnumerateFiles(dir).Any(), "Cancel wrote a file or reported an error");
            canceled = false;
            foreach (var (button, name, ids) in new[] { (additions!, "additions.x82", new[] { "Added" }), (complete!, "full.x82", new[] { "second", "Added" }) })
            {
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var output = Path.Combine(dir, name);
                Check(failures.Count == 0 && File.Exists(output), "No catalog X82 saved: " + string.Join("; ", failures.Select(f => f.Message)));
                using var input = File.OpenRead(output);
                Check(CatalogReaders.ReadX82(input, output).Entries.Select(entry => entry.Id).SequenceEqual(ids), "Wrong mode saved");
                Check(!System.Xml.Linq.XDocument.Load(output).Descendants().Any(element => element.Name.LocalName == "Qty"), "Catalog saved a quantity");
            }
            path = Path.Combine(dir, "full.x82");
            var existing = File.ReadAllBytes(path);
            int overwritePrompts = 0;
            bool overwrite = false;
            window.OverwritePrompt = target => { Check(target == path, "Wrong X82 overwrite target"); overwritePrompts++; return overwrite; };
            additions!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(overwritePrompts == 1 && failures.Count == 0 && existing.SequenceEqual(File.ReadAllBytes(path)), "Declining X82 overwrite failed");
            overwrite = true;
            additions!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            using (var replaced = File.OpenRead(path))
                Check(CatalogReaders.ReadX82(replaced, path).Entries.Select(entry => entry.Id).SequenceEqual(new[] { "Added" }), "Confirmed additions did not replace full X82");
            complete!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(overwritePrompts == 3 && failures.Count == 0 && existing.SequenceEqual(File.ReadAllBytes(path)), "Confirmed full X82 did not replace additions");
            path = workspace.SettingsPath;
            complete!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(failures.Count == 1 && !File.Exists(path), "Catalog created the protected workspace file");
            path = Path.Combine(dir, "project.x82");
            window.LvExportProjectPath = path;
            complete!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(overwritePrompts == 3 && failures.Count == 2 && !File.Exists(path), "Catalog offered or created a file at the protected project path");

            foreach (bool only in new[] { false, true })
            {
                var picker = AvaFileDialogs.SaveLvCatalog(only);
                Check(picker.Filter.StartsWith("GAEB DA82/3.3 (*.x82)|*.x82|", StringComparison.Ordinal)
                    && picker.FilterIndex == 1 && picker.AddExtension && picker.DefaultExt.TrimStart('.') == "x82"
                    && !picker.CheckFileExists && picker.CheckPathExists && !picker.CreateTestFile
                    && !picker.CreatePrompt && !picker.OverwritePrompt, "Catalog picker must not touch the target before protected publication");
            }
            Check(before == TemplateJson.Serialize(editor.Document), "Catalog export mutated AVA template");
        }
        finally { window.Close(); Directory.Delete(dir, true); }
    }

    private static void DriveEditor(Window parent, Action open, Action<LvSupplementEditorWindow> prepare, bool cancel = false)
    {
        Exception? failure = null; bool opened = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            var child = parent.OwnedWindows.OfType<Window>().FirstOrDefault();
            if (child == null) return;
            timer.Stop(); opened = true;
            try
            {
                Check(child is LvSupplementEditorWindow, "Expected a separate modal supplement editor");
                prepare((LvSupplementEditorWindow)child);
                Click(child, cancel ? "Abbrechen" : "Position übernehmen");
                if (child.IsVisible)
                    throw new InvalidOperationException("Acceptance kept the supplement editor open");
            }
            catch (Exception ex)
            {
                failure = ex;
                if (child.IsVisible) child.Close();
            }
        };
        try { timer.Start(); open(); }
        finally { timer.Stop(); }
        if (failure != null) throw failure;
        Check(opened, "Expected a separate modal supplement editor");
    }

    private static void MasterReplacementPromptsPreserveDiscardOrCancelSupplements()
    {
        const string supplementId = "BIMassistLV00000000000000000000000000000000";
        var source = SnapshotFixture(forSupplements: true);
        var anchor = new LvTitleAnchor("boq", "", []);
        source.LvSupplements = [new(supplementId, anchor, "second", "0020", "Projektzusatz", "m²", "Zusatz-Langtext")];
        var mapping = TemplateJson.Copy(source.Mappings.Single());
        mapping.Positions = [new() { LvItemId = supplementId }]; source.Mappings[0] = mapping;
        var replacementXml = """
            <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3"><BoQ ID="boq"><BoQInfo><Name>Ersatz</Name>
            <BoQBkdn><Type>Item</Type><Length>4</Length><Num>Yes</Num></BoQBkdn></BoQInfo><BoQBody><Itemlist>
            <Item ID="replacement-second" RNoPart="02"><QU>m²</QU><Description><OutlineText><p>Second</p></OutlineText></Description></Item>
            </Itemlist></BoQBody></BoQ></GAEB>
            """;
        Catalog<LvEntry> Replacement(string boqId)
        {
            using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(replacementXml.Replace("ID=\"boq\"", "ID=\"" + boqId + "\"", StringComparison.Ordinal)));
            return CatalogReaders.ReadX82(stream, "replacement.x82");
        }

        foreach (var answer in new[] { MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel })
        {
            var window = new AvaTemplateWindow { PendingPrompt = () => MessageBoxResult.No };
            var editor = Field<TemplateEditor>(window, "editor");
            editor.ImportJson(TemplateJson.Serialize(source));
            var before = TemplateJson.Serialize(editor.Document);
            string? prompt = null;
            window.LvReplacementPrompt = text => { prompt = text; return answer; };
            bool replaced = window.ReplaceLvCatalog(Replacement(answer == MessageBoxResult.Yes ? "boq" : "new-boq"));
            Check(prompt?.Contains("Ergänzung") == true && prompt.Contains("Mengenregel") && prompt.Contains("Abbrechen"),
                "Replacement prompt must explain supplement choices and dependent mapping impact");
            if (answer == MessageBoxResult.Cancel)
            {
                Check(!replaced && TemplateJson.Serialize(editor.Document) == before, "Cancel changed the current source catalog or project supplement");
            }
            else if (answer == MessageBoxResult.Yes)
            {
                Check(replaced && editor.Document.LvSupplements?.Single() is { IsUnresolved: false }
                    && editor.Document.LvSupplements.Single().AfterSourceItemId == "replacement-second"
                    && editor.Document.EffectiveLvEntries.Any(entry => entry.Id == supplementId)
                    && editor.Document.Mappings.Single().Positions.Any(position => position.LvItemId == supplementId),
                    "Exact title/item anchors should retain the project supplement and mapping");
                Check(TemplateJson.Deserialize(TemplateJson.Serialize(editor.Document)).LvSupplements?.Single().Id == supplementId,
                    "Portable JSON must preserve project-addition identity after a master replacement");
            }
            else
            {
                Check(replaced && editor.Document.LvSupplements == null
                    && editor.Document.Mappings.SelectMany(rule => rule.Positions).All(position => position.LvItemId != supplementId)
                    && editor.Document.EffectiveLvEntries.All(entry => entry.Id != supplementId),
                    "Choosing discard must remove only supplemental catalog data and dependent mapped position");
            }
            if (answer != MessageBoxResult.Cancel)
                Check(editor.Document.LvCatalog.Source.FileName == "replacement.x82", "Replacement source should be the imported catalog");
            window.Close();
        }
    }

    private static void ReassignUnresolvedSupplementThroughCatalog()
    {
        const string supplementId = "BIMassistLV00000000000000000000000000000001";
        var source = SnapshotFixture(forSupplements: true);
        var oldTitle = new LvTitleAnchor("boq", "", []);
        source.LvSupplements = [new(supplementId, oldTitle, "second", "20", "Projektzusatz", "m²", "Zusatz-Langtext")];
        var position = source.Mappings.Single().Positions.Single();
        position.LvItemId = supplementId;
        position.Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 2, Unit = "m²" };
        var mapping = System.Text.Json.JsonSerializer.Serialize(source.Mappings.Single());
        const string replacementXml = """
            <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3"><BoQ ID="new-boq"><BoQInfo>
            <BoQBkdn><Type>BoQLevel</Type><Length>2</Length><Num>Yes</Num></BoQBkdn>
            <BoQBkdn><Type>Item</Type><Length>4</Length><Num>Yes</Num></BoQBkdn></BoQInfo><BoQBody>
            <BoQCtgy ID="other-title" RNoPart="04"><BoQBody><Itemlist><Item ID="other-item" RNoPart="10"><QU>m²</QU></Item></Itemlist></BoQBody></BoQCtgy>
            <BoQCtgy ID="new-title" RNoPart="07"><BoQBody><Itemlist><Item ID="new-item" RNoPart="10"><QU>m²</QU></Item></Itemlist></BoQBody></BoQCtgy>
            </BoQBody></BoQ></GAEB>
            """;
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(replacementXml));
        var replacement = CatalogReaders.ReadX82(stream, "replacement.x82");
        var window = new AvaTemplateWindow
        {
            PendingPrompt = () => MessageBoxResult.No, LvReplacementPrompt = _ => MessageBoxResult.Yes,
            ShowInTaskbar = false, Left = -10000, Top = -10000
        };
        var editor = Field<TemplateEditor>(window, "editor");
        try
        {
            editor.ImportJson(TemplateJson.Serialize(source));
            Check(window.ReplaceLvCatalog(replacement), "Expected the replacement catalog to be accepted");
            var retained = editor.Document.LvSupplements!.Single();
            Check(retained.IsUnresolved && retained.Id == supplementId && retained.Title.Key == oldTitle.Key
                && retained.AfterSourceItemId == "second" && editor.Document.EffectiveLvEntries.All(entry => entry.Id != supplementId),
                "Keep must retain the old placement as unresolved, not infer a replacement anchor");
            var unresolved = TemplateJson.Serialize(editor.Document);
            var tree = (TreeView)window.FindName("LvCatalogTree");
            var tabs = ((DockPanel)window.Content).Children.OfType<TabControl>().Single();
            tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(tab => tab.Content is DockPanel panel && panel.Children.Contains(tree));
            window.Show();
            Row(tree, "unresolved:" + supplementId).IsSelected = true;
            var edit = (Button)window.FindName("LvSupplementEdit");
            Check(edit.IsEnabled, "Selecting an unresolved supplement must enable editing for explicit reassignment");
            ComboBox TargetPicker(LvSupplementEditorWindow child) => ((DockPanel)child.Content).Children.OfType<StackPanel>()
                .Single().Children.OfType<ComboBox>().Single();
            void Edit() => edit.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

            DriveEditor(window, Edit, child => Check(TargetPicker(child).SelectedItem == null, "The editor must not preselect a new title"));
            Check(TemplateJson.Serialize(editor.Document) == unresolved, "Accepting without choosing a title should preserve the unresolved draft and mapping");

            DriveEditor(window, Edit, child =>
            {
                var targets = TargetPicker(child);
                targets.SelectedItem = targets.Items.OfType<LvSupplementTitleChoice>().Single(choice =>
                    choice.Title.BoqId == "new-boq" && choice.Title.CategoryId == "new-title");
            });
            var reassigned = editor.Document.LvSupplements!.Single();
            Check(!reassigned.IsUnresolved && reassigned.Id == supplementId && reassigned.Title.CategoryId == "new-title"
                && reassigned.AfterSourceItemId == "", "Reassignment must use only the selected title and preserve the supplement ID");
            var effective = editor.Document.EffectiveLvEntries.Single(entry => entry.Id == supplementId);
            Check(effective.BoqId == "new-boq" && effective.Ordinal == "07.20" && effective.Text == retained.Text
                && effective.Unit == retained.Unit && effective.Description == retained.Description,
                "Effective LV must contain the same supplement under the chosen title");
            Check(Row(Row(tree, "category:new-title"), "item:" + supplementId).Tag is CatalogTreeNode { IsUnresolvedLvSupplement: false },
                "Catalog must show the reassigned supplement under its new title");
            Check(System.Text.Json.JsonSerializer.Serialize(editor.Document.Mappings.Single()) == mapping,
                "Reassignment changed the rule, mapped position ID, supplement reference, or quantity");
        }
        finally { window.Close(); }
    }

    private static AvaTemplate Fixture()
    {
        var t = new AvaTemplate { ReviewScope = "LV UI regression" };
        t.BgkCatalog.Entries.Add(new("01-10", "BGK", "", [new("100", "Type")]));
        t.LvCatalog.Entries.AddRange([
            new("first", "boq", ["01"], "01", "First", "First source text", "St"),
            new("second", "boq", ["02"], "02", "Second", "Full source\n  preserved text < 5 & > 1", "m²"),
            new("third", "boq", ["03"], "03", "Third", "Third source text", "m")]);
        t.Mappings.Add(new() { BgkKey = "01-10", TypeNumber = "100", Positions = [new() { LvItemId = "first", Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 2, Unit = "St" } }] });
        return t;
    }

    private static AvaTemplate SnapshotFixture(string detail = "<p>Source long text</p>", bool forSupplements = false)
    {
        var t = Fixture();
        var breakdown = forSupplements ? "<BoQBkdn><Type>Item</Type><Length>4</Length><Num>Yes</Num></BoQBkdn>" : "";
        var xml = "<GAEB xmlns=\"http://www.gaeb.de/GAEB_DA_XML/DA82/3.3\"><BoQ ID=\"boq\"><BoQInfo><Name>LV</Name>" + breakdown + "</BoQInfo><BoQBody><Itemlist><Item ID=\"second\" RNoPart=\"02\"><QU>m²</QU><Description><OutlineText><p>Second</p></OutlineText><DetailTxt>" + detail + "</DetailTxt></Description></Item></Itemlist></BoQBody></BoQ></GAEB>";
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml));
        t.LvCatalog = CatalogReaders.ReadX82(stream, "source.x82");
        t.Mappings[0].Positions[0].LvItemId = "second";
        t.Mappings[0].Positions[0].Quantity = null;
        return t;
    }

    private static void UnsafeOrUnmatchedSnapshotsFallBackToStoredPlainText()
    {
        var t = SnapshotFixture();
        var catalog = t.LvCatalog;
        var entry = catalog.Entries.Single() with { Description = "  literal <p>not markup</p> &lt;example&gt;\n\n  last  " };
        var xml = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(catalog.Source.X82SnapshotBase64!));
        SourceStamp Stamp(string content)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(content);
            return catalog.Source with { X82SnapshotBase64 = Convert.ToBase64String(bytes), Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) };
        }
        var item = System.Xml.Linq.XDocument.Parse(xml).Descendants().Single(element => element.Name.LocalName == "Item").ToString();
        foreach (var source in new[]
        {
            catalog.Source with { X82SnapshotBase64 = null },
            catalog.Source with { X82SnapshotBase64 = "not base64" },
            catalog.Source with { Sha256 = new string('0', 64) },
            Stamp("<malformed"),
            Stamp("<!DOCTYPE GAEB [<!ENTITY unsafe 'not allowed'>]>" + xml),
            Stamp(xml.Replace("ID=\"second\"", "ID=\"other\"", StringComparison.Ordinal)),
            Stamp(xml.Replace("ID=\"boq\"", "ID=\"other-boq\"", StringComparison.Ordinal)),
            Stamp(xml.Replace("</Itemlist>", item + "</Itemlist>", StringComparison.Ordinal)),
            Stamp(xml.Replace("DetailTxt", "OtherText", StringComparison.Ordinal))
        })
        {
            var candidate = new Catalog<LvEntry>(source, [entry]);
            Check(LvPositionDisplay.LongText(candidate, entry) == entry.Description, "Unsafe or unmatched snapshot must leave literal legacy text and whitespace intact");
        }
    }

    private static void ParameterNameLabelExplainsSharedParametersWithoutChangingBinding()
    {
        var source = new ParameterSource { Kind = ParameterKind.ByName, Name = "AVA_Volumen", Spec = "VOLUME", Scope = ParameterScope.Type };
        var editor = new ParameterSourceEditor([], source);
        var nameChoice = Field<ComboBox>(editor, "kind").Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, ParameterKind.ByName));
        Check(Equals(nameChoice.Content, "Parameter nach Name – Familie, Systemfamilie oder gemeinsam genutzte Parameter"), "By-name source label must explicitly say gemeinsam genutzte Parameter");
        var result = editor.ReadSource();
        Check(result.Kind == ParameterKind.ByName && result.Name == source.Name && result.Spec == source.Spec && result.Scope == source.Scope && result.SharedGuid == source.SharedGuid,
            "Label change must not alter source lookup or create model parameters");
    }

    private static void SnapshotKeepsInlineSpacesAndBlankParagraphs()
    {
        var t = SnapshotFixture("<div>\n  <p><span> A</span> <span>B </span></p>\n  <p/>\n  <p>C<br/><br/>D</p>\n</div>");
        Check(LvPositionDisplay.LongText(t.LvCatalog, t.LvCatalog.Entries.Single()) == " A B \n\nC\n\nD",
            "Plain text must preserve inline-only spaces, empty paragraphs and repeated br without XML indentation");
    }

    private static void PrettyPrintedParagraphsHaveNoXmlIndentation()
    {
        var t = SnapshotFixture("\n  <Text>\n    <p>\n      <span>Messtrupp einsetzen.</span>\n    </p>\n    <p/>\n    <p>\n      <span>Gerätekosten</span>\n      <span>einrechnen.</span>\n    </p>\n  </Text>\n");
        Check(LvPositionDisplay.LongText(t.LvCatalog, t.LvCatalog.Entries.Single()) == "Messtrupp einsetzen.\n\nGerätekosten einrechnen.",
            "XML indentation within p/span must not appear in the plain LV long text");
    }

    private static void CatalogDoubleClickOpensSeparateFullDetails()
    {
        var window = new AvaTemplateWindow { PendingPrompt = () => MessageBoxResult.No };
        var editor = Field<TemplateEditor>(window, "editor");
        var source = SnapshotFixture("<p>First<br/>next</p><div>Last</div>");
        var priced = new TemplateEditor();
        priced.ImportJson(TemplateJson.Serialize(source));
        priced.SetLvUnitPrice("second", 12.5m);
        editor.ImportJson(TemplateJson.Serialize(priced.Document));
        typeof(AvaTemplateWindow).GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
        window.ShowInTaskbar = false; window.Left = -10000; window.Top = -10000;
        window.Show();
        try
        {
            var before = TemplateJson.Serialize(editor.Document);
            var tree = (TreeView)window.FindName("LvCatalogTree");
            var row = Row(tree, "item:second");
            Check(((TextBlock)row.Header).Text == "02 Second (12,50 €/m²)", "The LV tree must show the saved override.");
            row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent });
            var detail = window.OwnedWindows.OfType<Window>().SingleOrDefault();
            Check(detail != null && detail.IsVisible, "Catalog double-click must open a separate details window");
            try
            {
                var text = ((DockPanel)detail!.Content).Children.OfType<TextBox>().Single();
                Check(text.IsReadOnly && text.Text == "02 Second (12,50 €/m²)\n\nFirst\nnext\nLast", "Catalog details must show the saved override, blank line and full plain long text.");
                Check(editor.Document.LvCatalog.Entries.Single().UnitPrice == null
                    && editor.Document.LvCatalog.Source == source.LvCatalog.Source, "Price display must not modify the master LV.");
                Check(window.IsVisible && TemplateJson.Serialize(editor.Document) == before, "Opening catalog details closed parent or changed data");
            }
            finally { detail!.Close(); }

            EditPrice("0", "Abbrechen");
            Check(TemplateJson.Serialize(editor.Document) == before, "Cancel must not change the price override.");
            EditPrice("0", "Einheitspreis übernehmen");
            Check(AvaPricing.EffectiveUnitPrice(editor.Document, "second") == 0m
                && ((TextBlock)Row(tree, "item:second").Header).Text == "02 Second (0,00 €/m²)", "An explicit zero must be saved and displayed as priced.");
            EditPrice("", "Einheitspreis übernehmen");
            Check(AvaPricing.EffectiveUnitPrice(editor.Document, "second") == null
                && ((TextBlock)Row(tree, "item:second").Header).Text == "02 Second (0,00 €/m²; EP fehlt)", "Clearing the override must restore the missing master price.");
            EditPrice("17,125", "Einheitspreis übernehmen");
            var reopened = TemplateJson.Deserialize(TemplateJson.Serialize(editor.Document));
            Check(AvaPricing.EffectiveUnitPrice(reopened, "second") == 17.125m
                && ((TextBlock)Row(tree, "item:second").Header).Text == "02 Second (17,125 €/m²)"
                && reopened.LvCatalog.Entries.Single() is { UnitPrice: null, Unit: "m²" }
                && reopened.LvCatalog.Source == source.LvCatalog.Source, "A missing price must be editable without rewriting the master or its unit.");
            var positionEditor = new PositionEditorWindow(reopened, reopened.Mappings[0].Positions[0]);
            try
            {
                var priceDetails = Field<LvPositionDetail>(positionEditor, "lvDetail").Document;
                Check(new TextRange(priceDetails.ContentStart, priceDetails.ContentEnd).Text.StartsWith("02 Second (17,125 €/m²)", StringComparison.Ordinal),
                    "Mapping position details must use the persisted price override.");
            }
            finally { positionEditor.Close(); }

            void EditPrice(string value, string action)
            {
                Exception? failure = null; bool opened = false;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                timer.Tick += (_, _) =>
                {
                    if (window.OwnedWindows.OfType<LvPositionDetailsWindow>().FirstOrDefault() is not { IsVisible: true } child) return;
                    timer.Stop(); opened = true;
                    try
                    {
                        ((TextBox)child.FindName("LvMasterPrice")).Text = value;
                        ((DockPanel)child.Content).Children.OfType<StackPanel>().Single().Children.OfType<WrapPanel>()
                            .Single().Children.OfType<Button>().Single(button => Equals(button.Content, action))
                            .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        Check(!child.IsVisible, "A valid price or cancellation must close the editor.");
                    }
                    catch (Exception ex) { failure = ex; child.Close(); }
                };
                Row(tree, "item:second").IsSelected = true;
                try { timer.Start(); Click(window, "Position bearbeiten…"); }
                finally { timer.Stop(); }
                if (failure != null) throw failure;
                Check(opened, "A selected master LV position must open a price editor.");
            }
        }
        finally { window.Close(); }
    }

    private static void SnapshotMarkupDisplaysFullPlainText()
    {
        var t = SnapshotFixture("<div>Before<p>Alpha <span font-weight=\"bold\">bold</span><br/>next</p><div>Beta &lt; 5 &amp; &gt; 1</div><p xml:space=\"preserve\">  keep  spaces</p>After &amp;lt;literal&amp;gt;</div>");
        var before = TemplateJson.Serialize(t);
        var window = new PositionEditorWindow(t, t.Mappings[0].Positions[0]);
        try
        {
            var detail = Field<LvPositionDetail>(window, "lvDetail");
            var displayed = new TextRange(detail.Document.ContentStart, detail.Document.ContentEnd).Text.ReplaceLineEndings("\n").TrimEnd('\n');
            Check(displayed == "02 Second (0,00 €/m²; EP fehlt)\n\nBefore\nAlpha bold\nnext\nBeta < 5 & > 1\n  keep  spaces\nAfter &lt;literal&gt;",
                "Full source long text must retain br/div/p boundaries and inline spaces without formatting or double-decoding literals");
            Check(TemplateJson.Serialize(t) == before, "Source snapshot or entries were rewritten for display");
        }
        finally { window.Close(); }
    }

    private static void CatalogLabelsAppendExactUnit()
    {
        foreach (var t in new[] { Fixture(), SnapshotFixture() })
        {
            var tree = CatalogTreeModel.BuildLv(t);
            var node = AllNodes(tree).Single(node => node.Key == "item:second");
            Check(node.Label == "02 Second (0,00 €/m²; EP fehlt)" && node.SourceId == "second", "LV tree must identify the missing EP and append the exact unit, preserving ID");
            var picker = new LvPositionPickerWindow(t);
            try
            {
                var row = Row(Field<TreeView>(picker, "tree"), "item:second");
                var label = ((StackPanel)row.Header).Children.OfType<TextBlock>().Single().Text;
                Check(label == node.Label, "Picker must not append duplicate unit after common tree label");
            }
            finally { picker.Close(); }
        }
    }

    private static IEnumerable<CatalogTreeNode> AllNodes(IEnumerable<CatalogTreeNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in AllNodes(node.Children)) yield return child;
        }
    }

    private static void PositionDetailsUsePlainHeadingAndFullText()
    {
        var t = Fixture();
        var before = TemplateJson.Serialize(t);
        var window = new PositionEditorWindow(t, t.Mappings[0].Positions[0]);
        try
        {
            var detail = Field<LvPositionDetail>(window, "lvDetail");
            string DisplayedText() => new TextRange(detail.Document.ContentStart, detail.Document.ContentEnd).Text.ReplaceLineEndings("\n").TrimEnd('\n');
            Check(detail.IsReadOnly && DisplayedText() == "01 First (0,00 €/St; EP fehlt)\n\nFirst source text"
                && ((Run)((Paragraph)detail.Document.Blocks.Single()).Inlines.First()).FontWeight == FontWeights.Bold,
                $"Initial details must show a bold heading and plain long text (text={DisplayedText().Replace("\n", "\\n")}, weight={((Run)((Paragraph)detail.Document.Blocks.Single()).Inlines.First()).FontWeight})");
            window.SelectLvEntry("second");
            Check(DisplayedText() == "02 Second (0,00 €/m²; EP fehlt)\n\nFull source\n  preserved text < 5 & > 1", "Changed details lost source whitespace, literal symbols or full long text");
            Check(TemplateJson.Serialize(t) == before, "Display mutated catalog or mapping");
        }
        finally { window.Close(); }
    }

    private static void TopLevelAddUsesPositionEditor()
    {
        var window = new AvaTemplateWindow { PendingPrompt = () => MessageBoxResult.No };
        var editor = Field<TemplateEditor>(window, "editor");
        editor.ImportJson(TemplateJson.Serialize(Fixture()));
        window.RefreshMappings();
        window.ShowInTaskbar = false; window.Left = -10000; window.Top = -10000;
        window.Show();
        try
        {
            var tree = (TreeView)window.FindName("MappingsTree");
            Row(tree, "position:" + editor.Document.Mappings[0].Id + ":" + editor.Document.Mappings[0].Positions[0].Id).IsSelected = true;
            var sibling = System.Text.Json.JsonSerializer.Serialize(editor.Document.Mappings[0].Positions[0]);
            OpenChild(window, "Leistungsposition hinzufügen…", position =>
            {
                position.SelectLvEntry("second");
                var tabs = ((DockPanel)position.Content).Children.OfType<TabControl>().Single();
                Check(tabs.Items.Count == 2, "Add has no quantity tab"); tabs.SelectedIndex = 1;
                Field<CheckBox>(position, "hasQuantity").IsChecked = true;
                Field<TextBox>(position, "constantValue").Text = "3";
                Click(position, "Position übernehmen");
            });
            Check(window.IsVisible && editor.Document.Mappings[0].Positions.Count == 2, "Add closed parent or did not add position");
            var added = editor.Document.Mappings[0].Positions[1];
            Check(added.LvItemId == "second" && added.Quantity?.Unit == "m²" && added.Quantity.ConstantValue == 3, "Add lost LV identity or quantity");
            Check(System.Text.Json.JsonSerializer.Serialize(editor.Document.Mappings[0].Positions[0]) == sibling, "Add changed sibling IDs/quantity");
            var addedSnapshot = System.Text.Json.JsonSerializer.Serialize(added);
            OpenChild(window, "Leistungsposition hinzufügen…", position =>
            {
                var existing = Row(Field<TreeView>(position, "lvTree"), "item:second");
                Check(!existing.IsEnabled, "A sibling's previously assigned LV position must be disabled");
                Exception? rejected = null;
                position.ErrorReporter = error => rejected = error;
                position.SelectLvEntry("second");
                Click(position, "Position übernehmen");
                Check(rejected is InvalidDataException && position.IsVisible && position.Result == null, "Duplicate position must not be accepted");
                Click(position, "Abbrechen");
            });
            Check(editor.Document.Mappings[0].Positions.Count == 2 && System.Text.Json.JsonSerializer.Serialize(editor.Document.Mappings[0].Positions[1]) == addedSnapshot,
                "Repeated add duplicated existing LV identity or replaced its independent quantity/ID");
            OpenChild(window, "Leistungsposition hinzufügen…", position => { position.SelectLvEntry("third"); Click(position, "Abbrechen"); });
            Check(window.IsVisible && editor.Document.Mappings[0].Positions.Count == 2, "Cancel changed mappings or closed parent");
            Row(tree, "position:" + editor.Document.Mappings[0].Id + ":" + added.Id).IsSelected = true;
            OpenChild(window, "Ausgewählte bearbeiten…", position =>
            {
                Check(position.BuildPosition().Id == added.Id && position.BuildPosition().LvItemId == "second", "Edit changed position identity");
                Click(position, "Abbrechen");
            });
        }
        finally { window.Close(); }
    }

    private static void OpenChild(Window parent, string label, Action<PositionEditorWindow> action)
    {
        Click(parent, label);
        var child = parent.OwnedWindows.OfType<PositionEditorWindow>().SingleOrDefault();
        Check(child != null, "Add/edit must open an owned PositionEditorWindow directly");
        try
        {
            action(child!);
            Check(!child!.IsVisible, "Position test left the owned editor open");
        }
        finally
        {
            if (child?.IsVisible == true) child.Close();
            parent.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    private static TreeViewItem Row(ItemsControl parent, string key)
    {
        TreeViewItem? Find(ItemsControl control)
        {
            foreach (TreeViewItem item in control.Items)
            {
                string? candidate = item.Tag switch { MappingTreeNode mapping => mapping.Key, CatalogTreeNode catalog => catalog.Key, _ => null };
                if (candidate == key) return item;
                if (Find(item) is { } nested) return nested;
            }
            return null;
        }
        return Find(parent) ?? throw new Exception("Missing row " + key + "; current tree keys: "
            + string.Join(", ", parent.Items.OfType<TreeViewItem>().SelectMany(Enumerate).Select(node => node.Key)));

        static IEnumerable<CatalogTreeNode> Enumerate(TreeViewItem row)
        {
            if (row.Tag is CatalogTreeNode node) yield return node;
            foreach (var child in row.Items.OfType<TreeViewItem>())
                foreach (var nested in Enumerate(child)) yield return nested;
        }
    }

    private static void Click(Window window, string label)
    {
        FindButtons((DependencyObject)window.Content).Single(button => Equals(button.Content, label))
            .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        static IEnumerable<Button> FindButtons(DependencyObject parent)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
            {
                if (child is Button button) yield return button;
                foreach (var nested in FindButtons(child)) yield return nested;
            }
        }
    }
    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
}