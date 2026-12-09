using BIMassist.Core;
var input = new long[] { 2147483650, 7, 7 };
var row = new TemporaryViewSnapshot(9, "store-uid", "revision", " Name ", input);
input[0] = 0;
if (row.Name != "Name" || !row.ElementIds.SequenceEqual(new long[] { 7, 2147483650 }))
    throw new Exception("Snapshot must retain a normalized immutable 64-bit ID set.");
if (row.ElementIds is IList<long> list && !list.IsReadOnly) throw new Exception("Mutable UI IDs");
Console.WriteLine("PASS immutable scalar snapshots");
var doc = new Autodesk.Revit.DB.Document();
BIMassist.Services.TemporaryViewSnapshotStore store = new();
Api.Run(() => {
    var ids = store.Capture(doc);
    if (!ids.SequenceEqual(new long[] { 7, 2147483650 })) throw new Exception("Capture omitted visible IDs");
    using var tx = new Autodesk.Revit.DB.Transaction(doc, "test"); tx.Start();
    var saved = store.Save(doc, "one", ids, null);
    tx.Commit();
    var loaded = store.Load(doc).Single();
    if (loaded.Name != "one" || !loaded.ElementIds.SequenceEqual(ids)) throw new Exception("Roundtrip failed");
});
Console.WriteLine("PASS capture and named RVT storage roundtrip");
var app = new Autodesk.Revit.UI.UIApplication(doc.App) { ActiveDocument = doc };
var reports = new List<string>();
BIMassist.Services.TemporaryViewSession session = null!;
Api.Run(() => session = new(app, doc, (rows, message, busy) => reports.Add(message), () => { }));
session.Queue(new(BIMassist.Services.TemporaryViewAction.Restore, storeRow()));
Autodesk.Revit.UI.ExternalEvent.Last!.Fire(app);
if (doc.ActiveView.Isolated == null || !doc.ActiveView.Isolated.SetEquals(new long[] { 7, 2147483650 })) throw new Exception("Restore must temporarily isolate the complete stored set");
if (!reports.Any(r => r.Contains("temporär isoliert"))) throw new Exception("Missing verified restore result");
session.Close(); doc.App.Idle();
Console.WriteLine("PASS modeless restore uses ExternalEvent");
// Restore safety: missing IDs, empty legacy snapshots, document mismatch and Pending ownership.
foreach (var branch in new[] { "missing", "empty", "switched", "wrapped", "pending", "rollback" })
{
    var d = new Autodesk.Revit.DB.Document();
    TemporaryViewSnapshot item = null!;
    Api.Run(() => { using var tx = new Autodesk.Revit.DB.Transaction(d, "fixture"); tx.Start(); item = store.Save(d, branch, new long[] { 7, 2147483650 }, null); tx.Commit(); });
    var a = new Autodesk.Revit.UI.UIApplication(d.App) { ActiveDocument = d };
    var messages = new List<string>();
    BIMassist.Services.TemporaryViewSession s = null!;
    Api.Run(() => s = new(a, d, (_, m, _) => messages.Add(m), () => { }));
    var signal = Autodesk.Revit.UI.ExternalEvent.Last!;
    if (branch == "missing") d.Elements.Remove(2147483650);
    if (branch == "empty") d.Elements.Clear();
    if (branch == "switched") a.ActiveDocument = new();
    if (branch == "wrapped") a.ActiveDocument = new() { Identity = d.Identity };
    if (branch == "pending") d.CommitResult = Autodesk.Revit.DB.TransactionStatus.Pending;
    if (branch == "rollback") d.CommitResult = Autodesk.Revit.DB.TransactionStatus.RolledBack;
    s.Queue(new(BIMassist.Services.TemporaryViewAction.Restore, item)); signal.Fire(a);
    if (branch == "missing" && (!messages.Last().Contains("1") || !d.ActiveView.Isolated!.SetEquals(new long[] { 7 }))) throw new Exception("Missing-ID warning/isolation failed");
    if (branch == "wrapped" && (d.ActiveView.Isolated == null || !d.ActiveView.Isolated.SetEquals(new long[] { 7, 2147483650 }))) throw new Exception("Equivalent Document wrapper must remain the same Revit project");
    if (branch is "empty" or "switched" && (d.ActiveView.ResetCount != 0 || d.ActiveView.Isolated != null)) throw new Exception("Unsafe restore on empty/wrong project");
    if (branch is "empty" or "switched" or "pending" or "rollback" && messages.Any(m => m.Contains("temporär isoliert"))) throw new Exception("Fabricated success");
    s.Close();
    if (branch == "pending")
    {
        if (d.LastTransaction!.Disposed || signal.Disposed) throw new Exception("Disposed Pending owner");
        Api.Run(() => d.LastTransaction.CompletePending(Autodesk.Revit.DB.TransactionStatus.Committed));
    }
    d.App.Idle();
    if (!signal.Disposed) throw new Exception("Closed session retained terminal event");
}
Console.WriteLine("PASS restore missing/empty/project/Pending/rollback guards");
// Modeless named CRUD, replacing only an explicitly selected unchanged snapshot.
{
    var d = new Autodesk.Revit.DB.Document();
    var a = new Autodesk.Revit.UI.UIApplication(d.App) { ActiveDocument = d };
    IReadOnlyList<TemporaryViewSnapshot>? rows = null;
    var messages = new List<string>();
    BIMassist.Services.TemporaryViewSession s = null!;
    Api.Run(() => s = new(a, d, (r, m, _) => { rows = r ?? rows; messages.Add(m); }, () => { }));
    var signal = Autodesk.Revit.UI.ExternalEvent.Last!;
    void Run(BIMassist.Services.TemporaryViewRequest r) { if(!s.Queue(r)) throw new Exception("Unexpected busy"); signal.Fire(a); }
    Run(new(BIMassist.Services.TemporaryViewAction.Save, Name: " new "));
    if (rows?.Single().Name != "new") throw new Exception("Modeless save missing");
    var old = rows.Single();
    Run(new(BIMassist.Services.TemporaryViewAction.Save, Name: "NEW"));
    if (d.Stores.Count != 1 || !messages.Last().Contains("Nicht bestätigt")) throw new Exception("Duplicate silently overwritten");
    d.ActiveView.Isolated = new() { 7 };
    Run(new(BIMassist.Services.TemporaryViewAction.Replace, old));
    if (rows.Single().StorageId != old.StorageId || !rows.Single().ElementIds.SequenceEqual(new long[] { 7 })) throw new Exception("Replace lost identity/visible set");
    Run(new(BIMassist.Services.TemporaryViewAction.Rename, rows.Single(), "renamed"));
    if (rows.Single().Name != "renamed") throw new Exception("Rename failed");
    Run(new(BIMassist.Services.TemporaryViewAction.Delete, old));
    if (d.Stores.Count != 1) throw new Exception("Stale selection deleted changed snapshot");
    Run(new(BIMassist.Services.TemporaryViewAction.Delete, rows.Single()));
    if (d.Stores.Count != 0 || rows.Count != 0) throw new Exception("Delete/readback failed");
    s.Close(); d.App.Idle();
}
Console.WriteLine("PASS modeless save/duplicate/replace/rename/stale/delete");
// Failures and lifecycle paths must never fabricate a committed result.
foreach (var branch in new[] { "empty-save", "empty-stored", "template", "unsupported", "iteration", "readonly", "busy", "set", "commit", "postcommit", "rollback-retry", "denied", "cancel", "document-close", "document-close-wrapper", "pending-commit", "pending-rollback" })
{
    var d = new Autodesk.Revit.DB.Document();
    TemporaryViewSnapshot item = null!;
    Api.Run(() => { using var tx = new Autodesk.Revit.DB.Transaction(d, "fixture"); tx.Start(); item = store.Save(d, branch, new long[] { 7, 2147483650 }, null); tx.Commit(); });
    int starts = d.TransactionStarts;
    var a = new Autodesk.Revit.UI.UIApplication(d.App) { ActiveDocument = d };
    var messages = new List<string>(); bool closeCalled = false;
    BIMassist.Services.TemporaryViewSession s = null!;
    Api.Run(() => s = new(a, d, (_, m, _) => messages.Add(m), () => {
        closeCalled = true;
        if (s.Queue(new(BIMassist.Services.TemporaryViewAction.Save, Name: "late"))) throw new Exception("Close guard too late");
    }));
    var signal = Autodesk.Revit.UI.ExternalEvent.Last!;
    d.ActiveView.Isolated = new() { 2147483650 };
    if (branch == "empty-save") d.Drawn.Clear();
    if (branch == "empty-stored") d.Stores.Single().Entities.Values.Single().Values["ElementIdsJson"] = "[]";
    if (branch == "template") d.ActiveView.Template = true;
    if (branch == "unsupported") d.ActiveView.Supported = false;
    if (branch == "iteration") d.ActiveView.Iteration = false;
    if (branch == "readonly") d.ReadOnly = true;
    if (branch == "busy") d.Modifiable = true;
    if (branch == "set") d.ThrowSet = true;
    if (branch == "commit") d.ThrowCommit = true;
    if (branch == "postcommit") d.CorruptAfterCommit = true;
    if (branch == "rollback-retry") { d.ThrowCommit = true; d.ThrowRollback = true; }
    if (branch == "denied") Autodesk.Revit.UI.ExternalEvent.NextRaise = Autodesk.Revit.UI.ExternalEventRequest.Denied;
    if (branch.StartsWith("pending-")) d.CommitResult = Autodesk.Revit.DB.TransactionStatus.Pending;
    var action = branch is "empty-stored" or "template" or "unsupported" or "iteration" ? BIMassist.Services.TemporaryViewAction.Restore : BIMassist.Services.TemporaryViewAction.Replace;
    s.Queue(new(action, item));
    if (branch is "cancel" or "document-close" or "document-close-wrapper")
    {
        if (branch == "cancel") s.Close();
        else d.App.CloseDocument(branch == "document-close-wrapper" ? new Autodesk.Revit.DB.Document { Identity = d.Identity } : d);
        if (!signal.Disposed || d.TransactionStarts != starts || ((branch is "document-close" or "document-close-wrapper") && !closeCalled)) throw new Exception(branch + " did not cancel queued work");
        d.App.Idle(); continue;
    }
    if (branch == "denied")
    {
        if (s.Queue(new(BIMassist.Services.TemporaryViewAction.Delete, item))) throw new Exception("Queued action silently replaced");
        d.App.Idle();
    }
    signal.Fire(a);
    if (branch == "rollback-retry")
    {
        if (d.LastTransaction!.Disposed) throw new Exception("Disposed failed rollback");
        d.ThrowRollback = false; d.App.Idle();
    }
    if (branch.StartsWith("pending-"))
    {
        if (d.LastTransaction!.Disposed || messages.Any(m => m.Contains("im RVT gespeichert"))) throw new Exception("Pending reported success/disposed");
        Api.Run(() => d.LastTransaction.CompletePending(branch == "pending-commit" ? Autodesk.Revit.DB.TransactionStatus.Committed : Autodesk.Revit.DB.TransactionStatus.RolledBack));
        d.App.Idle();
    }
    bool success = messages.Any(m => m.Contains("im RVT gespeichert"));
    if (success != (branch is "denied" or "pending-commit")) throw new Exception(branch + " fabricated/missing success: " + string.Join(" | ", messages));
    if (branch is "empty-save" or "empty-stored" or "template" or "unsupported" or "iteration" or "readonly" or "busy")
    {
        if (d.TransactionStarts != starts || d.ActiveView.ResetCount != 0 || !d.ActiveView.Isolated!.SetEquals(new long[] { 2147483650 })) throw new Exception("Unsafe mutation in " + branch);
    }
    s.Close(); d.App.Idle();
    if (!signal.Disposed || !s.IsDisposed) throw new Exception(branch + " failed terminal cleanup");
}
Console.WriteLine("PASS empty/view/write/readback/retry/cancel/document-close/Pending lifecycle guards");
// Ribbon commands open the same native host; shutdown cancels queued model work before closing.
{
    var d = new Autodesk.Revit.DB.Document();
    var a = new Autodesk.Revit.UI.UIApplication(d.App) { ActiveDocument = d };
    var data = new Autodesk.Revit.UI.ExternalCommandData { Application = a }; string message = "";
    Api.Run(() => {
        var result = new BIMassist.Commands.SaveTemporaryViewCommand().Execute(data, ref message, new());
        if (result != Autodesk.Revit.UI.Result.Succeeded || BIMassist.Views.TemporaryViewManagerWindow.Last?.IsVisible != true) throw new Exception("Save ribbon host failed");
    });
    var previous = BIMassist.Views.TemporaryViewManagerWindow.Last!;
    Api.Run(() => new BIMassist.Commands.RestoreTemporaryViewCommand().Execute(data, ref message, new()));
    if (!previous.Closed) throw new Exception("Duplicate manager not closed");
    var current = BIMassist.Views.TemporaryViewManagerWindow.Last!;
    BIMassist.Views.TemporaryViewManagerWindow.ThrowClose = true;
    Api.Run(BIMassist.Services.TemporaryViewHost.Shutdown);
    if (!BIMassist.Services.TemporaryViewHost.IsShuttingDown || !current.Closed) throw new Exception("Shutdown guard missing before close");
    Api.Run(() => {
        if (new BIMassist.Commands.SaveTemporaryViewCommand().Execute(data, ref message, new()) != Autodesk.Revit.UI.Result.Cancelled) throw new Exception("Shutdown reopened window");
    });
    if (d.TransactionStarts != 0) throw new Exception("Shutdown executed queued model write");
}
Console.WriteLine("PASS commands/duplicate-host/shutdown-throw/guard");
TemporaryViewSnapshot storeRow() { TemporaryViewSnapshot result = null!; Api.Run(() => result = store.Load(doc).Single()); return result; }
