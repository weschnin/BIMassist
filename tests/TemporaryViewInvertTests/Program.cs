using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Commands;

static void Check(bool yes, string why) { if (!yes) throw new Exception(why); }
static (Document, UIApplication, ExternalCommandData) Fixture()
{
    var doc = new Document();
    var view = doc.ActiveView;
    doc.Elements.Add(view);
    foreach (var id in new long[] { 1, 2, 3 })
        doc.Elements.Add(new FamilyInstance { Id = new(id), VisibleInViews = { view.Id.Value } });
    view.TemporaryHideIsolateActive = true;
    view.TemporaryVisibleElementIds.UnionWith([1, 3]);
    return (doc, new UIApplication { ActiveUIDocument = new UIDocument(doc) }, new ExternalCommandData());
}
static (Result, string) Queue(ExternalCommandData command, UIApplication app)
{
    command.Application = app;
    var message = "";
    var result = new InvertTemporaryViewCommand().Execute(command, ref message, new ElementSet());
    return (result, message);
}
static (Result, string) Run(ExternalCommandData command, UIApplication app)
{
    var before = TaskDialog.Messages.Count;
    var (result, message) = Queue(command, app);
    if (result != Result.Succeeded) return (result, message);
    app.Idle();
    if (TaskDialog.Messages.Count == before) return (Result.Cancelled, "Ergebnis nicht bestätigt");
    var outcome = TaskDialog.Messages.Last();
    return (outcome.Contains("temporär isoliert") ? Result.Succeeded : Result.Failed, outcome);
}
{
    var (doc, app, command) = Fixture();
    Check(Queue(command, app).Item1 == Result.Succeeded && doc.TransactionStarts == 0,
        "The ribbon command must return before any transaction starts (Revit requires them closed on command return)");
    var other = Fixture().Item1;
    app.ActiveUIDocument = new UIDocument(other);
    app.Idle();
    Check(doc.TransactionStarts == 0 && other.TransactionStarts == 0, "A queued inversion must not write after a project switch");
    Check(TaskDialog.Messages.Last().Contains("gewechselt"), "Project switch must have a visible explanation");
    Console.WriteLine("PASS deferred transaction and project-switch guard");
}
{
    var (doc, app, command) = Fixture();
    var result = Run(command, app);
    Check(result.Item1 == Result.Succeeded, "Inversion must succeed: " + result.Item2);
    Check(doc.ActiveView.TemporaryVisibleElementIds.SetEquals([2]), "Inversion must isolate normal visible candidates minus BEFORE-reset snapshot");
    Check(doc.ActiveView.ResetCount == 1 && doc.TransactionStarts == 1, "Reset and isolation must share exactly one transaction");
    Check(doc.LastTransaction?.Status == TransactionStatus.Committed && doc.LastTransaction.Disposed, "Commit must be terminal and disposed");
    Console.WriteLine("PASS inverse snapshot/one transaction");
}
{
    var (doc, app, command) = Fixture();
    doc.ActiveView.TemporaryVisibleElementIds.Clear();
    var (result, message) = Run(command, app);
    Check(result == Result.Succeeded && doc.ActiveView.TemporaryHideIsolateActive
        && doc.ActiveView.TemporaryVisibleElementIds.SetEquals([1, 2, 3]),
        "An empty snapshot in active mode must isolate all regular candidates: " + message);
    Console.WriteLine("PASS active mode with empty snapshot");
}
{
    var ribbon = File.ReadAllText(Path.GetFullPath("App.cs"));
    Check(ribbon.Contains("BIMassist.Commands.InvertTemporaryViewCommand")
        && ribbon.Contains("Temporäreansicht invertieren"), "Ansichten ribbon must expose inversion command");
    Console.WriteLine("PASS ribbon wiring");
}
{
    var (doc, app, command) = Fixture();
    doc.ActiveView.TemporaryHideIsolateActive = false;
    var (result, message) = Run(command, app);
    Check(result != Result.Succeeded && message.Contains("nicht aktiv") && doc.TransactionStarts == 0, "Inactive mode must not report success or mutate");
    doc.ActiveView.TemporaryHideIsolateActive = true;
    doc.ActiveView.TemporaryVisibleElementIds.UnionWith([1, 2, 3]);
    (result, message) = Run(command, app);
    Check(result != Result.Succeeded && message.Contains("Keine invertierbaren") && doc.ActiveView.TemporaryHideIsolateActive
        && doc.ActiveView.TemporaryVisibleElementIds.SetEquals([1, 2, 3])
        && doc.LastTransaction?.Status == TransactionStatus.RolledBack && doc.LastTransaction.Disposed, "Empty complement must roll back");
    Console.WriteLine("PASS inactive/empty complement");
}
{
    var (doc, app, command) = Fixture();
    var view = doc.ActiveView;
    view.HiddenCategoryIds.Add(99);
    doc.Elements.Single(e => e.Id.Value == 2).Category!.Id = new(99);
    var (result, message) = Run(command, app);
    Check(result != Result.Succeeded && view.TemporaryVisibleElementIds.SetEquals([1, 3]), "Permanently hidden category must not be made visible");
    Console.WriteLine("PASS permanent visibility preserved");
}
{
    var (doc, app, command) = Fixture();
    doc.ActiveView.Supported = false;
    var (result, message) = Run(command, app);
    Check(result != Result.Succeeded && message.Contains("Modellansicht") && doc.TransactionStarts == 0, "Unsupported view must fail before transaction");
    Console.WriteLine("PASS unsupported view");
}
{
    var (doc, app, command) = Fixture();
    doc.ThrowCommit = true;
    var (result, _) = Run(command, app);
    Check(result != Result.Succeeded && doc.ActiveView.TemporaryVisibleElementIds.SetEquals([1, 3])
        && doc.LastTransaction?.Status == TransactionStatus.RolledBack && doc.LastTransaction.Disposed, "Failed commit must roll back original temporary view");
    Console.WriteLine("PASS failed commit rollback");
}
{
    var (doc, app, command) = Fixture();
    doc.CommitResult = TransactionStatus.Pending;
    var (result, message) = Run(command, app);
    Check(result != Result.Succeeded && message.Contains("nicht bestätigt") && doc.LastTransaction?.Disposed == false, "Pending is not success/disposable");
    Check(Queue(command, app).Item1 != Result.Succeeded && doc.TransactionStarts == 1, "Pending blocks another action");
    doc.LastTransaction!.CompletePending(TransactionStatus.Committed);
    app.Idle();
    Check(doc.LastTransaction.Disposed && TaskDialog.Messages.Last().Contains("temporär isoliert"), "Terminal Pending commit reports confirmed result");
    Console.WriteLine("PASS pending ownership and terminal success");
}
{
    var (doc, app, command) = Fixture();
    app.ThrowUnsubscribe = true;
    var (result, message) = Run(command, app);
    Check(result == Result.Succeeded && message.Contains("temporär isoliert"), "Cleanup failure must not erase confirmed commit");
    Check(Run(command, app).Item1 != Result.Succeeded, "Unsubscribed ownership must block reentry");
    app.ThrowUnsubscribe = false;
    app.Idle();
    Check(Run(command, app).Item1 == Result.Succeeded, "Terminal cleanup retry must unblock action");
    Console.WriteLine("PASS confirmed commit survives cleanup failure");
}
{
    var (doc, app, command) = Fixture();
    doc.CommitResult = TransactionStatus.Pending;
    var (result, _) = Run(command, app);
    Check(result != Result.Succeeded, "Unconfirmed pending must not succeed");
    doc.LastTransaction!.CompletePending(TransactionStatus.RolledBack);
    app.Idle();
    Check(doc.LastTransaction.Disposed && doc.ActiveView.TemporaryVisibleElementIds.SetEquals([1, 3])
        && !TaskDialog.Messages.Last().Contains("temporär isoliert"), "Rolled-back Pending must preserve original mode without success");
    doc.CommitResult = TransactionStatus.Committed;
    Check(Run(command, app).Item1 == Result.Succeeded, "Terminal rollback must release reentry guard");
    Console.WriteLine("PASS pending rollback and retry");
}
{
    var (doc, app, command) = Fixture();
    doc.ThrowCommit = true;
    doc.ThrowRollback = true;
    var (result, _) = Run(command, app);
    Check(result != Result.Succeeded && doc.LastTransaction?.Disposed == false, "Failed rollback retains unresolved transaction");
    Check(Run(command, app).Item1 != Result.Succeeded && doc.TransactionStarts == 1, "Unresolved Started blocks reentry");
    doc.ThrowRollback = false;
    app.Idle();
    Check(doc.LastTransaction!.Disposed && doc.ActiveView.TemporaryVisibleElementIds.SetEquals([1, 3]), "Idling must retry Started rollback");
    doc.ThrowCommit = false;
    Check(Run(command, app).Item1 == Result.Succeeded, "Successful recovery releases guard");
    Console.WriteLine("PASS failed rollback retained/retried");
}
{
    var (doc, app, command) = Fixture();
    var view = doc.ActiveView;
    // A visible annotation and model line must be captured before the reset, not added to the complement.
    doc.Elements.Add(new Element { Id = new(4), ViewSpecific = true, VisibleInViews = { view.Id.Value }, Category = new Category { CategoryType = CategoryType.Annotation } });
    doc.Elements.Add(new CurveElement { Id = new(5), VisibleInViews = { view.Id.Value } });
    view.TemporaryVisibleElementIds.UnionWith([4, 5]);
    doc.Elements.Add(new Element { Id = new(6), VisibleInViews = { view.Id.Value } }); // system-family instance
    doc.Elements.Add(new FamilyInstance { Id = new(7), VisibleInViews = { view.Id.Value }, HiddenInViews = { view.Id.Value } });
    doc.Elements.Add(new FamilyInstance { Id = new(8), VisibleInViews = { view.Id.Value }, Category = new Category { Id = new(80) } });
    view.HiddenCategoryIds.Add(80);
    doc.Elements.Add(new Element { Id = new(9), ViewSpecific = true, VisibleInViews = { view.Id.Value }, Category = new Category { CategoryType = CategoryType.Annotation } });
    doc.Elements.Add(new CurveElement { Id = new(10), ViewSpecific = true, VisibleInViews = { view.Id.Value } }); // detail line
    doc.Elements.Add(new CurveElement { Id = new(11), VisibleInViews = { view.Id.Value } }); // model line
    doc.Elements.Add(new FamilyInstance { Id = new(12) }); // Not returned by the view collector.
    doc.Elements.Add(new ElementType { Id = new(13), VisibleInViews = { view.Id.Value } });
    var (result, message) = Run(command, app);
    Check(result == Result.Succeeded && view.TemporaryVisibleElementIds.SetEquals([2, 6, 9, 10, 11]),
        "The complement must include annotations and model/detail lines while respecting the original snapshot, permanent hides and view scope. Actual IDs: "
        + string.Join(", ", view.TemporaryVisibleElementIds.Order()) + ". " + message);
    Check(doc.Elements.Single(e => e.Id.Value == 7).IsHidden(view) && view.GetCategoryHidden(new(80)),
        "Inversion must not change permanent element or category hides");
    Console.WriteLine("PASS general view candidates and permanent visibility");
}
