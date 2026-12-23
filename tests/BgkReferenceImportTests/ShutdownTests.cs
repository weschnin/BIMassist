using System.Runtime.CompilerServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Revit;
using BIMassist.Core;

internal static class ShutdownTests
{
    internal static void Run()
    {
        var unresolved = ExerciseShutdown();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Check(unresolved.All(reference => reference.IsAlive), "Detached retired clear/import transactions must remain rooted through shutdown");
        Console.WriteLine("PASS AVA BGK clear/import: retired Pending and Started transactions rooted and inert at shutdown; interrupted Commit stays unconfirmed");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] ExerciseShutdown()
    {
        var retired = new List<(string Name, UIApplication App, Document Target)>();
        foreach (bool pending in new[] { true, false })
        {
            var (app, target, _) = Setup(pending);
            var clear = new BgkClearSelectionSession(app, _ => { }, ownExternalEvent: false);
            clear.RunInContext(app, target, app.ActiveUIDocument!.Selection.GetElementIds());
            clear.Close(inApiContext: false);
            retired.Add(($"clear ({pending})", app, target));

            var import = Setup(pending);
            var reference = new BgkReferenceImportSession(import.App, _ => { }, ownExternalEvent: false);
            reference.RunInContext(import.App, import.Target, out _, (_, _) => import.Source);
            reference.Close(inApiContext: true);
            retired.Add(($"reference ({pending})", import.App, import.Target));
        }
        var lateCallbacks = retired.Select(case_ =>
        {
            var transaction = case_.Target.LastTransaction ?? throw new Exception(case_.Name + " did not create a transaction");
            Check(case_.App.IdlingSubscribers == 1 && !transaction.Disposed &&
                transaction.Status is TransactionStatus.Pending or TransactionStatus.Started,
                case_.Name + " fixture must retire with unfinished work still owned");
            case_.App.ActiveUIDocument = null;
            case_.Target.LastTransaction = null; // Only the session is allowed to own it beyond the test call.
            return (case_.Name, case_.App, case_.Target, Capture: case_.App.CaptureIdling(), Transaction: transaction, Before: transaction.Calls);
        }).ToArray();

        // Shutdown can also occur on the nested message loop of a transaction Commit.
        var active = Setup(pending: true);
        active.Target.CommitResult = TransactionStatus.Committed;
        var messages = new List<string>();
        var activeImport = new BgkReferenceImportSession(active.App, messages.Add, ownExternalEvent: false);
        var activeClearContext = Setup(pending: true);
        var activeClear = new BgkClearSelectionSession(activeClearContext.App, messages.Add, ownExternalEvent: false);
        activeClearContext.Target.DuringCommit = AvaIdlingSubscription.ShutdownAll;
        active.Target.DuringCommit = () => activeClear.RunInContext(activeClearContext.App, activeClearContext.Target,
            activeClearContext.App.ActiveUIDocument!.Selection.GetElementIds());
        TaskDialog.Reset();
        var result = activeImport.RunInContext(active.App, active.Target, out _, (_, _) => active.Source);
        Check(result != Result.Succeeded && active.Target.LastTransaction!.Calls == default && activeClearContext.Target.LastTransaction!.Calls == default &&
            !TaskDialog.Shown.Contains("BGK-Übernahme abgeschlossen") && messages.Count == 0,
            "in-flight clear/import published status or touched a transaction after shutdown returned to Commit");
        foreach (var (name, app, target, replay, transaction, before) in lateCallbacks)
        {
            // A captured callback must still be inert if Revit makes the status terminal after shutdown.
            if (transaction.Status == TransactionStatus.Pending) transaction.Status = TransactionStatus.Committed;
            target.ThrowRollback = false;
            app.Idle();
            replay();
            Check(app.IdlingSubscribers == 0 && transaction.Calls == before && !transaction.Disposed,
                name + " must detach even without a workspace and must not recover through a captured late callback");
        }
        return lateCallbacks.Select(entry => new WeakReference(entry.Transaction)).ToArray();
    }

    private static (UIApplication App, Document Target, Document Source) Setup(bool pending)
    {
        TaskDialog.Reset();
        var target = new Document { CommitResult = TransactionStatus.Pending, ThrowRollback = !pending };
        target.Symbols.Add(new FamilySymbol { Bgk = new() { Value = "old", ReturnFalse = !pending } });
        target.Instances.Add(new FamilyInstance { Id = new(7), TypeId = target.Symbols[0].Id });
        var source = new Document();
        source.Symbols.Add(new FamilySymbol { Bgk = new() { Value = "new" } });
        source.PlaceTypes();
        var app = new UIApplication { ActiveUIDocument = new(target) };
        app.ActiveUIDocument.Selection.Ids = [new(7)];
        app.Application.Documents.AddRange([target, source]);
        return (app, target, source);
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
