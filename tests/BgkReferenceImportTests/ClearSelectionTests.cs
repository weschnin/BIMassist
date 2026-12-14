using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Core;

internal static class ClearSelectionTests
{
    internal static void Run()
    {
        ClearsOnlyConfirmedTypes();
        RefusesMissingOrStaleSelection();
        RefusesInvalidOrUnwritableTargets();
        RevalidatesAfterConfirmation();
        RequiresCheckedCommitAndReadback();
        RetainsUnsettledTransaction();
        DiscardsRejectedOrClosedRequests();
        SharedEditorCallbackClearsWithNoAdditionalEvent();
        SharedEditorBulkClearSkipsUnmarkedTypes();
    }

    private static void ClearsOnlyConfirmedTypes()
    {
        using var f = new Fixture();
        f.Type.Bgk!.StoreEmptyAsNull = true;
        f.Select(11, 12, 21);
        f.Capture(new Document { Identity = f.Doc.Identity });
        TaskDialog.OnShow = dialog =>
        {
            Check(dialog.DefaultButton == TaskDialogResult.No && f.Doc.LastTransaction == null, "Consent must default to No and precede the transaction");
            Check(dialog.MainContent.Contains("Wand / Außenwand") && dialog.MainContent.Contains("Familie / Stütze")
                && dialog.MainContent.Contains("3 Instanzen") && dialog.MainContent.Contains("2 ausgewählt")
                && dialog.MainContent.Contains("Typkommentare") && dialog.MainContent.Contains("Beschreibung"),
                "Confirmation must name each exact type, shared instances and affected fields");
        };
        TaskDialog.Confirmation = TaskDialogResult.No;
        f.Queue(); f.Fire();
        Check(f.Doc.LastTransaction == null && f.Type.Bgk.Value == "001 BGK", "No must leave all data untouched");
        TaskDialog.Confirmation = TaskDialogResult.Yes;
        f.Queue(); f.Fire();
        Check(f.Messages.Last().Contains("2 Revit-Typen") && f.Messages.Last().Contains("4 Instanzen"), "Success must report verified types and full instance scope");
        Check(f.Type.Bgk.Value == null && f.Type.Bgk.SetCount == 1 && f.Type.Other.Value == "" && f.Type.Description.Value == "", "Each shared type's three fields must be cleared once, including null readback");
        Check(f.Second.Bgk!.Value == "" && f.Second.Other.SetCount == 0 && f.Second.Description.SetCount == 0, "Already empty fields must not be written");
        Check(f.Type.Unrelated == "untouched" && f.Unrelated.Bgk!.Value == "999 BGK" && f.Doc.Instances.Count == 5, "No unrelated fields/types or model elements may change");
        Check(f.Doc.LastTransaction is { Disposed: true } && f.Doc.ForcedModal, "Confirmed transaction must be terminal and disposed");
        Console.WriteLine("PASS BGK clear: default No, named shared types, deduplication and exact writes");
    }

    private static void RefusesMissingOrStaleSelection()
    {
        using var f = new Fixture();
        f.Select(); f.Capture(); f.Queue(); f.Fire();
        Check(f.Messages.Last().Contains("auswählen") && f.Doc.LastTransaction == null, "No selection must not prompt to clear anything");
        f.Select(11); f.Capture(); f.Queue(); f.Select(); f.Fire();
        f.Select(11); f.Capture(); f.Queue(); f.Select(21); f.Fire();
        f.Select(11); f.Capture(); f.Queue(); f.App.ActiveUIDocument = new UIDocument(new Document()); f.Fire();
        Check(TaskDialog.Shown.Count == 0 && f.Doc.LastTransaction == null, "Focus-cleared/stale selection and changed documents must never redirect destructive work");
        Console.WriteLine("PASS BGK clear: no selection and stale selection/document rejected");
    }

    private static void RefusesInvalidOrUnwritableTargets()
    {
        using var f = new Fixture();
        f.Select(11, 999); f.Capture(); f.Queue(); f.Fire();
        f.Doc.Instances.Add(new RevitLinkInstance { Id = new(99), TypeId = f.Type.Id });
        f.Select(99); f.Capture(); f.Queue(); f.Fire();
        f.Select(11); f.Capture();
        f.Doc.IsFamilyDocument = true; f.Queue(); f.Fire(); f.Doc.IsFamilyDocument = false;
        f.Doc.IsReadOnly = true; f.Queue(); f.Fire(); f.Doc.IsReadOnly = false;
        f.Type.Description.IsReadOnly = true; f.Queue(); f.Fire(); f.Type.Description.IsReadOnly = false;
        f.Type.Other.StorageType = StorageType.Integer; f.Queue(); f.Fire(); f.Type.Other.StorageType = StorageType.String;
        f.Type.Bgk!.Value = ""; f.Queue(); f.Fire();
        Check(f.Messages.Last().Contains("Baugruppencode") && f.Type.Description.Value == "Beschreibung A"
            && TaskDialog.Shown.Count == 0 && f.Doc.LastTransaction == null, "Invalid/mixed/linked/unsupported targets and other metadata without a BGK code must not be altered");
        Console.WriteLine("PASS BGK clear: linked, invalid, protected and unmarked targets left intact");
    }

    private static void RevalidatesAfterConfirmation()
    {
        using var f = new Fixture();
        f.Select(11); f.Capture();
        foreach (Action makeStale in new Action[]
        {
            () => f.Select(21),
            () => f.App.ActiveUIDocument = new UIDocument(new Document()),
            () => f.Type.Bgk!.Value = "new assignment",
            () => f.Doc.Instances.Add(new Element { Id = new(92), TypeId = f.Type.Id }),
        })
        {
            TaskDialog.OnShow = _ => makeStale();
            f.Queue(); f.Fire();
            Check(f.Doc.LastTransaction == null && f.Type.Other.Value == "01", "Consent must not survive changed scope or values");
            f.App.ActiveUIDocument = f.UiDoc; f.Select(11);
        }
        Console.WriteLine("PASS BGK clear: confirmation invalidated by changed document, selection, fields or type impact");
    }

    private static void RequiresCheckedCommitAndReadback()
    {
        using var f = new Fixture();
        f.Select(11); f.Capture();
        f.Doc.StartResult = TransactionStatus.Uninitialized;
        f.Queue(); f.Fire();
        Check(f.Type.Bgk!.SetCount == 0 && f.Messages.Last().Contains("nicht"), "Failed start must not write");
        f.Doc.StartResult = TransactionStatus.Started;
        f.Type.Description.ReturnFalse = true;
        f.Queue(); f.Fire();
        Check(f.Doc.LastTransaction is { Status: TransactionStatus.RolledBack, Disposed: true } && f.Type.Bgk.Value == "001 BGK", "Revit rejecting Set must roll back earlier writes");
        f.Type.Description.ReturnFalse = false; f.Type.Description.IgnoreSet = true;
        f.Queue(); f.Fire();
        Check(f.Doc.LastTransaction is { Status: TransactionStatus.RolledBack } && f.Type.Bgk.Value == "001 BGK", "Nonempty precommit readback must roll back all writes");
        f.Type.Description.IgnoreSet = false; f.Doc.CommitResult = TransactionStatus.RolledBack;
        f.Queue(); f.Fire();
        Check(f.Type.Bgk.Value == "001 BGK" && !f.Messages.Last().Contains("gelöscht und geprüft"), "Rollback result must not claim success");
        f.Doc.CommitResult = TransactionStatus.Committed; f.Doc.CorruptAfterCommit = true;
        f.Queue(); f.Fire();
        Check(f.Messages.Last().Contains("Rückleseprüfung") && !f.Messages.Last().Contains("gelöscht und geprüft"), "Commit alone does not establish a successful clear");
        Console.WriteLine("PASS BGK clear: checked start, Set, atomic rollback, commit and readback");
    }

    private static void RetainsUnsettledTransaction()
    {
        using var f = new Fixture();
        f.Select(11); f.Capture();
        f.Doc.CommitResult = TransactionStatus.Pending;
        f.Queue(); f.Fire();
        var pending = f.Doc.LastTransaction!;
        Check(!pending.Disposed && !f.Messages.Last().Contains("gelöscht und geprüft"), "Pending is not a successful commit and cannot be disposed");
        f.Queue(); f.Fire();
        Check(ReferenceEquals(pending, f.Doc.LastTransaction), "Pending clear blocks another write");
        pending.Status = TransactionStatus.Committed;
        f.App.Idle();
        Check(pending.Disposed && f.Messages.Last().Contains("gelöscht und geprüft"), "Only a terminal commit plus readback may report completion");

        f.Type.Bgk!.Value = "001 BGK"; f.Type.Other.Value = "01"; f.Type.Other.ReturnFalse = true;
        f.Doc.ThrowRollback = true; f.Doc.IsModifiable = false;
        f.Queue(); f.Fire();
        var started = f.Doc.LastTransaction!;
        Check(started.Status == TransactionStatus.Started && !started.Disposed, "If rollback throws, transaction must remain owned");
        f.Session.Close();
        Check(f.App.IdlingSubscribers == 1 && !started.Disposed, "Closing must not abandon an unfinished transaction");
        f.Doc.ThrowRollback = false;
        f.App.Idle();
        Check(started.Status == TransactionStatus.RolledBack && started.Disposed && f.App.IdlingSubscribers == 0 && f.Type.Bgk.Value == "001 BGK", "Idling must retry rollback, restore values, and release a closed session");
        Console.WriteLine("PASS BGK clear: terminal recovery across Pending and failed rollback");
    }

    private static void DiscardsRejectedOrClosedRequests()
    {
        using var f = new Fixture();
        f.Select(11); f.Capture();
        ExternalEvent.NextRaise = ExternalEventRequest.Denied;
        f.Queue(); f.Fire();
        ExternalEvent.ThrowRaise = true; f.Queue(); f.Fire(); ExternalEvent.ThrowRaise = false;
        Check(f.Doc.LastTransaction == null && TaskDialog.Shown.Count == 0, "Denied/thrown queue work must not execute later");
        ExternalEvent.NextRaise = ExternalEventRequest.Accepted; f.Queue(); f.Session.Close();
        Check(f.Event.Disposed && f.App.IdlingSubscribers == 0 && f.Doc.LastTransaction == null, "Closed session must discard pending work and detach");
        Console.WriteLine("PASS BGK clear: denied events and session shutdown are safe");
    }

    private static void SharedEditorCallbackClearsWithNoAdditionalEvent()
    {
        using var f = new Fixture();
        f.Select(11);
        var editorSession = new BgkClearSelectionSession(f.App, f.Messages.Add, ownExternalEvent: false);
        TaskDialog.OnShow = _ => editorSession.Close(inApiContext: false);
        editorSession.RunInContext(f.App, f.Doc, f.UiDoc.Selection.GetElementIds());
        Check(f.Doc.LastTransaction == null, "Closing the editor during consent must abort the direct clear path");
        f.App.Idle();
        Check(f.App.IdlingSubscribers == 1, "Closed direct clear session retained its recovery callback");
        TaskDialog.OnShow = null;
        editorSession = new BgkClearSelectionSession(f.App, f.Messages.Add, ownExternalEvent: false);
        editorSession.RunInContext(f.App, f.Doc, f.UiDoc.Selection.GetElementIds());
        Check(ReferenceEquals(ExternalEvent.Last, f.Event) && f.Type.Bgk!.Value == "" && f.Second.Bgk!.Value == "002 BGK"
            && f.Messages.Last().Contains("gelöscht und geprüft"), "The direct editor path must reuse the checked write, not create another native event");
        editorSession.Close(inApiContext: false);
        f.App.Idle();
        Check(f.App.IdlingSubscribers == 1, "Direct clear teardown must unsubscribe in API context");
        Console.WriteLine("PASS AVA BGK clear: shared callback, checked model scope and guarded close");
    }

    private static void SharedEditorBulkClearSkipsUnmarkedTypes()
    {
        using var f = new Fixture();
        f.Unrelated.Bgk!.Value = " ";
        f.Unrelated.Other.Value = "unrelated type comments";
        f.Unrelated.Description.Value = "unrelated description";
        f.Select(11, 12, 21, 31);
        var editorSession = new BgkClearSelectionSession(f.App, f.Messages.Add, ownExternalEvent: false);
        try
        {
            TaskDialog.OnShow = dialog => f.Unrelated.Bgk.Value = "new assignment";
            editorSession.RunInContext(f.App, f.Doc, f.UiDoc.Selection.GetElementIds());
            Check(f.Doc.LastTransaction == null, "Changing an excluded type to an assigned type during confirmation must invalidate the plan");
            f.Unrelated.Bgk.Value = " ";
            TaskDialog.OnShow = dialog => Check(dialog.DefaultButton == TaskDialogResult.No
                && dialog.MainContent.Contains("3 Instanzen") && dialog.MainContent.Contains("2 ausgewählt")
                && dialog.MainContent.Contains("1 Typ ohne Baugruppencode"), "Bulk consent must describe shared scope and the skipped unmarked type");
            editorSession.RunInContext(f.App, f.Doc, f.UiDoc.Selection.GetElementIds());
            Check(f.Type.Bgk!.Value == "" && f.Type.Bgk.SetCount == 1 && f.Second.Bgk!.Value == ""
                && f.Messages.Last().Contains("2 Revit-Typen") && f.Messages.Last().Contains("4 Instanzen"),
                "The editor must clear all selected assigned types once in a mixed selection");
            Check(f.Unrelated.Bgk.Value == " " && f.Unrelated.Other.Value == "unrelated type comments"
                && f.Unrelated.Description.Value == "unrelated description", "Bulk clear must leave unmarked types untouched");
            Console.WriteLine("PASS AVA BGK clear: mixed selection, shared type scope and consent revalidation");
        }
        finally { editorSession.Close(); }
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    private sealed class Fixture : IDisposable
    {
        internal readonly Document Doc = new() { Title = "Testprojekt" };
        internal readonly UIApplication App = new();
        internal readonly UIDocument UiDoc;
        internal readonly ElementType Type = new() { Id = new(1), FamilyName = "Wand", Name = "Außenwand" };
        internal readonly FamilySymbol Second = new() { Id = new(2), Family = new Family { Name = "Familie" }, Name = "Stütze" };
        internal readonly ElementType Unrelated = new() { Id = new(3) };
        internal readonly List<string> Messages = [];
        internal readonly BgkClearSelectionSession Session;
        internal readonly ExternalEvent Event;

        internal Fixture()
        {
            TaskDialog.Reset(); ExternalEvent.NextRaise = ExternalEventRequest.Accepted; ExternalEvent.ThrowRaise = false;
            UiDoc = new UIDocument(Doc); App.ActiveUIDocument = UiDoc;
            Doc.SystemTypes.AddRange([Type, Unrelated]); Doc.Symbols.Add(Second);
            Doc.Instances.AddRange(new[] { (11, 1), (12, 1), (13, 1), (21, 2), (31, 3) }
                .Select(pair => new Element { Id = new(pair.Item1), TypeId = new(pair.Item2) }));
            Type.Bgk!.Value = "001 BGK"; Type.Other.Value = "01"; Type.Description.Value = "Beschreibung A";
            Second.Bgk!.Value = "002 BGK"; Unrelated.Bgk!.Value = "999 BGK";
            Session = new BgkClearSelectionSession(App, Messages.Add); Event = ExternalEvent.Last!;
        }

        internal void Select(params long[] ids) => UiDoc.Selection.Ids = ids.Select(id => new ElementId(id)).ToArray();
        internal void Capture(Document? wrapper = null) => Session.CaptureSelection(wrapper ?? Doc, UiDoc.Selection.GetElementIds());
        internal void Queue()
        {
            ApiContext.Allowed = false;
            try { Session.Queue(); }
            finally { ApiContext.Allowed = true; }
        }
        internal void Fire() => Event.Fire(App);
        public void Dispose() => Session.Close();
    }
}
