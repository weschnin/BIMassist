using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace BIMassist.Ava.Revit;

/// <summary>Checked BGK model/view transactions with terminal Idling recovery.</summary>
internal sealed class AvaInvalidBgkIsolationSession
{
    private readonly UIApplication application;
    private readonly AvaIdlingSubscription idling;
    private Action<string>? report;
    private Transaction? transaction;
    private Action? readBack;
    private string? successMessage;
    private string operation = "BGK-Isolation";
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
        => Isolate(target, view, elements, isCurrent, excluded: false);

    internal void Isolate(Document target, View view, IReadOnlyList<ElementId> elements, Func<bool> isCurrent, bool excluded)
    {
        if (closed || IsBusy || elements.Count == 0) return;
        if (!isCurrent() || !target.IsValidObject || !target.Equals(application.ActiveUIDocument?.Document)
            || target.ActiveView.Id != view.Id)
            throw new InvalidOperationException("Projekt oder Ansicht vor der Isolation geändert. Bitte erneut auslösen.");
        if (target.IsReadOnly || target.IsModifiable || !view.CanUseTemporaryVisibilityModes())
            throw new InvalidOperationException("Die aktive Projektansicht unterstützt momentan keine temporäre Isolation.");
        var viewId = view.Id;
        var ids = elements.Distinct().ToArray();
        RunWriteInContext(target, "BGK-Isolation", () =>
        {
            if (view.IsInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate))
                view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
            view.IsolateElementsTemporary(ids);
        }, () =>
        {
            if (!target.IsValidObject || target.GetElement(viewId) is not View persistedView
                || !persistedView.IsInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate)
                || ids.Any(id => target.GetElement(id) == null
                    || !persistedView.IsElementVisibleInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate, id)))
                throw new InvalidOperationException("Die temporäre BGK-Isolation konnte nicht rückgelesen werden.");
        }, $"{ids.Length} sichtbare Modellelemente " + (excluded ? "mit Mengenausschluss" : "ohne gültige BGK-/Typzuordnung")
            + " temporär isoliert und geprüft.");
    }

    internal void RunWriteInContext(Document target, string operationName, Action apply, Action verify, string success)
    {
        if (closed || IsBusy || AvaIdlingSubscription.IsStopping) return;
        executing = true;
        try
        {
            operation = operationName; readBack = verify; successMessage = success;
            commitRequested = false; failure = completion = lastStatus = null;
            transaction = new Transaction(target, "BIMassist – " + operationName);
            if (transaction.Start() != TransactionStatus.Started)
                throw new InvalidOperationException("Revit konnte die Transaktion nicht starten.");
            transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions().SetForcedModalHandling(true));
            apply();
            verify();
            commitRequested = true;
            var status = transaction.Commit();
            if (status is not (TransactionStatus.Committed or TransactionStatus.Pending))
                failure = $"Revit hat die Änderung nicht übernommen ({status}).";
        }
        catch (Exception ex) { failure = ex.Message; }
        finally
        {
            try { Resolve(); }
            finally { executing = false; ReleaseIfClosed(); }
        }
    }


    private void Resolve()
    {
        if (AvaIdlingSubscription.IsStopping || transaction is not { } current) return;
        var recovery = X31ReviewTransactionRecovery.Resolve(current.GetStatus, current.RollBack,
            TransactionStatus.Started, TransactionStatus.Pending,
            status => status is TransactionStatus.Uninitialized or TransactionStatus.Committed or TransactionStatus.RolledBack);
        if (!recovery.CanDispose)
        {
            Notify(operation + " noch ausstehend; Revit verarbeitet die Transaktion."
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
        transaction = null; readBack = null; successMessage = null;
        Notify(completion);
    }

    private string DescribeOutcome(TransactionStatus status)
    {
        if (status != TransactionStatus.Committed || !commitRequested)
            return operation + " nicht übernommen. " + (failure ?? "Die Transaktion wurde zurückgesetzt.");
        try { readBack!(); }
        catch (Exception ex) { return "Transaktion übernommen, " + operation + " aber nicht bestätigt: " + ex.Message; }
        return successMessage!;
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
