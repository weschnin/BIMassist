using BIMassist.Commands;
using Autodesk.Revit.UI;
using System.Text.RegularExpressions;
using BIMassist.Ava.Core;
using BIMassist.Ava.Revit;
using BIMassist.Ava.Views;
using BIMassist.Views;
using Autodesk.Revit.DB;
using QuantityHandler = BIMassist.Commands.AvaX31ReviewCommand.X31ReviewExternalEventHandler;

var command = new AvaTemplateCommand();
var app = new UIApplication();
var data = new ExternalCommandData { Application = app };
string message = "";
var result = command.Execute(data, ref message, new ElementSet());
Check(result == Result.Succeeded && ReferenceEquals(app, WpfOwner.LastOwner)
    && WpfOwner.LastWindow is { IsVisible: true, QuantityPane: { ActionsEnabled: false } }
    && WpfOwner.ShownModeless && ExternalEvent.LastQuantityEvent == null,
    "The ribbon must show the file-only workspace modelessly with an inert quantity pane when no project is active.");
var fileEditor = WpfOwner.LastWindow!;
fileEditor.QuantityPane!.OpenX31();
fileEditor.QuantityPane.OpenX82();
Check(AvaFileViewerSession.LastX31 == (fileEditor, fileEditor.Template.Json)
    && ReferenceEquals(AvaFileViewerSession.LastX82, fileEditor),
    "Both file viewers must remain available without a project, owned by the workspace.");
var fileViewer = AvaFileViewerSession.Latest!;
fileEditor.Close();
Check(fileViewer.Disposed && fileEditor.QuantityPane.PresentationClosed,
    "Closing a file-only workspace must release its embedded presentation and viewer session.");

var source = new Document(1);
app.ActiveUIDocument = new(source);
WpfOwner.ThrowOnShow = true;
result = command.Execute(data, ref message, new ElementSet());
Check(result == Result.Failed && message.Contains("test window failure", StringComparison.Ordinal)
    && ExternalEvent.LastBgkEvent?.DisposeCalls == 1 && ExternalEvent.LastQuantityEvent?.DisposeCalls == 1,
    "A failed workspace Show must preserve the original error and release both events.");
WpfOwner.ThrowOnShow = false;

static AvaQuantityRun Run(string marker) => new(1, Guid.NewGuid(), DateTimeOffset.UtcNow, "Project", "", "Model", marker, []);
var runA = Run("run A template");
var runB = Run("run B template");
var switchedDocument = new Document(2);
var switchedRun = Run("project 2 template");
AvaQuantityRunStorage.Runs[source] = runA;
AvaComputedElementStorage.Ids[source] = new HashSet<long> { 42 };
var editor = OpenEditor();
var pane = editor.QuantityPane!;
var handler = QuantityHandler.Last!;
var captureEditorExportSource = handler.CaptureEditorExportSource!;
editor.ExportSource = (new("working.x82"), "working-source-path", null, null);
Check(captureEditorExportSource() == editor.ExportSource, "Quantity export must read the live editor source rather than its opening snapshot.");
var signal = ExternalEvent.LastQuantityEvent!;
var bgkSignal = ExternalEvent.LastBgkEvent!;
Check(editor.LvExportProjectPath == source.PathName && pane.ActionsEnabled && ReferenceEquals(pane.CurrentRun, runA)
    && pane.ComputedIds?.SetEquals([42L]) == true && ReferenceEquals(handler.Run, runA),
    "Opening the editor must capture the RVT path and load that project's run and computed IDs into the same pane/handler.");
pane.OpenX31();
var projectViewers = AvaFileViewerSession.Latest!;
Check(AvaFileViewerSession.LastX31 == (editor, runA.TemplateJson), "X31 must prefer the current run's frozen template.");

app.ActiveUIDocument = new(new Document(1)); // Distinct wrapper for the same project.
AvaQuantityRunStorage.Runs[source] = runB;
AvaComputedElementStorage.Ids[source] = new HashSet<long> { 57 };
editor.WindowState = System.Windows.WindowState.Minimized;
Check(ReferenceEquals(editor, OpenEditor()) && ReferenceEquals(editor.QuantityPane, pane)
    && ReferenceEquals(signal, ExternalEvent.LastQuantityEvent) && ReferenceEquals(bgkSignal, ExternalEvent.LastBgkEvent)
    && ReferenceEquals(handler.Run, runB) && ReferenceEquals(pane.CurrentRun, runB) && pane.ComputedIds?.SetEquals([57L]) == true
    && pane.RefreshSteps.SequenceEqual(["computed", "run"]) && WpfOwner.ShowCalls == 2 && editor.Activations == 1
    && editor.WindowState == System.Windows.WindowState.Normal && editor.ClosePrompts == 0,
    "Same-project ribbon reuse must restore the one workspace and refresh the stored quantity and computed IDs without closing or prompting.");

editor.Template = new("working draft", "template.json", true);
var draft = editor.Template;
AvaQuantityRunWindowHost.Show(app, switchedDocument, switchedRun);
Check(editor.QuantityTabSelections == 0 && ReferenceEquals(pane.CurrentRun, runB),
    "The legacy entry must reject a different project before touching the tab or run.");
AvaQuantityRunWindowHost.Show(app, source, runA);
Check(editor.QuantityTabSelections == 1 && ReferenceEquals(editor.QuantityPane, pane) && WpfOwner.ShowCalls == 2
    && ReferenceEquals(pane.CurrentRun, runA) && ReferenceEquals(editor.Template, draft) && editor.ClosePrompts == 0,
    "The legacy entry must select the quantity tab in the existing workspace without prompting to discard or save the draft.");
pane.OpenX31();
Check(AvaFileViewerSession.LastX31 == (editor, runA.TemplateJson), "The viewer must see the reloaded snapshot, not the snapshot at construction.");

signal.NextRaise = ExternalEventRequest.Denied;
WithoutDocumentReads(() => pane.Recalculate(false));
Check(pane.Attempt?.Contains("nicht angenommen", StringComparison.Ordinal) == true && pane.SaveAttempt != null
    && ReferenceEquals(pane.CurrentRun, runA) && ReferenceEquals(handler.Run, runA) && handler.QueuedTemplate == null,
    "A denied recalculation must publish its own savable report without replacing or invalidating the saved run.");
WithoutDocumentReads(() => pane.Recalculate(true));
Check(ReferenceEquals(handler.QueuedTemplate, draft), "Recalculation must queue the working template snapshot without reading Revit from WPF.");
pane.QueueSettings!(new());
var settings = AvaQuantityViewSettingsSession.Queued.Last();
settings.Notify(AvaQuantityViewSettingsSession.SavedMessage);
Check(pane.Status == null, "Successful queued settings must not replace pane status.");

app.ActiveUIDocument = new(switchedDocument);
AvaQuantityRunStorage.Runs[switchedDocument] = switchedRun;
var queuedBeforeSwitch = AvaQuantityViewSettingsSession.Queued.Count;
var oldPaneStillAttached = false;
pane.SettledOnClose = () =>
{
    oldPaneStillAttached = ReferenceEquals(editor.QuantityPane, pane);
    return new();
};
Check(ReferenceEquals(OpenEditor(), editor) && editor.LvExportProjectPath == switchedDocument.PathName
    && !ReferenceEquals(editor.QuantityPane, pane) && ReferenceEquals(editor.QuantityPane!.CurrentRun, switchedRun)
    && pane.PresentationClosed && projectViewers.Disposed && settings.Document.Equals(source)
    && AvaQuantityViewSettingsSession.Closed.Count(s => ReferenceEquals(s, settings)) == 1
    && signal.DisposeCalls == 1 && handler.RunWindow == null && handler.QueuedTemplate == null
    && WpfOwner.ShowCalls == 2 && ReferenceEquals(editor.Template, draft) && editor.ClosePrompts == 0,
    "Project switch must retain the draft but replace and dispose the old project pane, viewers, settings and event.");
Check(oldPaneStillAttached && AvaQuantityViewSettingsSession.Queued.Count == queuedBeforeSwitch + 1
    && ReferenceEquals(AvaQuantityViewSettingsSession.Queued.Last(), settings),
    "The old pane must capture its settled layout before replacement and queue it only to its own project session.");
Check(handler.CaptureEditorExportSource == null, "The old quantity handler must not retain an editor-source callback.");
try { captureEditorExportSource(); throw new Exception("A captured export continued after its pane detached."); }
catch (System.IO.InvalidDataException) { }
signal.Dispatch(app);
WithoutDocumentReads(() => pane.Recalculate(false));
settings.Notify("late settings warning");
Check(handler.Executions == 0 && signal.RaiseCalls == 2 && pane.Status == null,
    "A disposed project pane must not replay its queued run, raise a new request or receive settings callbacks.");

var finalPane = editor.QuantityPane!;
var finalSignal = ExternalEvent.LastQuantityEvent!;
QuantityHandler.Last!.HasStagedRunAction = true;
AvaQuantityRunStorage.FailLoad = true;
try { OpenEditor(); }
finally { AvaQuantityRunStorage.FailLoad = false; }
Check(finalPane.CurrentRun == null && finalPane.Status is { } refreshStatus
    && refreshStatus.Contains("Invalid persisted run", StringComparison.Ordinal)
    && refreshStatus.Contains(QuantityHandler.StaleRunAction, StringComparison.Ordinal),
    "A failed reload must surface both the read error and retry status from a cancelled staged action.");
editor.Close();
Check(finalPane.PresentationClosed && finalSignal.DisposeCalls == 1 && bgkSignal.DisposeCalls == 1,
    "Closing the workspace must detach both project action sessions.");
Console.WriteLine("PASS unified workspace: file-only mode, failed show, same-document reload, in-place legacy tab, project switch and close (API/WPF doubles)");

BgkTransferBoundaryTests.Run(app);

var badLayoutRead = new Autodesk.Revit.Exceptions.InvalidOperationException("Schema blocks reading the layout");
var badMarkerRead = new Autodesk.Revit.Exceptions.ArgumentException("Marker entity has an incompatible field");
var oldMarkers = AvaComputedElementStorage.Ids[source];
foreach (var (layoutError, markerError) in new (Exception?, Exception?)[]
    {
        (badLayoutRead, null), (null, badMarkerRead), (badLayoutRead, badMarkerRead),
        (new Autodesk.Revit.Exceptions.InvalidObjectException("The layout entity became invalid"),
            new System.IO.InvalidDataException("Invalid marker payload"))
    })
{
    app.ActiveUIDocument = new(source);
    AvaQuantityViewSettingsStorage.LoadError = layoutError;
    AvaComputedElementStorage.LoadError = markerError;
    try
    {
        var degraded = OpenEditor();
        var degradedPane = degraded.QuantityPane!;
        Check(degraded.BgkRevitActionsEnabled && degraded.PostBgkRevitAction != null
            && degradedPane.ActionsEnabled && degradedPane.CurrentRun != null,
            "An unreadable optional store must not block opening LV/AVA, BGK or calculation.");
        degradedPane.OpenX31(); degradedPane.OpenX82();
        Check((degradedPane.QueueSettings == null) == (layoutError != null)
            && (degradedPane.ComputedIds == null) == (markerError != null),
            "Only the failing optional store must be disabled, and unknown markers must not appear loaded.");
        Check(degradedPane.Status is { } warning
            && (layoutError == null || warning.Contains(layoutError.Message, StringComparison.Ordinal))
            && (markerError == null || warning.Contains(markerError.Message, StringComparison.Ordinal)),
            "The optional store warning must identify each actual read failure.");
        var raises = ExternalEvent.LastQuantityEvent!.RaiseCalls;
        var markerHandler = QuantityHandler.Last!;
        WithoutDocumentReads(() => degradedPane.SetComputed?.Invoke(["42"], true, true));
        WithoutDocumentReads(() => degradedPane.SetComputed?.Invoke(["42"], false, false));
        degradedPane.ReviewUncomputed?.Invoke(true);
        Check(ExternalEvent.LastQuantityEvent.RaiseCalls == raises + (markerError == null ? 3 : 0)
            && ReferenceEquals(AvaComputedElementStorage.Ids[source], oldMarkers),
            "Do not schedule marker writes or unchecked isolation if the marker store is unreadable.");
        Check(markerHandler.ComputedRequests.Select(request => (request.Ids.Single(), request.Computed, request.FromCheckbox))
                .SequenceEqual(markerError == null ? [("42", true, true), ("42", false, false)] : []),
            "The pane must route checkbox and explicit bulk intent through the quantity event without model reads at click time.");
        degraded.Close();
    }
    finally
    {
        AvaQuantityViewSettingsStorage.LoadError = null;
        AvaComputedElementStorage.LoadError = null;
    }
}
foreach (var (layoutError, markerError) in new (Exception?, Exception?)[]
    {
        (new System.InvalidOperationException("Unexpected layout programming failure"), null),
        (null, new Autodesk.Revit.Exceptions.ArgumentNullException("Unexpected null API argument"))
    })
{
    AvaQuantityViewSettingsStorage.LoadError = layoutError;
    AvaComputedElementStorage.LoadError = markerError;
    try
    {
        var error = layoutError ?? markerError!;
        Check(command.Execute(data, ref message, new ElementSet()) == Result.Failed
            && message.Contains(error.Message, StringComparison.Ordinal),
            "Programming faults must reach the command boundary, not become optional-store warnings.");
    }
    finally
    {
        AvaQuantityViewSettingsStorage.LoadError = null;
        AvaComputedElementStorage.LoadError = null;
    }
}
Console.WriteLine("PASS optional Revit store read failures degrade independently without hiding programming faults");

editor = OpenEditor();
pane = editor.QuantityPane!;
signal = ExternalEvent.LastQuantityEvent!;
bgkSignal = ExternalEvent.LastBgkEvent!;
WithoutDocumentReads(() => editor.PostBgkRevitAction!(new BgkRevitRequest.ChooseReference()));
bgkSignal.Dispatch(app); // Construct the BGK action session before testing its shutdown.
var bgkClosesBeforeShutdown = AvaBgkRevitActions.CloseCalls;
WithoutDocumentReads(() => pane.Recalculate(false));
WithoutDocumentReads(() => editor.PostBgkRevitAction!(new BgkRevitRequest.ChooseReference()));
var shutdownHandler = QuantityHandler.Last!;
var executedBeforeShutdown = AvaBgkRevitActions.Executed.Count;
editor.ThrowOnShutdown = true;
try { AvaTemplateWindowHost.CloseForShutdown(); throw new Exception("Expected the test close failure."); }
catch (InvalidOperationException failure) when (failure.Message == "test close failure") { }
signal.Dispatch(app);
bgkSignal.Dispatch(app);
Check(editor.IsStopping && editor.ClosePrompts == 0 && editor.PostBgkRevitAction == null
    && pane.PresentationClosed && shutdownHandler.RunWindow == null && shutdownHandler.Executions == 0
    && AvaBgkRevitActions.Executed.Count == executedBeforeShutdown && signal.DisposeCalls == 1 && bgkSignal.DisposeCalls == 1
    && AvaTemplateCommand.Open(app) == Result.Cancelled,
    "Shutdown must set the guard, dispose both action sessions even if close throws, and reject pending callbacks and new openings.");
Check(AvaBgkRevitActions.CloseCalls == bgkClosesBeforeShutdown + 1 && !AvaBgkRevitActions.LastCloseMayAccessModel,
    "Single-workspace shutdown must not enter the BGK model/transaction recovery path from OnShutdown.");

AvaTemplateWindow OpenEditor()
{
    Check(AvaTemplateCommand.Open(app) == Result.Succeeded, "Workspace open failed.");
    return WpfOwner.LastWindow!;
}
void WithoutDocumentReads(Action post)
{
    app.AllowDocumentRead = false;
    try { post(); }
    finally { app.AllowDocumentRead = true; }
}
static void Check(bool success, string failure)
{
    if (!success) throw new Exception(failure);
}

string? root = AppContext.BaseDirectory;
while (root != null && !File.Exists(Path.Combine(root, "App.cs"))) root = Directory.GetParent(root)?.FullName;
if (root == null) throw new Exception("Repository root not found.");
string ribbon = File.ReadAllText(Path.Combine(root, "App.cs"));
var viewsGroup = Regex.Match(ribbon, @"new\s+PulldownButtonData\(\s*""Ansichten""\s*,\s*""Ansichten""\s*\)");
Check(viewsGroup.Success, "The Ansichten pulldown is missing.");
string viewsStart = Regex.Split(ribbon[(viewsGroup.Index + viewsGroup.Length)..], @"new\s+PulldownButtonData\(|panel\.AddSeparator\(")[0];
var firstViewCommand = Regex.Match(viewsStart, @"new\s+PushButtonData\([^;]+?""(BIMassist\.Commands\.\w+)""");
Check(firstViewCommand.Groups[1].Value == "BIMassist.Commands.RestoreSectionBoxCommand",
    "Schnittbereich verwalten must be the first command in Ansichten.");
Check(viewsStart.Contains("new PushButtonData(\"Temporäre Ansicht speichern\", \"Temporäre Ansicht speichern\"", StringComparison.Ordinal),
    "The temporary view save action must use the requested ribbon caption.");
foreach (string commandName in new[] { "SaveTemporaryViewCommand", "RestoreTemporaryViewCommand" })
    Check(Regex.Matches(viewsStart, @"new\s+PushButtonData\([^;]+?""BIMassist\.Commands\." + commandName + @"""\s*\)(?:\s*\{[^}]*\})?\s*;\s*pulldownGroup\.AddPushButton\(btnData\)").Count == 1,
        $"Ansichten must expose {commandName} exactly once.");
var geometryGroup = Regex.Match(ribbon, @"new\s+PulldownButtonData\(\s*""Geometrien""\s*,\s*""Geometrien""\s*\)");
Check(geometryGroup.Success, "The Geometrien pulldown is missing.");
var geometryStart = Regex.Split(ribbon[(geometryGroup.Index + geometryGroup.Length)..], @"new\s+PulldownButtonData\(")[0];
foreach (string commandName in new[] { "SplitWallLayersCommand", "SplitFloorLayersCommand" })
    Check(Regex.Matches(geometryStart, @"new\s+PushButtonData\([^;]+?""BIMassist\.Commands\." + commandName + @"""\s*\)[^;]*;\s*pulldownGroup\.AddPushButton\(btnData\)").Count == 1,
        $"Geometrien must register {commandName} exactly once.");
int appShutdown = ribbon.IndexOf("public Result OnShutdown(", StringComparison.Ordinal);
Check(appShutdown >= 0 && Regex.IsMatch(ribbon[appShutdown..],
    @"try\s*\{\s*AvaTemplateWindowHost\.CloseForShutdown\(\);\s*\}\s*catch\s*(\(Exception\s+\w+\)\s*)?\{[^}]*\}[\s\S]*?TemporaryViewHost\.Shutdown\(\);[\s\S]*?CloseModelessWindows\(\);"),
    "Production shutdown must close the editor and temporary view host through guarded APIs before the general sweep.");
var workspaceButtons = Regex.Matches(ribbon,
    @"panel\.AddItem\(new\s+PushButtonData\(\s*""[^""]+""\s*,\s*""LV/AVA""\s*,[^;]*?""BIMassist\.Commands\.AvaTemplateCommand""\s*\)\s*\{(?<icons>[^}]+)\}\)");
int info = ribbon.IndexOf("new PushButtonData(\"BIMassist Info\"", StringComparison.Ordinal);
Check(workspaceButtons.Count == 1 && workspaceButtons[0].Index < info
    && Regex.Matches(ribbon, @"new\s+(?:PushButtonData|PulldownButtonData)\([^;]*?,\s*""LV/AVA""").Count == 1,
    "Exactly one direct LV/AVA button must register the template workspace before Info (not a pulldown).");
string icons = workspaceButtons[0].Groups["icons"].Value;
Check(icons.Contains("Image = GetImageSource(\"label_16px.png\")", StringComparison.Ordinal)
    && icons.Contains("LargeImage = GetImageSource(\"label_24px.png\")", StringComparison.Ordinal),
    "The direct LV/AVA button must carry both former BGK icon sizes.");
Check(!ribbon.Contains("GetBGKManagerDockablePaneID") && !ribbon.Contains("BGKManagerPaneProvider")
    && ribbon.Contains("GetMetadataDockablePaneID"), "The BGK pane must not be registered or managed; metadata docking must remain.");
foreach (string retiredRegistration in new[] { "AvaQuantityTakeoffCommand", "AvaX31ReviewCommand", "AvaLvViewerCommand", "BgkTransferFromReferenceCommand" })
    Check(!ribbon.Contains("BIMassist.Commands." + retiredRegistration, StringComparison.Ordinal),
        "No separate AVA command belongs on the ribbon: " + retiredRegistration);
string viewerCommand = File.ReadAllText(Path.Combine(root, "Commands", "AvaLvViewerCommand.cs"));
if (!viewerCommand.Contains("TransactionMode.ReadOnly", StringComparison.Ordinal)
    || !viewerCommand.Contains("new FileOpenDialog(\"GAEB-LV (*.x82)", StringComparison.Ordinal)
    || !viewerCommand.Contains("LvX82ViewerWindow.Show(path", StringComparison.Ordinal))
    throw new Exception("The LV viewer command must open a selected X82 through the read-only Revit file dialog.");
string reviewCommand = File.ReadAllText(Path.Combine(root, "Commands", "AvaX31ReviewCommand.cs"));
string runHost = File.ReadAllText(Path.Combine(root, "Ava", "Revit", "AvaQuantityRunWindowHost.cs"));
Check(!runHost.Contains("SetTemplateRequest", StringComparison.Ordinal)
    && !runHost.Contains("WpfOwner.ShowModeless", StringComparison.Ordinal)
    && !runHost.Contains("Pane.Show()", StringComparison.Ordinal),
    "The quantity host must not show a separate window or retain cross-window navigation.");
if (!reviewCommand.Contains("sourceDocument.Equals(activeDocument)", StringComparison.Ordinal)
    || reviewCommand.Contains("ReferenceEquals(uiDocument.Document, sourceDocument)", StringComparison.Ordinal))
    throw new Exception("X31 review must compare Revit documents by their API equality, not managed wrapper reference identity.");
int activeValidityGuard = reviewCommand.IndexOf("if (!activeDocument.IsValidObject)", StringComparison.Ordinal);
int documentMatchGuard = reviewCommand.IndexOf("if (!sourceDocument.Equals(activeDocument))", StringComparison.Ordinal);
if (activeValidityGuard < 0 || documentMatchGuard <= activeValidityGuard
    || reviewCommand[activeValidityGuard..documentMatchGuard].Contains("activeDocument.Title", StringComparison.Ordinal))
    throw new Exception("An invalid active Revit document must be handled before reading its title.");
int isolateCall = reviewCommand.IndexOf("IsolateElementsTemporary(allIds)", StringComparison.Ordinal);
int transactionStart = reviewCommand.IndexOf("transaction.Start()", StringComparison.Ordinal);
int transactionCommit = reviewCommand.IndexOf("transaction.Commit()", StringComparison.Ordinal);
if (isolateCall < 0 || transactionStart < 0 || transactionCommit < 0
    || !(transactionStart < isolateCall && isolateCall < transactionCommit)
    || !reviewCommand.Contains("TransactionStatus.Committed", StringComparison.Ordinal))
    throw new Exception("Temporary isolation must execute in a checked Revit transaction within the external event.");
if (!reviewCommand.Contains("TransactionStatus.Pending", StringComparison.Ordinal)
    || !reviewCommand.Contains("transaction.GetStatus, transaction.RollBack", StringComparison.Ordinal)
    || !reviewCommand.Contains("X31ReviewTransactionRecovery.Resolve(", StringComparison.Ordinal))
    throw new Exception("Pending Revit failure handling cannot be reported as a final failure; failed isolation must roll back explicitly.");
int transactionCreate = reviewCommand.IndexOf("var transaction = new Transaction(document,", StringComparison.Ordinal);
int pendingTransactionEnd = transactionCreate >= 0
    ? reviewCommand.IndexOf("private bool ClearPreviousTemporaryIsolation", transactionCreate, StringComparison.Ordinal)
    : -1;
if (transactionCreate < 0 || pendingTransactionEnd <= transactionCreate
    || reviewCommand[transactionCreate..pendingTransactionEnd].Contains("using var transaction =", StringComparison.Ordinal)
    || !reviewCommand.Contains("isolationIdling = new(app, OnIsolationTransactionIdling)", StringComparison.Ordinal)
    || !reviewCommand.Contains("isolationIdling.TryDetach()", StringComparison.Ordinal)
    || !reviewCommand.Contains("SetForcedModalHandling(true)", StringComparison.Ordinal))
    throw new Exception("An unfinished Revit transaction must be retained until failure handling finishes, not disposed on Pending.");
if (reviewCommand.Contains("pendingIsolationNeedsRollback", StringComparison.Ordinal)
    || !reviewCommand.Contains("!recovery.CanDispose", StringComparison.Ordinal)
    || !reviewCommand.Contains("RetainPendingIsolation(app, transaction", StringComparison.Ordinal)
    || !reviewCommand.Contains("handler.Window = null", StringComparison.Ordinal))
    throw new Exception("An unresolved rollback/status must retain the transaction and block further model actions without reporting success; a closed window must be released.");
if (reviewCommand.IndexOf("isolationIdling = new(app, OnIsolationTransactionIdling)", StringComparison.Ordinal) > transactionStart
    || !reviewCommand.Contains("pendingIsolationFinalStatus", StringComparison.Ordinal)
    || !reviewCommand.Contains("catch (Exception cleanupError)", StringComparison.Ordinal))
    throw new Exception("Subscribe to Idling before committing; keep the final status and retry cleanup if an event or Dispose call fails.");
if (reviewCommand.Contains("window?.ShowStatus(", StringComparison.Ordinal)
    || !reviewCommand.Contains("Revit hat die Isolation übernommen;", StringComparison.Ordinal))
    throw new Exception("A closing status window must not throw into Revit, and a cleanup error must not misreport a confirmed commit as failure.");
Console.WriteLine("PASS AVA direct ribbon placement and icon, no separate quantity window, shutdown route and legacy X31 isolation guards (source checks)");
