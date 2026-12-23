using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using BIMassist.Commands;
using BIMassist.Ava.Revit;

namespace BIMassist.Core;


internal sealed class BgkReferenceImportSession : IExternalEventHandler
{
    private readonly ExternalEvent? externalEvent;
    private readonly AvaIdlingSubscription idling;
    private readonly BgkReferenceImportWriter writer = new();
    private readonly Func<UIApplication, IReadOnlyList<Document>, Document?>? selectReference;
    private Action<string>? report;
    private Action<BgkReferenceTransferReport>? presentOutcome;
    private Document? pending;
    private bool executing, closed, disposed;
    private bool IsInactive => closed || AvaIdlingSubscription.IsStopping;

    internal BgkReferenceImportSession(UIApplication application, Action<string> report,
        Func<UIApplication, IReadOnlyList<Document>, Document?>? selectReference = null, bool ownExternalEvent = true,
        Action<BgkReferenceTransferReport>? presentOutcome = null)
    {
        if (AvaIdlingSubscription.IsStopping) throw new InvalidOperationException("Revit wird beendet.");
        this.selectReference = selectReference;
        this.report = report;
        this.presentOutcome = presentOutcome;
        if (ownExternalEvent) externalEvent = ExternalEvent.Create(this);
        writer.Report = Notify;
        try { idling = new(application, OnIdling); }
        catch { externalEvent?.Dispose(); throw; }
    }

    internal void Queue(Document? target)
    {
        if (IsInactive) return;
        if (pending != null || executing || writer.IsBusy) { Notify("Die vorherige BGK-Übernahme wird noch verarbeitet."); return; }
        if (target == null) { report?.Invoke("Zuerst ein Revit-Projekt öffnen."); return; }
        pending = target;
        try
        {
            var result = externalEvent!.Raise();
            if (result is ExternalEventRequest.Accepted or ExternalEventRequest.Pending) return;
            pending = null;
            report?.Invoke("BGK-Übernahme nicht angenommen. Bitte erneut auslösen: " + result);
        }
        catch (Exception ex) { pending = null; report?.Invoke("BGK-Übernahme nicht angenommen: " + ex.Message); }
    }

    public void Execute(UIApplication app)
    {
        if (IsInactive || executing || pending == null) return;
        var target = pending; pending = null;
        Run(app, target, selectReference, null);
    }

    internal bool IsBusy => pending != null || executing || writer.IsBusy;

    private void Run(UIApplication app, Document target,
        Func<UIApplication, IReadOnlyList<Document>, Document?>? select, Func<bool>? isCurrent)
    {
        executing = true;
        try
        {
            string message = "";
            var result = BgkReferenceImportWorkflow.Run(app, target, writer, ref message, select,
                isCurrent: () => !IsInactive && isCurrent?.Invoke() != false, report: Notify,
                present: presentOutcome == null ? null : Present);
            LastResult = AvaIdlingSubscription.IsStopping ? Result.Cancelled : result;
            LastMessage = message;
            if (LastResult != Result.Succeeded) Notify(string.IsNullOrEmpty(message) ? "BGK-Übernahme abgebrochen." : message);
        }
        finally { executing = false; }
    }

    internal Result LastResult { get; private set; } = Result.Cancelled;
    internal string LastMessage { get; private set; } = "";

    internal Result RunInContext(UIApplication app, Document? target, out string message,
        Func<UIApplication, IReadOnlyList<Document>, Document?>? select = null, Func<bool>? isCurrent = null)
    {
        if (IsInactive || IsBusy || target == null)
        {
            message = "BGK-Übernahme nicht verfügbar.";
            Notify(message);
            return Result.Cancelled;
        }
        Run(app, target, select ?? selectReference, isCurrent);
        message = LastMessage;
        return LastResult;
    }

    private void OnIdling(object? sender, IdlingEventArgs args)
    {
        if (executing) return;
        executing = true;
        try { writer.Resolve(); }
        finally
        {
            executing = false; DisposeIfComplete();
            if (disposed && !AvaIdlingSubscription.IsStopping) idling.TryDetach();
        }
    }

    internal void Close(bool inApiContext = false)
    {
        closed = true; pending = null; report = null; presentOutcome = null; writer.Committed = null; writer.Unconfirmed = null;
        DisposeIfComplete();
        if (inApiContext && disposed && !AvaIdlingSubscription.IsStopping) idling.TryDetach();
        // Idling owns recovery and detaches its subscription in valid API context.
    }

    private void DisposeIfComplete()
    {
        if (!closed || disposed || executing || writer.IsBusy || AvaIdlingSubscription.IsStopping) return;
        externalEvent?.Dispose(); disposed = true; writer.Report = null;
    }

    private void Notify(string message) { if (IsInactive) return; try { report?.Invoke(message); } catch { } }

    private void Present(BgkReferenceTransferReport outcome, Result result)
    {
        if (IsInactive) return;
        LastResult = result; LastMessage = outcome.Summary;
        presentOutcome?.Invoke(outcome);
    }

    public string GetName() => "BIMassist – BGK aus Referenzprojekt übernehmen";
}