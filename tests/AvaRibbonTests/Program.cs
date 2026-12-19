using BIMassist.Commands;
using Autodesk.Revit.UI;
using System.Text.RegularExpressions;
using BIMassist.Ava.Revit;
using BIMassist.Ava.Views;
using BIMassist.Views;
using Autodesk.Revit.DB;

var command = new AvaTemplateCommand();
var app = new UIApplication();
var data = new ExternalCommandData { Application = app };
string message = "";
var result = command.Execute(data, ref message, new ElementSet());
if (result != Result.Succeeded || !ReferenceEquals(app, BIMassist.Views.WpfOwner.LastOwner)
    || BIMassist.Views.WpfOwner.LastWindow is not { IsVisible: true, TakeoffNavigationEnabled: false } fileEditor || !WpfOwner.ShownModeless)
    throw new Exception("Ribbon must show a modeless editor owned by this Revit application.");
Check(AvaQuantityTakeoffCommand.OpenCalls == 0, "Opening a file-only editor must not start a takeoff.");
fileEditor.Close();
BIMassist.Views.WpfOwner.ThrowOnShow = true;
result = command.Execute(data, ref message, new ElementSet());
Check(result == Result.Failed && message.Contains("test window failure", StringComparison.Ordinal)
    && ExternalEvent.LastCreated?.DisposeCalls == 1, "A failed Show must report the original error and release its event.");
WpfOwner.ThrowOnShow = false;

var source = new Document(1);
app.ActiveUIDocument = new(source);
var editor = OpenEditor();
Check(editor.LvExportProjectPath == source.PathName, "Opening the editor must capture the active RVT path for create-new LV export protection.");
var request = ExternalEvent.LastCreated!;
Check(WpfOwner.ShowCalls == 2 && editor.TakeoffNavigationEnabled, "Opening in a project must expose navigation.");
var owner = new AvaQuantityRunWindow();
editor.WindowState = System.Windows.WindowState.Minimized;
Check(ReferenceEquals(editor, OpenEditor(owner)) && WpfOwner.ShowCalls == 2 && editor.Activations == 1
    && editor.WindowState == System.Windows.WindowState.Normal && ReferenceEquals(request, ExternalEvent.LastCreated),
    "Ribbon and quantity entry points must restore and reuse the same editor without replacing the draft.");

request.NextRaise = ExternalEventRequest.Denied;
Post(editor);
request.Dispatch(app);
Check(editor.IsVisible && editor.ClosePrompts == 0 && editor.Status?.Contains("nicht angenommen") == true,
    "A denied raise must clear the request and leave the editor available for an explicit retry.");
request.NextRaise = ExternalEventRequest.Pending;
Post(editor);
Post(editor);
Check(request.RaiseCalls == 2 && editor.ClosePrompts == 0 && AvaQuantityTakeoffCommand.OpenCalls == 0,
    "WPF posts without model access, does not prompt, and coalesces repeated clicks.");
app.ActiveUIDocument = new(new Document(2));
request.Dispatch(app);
Check(editor.IsVisible && editor.ClosePrompts == 0 && editor.Status?.Contains("nicht aktiv") == true,
    "A switched project must not consume the editor or prompt to save.");

app.ActiveUIDocument = new(new Document(1)); // Different wrapper, same document.
var revitOwner = app.MainWindowHandle;
Post(editor);
app.MainWindowHandle = IntPtr.Zero;
request.Dispatch(app);
Check(editor.IsVisible && editor.ClosePrompts == 0, "A stale Revit host HWND must not receive the click.");
app.MainWindowHandle = revitOwner;

Post(editor);
owner.IsVisible = false;
request.Dispatch(app);
Check(editor.IsVisible && editor.ClosePrompts == 0, "A closed quantity owner must invalidate pending return navigation.");
Check(AvaTemplateCommand.Open(app, owner) == Result.Cancelled, "A closed quantity owner cannot initiate an opening.");
OpenEditor(); // Explicit ribbon open detaches the obsolete owner.

Post(editor);
app.ActiveUIDocument = new(new Document(2));
Check(ReferenceEquals(editor, OpenEditor()), "Switching contexts must retain the file draft.");
Check(editor.LvExportProjectPath == app.ActiveUIDocument!.Document.PathName, "Rebinding the editor must update the protected RVT path.");
request.Dispatch(app);
Check(editor.IsVisible && editor.ClosePrompts == 0, "A rebound editor must not replay a queued click in the new project.");
app.ActiveUIDocument = new(new Document(1));
OpenEditor();

editor.CancelClose = true;
Post(editor);
request.Dispatch(app);
request.Dispatch(app);
Check(editor.IsVisible && editor.ClosePrompts == 1 && AvaQuantityTakeoffCommand.OpenCalls == 0 && request.DisposeCalls == 0,
    "Cancel must retain the editor and never replay the prompt or start takeoff.");
Check(ReferenceEquals(editor, OpenEditor()), "Reopening after cancelled navigation must retain the draft.");
editor.CancelClose = false;
Post(editor);
request.Dispatch(app);
Check(!editor.IsVisible && AvaQuantityTakeoffCommand.OpenCalls == 1, "A successful guarded close must route in the callback for an equal document wrapper.");
editor.Dispatcher.Drain();
Check(request.DisposeCalls == 1 && editor.PostTakeoffNavigation == null, "Successful navigation must detach and dispose after the callback.");

app.ActiveUIDocument = new(source);
editor = OpenEditor();
request = ExternalEvent.LastCreated!;
Post(editor);
source.IsValidObject = false;
app.ActiveUIDocument = new(new Document(1));
request.Dispatch(app);
Check(editor.ClosePrompts == 0 && editor.IsVisible, "A closed originating document cannot route even when the new wrapper compares equal.");

OpenEditor();
Post(editor);
editor.OnGuardedClose = () => app.ActiveUIDocument = new(new Document(2));
request.Dispatch(app);
editor.Dispatcher.Drain();
Check(!editor.IsVisible && AvaQuantityTakeoffCommand.OpenCalls == 1 && request.DisposeCalls == 1,
    "The active project must be revalidated after the guarded close as prompts can yield.");

editor = OpenEditor();
request = ExternalEvent.LastCreated!;
Post(editor);
editor.Close();
request.Dispatch(app);
Check(request.DisposeCalls == 1 && editor.PostTakeoffNavigation == null && AvaQuantityTakeoffCommand.OpenCalls == 1,
    "An ordinary close must discard the queued click and release the event exactly once.");

BgkTransferBoundaryTests.Run(app);

// The Revit-owned editor stays open independently of the quantity window it was opened from.
app.ActiveUIDocument = new(new Document(7));
var closingOwner = new AvaQuantityRunWindow();
editor = OpenEditor(closingOwner);
request = ExternalEvent.LastCreated!;
closingOwner.IsVisible = false;
var opensBeforeRetry = AvaQuantityTakeoffCommand.OpenCalls;
Post(editor);
Check(request.RaiseCalls == 1 && editor.IsVisible && editor.ClosePrompts == 0,
    "A fresh click after closing the old quantity window must reach Revit without reopening the editor from the ribbon.");
app.ActiveUIDocument = new(new Document(8));
request.Dispatch(app);
Check(editor.IsVisible && editor.ClosePrompts == 0 && editor.Status?.Contains("nicht aktiv") == true
    && AvaQuantityTakeoffCommand.OpenCalls == opensBeforeRetry,
    "A new click without a live quantity window must still reject a different project.");
app.ActiveUIDocument = new(new Document(7)); // Distinct wrapper for the same project.
Post(editor);
request.Dispatch(app);
editor.Dispatcher.Drain();
Check(!editor.IsVisible && editor.ClosePrompts == 1 && request.DisposeCalls == 1
    && AvaQuantityTakeoffCommand.OpenCalls == opensBeforeRetry + 1,
    "A new click must open Mengenermittlung in the same project even after the old quantity window closed.");
Console.WriteLine("PASS AVA return navigation after the originating quantity window closes");

editor = OpenEditor();
request = ExternalEvent.LastCreated!;
Post(editor);
AvaTemplateWindowHost.CloseForShutdown();
request.Dispatch(app);
Check(!editor.IsVisible && editor.IsStopping && editor.ClosePrompts == 0 && request.DisposeCalls == 1
    && AvaQuantityTakeoffCommand.OpenCalls == opensBeforeRetry + 1 && AvaTemplateCommand.Open(app) == Result.Cancelled,
    "App shutdown must close silently, dispose, and reject pending callbacks and new openings.");

AvaTemplateWindow OpenEditor(AvaQuantityRunWindow? origin = null)
{
    Check(AvaTemplateCommand.Open(app, origin) == Result.Succeeded, "Template editor open failed.");
    return WpfOwner.LastWindow!;
}
void Post(AvaTemplateWindow window)
{
    app.AllowDocumentRead = false;
    try { window.PostTakeoffNavigation!(); }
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
var ava = Regex.Match(ribbon, "new\\s+PulldownButtonData\\(\\s*\"AVA\"\\s*,\\s*\"LV/AVA\"\\s*\\)");
int info = ribbon.IndexOf("new PushButtonData(\"BIMassist Info\"", StringComparison.Ordinal);
if (!ava.Success || info <= ava.Index) throw new Exception("AVA group must precede Info.");
int nextGroup = ribbon.IndexOf("new PushButtonData(\"Metadaten\"", ava.Index, StringComparison.Ordinal);
if (nextGroup <= ava.Index || nextGroup >= info) throw new Exception("Metadata ribbon group boundary was not found.");
string segment = ribbon[ava.Index..nextGroup];
var avaLabels = Regex.Matches(segment, "new PushButtonData\\(\"[^\"]+\",\\s*\"([^\"]+)\"")
    .Select(match => match.Groups[1].Value).ToArray();
Check(avaLabels.SequenceEqual(["AVA-Vorlage verwalten", "Mengenermittlung"]),
    "LV/AVA must contain exactly AVA-Vorlage verwalten and Mengenermittlung. Actual: " + string.Join(", ", avaLabels));
Check(!ribbon.Contains("GetBGKManagerDockablePaneID") && !ribbon.Contains("BGKManagerPaneProvider")
    && ribbon.Contains("GetMetadataDockablePaneID"), "The BGK pane must not be registered or managed; metadata docking must remain.");
if (segment.Contains("BIMassist.Commands.AvaLvViewerCommand", StringComparison.Ordinal)
    || segment.Contains("BIMassist.Commands.BgkTransferFromReferenceCommand", StringComparison.Ordinal))
    throw new Exception("File viewers belong in Mengenermittlung and reference transfer belongs in the AVA BGK catalog, not separate ribbon entries.");
string viewerCommand = File.ReadAllText(Path.Combine(root, "Commands", "AvaLvViewerCommand.cs"));
if (!viewerCommand.Contains("TransactionMode.ReadOnly", StringComparison.Ordinal)
    || !viewerCommand.Contains("new FileOpenDialog(\"GAEB-LV (*.x82)", StringComparison.Ordinal)
    || !viewerCommand.Contains("LvX82ViewerWindow.Show(path", StringComparison.Ordinal))
    throw new Exception("The LV viewer command must open a selected X82 through the read-only Revit file dialog.");
if (!segment.Contains("Image = GetImageSource(\"label_16px.png\")", StringComparison.Ordinal)
    || !segment.Contains("LargeImage = GetImageSource(\"label_24px.png\")", StringComparison.Ordinal)
    || segment.IndexOf("Image = GetImageSource", StringComparison.Ordinal) > segment.IndexOf("new PushButtonData(", StringComparison.Ordinal)
    || segment.IndexOf("LargeImage = GetImageSource", StringComparison.Ordinal) > segment.IndexOf("new PushButtonData(", StringComparison.Ordinal)
    || !segment.Contains("BIMassist.Commands.AvaTemplateCommand", StringComparison.Ordinal)
    || !segment.Contains("BIMassist.Commands.AvaQuantityTakeoffCommand", StringComparison.Ordinal)
    || !segment.Contains("AVA-Vorlage verwalten", StringComparison.Ordinal))
    throw new Exception("LV/AVA group must carry the former BGK icon while its commands remain icon-free.");
int takeoff = segment.IndexOf("new PushButtonData(\"AVA Mengenermittlung\", \"Mengenermittlung\"", StringComparison.Ordinal);
int review = segment.IndexOf("new PushButtonData(\"AVA Mengenermittlung kontrollieren oder prüfen\"", StringComparison.Ordinal);
if (takeoff < 0 || review >= 0)
    throw new Exception("LV/AVA must expose one unified Mengenermittlung action instead of a separate X31 review button.");
string reviewCommand = File.ReadAllText(Path.Combine(root, "Commands", "AvaX31ReviewCommand.cs"));
string runHost = File.ReadAllText(Path.Combine(root, "Ava", "Revit", "AvaQuantityRunWindowHost.cs"));
int activeProjectCheck = reviewCommand.IndexOf("!sourceDocument.Equals(activeDocument)", StringComparison.Ordinal);
int openEditorFromQuantity = reviewCommand.IndexOf("AvaTemplateCommand.Open(app, owner)", StringComparison.Ordinal);
Check(runHost.Contains("Post(handler.SetTemplateRequest)", StringComparison.Ordinal)
    && activeProjectCheck >= 0 && openEditorFromQuantity > activeProjectCheck,
    "The Mengenermittlung button must post to its existing project-validated ExternalEvent before calling the shared editor entry point.");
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
    || !reviewCommand.Contains("app.Idling += OnIsolationTransactionIdling", StringComparison.Ordinal)
    || !reviewCommand.Contains("app.Idling -= OnIsolationTransactionIdling", StringComparison.Ordinal)
    || !reviewCommand.Contains("SetForcedModalHandling(true)", StringComparison.Ordinal))
    throw new Exception("An unfinished Revit transaction must be retained until failure handling finishes, not disposed on Pending.");
if (reviewCommand.Contains("pendingIsolationNeedsRollback", StringComparison.Ordinal)
    || !reviewCommand.Contains("!recovery.CanDispose", StringComparison.Ordinal)
    || !reviewCommand.Contains("RetainPendingIsolation(app, transaction", StringComparison.Ordinal)
    || !reviewCommand.Contains("handler.Window = null", StringComparison.Ordinal))
    throw new Exception("An unresolved rollback/status must retain the transaction and block further model actions without reporting success; a closed window must be released.");
if (reviewCommand.IndexOf("app.Idling += OnIsolationTransactionIdling", StringComparison.Ordinal) > transactionStart
    || !reviewCommand.Contains("pendingIsolationFinalStatus", StringComparison.Ordinal)
    || !reviewCommand.Contains("catch (Exception cleanupError)", StringComparison.Ordinal))
    throw new Exception("Subscribe to Idling before committing; keep the final status and retry cleanup if an event or Dispose call fails.");
if (reviewCommand.Contains("window?.ShowStatus(", StringComparison.Ordinal)
    || !reviewCommand.Contains("Revit hat die Isolation übernommen;", StringComparison.Ordinal))
    throw new Exception("A closing status window must not throw into Revit, and a cleanup error must not misreport a confirmed commit as failure.");
Console.WriteLine("PASS AVA ribbon placement and modeless template navigation: reuse, guarded close, ExternalEvent, document/owner checks and shutdown (API doubles, not Revit runtime)");
