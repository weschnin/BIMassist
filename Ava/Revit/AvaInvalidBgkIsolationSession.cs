using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace BIMassist.Ava.Revit;

/// <summary>API-context-only isolation. Owns unfinished transactions through terminal Idling recovery.</summary>
internal sealed class AvaInvalidBgkIsolationSession
{
    private readonly UIApplication application;
    private readonly AvaIdlingSubscription idling;
    private Action<string>? report;
    private Transaction? transaction;
    private Document? document;
    private ElementId? viewId;
    private ElementId[] ids = [];
    private bool closed, executing, commitRequested;
    private string? failure, completion, lastStatus;

    internal bool IsBusy => executing || transaction != null;

    internal AvaInvalidBgkIsolationSession(UIApplication application, Action<string> report)
    {
        this.application = application;
        this.report = report;
        idling = new(application, OnIdling);
    }

    internal void RunInContext(Document target, View view, IReadOnlyList<ElementId> elements, Func<bool> isCurrent)
    {
        if (closed || IsBusy || elements.Count == 0) return;
        if (!isCurrent() || !target.IsValidObject || !target.Equals(application.ActiveUIDocument?.Document)
            || target.ActiveView.Id != view.Id)
            throw new InvalidOperationException("Projekt oder Ansicht vor der Isolation geändert. Bitte erneut auslösen.");
        if (target.IsReadOnly || target.IsModifiable || !view.CanUseTemporaryVisibilityModes())
            throw new InvalidOperationException("Die aktive Projektansicht unterstützt momentan keine temporäre Isolation.");
        executing = true;
        try
        {
            document = target; viewId = view.Id; ids = elements.Distinct().ToArray();
            commitRequested = false; failure = completion = lastStatus = null;
            transaction = new Transaction(target, "Elemente ohne gültige BGK-/Typzuordnung isolieren");
            if (transaction.Start() != TransactionStatus.Started)
                throw new InvalidOperationException("Revit konnte die Isolationstransaktion nicht starten.");
            transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions().SetForcedModalHandling(true));
            if (view.IsInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate))
                view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
            view.IsolateElementsTemporary(ids);
            Verify();
            commitRequested = true;
            var status = transaction.Commit();
            if (status is not (TransactionStatus.Committed or TransactionStatus.Pending))
                failure = $"Revit hat die Isolation nicht übernommen ({status}).";
        }
        catch (Exception ex) { failure = ex.Message; }
        finally
        {
            try { Resolve(); }
            finally { executing = false; ReleaseIfClosed(); }
        }
    }

    private void Verify()
    {
        if (document is not { IsValidObject: true } || viewId == null || document.GetElement(viewId) is not View view
            || !view.IsInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate)
            || ids.Any(id => document.GetElement(id) == null
                || !view.IsElementVisibleInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate, id)))
            throw new InvalidOperationException("Die temporäre BGK-Isolation konnte nicht rückgelesen werden.");
    }

    private void Resolve()
    {
        if (AvaIdlingSubscription.IsStopping || transaction is not { } current) return;
        var recovery = X31ReviewTransactionRecovery.Resolve(current.GetStatus, current.RollBack,
            TransactionStatus.Started, TransactionStatus.Pending,
            status => status is TransactionStatus.Uninitialized or TransactionStatus.Committed or TransactionStatus.RolledBack);
        if (!recovery.CanDispose)
        {
            Notify("BGK-Isolation noch ausstehend; Revit verarbeitet die Transaktion."
                + (recovery.Error == null ? "" : " " + recovery.Error.Message));
            return;
        }
        completion ??= DescribeOutcome(recovery.Status);
        try { current.Dispose(); }
        catch (Exception ex)
        {
            Notify(completion + " Transaktionsbereinigung ausstehend: " + ex.Message);
            return;
        }
        transaction = null; document = null; viewId = null; ids = [];
        Notify(completion);
    }

    private string DescribeOutcome(TransactionStatus status)
    {
        if (status != TransactionStatus.Committed || !commitRequested)
            return "Modellelemente nicht isoliert. " + (failure ?? "Die Transaktion wurde zurückgesetzt.");
        try { Verify(); }
        catch (Exception ex) { return "Transaktion übernommen, BGK-Isolation aber nicht bestätigt: " + ex.Message; }
        return $"{ids.Length} sichtbare Modellelemente ohne gültige BGK-/Typzuordnung temporär isoliert und geprüft.";
    }

    private void OnIdling(object? sender, IdlingEventArgs args)
    {
        if (executing) return;
        executing = true;
        try { Resolve(); }
        finally { executing = false; ReleaseIfClosed(); }
    }

    // WPF closure never reads/disposes/rolls back a Revit transaction.
    internal void Close(bool inApiContext)
    {
        closed = true; report = null;
        if (!inApiContext || executing) return;
        Resolve();
        ReleaseIfClosed();
    }

    private void ReleaseIfClosed()
    {
        if (closed && !executing && transaction == null && !AvaIdlingSubscription.IsStopping) idling.TryDetach();
    }

    private void Notify(string message)
    {
        if (lastStatus == message) return;
        lastStatus = message;
        try { report?.Invoke(message); } catch { /* UI failure must not interrupt transaction recovery. */ }
    }
}
