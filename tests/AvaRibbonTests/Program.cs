using BIMassist.Commands;
using Autodesk.Revit.UI;
using Autodesk.Revit.Attributes;
using System.Text.RegularExpressions;
using BIMassist.Ava.Revit;
using BIMassist.Ava.Views;
using BIMassist.Views;
using Autodesk.Revit.DB;

var command = new AvaTemplateCommand();
var app = new UIApplication();
var data = new ExternalCommandData { Application = app };
string message = "";
var result = command.Execute(data, ref message, new Autodesk.Revit.DB.ElementSet());
if (result != Result.Succeeded || !ReferenceEquals(app, BIMassist.Views.WpfOwner.LastOwner)
    || BIMassist.Views.WpfOwner.LastWindow == null)
    throw new Exception("AVA command must show the template editor owned by this Revit application.");
BIMassist.Views.WpfOwner.ThrowOnShow = true;
result = command.Execute(data, ref message, new Autodesk.Revit.DB.ElementSet());
if (result != Result.Failed || !message.Contains("test window failure", StringComparison.Ordinal))
    throw new Exception("Window failure must return Failed with the real error, not false success.");
WpfOwner.ThrowOnShow = false;
var attribute = (TransactionAttribute?)Attribute.GetCustomAttribute(typeof(AvaTemplateCommand), typeof(TransactionAttribute));
if (attribute?.Mode != TransactionMode.Manual)
    throw new Exception("Returning to takeoff from the editor must permit the shared workflow to persist a first run.");
if (WpfOwner.LastWindow!.TakeoffNavigationEnabled || AvaQuantityTakeoffCommand.OpenCalls != 0)
    throw new Exception("File-only editor opening requires no active project and must not start a takeoff.");

var source = new Document(1);
app.ActiveUIDocument = new(source);
WpfOwner.ShowEditor = window =>
{
    if (!window.TakeoffNavigationEnabled || AvaQuantityTakeoffCommand.OpenCalls != 0)
        throw new Exception("The editor must offer return in a project without running takeoff during its modal lifetime.");
    app.ActiveUIDocument = new(new Document(1)); // A separate wrapper, same document.
    window.TakeoffNavigationRequested = true;
};
result = command.Execute(data, ref message, new ElementSet());
if (result != Result.Succeeded || AvaQuantityTakeoffCommand.OpenCalls != 1)
    throw new Exception("A successful modal navigation must open takeoff for the same document even when its wrapper changed.");

var owner = new AvaQuantityRunWindow();
owner.ShowEditor = window =>
{
    if (!ReferenceEquals(window.Owner, owner)) throw new Exception("Opened editor must be owned by the originating takeoff window.");
    app.ActiveUIDocument = new(new Document(2));
    window.TakeoffNavigationRequested = true;
};
result = AvaTemplateCommand.Open(app, owner);
if (result != Result.Cancelled || AvaQuantityTakeoffCommand.OpenCalls != 1 || owner.Status?.Contains("nicht aktiv") != true)
    throw new Exception("A different active document must not receive the pending navigation.");

app.ActiveUIDocument = new(source);
owner.ShowEditor = window =>
{
    source.IsValidObject = false;
    app.ActiveUIDocument = new(new Document(1));
    window.TakeoffNavigationRequested = true;
};
if (AvaTemplateCommand.Open(app, owner) != Result.Cancelled || AvaQuantityTakeoffCommand.OpenCalls != 1)
    throw new Exception("A closed originating document must not be re-used.");

owner.ShowEditor = window => { owner.IsVisible = false; window.TakeoffNavigationRequested = true; };
if (AvaTemplateCommand.Open(app, owner) != Result.Cancelled || AvaQuantityTakeoffCommand.OpenCalls != 1)
    throw new Exception("Closing the owner must invalidate pending return navigation.");
owner.IsVisible = true;
owner.ShowEditor = window => { AvaQuantityRunWindowHost.IsShuttingDown = true; window.TakeoffNavigationRequested = true; };
if (AvaTemplateCommand.Open(app, owner) != Result.Cancelled || AvaQuantityTakeoffCommand.OpenCalls != 1)
    throw new Exception("Returning from an editor during shutdown must not reopen takeoff.");
owner.ShowEditor = _ => throw new Exception("Shutdown opened a modal editor.");
if (AvaTemplateCommand.Open(app, owner) != Result.Cancelled)
    throw new Exception("Shutdown must reject new editor openings.");

string? root = AppContext.BaseDirectory;
while (root != null && !File.Exists(Path.Combine(root, "App.cs"))) root = Directory.GetParent(root)?.FullName;
if (root == null) throw new Exception("Repository root not found.");
string ribbon = File.ReadAllText(Path.Combine(root, "App.cs"));
var ava = Regex.Match(ribbon, "new\\s+PulldownButtonData\\(\\s*\"AVA\"\\s*,\\s*\"BGK/GAEB\"\\s*\\)");
int info = ribbon.IndexOf("new PushButtonData(\"BIMassist Info\"", StringComparison.Ordinal);
if (!ava.Success || info <= ava.Index) throw new Exception("AVA group must precede Info.");
int nextGroup = ribbon.IndexOf("new PushButtonData(\"Metadaten\"", ava.Index, StringComparison.Ordinal);
if (nextGroup <= ava.Index || nextGroup >= info) throw new Exception("Metadata ribbon group boundary was not found.");
string segment = ribbon[ava.Index..nextGroup];
if (segment.Contains("BIMassist.Commands.AvaLvViewerCommand", StringComparison.Ordinal)
    || segment.Contains("BIMassist.Commands.BgkTransferFromReferenceCommand", StringComparison.Ordinal))
    throw new Exception("File viewers belong in Mengenermittlung and reference transfer belongs in BGK-Manager, not separate ribbon entries.");
string viewerCommand = File.ReadAllText(Path.Combine(root, "Commands", "AvaLvViewerCommand.cs"));
if (!viewerCommand.Contains("TransactionMode.ReadOnly", StringComparison.Ordinal)
    || !viewerCommand.Contains("new FileOpenDialog(\"GAEB-LV (*.x82)", StringComparison.Ordinal)
    || !viewerCommand.Contains("LvX82ViewerWindow.Show(path", StringComparison.Ordinal))
    throw new Exception("The LV viewer command must open a selected X82 through the read-only Revit file dialog.");
if (!segment.Contains("Image = GetImageSource(\"label_16px.png\")", StringComparison.Ordinal)
    || !segment.Contains("LargeImage = GetImageSource(\"label_24px.png\")", StringComparison.Ordinal)
    || segment.IndexOf("Image = GetImageSource", StringComparison.Ordinal) > segment.IndexOf("new PushButtonData(\"BGK-Manager\"", StringComparison.Ordinal)
    || segment.IndexOf("LargeImage = GetImageSource", StringComparison.Ordinal) > segment.IndexOf("new PushButtonData(\"BGK-Manager\"", StringComparison.Ordinal)
    || !segment.Contains("new PushButtonData(\"BGK-Manager\", \"BGK-Manager\"", StringComparison.Ordinal)
    || !segment.Contains("BIMassist.Commands.AvaTemplateCommand", StringComparison.Ordinal)
    || !segment.Contains("BIMassist.Commands.AvaQuantityTakeoffCommand", StringComparison.Ordinal)
    || !segment.Contains("Vorlagen verwalten", StringComparison.Ordinal))
    throw new Exception("BGK/GAEB group must carry the former BGK icon while its commands remain icon-free.");
int takeoff = segment.IndexOf("new PushButtonData(\"AVA Mengenermittlung\", \"Mengenermittlung\"", StringComparison.Ordinal);
int review = segment.IndexOf("new PushButtonData(\"AVA Mengenermittlung kontrollieren oder prüfen\"", StringComparison.Ordinal);
if (takeoff < 0 || review >= 0)
    throw new Exception("BGK/GAEB must expose one unified Mengenermittlung action instead of a separate X31 review button.");
string reviewCommand = File.ReadAllText(Path.Combine(root, "Commands", "AvaX31ReviewCommand.cs"));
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
    || !reviewCommand.Contains("transaction.RollBack()", StringComparison.Ordinal))
    throw new Exception("Pending Revit failure handling cannot be reported as a final failure; failed isolation must roll back explicitly.");
int transactionCreate = reviewCommand.IndexOf("var transaction = new Transaction(document, \"AVA – X31 temporär isolieren\")", StringComparison.Ordinal);
int pendingTransactionEnd = transactionCreate >= 0
    ? reviewCommand.IndexOf("private bool ClearPreviousTemporaryIsolation", transactionCreate, StringComparison.Ordinal)
    : -1;
if (transactionCreate < 0 || pendingTransactionEnd <= transactionCreate
    || reviewCommand[transactionCreate..pendingTransactionEnd].Contains("using var transaction =", StringComparison.Ordinal)
    || !reviewCommand.Contains("app.Idling += OnIsolationTransactionIdling", StringComparison.Ordinal)
    || !reviewCommand.Contains("app.Idling -= OnIsolationTransactionIdling", StringComparison.Ordinal)
    || !reviewCommand.Contains("SetForcedModalHandling(true)", StringComparison.Ordinal))
    throw new Exception("An unfinished Revit transaction must be retained until failure handling finishes, not disposed on Pending.");
if (!reviewCommand.Contains("catch (Exception rollbackError)", StringComparison.Ordinal)
    || !reviewCommand.Contains("catch (Exception statusError)", StringComparison.Ordinal)
    || reviewCommand.Contains("pendingIsolationNeedsRollback", StringComparison.Ordinal)
    || !reviewCommand.Contains("Rücknahme nicht bestätigt", StringComparison.Ordinal)
    || !reviewCommand.Contains("handler.Window = null", StringComparison.Ordinal))
    throw new Exception("A failed synchronous rollback must not await Idling while a transaction remains Started or report success; a closed window must be released.");
if (reviewCommand.IndexOf("app.Idling += OnIsolationTransactionIdling", StringComparison.Ordinal) > transactionStart
    || !reviewCommand.Contains("pendingIsolationFinalStatus", StringComparison.Ordinal)
    || !reviewCommand.Contains("catch (Exception cleanupError)", StringComparison.Ordinal))
    throw new Exception("Subscribe to Idling before committing; keep the final status and retry cleanup if an event or Dispose call fails.");
if (reviewCommand.Contains("window?.ShowStatus(", StringComparison.Ordinal)
    || !reviewCommand.Contains("Revit hat die Isolation übernommen;", StringComparison.Ordinal))
    throw new Exception("A closing status window must not throw into Revit, and a cleanup error must not misreport a confirmed commit as failure.");
Console.WriteLine("PASS AVA ribbon placement and template navigation: modal ownership, equal wrappers, document switch/close, owner close and shutdown (API doubles, not Revit runtime)");
