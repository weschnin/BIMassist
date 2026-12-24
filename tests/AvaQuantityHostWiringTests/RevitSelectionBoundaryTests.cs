using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

internal static class RevitSelectionBoundaryTests
{
    internal static void Run(string host, string command, string root)
    {
        var handler = CSharpSyntaxTree.ParseText(command).GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Single(type => type.Identifier.ValueText == "X31ReviewExternalEventHandler");
        // Compile the actual handler, including its full Execute and transaction recovery paths.
        // Export/picker methods are outside these tests; replace their bodies with tripwires.
        var exports = handler.Members.OfType<MethodDeclarationSyntax>().Where(method => method.Identifier.ValueText is
            "ExportMeasuredX31" or "ExportMeasuredX82" or "ExportConfiguredExcel" or "CreateExportPicker"
            or "EnsureGaebExtension" or "SourceLv" or "ProtectedExportPaths" or "ChooseExportDestination").ToArray();
        var exportContext = handler.Members.OfType<PropertyDeclarationSyntax>()
            .Where(property => property.Identifier.ValueText == "CaptureEditorExportSource");
        var shell = handler.RemoveNodes(exports.Cast<SyntaxNode>().Concat(exportContext), SyntaxRemoveOptions.KeepNoTrivia)!.ToFullString();
        var probe = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Globalization;
            using System.IO;
            using System.Reflection;
            using BIMassist.Ava.Core;
            using BIMassist.Ava.Revit;
            """ + TestDoubles + "\n" + shell.Insert(shell.LastIndexOf('}'), """
                private void ExportMeasuredX31(Document d) => throw new Exception("Unexpected export");
                private void ExportMeasuredX82(Document d) => throw new Exception("Unexpected export");
                private void ExportConfiguredExcel(Document d, AvaQuantityTable t) => throw new Exception("Unexpected export");
                public static object Exercise(string action, bool sameDocument, bool closed, bool sourceValid, bool activeValid, bool shuttingDown)
                {
                    var document = new Document(1) { IsValidObject = sourceValid };
                    var active = new Document(sameDocument ? 1 : 2) { IsValidObject = activeValid };
                    var view = new View();
                    var selection = new Selection();
                    var ui = new UIDocument(active, view, selection);
                    var app = new UIApplication(ui);
                    var window = new AvaQuantityRunWindow();
                    var handler = new X31ReviewExternalEventHandler(document, new HashSet<long>());
                    AvaQuantityTakeoffCommand.Calls = 0;
                    AvaQuantityTakeoffCommand.ReceivedTemplate = null;
                    AvaQuantityTakeoffCommand.Incremental = false;
                    var draft = new AvaTakeoffTemplateSnapshot("working JSON", "working.json", true);
                    var computed = action.StartsWith("computed-", StringComparison.Ordinal);
                    var run = new AvaQuantityRun(1, Guid.NewGuid(), DateTimeOffset.UtcNow, "", "", "", "{}", []);
                    if (computed)
                    {
                        run = run with { Records = new[] { "42", "9007199254740993" }.Select(id =>
                            new AvaQuantityRecord(Guid.NewGuid(), "", "a", "01", "X", "St", id, "", "", "", "", "", "", 1)).ToArray() };
                        AvaComputedElementStorage.Reset(action != "computed-last-marker");
                        window.DisplayedComputedIds = AvaComputedElementStorage.Load(document);
                    }
                    else if (action.StartsWith("uncomputed", StringComparison.Ordinal) || action.StartsWith("missing-", StringComparison.Ordinal))
                    {
                        var uncheckedId = action.Contains("pending", StringComparison.Ordinal) ? "9007199254740993" : "43";
                        run = run with { Records = new[] { "42", uncheckedId, uncheckedId }.Select(id =>
                            new AvaQuantityRecord(Guid.NewGuid(), "", "a", "01", "X", "St", id, "", "", "", "", "", "", 1)).ToArray() };
                        AvaComputedElementStorage.Reset();
                    }
                    handler.UpdateRun(action == "statistics-snapshot" ? null : run);
                    AvaQuantityTakeoffCommand.UpdatedRun = run with { RunId = Guid.NewGuid() };
                    if (action != "legacy-select") handler.RunWindow = window;
                    else handler.Window = new X31ReviewWindow();
                    var pending = action.StartsWith("uncomputed-pending", StringComparison.Ordinal) || action.StartsWith("computed-pending", StringComparison.Ordinal);
                    var pendingReset = action.StartsWith("reset-pending", StringComparison.Ordinal);
                    Transaction.DeferCommit = pending || pendingReset;
                    if (pending) view.UncomputedId = 9007199254740993L;
                    if (action == "read")
                    {
                        var request = handler.GetType().GetMethod("SetReadSelectionRequest");
                        if (request == null) throw new Exception("No queued read-only Revit-selection request");
                        request.Invoke(handler, null);
                        if (selection.Reads != 0) throw new Exception("Cannot access selection before Execute");
                        try { handler.SetRequest(new X31SelectionPlan(["42"], false), false); throw new Exception("Pending read was overwritten"); }
                        catch (InvalidOperationException) { }
                        selection.Ids = [new(9007199254740993L), new(15)];
                    }
                    else if (action.StartsWith("uncomputed", StringComparison.Ordinal))
                    {
                        if (action is "uncomputed-empty" or "uncomputed-unreadable") view.AddUncomputed = false;
                        if (action == "uncomputed-unreadable") Transaction.Unreadable = true;
                        if (action == "uncomputed-rejected") view.RejectIsolation = true;
                        handler.SetUncomputedRequest(action != "uncomputed-select");
                    }
                    else if (action.StartsWith("missing-", StringComparison.Ordinal))
                    {
                        if (action == "missing-select-inactive") view.TemporaryActive = false;
                        if (action == "missing-select-pending") Transaction.DeferCommit = true;
                        handler.SetMissingRequest(action == "missing-isolate");
                    }
                    else if (action.StartsWith("statistics-", StringComparison.Ordinal))
                    {
                        AvaQuantityTakeoffCommand.ZeroRows = action == "statistics-empty";
                        if (action == "statistics-update") handler.SetUpdateRequest(draft);
                        else if (action == "statistics-snapshot") handler.SetRecalculateRequest(true, draft);
                        else handler.SetRecalculateRequest(false);
                        if (AvaQuantityTakeoffCommand.Calls != 0) throw new Exception("Recalculation must wait for Execute.");
                    }
                    else if (action.StartsWith("reset", StringComparison.Ordinal))
                    {
                        if (action == "reset-inactive") view.TemporaryActive = false;
                        var reset = handler.GetType().GetMethod("SetResetIsolationRequest");
                        if (reset == null) throw new Exception("No queued standalone temporary-isolation reset");
                        reset.Invoke(handler, null);
                        if (view.Resets != 0 || Transaction.Commits != 0) throw new Exception("Reset ran outside Execute");
                    }
                    else if (computed)
                    {
                        string[] ids = action == "computed-mark" ? ["9007199254740993", "9007199254740993"]
                            : action == "computed-outside-run" ? ["42", "99"]
                            : action == "computed-marker-only-undo"
                                ? ["42", "9007199254740993"] : ["42"];
                        if (action == "computed-marker-only-undo")
                            AvaComputedElementStorage.Replace([99, 9007199254740993L]); // Undo without changing the saved run.
                        if (action == "computed-unrelated-marker-change")
                            AvaComputedElementStorage.Replace([42, 77]);
                        handler.SetComputedRequest(ids, action is "computed-mark" or "computed-noop", fromCheckbox: true);
                        if (action == "computed-stale-run") handler.UpdateRun(run with { RunId = Guid.NewGuid() });
                        if (action == "computed-storage-error") Transaction.RejectStorageWrite = true;
                        if (action == "computed-unreadable-store") AvaComputedElementStorage.FailReads = true;
                    }
                    else if (action is "refresh-x31" or "undo-x31") handler.SetX31Request();
                    else if (action == "undo-xlsx") handler.SetExcelRequest(new AvaQuantityTable([], []));
                    else if (action == "undo-independent-read") handler.SetReadSelectionRequest();
                    else if (action == "undo-independent-reset") handler.SetResetIsolationRequest();
                    else if (action == "undo-independent-recalculate") handler.SetRecalculateRequest(true, draft);
                    else if (action == "refresh-x82") handler.SetX82Request();
                    else if (action == "refresh-xlsx") handler.SetExcelRequest(new AvaQuantityTable([], []));
                    else if (action == "refresh-missing") handler.SetMissingRequest(true);
                    else if (action == "refresh-uncomputed") handler.SetUncomputedIsolationRequest();
                    else if (action == "refresh-reset") handler.SetResetIsolationRequest();
                    else if (action == "refresh-read") handler.SetReadSelectionRequest();
                    else if (action == "refresh-recalculate") handler.SetRecalculateRequest(true, draft);
                    else handler.SetRequest(new X31SelectionPlan(["42"], false), action == "isolate");
                    if (action.StartsWith("refresh-", StringComparison.Ordinal)
                        && handler.UpdateRun(run with { TemplateJson = "changed content under same identity" }))
                        window.ShowStatus(X31ReviewExternalEventHandler.StaleRunAction);
                    if (action == "equivalent-refresh") handler.UpdateRun(run with { Records = run.Records.ToList() });
                    if (closed) { handler.RunWindow = null; handler.CancelRequest(); }
                    AvaTemplateWindowHost.IsShuttingDown = shuttingDown;
                    app.InCallback = true;
                    AvaQuantityRunStorage.Read = () =>
                    {
                        if (!app.InCallback) throw new Exception("Stored run read outside Execute");
                        if (action == "undo-unreadable" || action == "legacy-select" || action.StartsWith("undo-independent", StringComparison.Ordinal))
                            throw new InvalidDataException("Stored run unreadable");
                        return action.StartsWith("undo-", StringComparison.Ordinal) || action == "computed-archived-run"
                            ? run with { TemplateJson = "different stored snapshot after Undo" } : run;
                    };
                    handler.Execute(app);
                    handler.Execute(app); // Consumed or cancelled requests may not run a second time.
                    if (action == "statistics-update")
                    {
                        if (!AvaQuantityTakeoffCommand.Incremental || !window.DisplayedComputedIds.SetEquals([77]))
                            throw new Exception("Update must use the incremental route and present the confirmed marker readback.");
                    }
                    if (action == "computed-unreadable-store")
                    {
                        if (AvaComputedElementStorage.Writes != 0 || Transaction.Disposals != 0 || window.Marked.Length != 0
                            || !window.Status.Contains("Marker schema prevents reading", StringComparison.Ordinal))
                            throw new Exception("A failed marker read must not open a write transaction or publish new checkbox values.");
                        AvaComputedElementStorage.FailReads = false;
                    }
                    else if (action == "computed-marker-only-undo")
                    {
                        if (AvaComputedElementStorage.Writes != 0 || Transaction.Disposals != 0
                            || !AvaComputedElementStorage.Load(document).SetEquals([99, 9007199254740993L]))
                            throw new Exception("Marker-only Undo in the SAME run: the first stale checkbox click must not overwrite the restored markers.");
                        if (!window.DisplayedComputedIds.SetEquals([99, 9007199254740993L])
                            || !window.Status.Contains("erneut", StringComparison.Ordinal))
                            throw new Exception("The stale click must refresh the checkboxes and tell the user to retry.");
                        handler.SetComputedRequest(["42", "9007199254740993"], !window.DisplayedComputedIds.Contains(42), fromCheckbox: false);
                        handler.Execute(app);
                    }
                    if (action == "missing-select-pending")
                    {
                        app.RaiseIdling();
                        if (selection.Ids.Any() || selection.Writes != 1 || Transaction.Disposals != 0 || window.Status.Contains("selektiert", StringComparison.Ordinal))
                            throw new Exception("A Pending view reset must clear the old selection but not apply candidates, report success or dispose early.");
                        Transaction.CompleteCommit(TransactionStatus.Committed);
                        app.RaiseIdling();
                    }
                    else if (pendingReset)
                    {
                        app.RaiseIdling();
                        if (selection.Writes != 0 || Transaction.Disposals != 0 || window.Status.Contains("ist ausgeschaltet", StringComparison.Ordinal))
                            throw new Exception("A Pending reset must not change selection, report success or dispose early.");
                        Transaction.CompleteCommit(action == "reset-pending-rollback" ? TransactionStatus.RolledBack : TransactionStatus.Committed);
                        app.RaiseIdling();
                    }
                    else if (pending && computed)
                    {
                        app.RaiseIdling();
                        if (window.Marked.Length != 0 || Transaction.Disposals != 0)
                            throw new Exception("Pending computed edits must not be shown before commit or disposed early.");
                        Transaction.CompleteCommit(action == "computed-pending-rollback" ? TransactionStatus.RolledBack : TransactionStatus.Committed);
                        app.RaiseIdling();
                    }
                    else if (pending)
                    {
                        app.RaiseIdling();
                        if (selection.Writes != 0 || !selection.Ids.Select(id => id.Value).SequenceEqual([15L])
                            || Transaction.Disposals != 0 || !window.Status.Contains("nicht bestätigt", StringComparison.Ordinal))
                            throw new Exception("A still-Pending isolation must leave selection unchanged and must not report success or dispose.");
                        view.AddUncomputed = false; // Completion must use the original IDs, not rescan the view.
                        if (action == "uncomputed-pending-view") ui.CurrentView = new View { Id = new(8) };
                        var otherSelection = new Selection();
                        if (action == "uncomputed-pending-project")
                            app.Current = new UIDocument(new Document(2), new View { Id = view.Id }, otherSelection);
                        if (action == "uncomputed-pending-selection-error") selection.RejectWrite = true;
                        if (action == "uncomputed-pending-closed") handler.RunWindow = null;
                        if (action == "uncomputed-pending-shutdown")
                        {
                            handler.RunWindow = null; // previously retired pane, no current host
                            AvaTemplateWindowHost.IsShuttingDown = true;
                            handler.GetType().Assembly.GetType("BIMassist.Ava.Revit.AvaIdlingSubscription")
                                ?.GetMethod("ShutdownAll", BindingFlags.NonPublic | BindingFlags.Static)?.Invoke(null, null);
                            if (app.IdlingSubscriberCount != 0 || Transaction.Disposals != 0 || Transaction.Rollbacks != 0)
                                throw new Exception("Shutdown must detach the retired isolation callback without touching its Pending transaction.");
                        }
                        Transaction.CompleteCommit(action == "uncomputed-pending-rollback"
                            ? TransactionStatus.RolledBack : TransactionStatus.Committed);
                        app.RaiseIdling();
                        app.Current = ui;
                        ui.CurrentView = view;
                        selection.RejectWrite = false;
                        app.RaiseIdling(); // Do not retry after completion, even if the original context is back.
                        if (otherSelection.Writes != 0) throw new Exception("Completion selected elements in the wrong project.");
                    }
                    app.InCallback = false;
                    return new object[] { selection.Reads, selection.Writes, selection.Ids.Select(id => id.Value).ToArray(),
                        view.Resets, view.Isolations, Transaction.Commits, window.Marked, window.Status, ui.ViewReads,
                        view.TemporaryActive, Transaction.Rollbacks, Transaction.Disposals,
                        computed ? AvaComputedElementStorage.Load(document).Order().ToArray() : Array.Empty<long>(), window.Attempt,
                        window.PresentationSteps.ToArray(), AvaQuantityTakeoffCommand.Calls,
                        ReferenceEquals(AvaQuantityTakeoffCommand.ReceivedTemplate, draft), AvaQuantityTakeoffCommand.ReceivedTemplate == null };
                }
            """);
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var paths = new[] { "Ava/Core/AvaQuantityRun.cs", "Ava/Core/AvaQuantityTable.cs", "Ava/Core/X31ElementSelectionPlanner.cs",
            "Ava/Core/X31ReviewReader.cs", "Ava/Core/AvaComputedElementIds.cs", "Ava/Revit/X31ReviewTransactionRecovery.cs" };
        var trees = paths.Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(root, path))))
            .Prepend(CSharpSyntaxTree.ParseText("global using System; global using System.Linq; global using System.Collections.Generic;"))
            .Append(CSharpSyntaxTree.ParseText(probe))
            .Append(CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(root, "Ava/Revit/AvaIdlingSubscription.cs"))
                .Replace("using Autodesk.Revit.UI;", "").Replace("using Autodesk.Revit.UI.Events;", "")));
        var compilation = CSharpCompilation.Create("RevitSelectionBoundaryProbe", trees, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var buffer = new MemoryStream();
        var emitted = compilation.Emit(buffer);
        if (!emitted.Success) throw new Exception(string.Join("\n", emitted.Diagnostics));
        var method = Assembly.Load(buffer.ToArray()).GetType("X31ReviewExternalEventHandler")!.GetMethod("Exercise")!;
        object[] Exercise(string action, bool same = true, bool closed = false, bool sourceValid = true, bool activeValid = true, bool shutdown = false)
        {
            // Transaction counters on the isolated doubles are reset for each action.
            method.DeclaringType!.Assembly.GetType("Transaction")!.GetField("Commits")!.SetValue(null, 0);
            method.DeclaringType!.Assembly.GetType("Transaction")!.GetField("Rollbacks")!.SetValue(null, 0);
            method.DeclaringType!.Assembly.GetType("Transaction")!.GetField("Regenerations")!.SetValue(null, 0);
            method.DeclaringType!.Assembly.GetType("Transaction")!.GetField("Disposals")!.SetValue(null, 0);
            method.DeclaringType!.Assembly.GetType("Transaction")!.GetField("Unreadable")!.SetValue(null, false);
            try { return (object[])method.Invoke(null, [action, same, closed, sourceValid, activeValid, shutdown])!; }
            catch (TargetInvocationException ex) { throw new Exception(ex.InnerException!.Message, ex.InnerException); }
        }
        static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
        var failed = new List<string>();
        foreach (var action in new[] { "refresh-select", "refresh-missing", "refresh-uncomputed", "refresh-x31", "refresh-x82", "refresh-xlsx" })
        {
            var stale = Exercise(action);
            Check((int)stale[1] == 0 && (int)stale[5] == 0 && ((string)stale[7]).Contains("Bitte erneut versuchen", StringComparison.Ordinal),
                $"{action}: A changed snapshot with the same run ID must cancel the old action and ask for retry. Status: {stale[7]}");
        }
        foreach (var action in new[] { "undo-select", "undo-x31", "undo-xlsx", "undo-unreadable" })
        {
            var stale = Exercise(action);
            Check((int)stale[1] == 0 && (int)stale[5] == 0 && ((string)stale[7]).Contains("erneut", StringComparison.OrdinalIgnoreCase),
                $"{action}: Undo or an unreadable stored run must prevent a stale action without reopening the ribbon. Status: {stale[7]}");
        }
        Check((int)Exercise("undo-independent-read")[0] == 1 && (int)Exercise("undo-independent-reset")[3] == 1
            && (int)Exercise("undo-independent-recalculate")[15] == 1 && (int)Exercise("legacy-select")[1] >= 1,
            "Current selection, reset, recalculation and legacy file review must not depend on stored-run access.");
        Check((int)Exercise("equivalent-refresh")[1] == 1, "A content-identical reload must preserve the staged selection.");
        Check((int)Exercise("refresh-reset")[3] == 1 && (int)Exercise("refresh-read")[0] == 1 && (int)Exercise("refresh-recalculate")[15] == 1,
            "A new run must not cancel independent reset, current Revit selection read, or explicit draft recalculation.");
        try
        {
            var select = Exercise("select");
            Check((int)select[0] == 0 && (int)select[1] == 1 && ((long[])select[2]).SequenceEqual([42L])
                && (int)select[3] == 0 && (int)select[4] == 0 && (int)select[5] == 0 && (int)select[8] == 0,
                "Table-to-Revit selection must write only the requested selection, without touching or resetting the view.");
            var uncomputedSelect = Exercise("uncomputed-select");
            Check(((long[])uncomputedSelect[2]).SequenceEqual([43L])
                && (int)uncomputedSelect[4] == 0
                && ((string)uncomputedSelect[7]).Contains("selektiert", StringComparison.Ordinal),
                $"Selecting unreviewed elements must select current-run candidates without isolation. IDs={string.Join(",", (long[])uncomputedSelect[2])}; isolate={uncomputedSelect[4]}; status={uncomputedSelect[7]}");
        }
        catch (Exception ex) { failed.Add(ex.Message); }
        try
        {
            var read = Exercise("read");
            Check((int)read[0] == 1 && (int)read[1] == 0 && (int)read[3] == 0 && (int)read[4] == 0
                && (int)read[5] == 0 && (int)read[8] == 0 && ((long[])read[6]).SequenceEqual((long[])read[2]),
                "Revit-to-table selection must read the callback-time 64-bit IDs, accept equivalent wrappers, and leave the model, view and selection untouched.");
            foreach (var rejected in new[] { Exercise("read", same: false), Exercise("read", closed: true),
                         Exercise("read", sourceValid: false), Exercise("read", activeValid: false), Exercise("read", shutdown: true) })
                Check((int)rejected[0] == 0 && (int)rejected[1] == 0 && ((long[])rejected[6]).Length == 0,
                    "A mismatched, invalid, closed or shutting-down project/window must not read or deliver IDs.");
            Check(host.Contains("postReadSelection: () => Post(h => h.SetReadSelectionRequest())", StringComparison.Ordinal)
                && host.Contains("externalEvent.Raise()", StringComparison.Ordinal), "The modeless button must post through the registered ExternalEvent.");
        }
        catch (Exception ex) { failed.Add(ex.Message); }
        var isolate = Exercise("isolate");
        Check((int)isolate[3] == 1 && (int)isolate[4] == 1 && (int)isolate[5] == 2,
            "Explicit isolation must reset and apply through the existing checked transactions.");
        var uncomputed = Exercise("uncomputed");
        Check(((long[])uncomputed[2]).SequenceEqual([43L]) && (int)uncomputed[3] == 1
            && (int)uncomputed[4] == 1 && (int)uncomputed[5] == 1,
            "Uncomputed isolation must include only run IDs without a review marker, never the missing ID 44.");
        var missingRows = Exercise("missing-isolate");
        Check(((long[])missingRows[2]).SequenceEqual([44L]) && (int)missingRows[3] == 1
            && (int)missingRows[4] == 1 && (int)missingRows[5] == 1,
            "Missing isolation must include only candidates absent from the run, even after prior temporary isolation.");
        var selectMissing = Exercise("missing-select");
        Check(((long[])selectMissing[2]).SequenceEqual((long[])missingRows[2]) && (int)selectMissing[1] == 2
            && (int)selectMissing[3] == 1 && (int)selectMissing[4] == 0 && (int)selectMissing[5] == 1
            && !(bool)selectMissing[9] && (int)selectMissing[10] == 0,
            "Missing selection must clear the old selection and commit the reset before collecting the same regular-view IDs as isolation.");
        var selectRegular = Exercise("missing-select-inactive");
        Check(((long[])selectRegular[2]).SequenceEqual([44L]) && (int)selectRegular[1] == 2 && (int)selectRegular[3] == 0
            && (int)selectRegular[5] == 0 && !(bool)selectRegular[9] && (int)selectRegular[11] == 0,
            "Missing selection must be transaction-free if the view is already unfiltered.");
        var selectPending = Exercise("missing-select-pending");
        Check(((long[])selectPending[2]).Length == 0 && (int)selectPending[1] == 1
            && !(bool)selectPending[9] && (int)selectPending[11] == 1
            && ((string)selectPending[7]).Contains("erneut", StringComparison.OrdinalIgnoreCase),
            "An unresolved reset confirms only the reset later and needs a fresh selection request.");
        var reset = Exercise("reset");
        Check(((long[])reset[2]).SequenceEqual([15L]) && (int)reset[1] == 0 && (int)reset[3] == 1
            && (int)reset[4] == 0 && (int)reset[5] == 1 && !(bool)reset[9],
            "Standalone reset must disable temporary isolation in one transaction while preserving selection.");
        foreach (var untouched in new[] { Exercise("reset-inactive"), Exercise("reset", same: false), Exercise("reset", closed: true) })
            Check((int)untouched[1] == 0 && (int)untouched[3] == 0 && (int)untouched[5] == 0,
                "Inactive, mismatched and closed contexts must not change the view or selection.");
        foreach (bool rollback in new[] { false, true })
        {
            var completedReset = Exercise(rollback ? "reset-pending-rollback" : "reset-pending");
            Check((bool)completedReset[9] == rollback && (int)completedReset[1] == 0 && (int)completedReset[11] == 1
                && ((string)completedReset[7]).Contains(rollback ? "nicht aufgehoben" : "ist ausgeschaltet", StringComparison.Ordinal),
                "A standalone reset must report only the confirmed terminal result and preserve selection.");
        }
        Check(host.Contains("postResetIsolation: () => Post(h => h.SetResetIsolationRequest())", StringComparison.Ordinal),
            "Standalone reset must run through the modeless ExternalEvent.");
        foreach (var action in new[] { "statistics-measured", "statistics-empty" })
        {
            var report = Exercise(action);
            var attempt = (string)report[13];
            Check(attempt.Contains("BGK-Statistik: 2 ohne Kennzeichnung, 1 ohne Zuordnung.", StringComparison.Ordinal)
                && !attempt.Contains("abgebrochen", StringComparison.Ordinal),
                "Informational BGK counts must reach the independently savable attempt, including zero-row outcomes.");
            Check((int)report[15] == 1 && (bool)report[17]
                && ((string[])report[14]).SequenceEqual(action == "statistics-empty" ? ["attempt"] : ["markers", "run", "attempt"]),
                "A default recalculation must execute once without a snapshot and install the report separately from any saved run refresh.");
        }
        var fromDraft = Exercise("statistics-snapshot");
        Check((int)fromDraft[15] == 1 && (bool)fromDraft[16] && ((string[])fromDraft[14]).SequenceEqual(["markers", "run", "attempt"]),
            "A first calculation must deliver the exact queued working template snapshot before publishing its run and attempt.");
        var update = Exercise("statistics-update");
        Check((int)update[15] == 1 && (bool)update[16] && ((string[])update[14]).SequenceEqual(["markers", "run", "attempt"]),
            "An update must use the queued template and install the confirmed markers before rebuilding the rows.");
        var rejectedRecalculate = Exercise("statistics-measured", same: false);
        Check((int)rejectedRecalculate[15] == 0 && ((string[])rejectedRecalculate[14]).SequenceEqual(["attempt"])
            && ((string)rejectedRecalculate[13]).Contains("nicht gestartet", StringComparison.Ordinal),
            "A document preflight rejection must leave a savable attempt without executing takeoff.");
        foreach (var abandoned in new[] { Exercise("statistics-snapshot", closed: true), Exercise("statistics-snapshot", shutdown: true) })
            Check((int)abandoned[15] == 0 && ((string[])abandoned[14]).Length == 0,
                "Queued recalculation must not run or publish a report after the pane closes or the workspace shuts down.");
        var pendingCommit = Exercise("uncomputed-pending");
        Check((int)pendingCommit[1] == 1 && ((long[])pendingCommit[2]).SequenceEqual([9007199254740993L]),
            "Confirmed Pending uncomputed isolation must select its original 64-bit complement exactly once.");
        Check((int)pendingCommit[11] == 1 && ((string)pendingCommit[7]).Contains("1 Revit-Element(e) temporär isoliert.", StringComparison.Ordinal),
            "Confirmed Pending isolation must release the transaction and report success.");
        foreach (var action in new[] { "uncomputed-pending-project", "uncomputed-pending-view" })
        {
            var switched = Exercise(action);
            Check((int)switched[1] == 0 && ((long[])switched[2]).SequenceEqual([15L]) && (int)switched[11] == 1,
                $"{action}: Switching context must suppress deferred selection without preventing transaction cleanup.");
            Check(((string)switched[7]).Contains("temporär isoliert; Auswahl nicht geändert", StringComparison.Ordinal),
                $"{action}: Report the isolation commit and that selection was skipped after the context changed.");
        }
        var selectionError = Exercise("uncomputed-pending-selection-error");
        Check((int)selectionError[1] == 1 && ((long[])selectionError[2]).SequenceEqual([15L])
            && ((string)selectionError[7]).Contains("temporär isoliert; Auswahl konnte nicht aktualisiert werden", StringComparison.Ordinal)
            && ((string)selectionError[7]).Contains("Selection rejected", StringComparison.Ordinal),
            "A deferred selection exception must report the committed isolation and the selection failure separately.");
        var rolledBack = Exercise("uncomputed-pending-rollback");
        Check((int)rolledBack[1] == 0 && ((long[])rolledBack[2]).SequenceEqual([15L]) && (int)rolledBack[11] == 1
            && ((string)rolledBack[7]).Contains("nicht übernommen", StringComparison.Ordinal),
            "A rolled-back Pending isolation must leave selection unchanged and must not report a commit.");
        var rejectedIsolation = Exercise("uncomputed-rejected");
        Check((int)rejectedIsolation[5] == 0 && (bool)rejectedIsolation[9] && ((long[])rejectedIsolation[2]).SequenceEqual([15L]),
            "A rejected isolation must preserve the previous temporary view and selection.");
        var empty = Exercise("uncomputed-empty");
        Check((int)empty[3] == 1 && (int)empty[4] == 0 && (int)empty[5] == 0
            && (int)empty[10] == 1 && (bool)empty[9] && ((long[])empty[2]).SequenceEqual([15L]),
            "An empty complement must roll back the temporary reset and preserve the previous view and selection.");
        var unreadable = Exercise("uncomputed-unreadable");
        Check((int)unreadable[10] == 1 && (int)unreadable[11] == 0
            && ((string)unreadable[7]).Contains("unbestätigt", StringComparison.OrdinalIgnoreCase),
            "An unreadable rollback status must retain the transaction and report uncertainty, not dispose or report a preserved view as confirmed.");
        foreach (var (action, expected) in new (string, long[])[]
        {
            ("computed-mark", [42, 99, 9007199254740993L]), ("computed-unmark", [99]), ("computed-pending", [99]), ("computed-last-marker", []),
            ("computed-marker-only-undo", [42, 99, 9007199254740993L]), ("computed-unrelated-marker-change", [77])
        })
        {
            var result = Exercise(action);
            Check((int)result[5] == 1 && ((long[])result[12]).SequenceEqual(expected)
                && ((long[])result[6]).Order().SequenceEqual(expected) && (int)result[1] == 0 && (int)result[4] == 0,
                action + ": Update exactly the requested run's 64-bit IDs, preserve other IDs and show the confirmed project state without changing the model selection or view.");
        }
        foreach (var rejected in new[] { Exercise("computed-outside-run"), Exercise("computed-stale-run"),
                     Exercise("computed-archived-run"), Exercise("computed-unmark", same: false), Exercise("computed-unmark", closed: true),
                     Exercise("computed-pending-rollback"), Exercise("computed-unreadable-store") })
            Check(((long[])rejected[12]).SequenceEqual([42L, 99L]) && ((long[])rejected[6]).Length == 0,
                "A stale, invalid, closed, switched or rolled-back computed edit must not change stored or displayed status.");
        var storageError = Exercise("computed-storage-error");
        Check((int)storageError[5] == 0 && (int)storageError[10] == 1 && ((long[])storageError[12]).SequenceEqual([42L, 99L])
            && ((string)storageError[7]).Contains("Berechnungsstatus", StringComparison.Ordinal),
            "A rejected status write must roll back and report an error about the status, not an isolation error.");
        var noOp = Exercise("computed-noop");
        Check((int)noOp[5] == 0 && (int)noOp[11] == 0 && ((long[])noOp[12]).SequenceEqual([42L, 99L]),
            "An already satisfied marking request must not open a transaction or write a new Undo entry.");


        if (failed.Count > 0) throw new Exception(string.Join("\n", failed));
        var closedWhilePending = Exercise("uncomputed-pending-closed");
        Check((int)closedWhilePending[1] == 0 && (int)closedWhilePending[11] == 1,
            "A retired pane must allow normal transaction recovery without applying deferred selection.");
        var pendingAtShutdown = Exercise("uncomputed-pending-shutdown");
        Check((int)pendingAtShutdown[1] == 0 && (int)pendingAtShutdown[11] == 0,
            "After shutdown no late selection, status or transaction disposal may run.");
        Console.WriteLine("PASS actual Revit handler with API doubles: run and marker-only Undo, explicit bulk markers, failed reads, selection, isolation and shutdown");
    }

    private const string TestDoubles = """
        namespace Autodesk.Revit.Exceptions
        {
            class ApplicationException(string message) : System.Exception(message);
            class ArgumentException(string message) : ApplicationException(message);
        }
        interface IExternalEventHandler { }
        sealed record ElementId(long Value);
        class Element { }
        sealed class Group : Element { public ElementId[] GetMemberIds() => []; }
        sealed class Document(int identity)
        {
            public bool IsValidObject { get; set; } = true;
            public bool IsReadOnly => false;
            public void Regenerate() { if (!Transaction.Open) throw new Exception("Regenerate outside transaction"); Transaction.Regenerations++; }
            public string Title => IsValidObject ? $"Project {identity}" : throw new Exception("Invalid document title read");
            public Element? GetElement(ElementId id) => id.Value == 42 ? new Element() : null;
            public override bool Equals(object? other) => other is Document document && document.GetHashCode() == identity;
            public override int GetHashCode() => identity;
        }
        sealed class UIApplication(UIDocument ui)
        {
            public UIDocument Current { get; set; } = ui;
            public bool InCallback { get => ui.Selection.InCallback; set => ui.Selection.InCallback = value; }
            public UIDocument ActiveUIDocument => InCallback ? Current : throw new Exception("Outside callback");
            public event EventHandler<IdlingEventArgs>? Idling;
            public int IdlingSubscriberCount => Idling?.GetInvocationList().Length ?? 0;
            public void RaiseIdling()
            {
                Current.Selection.InCallback = true;
                Idling?.Invoke(this, new IdlingEventArgs());
            }
        }
        sealed class UIDocument(Document document, View view, Selection selection)
        {
            public Document Document => document;
            public int ViewReads { get; private set; }
            public View CurrentView { get; set; } = view;
            public View ActiveView { get { ViewReads++; return CurrentView; } }
            public Selection Selection => selection;
        }
        sealed class Selection
        {
            public bool InCallback;
            public int Reads;
            public int Writes;
            public bool RejectWrite;
            public ElementId[] Ids = [new(15)];
            public ICollection<ElementId> GetElementIds() { CheckContext(); Reads++; return Ids; }
            public void SetElementIds(IEnumerable<ElementId> ids)
            {
                CheckContext();
                if (Transaction.Open) throw new Exception("Selection must wait for the checked transaction");
                Writes++;
                if (RejectWrite) throw new Exception("Selection rejected");
                Ids = ids.ToArray();
            }
            private void CheckContext() { if (!InCallback) throw new Exception("Outside callback"); }
        }
        sealed class View
        {
            public bool IsTemplate => false;
            public ElementId Id { get; init; } = new(4);
            public int Resets;
            public int Isolations;
            public bool AddUncomputed = true;
            public long UncomputedId = 43;
            public bool RejectIsolation;
            public bool TemporaryActive = true;
            public bool IsInTemporaryViewMode(TemporaryViewMode mode) => TemporaryActive;
            public void DisableTemporaryViewMode(TemporaryViewMode mode)
            {
                RequireTransaction();
                var previous = TemporaryActive;
                Transaction.Restore = () => TemporaryActive = previous;
                TemporaryActive = false;
                Resets++;
            }
            public void IsolateElementsTemporary(IEnumerable<ElementId> ids)
            {
                RequireTransaction();
                if (RejectIsolation) throw new Exception("Isolation rejected");
                TemporaryActive = true;
                Isolations++;
            }
            private static void RequireTransaction() { if (!Transaction.Open) throw new Exception("Missing checked transaction"); }
        }
        enum TemporaryViewMode { TemporaryHideIsolate }
        static class FilteredElementCollector { public static bool IsViewValidForElementIteration(Document d, ElementId id) => true; }
        static class X31ReviewViewCandidates
        {
            public static ElementId[] FindExcluded(Document d, View v) => Array.Empty<ElementId>();
            public static ElementId[] Find(Document d, View v, IEnumerable<long> ids) =>
                (v.TemporaryActive ? new long[] { 42 }
                    : v.Resets > 0 && Transaction.Regenerations == 0 ? throw new Exception("View collector used before regeneration")
                    : v.AddUncomputed ? [42, 44, v.UncomputedId] : [42, 44])
                    .Where(id => !ids.Contains(id)).Select(id => new ElementId(id)).ToArray();
        }
        static class AvaQuantityRunStorage
        {
            public static Func<AvaQuantityRun?> Read = null!;
            public static AvaQuantityRun? Load(Document document) => Read();
        }
        static class AvaComputedElementStorage
        {
            private static readonly HashSet<long> Ids = [42];
            public static bool FailReads;
            public static int Writes;
            public static void Reset(bool includeOther = true) { Replace(includeOther ? [42, 99] : [42]); FailReads = false; Writes = 0; }
            public static void Replace(IEnumerable<long> ids) { Ids.Clear(); Ids.UnionWith(ids); }
            public static IReadOnlySet<long> Load(Document d) => FailReads
                ? throw new Autodesk.Revit.Exceptions.ArgumentException("Marker schema prevents reading") : Ids.ToHashSet();
            public static void Save(Document d, IEnumerable<long> ids)
            {
                if (!Transaction.Open) throw new Exception("Missing checked transaction");
                Writes++;
                var previous = Ids.ToArray();
                Transaction.Restore = () => { Ids.Clear(); Ids.UnionWith(previous); };
                Ids.Clear(); Ids.UnionWith(ids);
                if (Transaction.RejectStorageWrite) { Transaction.RejectStorageWrite = false; throw new InvalidOperationException("Write rejected"); }
            }
        }
        sealed class IdlingEventArgs : EventArgs { }
        enum TransactionStatus { Uninitialized, Started, Pending, Committed, RolledBack }
        sealed class Transaction : IDisposable
        {
            public static bool RejectStorageWrite;
            public static bool Open;
            public static int Commits;
            public static int Rollbacks;
            public static int Regenerations;
            public static int Disposals;
            public static bool Unreadable;
            public static bool DeferCommit;
            public static bool DeferRollback;
            private static Transaction? pending;
            private TransactionStatus status;
            public static Action? Restore;
            public Transaction(Document d, string name) { }
            public TransactionStatus Start() { if (Open) throw new Exception("Nested transaction"); Open = true; Restore = null; return status = TransactionStatus.Started; }
            public TransactionStatus Commit()
            {
                if (!Open) throw new Exception("No open transaction");
                Commits++;
                if (DeferCommit) { pending = this; return status = TransactionStatus.Pending; }
                Open = false;
                Restore = null;
                return status = TransactionStatus.Committed;
            }
            public static void CompleteCommit(TransactionStatus result)
            {
                if (pending == null) throw new Exception("Expected Pending commit");
                if (result == TransactionStatus.RolledBack) Restore?.Invoke();
                pending.status = result;
                pending = null;
                Open = false;
                Restore = null;
            }
            public TransactionStatus GetStatus() => Unreadable ? throw new Exception("Status unavailable") : status;
            public TransactionStatus RollBack()
            {
                Rollbacks++;
                if (DeferRollback) { DeferRollback = false; pending = this; return status = TransactionStatus.Pending; }
                Restore?.Invoke(); Restore = null; Open = false;
                return status = TransactionStatus.RolledBack;
            }
            public Transaction GetFailureHandlingOptions() => this;
            public Transaction SetForcedModalHandling(bool modal) => this;
            public void SetFailureHandlingOptions(Transaction transaction) { }
            public void Dispose() { if (Open) throw new Exception("Unconfirmed transaction"); Disposals++; }
        }
        sealed class X31ReviewWindow { public void ShowStatus(string message) { } }
        sealed class AvaQuantityRunWindow
        {
            public bool IsVisible => true;
            public long[] Marked = [];
            public IReadOnlySet<long> DisplayedComputedIds = new HashSet<long>();

            public string Status = "";
            public string Attempt = "";
            public List<string> PresentationSteps = [];
            public void SetAttemptReport(string summary, string text, Func<string, Func<string, bool>, bool> save) { Attempt = summary; PresentationSteps.Add("attempt"); }
            public void MarkRevitSelection(IReadOnlyCollection<long> ids) => Marked = ids.ToArray();
            public bool IsComputedElementId(long id) => DisplayedComputedIds.Contains(id);
            public void SetComputedElementIds(IReadOnlyCollection<long> ids) { Marked = ids.ToArray(); DisplayedComputedIds = ids.ToHashSet(); PresentationSteps.Add("markers"); }
            public void ShowStatus(string message) => Status = message;
            public void SetRun(AvaQuantityRun run) => PresentationSteps.Add("run");
        }
        static class AvaTemplateWindowHost { public static bool IsShuttingDown { get; set; } }
        enum Result { Succeeded, Cancelled, Failed }
        sealed class AvaQuantityAttemptReport(string summary)
        {
            public string Summary => summary;
            public string Text => summary;
            public bool Save(string path, Func<string, bool> confirmOverwrite) => throw new Exception("Unexpected automatic report save");
            public static AvaQuantityAttemptReport NotStarted(AvaQuantityRun? run, bool visibleOnly, string reason)
                => new("Neuberechnung nicht gestartet: " + reason);
        }
        static class AvaQuantityTakeoffCommand
        {
            public static bool ZeroRows;
            public static int Calls;
            public static bool Incremental;
            public static AvaQuantityRun UpdatedRun = null!;
            public static AvaTakeoffTemplateSnapshot? ReceivedTemplate;
            public static Result Recalculate(UIApplication app, bool visibleOnly, Action<AvaQuantityRun> updated, out string message,
                out AvaQuantityAttemptReport report, AvaTakeoffTemplateSnapshot? template,
                Action<IReadOnlySet<long>> presentComputed, Func<bool> isCurrent)
            {
                Calls++;
                ReceivedTemplate = template;
                message = "BGK-Statistik: 2 ohne Kennzeichnung, 1 ohne Zuordnung.";
                report = new(message);
                if (!ZeroRows && isCurrent())
                {
                    presentComputed(new HashSet<long> { 77 });
                    updated(UpdatedRun);
                }
                return ZeroRows ? Result.Cancelled : Result.Succeeded;
            }
            public static Result Update(UIApplication app, Action<AvaQuantityRun> updated, out string message,
                out AvaQuantityAttemptReport report, AvaTakeoffTemplateSnapshot? template,
                Action<IReadOnlySet<long>> presentComputed, Func<bool> isCurrent, bool visibleOnly = false)
            {
                Incremental = true;
                return Recalculate(app, visibleOnly, updated, out message, out report, template, presentComputed, isCurrent);
            }
        }
        """;
}
