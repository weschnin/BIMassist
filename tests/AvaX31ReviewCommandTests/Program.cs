using Autodesk.Revit.DB;
using BIMassist.Ava.Core;
using BIMassist.Ava.Revit;
using BIMassist.Ava.Views;
using System.Windows;
using System.Windows.Controls;
using System.IO;

internal static class Program
{
    private enum FakeTransactionStatus { Uninitialized, Started, Pending, Committed, RolledBack }

    [STAThread]
    private static void Main()
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }
        QuantityRunWindowTests.GroupingAlwaysReflectsCurrentChoice();
        QuantityRunWindowTests.SettingsRoundTripAndRefresh();
        QuantityRunWindowTests.SortByHeader();
        QuantityRunWindowTests.TwoActionRowsAndMissingCallbacks();
        QuantityRunWindowTests.ExcelCapturesCurrentPresentation();
        QuantityRunWindowTests.ExcelEmptyStateIsVisible();
        QuantityRunWindowTests.DisplayRoundsWithoutChangingStoredValues();
        var document = new Document();
        var rollbackCalls = 0;
        var pendingRecovery = X31ReviewTransactionRecovery.Resolve(
            () => FakeTransactionStatus.Pending, () => { rollbackCalls++; return FakeTransactionStatus.RolledBack; },
            FakeTransactionStatus.Started, FakeTransactionStatus.Pending,
            status => status is FakeTransactionStatus.Committed or FakeTransactionStatus.RolledBack);
        Check(!pendingRecovery.CanDispose && rollbackCalls == 0,
            "Pending failure handling must neither retry rollback nor dispose the transaction.");
        foreach (var result in new[] { FakeTransactionStatus.Pending, FakeTransactionStatus.Started })
        {
            var held = X31ReviewTransactionRecovery.Resolve(
                () => FakeTransactionStatus.Started, () => { rollbackCalls++; return result; },
                FakeTransactionStatus.Started, FakeTransactionStatus.Pending,
                status => status is FakeTransactionStatus.Committed or FakeTransactionStatus.RolledBack);
            Check(!held.CanDispose && held.Status == result,
                $"Rollback result {result} must keep the transaction for later recovery.");
        }
        var rolledBack = X31ReviewTransactionRecovery.Resolve(
            () => FakeTransactionStatus.Started, () => { rollbackCalls++; return FakeTransactionStatus.RolledBack; },
            FakeTransactionStatus.Started, FakeTransactionStatus.Pending,
            status => status is FakeTransactionStatus.Committed or FakeTransactionStatus.RolledBack);
        Check(rolledBack.CanDispose && rolledBack.Status == FakeTransactionStatus.RolledBack,
            "A terminal rollback status must permit transaction cleanup.");
        var alreadyCommitted = X31ReviewTransactionRecovery.Resolve(
            () => FakeTransactionStatus.Committed, () => throw new Exception("rollback must not run"),
            FakeTransactionStatus.Started, FakeTransactionStatus.Pending,
            status => status is FakeTransactionStatus.Committed or FakeTransactionStatus.RolledBack);
        Check(alreadyCommitted.CanDispose && alreadyCommitted.Status == FakeTransactionStatus.Committed,
            "An already committed transaction must be cleaned up without rollback.");
        var statusError = X31ReviewTransactionRecovery.Resolve<FakeTransactionStatus>(
            () => throw new InvalidOperationException("status unavailable"), () => FakeTransactionStatus.RolledBack,
            FakeTransactionStatus.Started, FakeTransactionStatus.Pending,
            status => status is FakeTransactionStatus.Committed or FakeTransactionStatus.RolledBack);
        Check(!statusError.CanDispose && statusError.Error?.Message == "status unavailable",
            "An unreadable transaction status must not permit cleanup.");
        var rollbackError = X31ReviewTransactionRecovery.Resolve(
            () => FakeTransactionStatus.Started, () => throw new InvalidOperationException("rollback unavailable"),
            FakeTransactionStatus.Started, FakeTransactionStatus.Pending,
            status => status is FakeTransactionStatus.Committed or FakeTransactionStatus.RolledBack);
        Check(!rollbackError.CanDispose && rollbackError.Error?.Message == "rollback unavailable",
            "A failed Started rollback must retain the transaction for another recovery attempt.");
        var view = new View { Id = new(500) };
        var otherView = new View { Id = new(501) };
        document.Elements.AddRange([view, otherView]);
        Element Add(long id, CategoryType category = CategoryType.Model, long categoryId = 10)
        {
            var element = new Element { Id = new(id), Category = new Category { CategoryType = category, Id = new(categoryId) } };
            element.VisibleInViews.Add(view.Id.Value);
            document.Elements.Add(element);
            return element;
        }
        Add(1); // included by one review row
        Add(2); // included by another review row, not the selected row
        Add(3); // system-family instance (wall, floor etc.) with no AVA classification
        var family = new FamilyInstance { Id = new(4) }; family.VisibleInViews.Add(view.Id.Value); document.Elements.Add(family);
        Add(5).HiddenInViews.Add(view.Id.Value);
        Add(6, categoryId: 11); view.HiddenCategoryIds.Add(11);
        Add(7, CategoryType.Annotation);
        document.Elements.Add(new ElementType { Id = new(8), VisibleInViews = { 500 } });
        document.Elements.Add(new Element { Id = new(9), VisibleInViews = { 501 } });
        var link = new RevitLinkInstance { Id = new(10) }; link.VisibleInViews.Add(500); document.Elements.Add(link);
        var linkedImport = new ImportInstance { Id = new(11), IsLinked = true }; linkedImport.VisibleInViews.Add(500); document.Elements.Add(linkedImport);
        Add(12); // temporarily hidden
        foreach (var id in new[] { 13032132L, 17810710L })
            Add(id).Category!.CanAddSubcategory = false; // camera resources share CategoryType.Model
        Add(13).ViewSpecific = true; // view-owned detail, not a physical host instance
        var first = new X31ReviewRow(1, "01", "a", X31ReviewRowKind.Quantity, "", "1=", "1", null, null, ["1"], false);
        var second = new X31ReviewRow(2, "02", "b", X31ReviewRowKind.Quantity, "", "1=", "2", null, null, ["2"], false);
        var review = new X31ReviewDocument("sample.x31", [first, second], []);
        var included = review.Rows.SelectMany(row => row.ElementIdsForSelection).Select(long.Parse);
        var candidates = X31ReviewViewCandidates.Find(document, view, included);
        Check(candidates.Select(id => id.Value).OrderBy(id => id).SequenceEqual([3L, 4L, 12L]),
            "Expected only missing visible model instances (including system families), excluding ALL review rows and hidden/non-model items.");
        var physicalDocument = new Document();
        var physicalView = new View { Id = new(900), Category = null };
        physicalDocument.Elements.Add(physicalView);
        foreach (var id in new[] { 19100416L, 19101312L, 19101376L })
            physicalDocument.Elements.Add(new FamilyInstance { Id = new(id), VisibleInViews = { 900 } });
        foreach (var id in new[] { 13032132L, 17810710L })
            physicalDocument.Elements.Add(new Element { Id = new(id), VisibleInViews = { 900 },
                Category = new() { Name = "Kameras", CanAddSubcategory = false } });
        physicalDocument.Elements.Add(new Autodesk.Revit.DB.Mechanical.Zone { Id = new(570537), VisibleInViews = { 900 } });
        physicalDocument.Elements.Add(new ModelLine { Id = new(6247427), VisibleInViews = { 900 } });
        Check(X31ReviewViewCandidates.Find(physicalDocument, physicalView, [19100416L, 19101312L])
                .Select(id => id.Value).SequenceEqual([19101376L]),
            "Three physical beams plus cameras, HVAC zone and model line must select only the genuinely unmeasured beam.");
        Check(X31ReviewViewCandidates.Find(physicalDocument, physicalView, []).Select(id => id.Value)
                .SequenceEqual([19100416L, 19101312L, 19101376L]),
            "With no included rows the missing scope must retain all three unmarked physical beams, never the resources.");
        // Crop-space bounding boxes, including a rotated view frame, use the
        // transformed corner extrema; disjoint and touching cases stay distinct.
        Check(!X31ReviewViewCandidates.OverlapsRectangle(0, 0, 10, 10, 11, 2, 12, 3),
            "A model instance entirely beyond the rectangular crop must be excluded.");
        Check(X31ReviewViewCandidates.OverlapsRectangle(0, 0, 10, 10, 9, 2, 12, 3),
            "A partially cropped model instance must be retained.");
        Check(X31ReviewViewCandidates.OverlapsRectangle(0, 0, 10, 10, 10, 2, 12, 3),
            "An instance touching the boundary must be retained conservatively.");
        Check(!X31ReviewViewCandidates.OverlapsBox(0, 0, 0, 10, 10, 10, 11, 2, 2, 12, 3, 3),
            "An instance outside the active 3D section box must be excluded.");
        Check(X31ReviewViewCandidates.OverlapsBox(0, 0, 0, 10, 10, 10, 9, 2, 2, 12, 3, 12),
            "A partly intersecting 3D instance must be retained.");
        candidates = X31ReviewViewCandidates.Find(document, view, included, element => element.Id.Value != 12);
        Check(candidates.Select(id => id.Value).OrderBy(id => id).SequenceEqual([3L, 4L]),
            "An out-of-crop model instance returned by the view collector must not be selected.");
        view.TemporaryHideIsolateActive = true;
        view.TemporaryVisibleElementIds.UnionWith([1, 2, 3, 4]);
        candidates = X31ReviewViewCandidates.Find(document, view, included);
        Check(candidates.Select(id => id.Value).OrderBy(id => id).SequenceEqual([3L, 4L]),
            "Temporary-hide/isolate-invisible instances must be excluded.");
        view.IsTemplate = true;
        try { X31ReviewViewCandidates.Find(document, view, included); throw new Exception("Template view accepted"); }
        catch (InvalidOperationException) { }
        view.IsTemplate = false;
        try { X31ReviewViewCandidates.Find(document, new View { Id = new(777) }, included); throw new Exception("Invalid view accepted"); }
        catch (InvalidOperationException) { }

        bool? missingIsolation = null;
        X31SelectionPlan? rowPlan = null;
        var window = new X31ReviewWindow(review, (plan, _) => rowPlan = plan, isolate => missingIsolation = isolate);
        try
        {
            Check(window.ReviewGrid.Columns.Select(column => column.Header?.ToString()).SequenceEqual(
                ["OZ", "Kurztext", "Zeilentyp", "Bemerkung", "Formelnummer", "Berechnungsansatz", "Ergebnis", "Einheit"]),
                "Review must show every requested quantity field in separate columns.");
            Check(window.ReviewGrid.Columns.All(column => column.Width.IsAuto),
                "Every review column must size to its optimal content width.");
            Check(window.SelectButton.Content?.ToString() == "Selektieren" && window.IsolateButton.Content?.ToString() == "Isolieren",
                "Existing included-row buttons changed.");
            Check(missingIsolation == null, "Window posted an action before a click.");
            window.SelectMissingButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(missingIsolation == false && rowPlan == null, "Missing-select button must post its own view-wide action without row selection.");
            missingIsolation = null;
            window.IsolateMissingButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(missingIsolation == true && rowPlan == null, "Missing-isolate button must post a separate isolation action.");
            window.ReviewGrid.SelectedItem = first;
            window.SelectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(rowPlan?.ElementIds.SequenceEqual(["1"]) == true, "Existing row-select action changed.");
        }
        finally { window.Close(); }
        QuantityRunWindowTests.OpensTemplateOnExplicitClick();
        var runRecord = new AvaQuantityRecord(Guid.NewGuid(), "B0000001", "Item1", "0010", "Menge", "m",
            "12", "Length", "Length=3", "Teilbereich (Instanz)", "Raum A", "Familie", "Typ", 3m);
        var savedRun = new AvaQuantityRun(AvaQuantityRunCodec.CurrentSchemaVersion, Guid.NewGuid(), DateTimeOffset.UtcNow,
            "Testprojekt", "", "alle Elemente", "{}", [runRecord]);
        IReadOnlyList<string>? requestedIds = null;
        bool? requestedIsolation = null;
        var requestedX31 = false;
        var requestedX82 = false;
        var runWindow = new AvaQuantityRunWindow(savedRun, [new GroupingParameterOption("Teilbereich", ParameterScope.Instance)], (ids, isolate) =>
        {
            requestedIds = ids;
            requestedIsolation = isolate;
        }, () => requestedX31 = true, () => requestedX82 = true, _ => { }, _ => { },
            actionsEnabled: false, selectionActionsEnabled: true, x31ExportEnabled: true, x82ExportEnabled: true);
        try
        {
            var runLayout = (Grid)runWindow.Content;
            var runToolbar = runLayout.Children.OfType<WrapPanel>().OrderBy(Grid.GetRow).First();
            var runButtons = runLayout.Children.OfType<WrapPanel>().SelectMany(panel => panel.Children.OfType<Button>())
                .ToDictionary(button => button.Content?.ToString() ?? string.Empty);
            var grouping = runToolbar.Children.OfType<ComboBox>().Single(combo => combo.DisplayMemberPath == "DisplayName");
            Check(grouping.IsEnabled, "Saved-run grouping must be selectable without another Revit transaction.");
            var runGrid = runLayout.Children.OfType<DataGrid>().Single();
            Check(runWindow.GroupingDescriptionCount == 1, "The saved grouping parameter and value must group the run rows initially.");
            grouping.SelectedIndex = 0;
            Check(runWindow.GroupingDescriptionCount == 0, "Selecting no grouping must remove the local grouping view.");
            grouping.SelectedIndex = 1;
            Check(runWindow.GroupingDescriptionCount == 1, "Selecting a saved grouping parameter must regroup locally.");
            Check(runButtons["Selektieren"].IsEnabled && runButtons["Isolieren"].IsEnabled,
                "Select and Isolate must remain available when recalculation and exports are not yet connected.");
            Check(!runButtons["Neu berechnen"].IsEnabled && runButtons["X31 exportieren"].IsEnabled
                && runButtons["X82 exportieren"].IsEnabled,
                "Implemented exports must be available while unimplemented recalculation stays disabled.");
            runGrid.SelectedItem = runGrid.Items[0];
            runButtons["Selektieren"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(requestedIds?.SequenceEqual(["12"]) == true && requestedIsolation == false,
                "Select must post only the selected row's Revit IDs without isolation.");
            runButtons["Isolieren"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(requestedIds?.SequenceEqual(["12"]) == true && requestedIsolation == true,
                "Isolate must be a separate action using the selected row's Revit IDs.");
            runWindow.Show();
            runWindow.UpdateLayout();
            Check(runLayout.Children.OfType<WrapPanel>().OrderBy(Grid.GetRow).ElementAt(1).Children.OfType<ComboBox>().Count() == 0,
                "The X31 export toolbar must not offer an identity choice, even with default legacy settings.");
            runButtons["X31 exportieren"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(requestedX31, "X31 must post through its independent callback without an identity argument.");
            runButtons["X82 exportieren"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(requestedX82, "X82 export must post through its independent callback.");
        }
        finally { runWindow.Close(); }
        bool? requestedVisibility = null;
        var calculatingWindow = new AvaQuantityRunWindow(savedRun, [], (_, _) => { }, () => { }, () => { },
            _ => { }, visible => requestedVisibility = visible);
        try
        {
            var layout = (Grid)calculatingWindow.Content;
            var toolbar = layout.Children.OfType<WrapPanel>().OrderBy(Grid.GetRow).First();
            var visibility = toolbar.Children.OfType<CheckBox>().Single();
            visibility.IsChecked = true;
            var calculate = toolbar.Children.OfType<Button>().Single(button => Equals(button.Content, "Neu berechnen"));
            Check(calculate.IsEnabled && visibility.IsEnabled, "Recalculation and the active-view switch must be enabled together.");
            calculate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(requestedVisibility == true, "Recalculate must post the selected active-view scope, not read Revit from WPF.");
            var refreshed = savedRun with { ProjectTitle = "Aktualisiertes Projekt", CreatedUtc = savedRun.CreatedUtc.AddMinutes(1),
                Records = [runRecord with { GroupingParameter = "", GroupingValue = "", Result = 9m }] };
            calculatingWindow.SetRun(refreshed);
            var heading = layout.Children.OfType<StackPanel>().Single();
            Check(heading.Children.OfType<TextBlock>().Any(text => text.Text.Contains("Aktualisiertes Projekt")),
                "Refreshing a calculated run must also update project and timestamp metadata.");
            var selector = toolbar.Children.OfType<ComboBox>().Single(combo => combo.DisplayMemberPath == "DisplayName");
            Check(selector.Items.Count == 3, "After recalculation no grouping parameter from the previous run may remain offered.");
        }
        finally { calculatingWindow.Close(); }
        var snapshotRecord = runRecord with
        {
            GroupingValues = new Dictionary<string, string> { ["Teilbereich (Instanz)"] = "Raum A", ["Gewerk (Typ)"] = "Rohbau" }
        };
        var snapshotWindow = new AvaQuantityRunWindow(savedRun with { Records = [snapshotRecord] }, [], (_, _) => { },
            () => { }, () => { }, _ => { }, _ => { });
        try
        {
            var layout = (Grid)snapshotWindow.Content;
            var toolbar = layout.Children.OfType<WrapPanel>().OrderBy(Grid.GetRow).First();
            var selector = toolbar.Children.OfType<ComboBox>().Single(combo => combo.DisplayMemberPath == "DisplayName");
            var grid = layout.Children.OfType<DataGrid>().Single();
            Check(selector.Items.Count == 5, "Every captured grouping parameter must be offered without querying the live document.");
            selector.SelectedItem = selector.Items.Cast<object>().Single(item =>
                Equals(item.GetType().GetProperty("DisplayName")!.GetValue(item), "Gewerk (Typ)"));
            var row = grid.Items[0];
            Check(Equals(row.GetType().GetProperty("GroupingValue")!.GetValue(row), "Rohbau"),
                "Changing grouping must use that parameter's own saved value, not the previous group's label.");
            Check(snapshotWindow.CaptureSettings().Grouping == "Gewerk (Typ)",
                "Presentation settings must identify the currently selected grouping parameter.");
        }
        finally { snapshotWindow.Close(); }
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Commands", "AvaX31ReviewCommand.cs")))
            root = root.Parent;
        Check(root != null, "Could not locate production command source.");
        var command = File.ReadAllText(Path.Combine(root!.FullName, "Commands", "AvaX31ReviewCommand.cs"));
        Check(command.Contains("workspace.LoadLast()", StringComparison.Ordinal)
            && command.Contains("new X31ReviewPosition(", StringComparison.Ordinal)
            && command.Contains("X31ReviewReader.ReadFile(dialog.FileName, positions, X31Writer.EvaluateReb91)", StringComparison.Ordinal),
            "Review must load exact position metadata and evaluate emitted REB91 approaches with the production evaluator.");
        Check(command.Contains("handler.SetMissingRequest(", StringComparison.Ordinal)
            && command.Contains("X31ReviewViewCandidates.Find(", StringComparison.Ordinal)
            && command.Contains("review.Rows.SelectMany(row => row.ElementIdsForSelection)", StringComparison.Ordinal)
            && command.Contains("uiDocument.ActiveView", StringComparison.Ordinal)
            && command.Contains("uiDocument.ActiveView.IsolateElementsTemporary(allIds)", StringComparison.Ordinal),
            "The command must wire both missing actions through the Revit external event, compare every X31 row, and isolate in the active view.");
        var runHost = File.ReadAllText(Path.Combine(root.FullName, "Ava", "Revit", "AvaQuantityRunWindowHost.cs"));
        Check(!runHost.Contains("MatchesProject(", StringComparison.Ordinal),
            "A run loaded from project storage must remain openable after first Save, Save As or moving the RVT.");
        Check(runHost.Contains("currentWindow?.Close()", StringComparison.Ordinal)
            && runHost.Contains("currentWindow = window", StringComparison.Ordinal)
            && runHost.Contains("currentHandler?.IsForDocument(document) == true", StringComparison.Ordinal)
            && runHost.Contains("currentWindow.SetRun(run)", StringComparison.Ordinal)
            && runHost.Contains("currentWindow.Activate()", StringComparison.Ordinal),
            "Repeated ribbon execution must refresh the same-document window and retire a different-document window.");
        Check(runHost.Contains("SetRecalculateRequest", StringComparison.Ordinal)
            && command.Contains("AvaQuantityTakeoffCommand.Recalculate(", StringComparison.Ordinal)
            && command.Contains("RunWindow?.SetRun(", StringComparison.Ordinal)
            && !runHost.Contains("actionsEnabled: false", StringComparison.Ordinal),
            "The saved-run window must route recalculation through ExternalEvent and refresh the same window.");
        Check(command.Contains("internal sealed class X31ReviewExternalEventHandler", StringComparison.Ordinal)
            && command.Contains("public AvaQuantityRunWindow? RunWindow", StringComparison.Ordinal)
            && command.Contains("SetX31Request()", StringComparison.Ordinal)
            && command.Contains("public void SetX82Request()", StringComparison.Ordinal)
            && command.Contains("AvaQuantityRunExport.SaveX31(", StringComparison.Ordinal)
            && command.Contains("AvaQuantityRunExport.SaveX82(", StringComparison.Ordinal)
            && runHost.Contains("new AvaX31ReviewCommand.X31ReviewExternalEventHandler(", StringComparison.Ordinal)
            && runHost.Contains("ExternalEvent.Create(handler)", StringComparison.Ordinal)
            && runHost.Contains("handler.SetRequest(new X31SelectionPlan(elementIds, SelectionIncomplete: false), isolate)", StringComparison.Ordinal)
            && runHost.Contains("Post(handler.SetX31Request)", StringComparison.Ordinal)
            && runHost.Contains("Post(handler.SetX82Request)", StringComparison.Ordinal),
            "The persisted-run window must route Select/Isolate and measured GAEB exports through the checked ExternalEvent handler.");
        var measuredX31 = command[command.IndexOf("private void ExportMeasuredX31", StringComparison.Ordinal)..
            command.IndexOf("private void ExportMeasuredX82", StringComparison.Ordinal)];
        Check(measuredX31.IndexOf("CreateExportPicker(", StringComparison.Ordinal) >
                measuredX31.IndexOf("X31Writer.RevitIdForMeasuredRemark(record.RevitElementId)", StringComparison.Ordinal)
            && measuredX31.Contains("X31Writer.RevitIdForMeasuredRemark(record.RevitElementId)", StringComparison.Ordinal)
            && measuredX31.Contains("AvaQuantityRunExport.SaveX31(temporary, quantityRun)", StringComparison.Ordinal),
            "The fixed numeric X31 path must preflight exact Revit IDs before creating the picker and save exclusively in Revit ID mode.");
        var templateHost = File.ReadAllText(Path.Combine(root.FullName, "Commands", "AvaTemplateCommand.cs"));
        var templateOpen = command.IndexOf("AvaTemplateCommand.Open(app, owner)", StringComparison.Ordinal);
        var activeDocumentCheck = command.IndexOf("!sourceDocument.Equals(activeDocument)", StringComparison.Ordinal);
        var returnToTakeoff = templateHost.IndexOf("AvaQuantityTakeoffCommand.Open(application)", StringComparison.Ordinal);
        var modalClose = templateHost.IndexOf("if (!window.TakeoffNavigationRequested)", StringComparison.Ordinal);
        var returnDocumentCheck = templateHost.IndexOf("!sourceDocument.Equals(activeDocument)", StringComparison.Ordinal);
        Check(runHost.Contains("Post(handler.SetTemplateRequest)", StringComparison.Ordinal)
            && activeDocumentCheck >= 0 && templateOpen > activeDocumentCheck
            && modalClose >= 0 && returnDocumentCheck > modalClose && returnToTakeoff > returnDocumentCheck,
            "Navigation must use the active-project-checked ExternalEvent, then wait for a successful modal close and revalidate the same document before routing back.");
        Check(command.IndexOf("X31ReviewViewCandidates.Find(document, uiDocument.ActiveView, includedIds)", StringComparison.Ordinal)
                < command.IndexOf("if (!ClearPreviousTemporaryIsolation(app, uiDocument, document)) return;", StringComparison.Ordinal),
            "Candidate snapshot must respect temporary hide/isolate before resetting the view mode.");
        Check(!command.Contains("using var transaction = new Transaction(document, \"AVA – vorherige", StringComparison.Ordinal)
            && command.Contains("if (!ClearPreviousTemporaryIsolation(app, uiDocument, document)) return;", StringComparison.Ordinal)
            && command.Contains("pendingReset", StringComparison.Ordinal)
            && command.Contains("X31ReviewTransactionRecovery.Resolve(", StringComparison.Ordinal),
            "A Pending reset must retain its transaction and stop this request before another transaction starts.");
        var candidateSource = File.ReadAllText(Path.Combine(root.FullName, "Ava", "Revit", "X31ReviewViewCandidates.cs"));
        Check(candidateSource.Contains("view.CropBoxActive", StringComparison.Ordinal)
            && candidateSource.Contains("GetCropRegionShapeManager()", StringComparison.Ordinal)
            && candidateSource.Contains("view is View3D view3D", StringComparison.Ordinal)
            && candidateSource.Contains("view3D.IsSectionBoxActive", StringComparison.Ordinal)
            && candidateSource.Contains("view3D.GetSectionBox()", StringComparison.Ordinal)
            && candidateSource.Contains("inverse.OfPoint(box.Transform.OfPoint(", StringComparison.Ordinal)
            && candidateSource.Contains("OverlapsRectangle(crop.Min.X", StringComparison.Ordinal)
            && candidateSource.Contains("OverlapsBox(sectionBox.Min.X", StringComparison.Ordinal),
            "The host adapter must check 2D crop and 3D section-box geometry in their transformed coordinate frames.");
        Check(!command.Contains("nicht enthaltenen sichtbaren Modellelemente", StringComparison.Ordinal),
            "A bounding-box candidate is not necessarily visible/actually drawn.");
        Console.WriteLine("PASS: view-wide missing candidates, crop policy, and reset lifecycle wiring (API doubles/static; no live Revit).");
    }
}
