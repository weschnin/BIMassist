using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using BIMassist.Core;

namespace BIMassist.Services;

/// <summary>Project-bound modeless boundary. Queue/Close perform no model API access.</summary>
internal sealed class TemporaryViewSession : IExternalEventHandler
{
    private readonly UIApplication application;
    private readonly Document document;
    private readonly ExternalEvent externalEvent;
    private readonly TemporaryViewSnapshotStore store = new();
    private Action<IReadOnlyList<TemporaryViewSnapshot>?, string, bool>? report;
    private Action? closeWindow;
    private Action? released;
    private TemporaryViewRequest? pending;
    private Transaction? transaction;
    private Action? verify;
    private string completion = "";
    private bool closed, disposed, subscribed, executing, signalled, commitAccepted;
    internal bool IsDisposed => disposed && !subscribed;

    internal TemporaryViewSession(UIApplication application, Document document,
        Action<IReadOnlyList<TemporaryViewSnapshot>?, string, bool> report, Action closeWindow, Action? released = null)
    {
        if (!document.IsValidObject || document.IsFamilyDocument)
            throw new InvalidOperationException("Bitte ein gültiges Revit-Projekt öffnen.");
        this.application = application; this.document = document;
        this.report = report; this.closeWindow = closeWindow; this.released = released;
        externalEvent = ExternalEvent.Create(this);
        try
        {
            application.Idling += OnIdling;
            try { application.Application.DocumentClosing += OnDocumentClosing; }
            catch { application.Idling -= OnIdling; throw; }
            subscribed = true;
        }
        catch { externalEvent.Dispose(); throw; }
    }

    internal bool Queue(TemporaryViewRequest request)
    {
        if (closed) return false;
        if (pending != null || executing || transaction != null)
        {
            Report(null, "Eine Aktion ist noch offen. Bitte warten.", true); return false;
        }
        pending = request;
        Report(null, "Für die aktive Ansicht vorgemerkt. Revit-Ereignis ausstehend …", true);
        Signal(); return true;
    }

    // Closing cancels work that has not started, rather than applying a hidden late restore.
    internal void Close()
    {
        closed = true; pending = null; report = null; closeWindow = null;
        if (!executing && transaction == null && !disposed)
        {
            externalEvent.Dispose(); disposed = true;
        }
    }

    /// <summary>Call from application shutdown/API context; guard is set before window.Close.</summary>
    internal void CloseInApiContext()
    {
        Close();
        if (!executing) ResolveTransaction();
        Cleanup();
    }

    public void Execute(UIApplication app)
    {
        signalled = false;
        if (closed || disposed || executing || transaction != null) return;
        var request = pending; pending = null;
        if (request == null) return;
        executing = true;
        try
        {
            ValidateContext(app);
            if (request.Action == TemporaryViewAction.Refresh)
            {
                Report(store.Load(document), "Liste aktualisiert.", false); return;
            }
            if (document.IsReadOnly || document.IsModifiable)
                throw new InvalidOperationException("Das Projekt ist schreibgeschützt oder Revit ist beschäftigt. Bitte erneut versuchen.");
            switch (request.Action)
            {
                case TemporaryViewAction.Restore: Restore(request); break;
                case TemporaryViewAction.Save:
                case TemporaryViewAction.Replace:
                {
                    var replace = request.Action == TemporaryViewAction.Replace
                        ? store.Resolve(document, request.Snapshot ?? throw new InvalidOperationException("Bitte einen Eintrag auswählen.")) : null;
                    var ids = store.Capture(document);
                    if (ids.Length == 0) throw new InvalidOperationException("Keine sichtbaren Elemente. Der gespeicherte Stand bleibt unverändert.");
                    Start("Temporäre Ansicht speichern");
                    var saved = store.Save(document, replace?.Name ?? request.Name, ids, replace);
                    verify = () => store.Verify(document, saved);
                    completion = $"Snapshot „{saved.Name}“ mit {saved.ElementCount} IDs im RVT gespeichert. Bitte RVT speichern, um die Änderung auf Datenträger zu sichern.";
                    Commit(); break;
                }
                case TemporaryViewAction.Rename:
                {
                    var expected = request.Snapshot ?? throw new InvalidOperationException("Bitte einen Eintrag auswählen.");
                    Start("Temporäre Ansicht umbenennen");
                    var renamed = store.Rename(document, expected, request.Name);
                    verify = () => store.Verify(document, renamed); completion = "Snapshot umbenannt. Bitte RVT speichern.";
                    Commit(); break;
                }
                case TemporaryViewAction.Delete:
                {
                    var expected = request.Snapshot ?? throw new InvalidOperationException("Bitte einen Eintrag auswählen.");
                    Start("Temporäre Ansicht löschen"); store.Delete(document, expected);
                    verify = () => store.VerifyDeleted(document, expected); completion = "Snapshot gelöscht. Bitte RVT speichern.";
                    Commit(); break;
                }
                default: throw new InvalidOperationException("Unbekannte Aktion.");
            }
        }
        catch (Exception ex)
        {
            commitAccepted = false;
            Report(null, "Nicht bestätigt: " + ex.Message, false);
        }
        finally
        {
            ResolveTransaction();
            executing = false;
            Cleanup();
        }
    }

    private void ValidateContext(UIApplication app)
    {
        if (!document.IsValidObject || app.ActiveUIDocument?.Document.Equals(document) != true)
            throw new InvalidOperationException("Das Fenster gehört zu einem anderen oder geschlossenen Projekt. Bitte im richtigen Projekt neu öffnen.");
    }

    private void Restore(TemporaryViewRequest request)
    {
        var snapshot = store.Resolve(document, request.Snapshot ?? throw new InvalidOperationException("Bitte einen Eintrag auswählen."));
        var view = store.ActiveView(document);
        var ids = snapshot.ElementIds.Select(id => new ElementId(id)).Where(id => document.GetElement(id) != null).ToArray();
        int missing = snapshot.ElementIds.Count - ids.Length;
        if (ids.Length == 0)
            throw new InvalidOperationException($"Keine wiederherstellbaren Elemente ({missing} fehlend/gelöscht). Die aktuelle temporäre Sichtbarkeit bleibt unverändert.");
        Start("Temporäre Ansicht wiederherstellen");
        // Never reset the user's mode until the requested nonempty set has been resolved.
        if (view.IsInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate))
            view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
        view.IsolateElementsTemporary(ids);
        verify = () =>
        {
            if (!view.IsInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate)
                || ids.Any(id => !view.IsElementVisibleInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate, id)))
                throw new InvalidOperationException("Temporäre Isolation konnte nicht rückgelesen werden.");
        };
        completion = $"{ids.Length} Elemente temporär isoliert."
            + (missing > 0 ? $" Warnung: {missing} gespeicherte IDs fehlen/wurden gelöscht." : "")
            + " Dauerhafte Sichtbarkeit, Filter und Ansichtsbereich bleiben unverändert.";
        Commit();
    }

    private void Start(string title)
    {
        verify = null; completion = ""; commitAccepted = false;
        transaction = new Transaction(document, title);
        if (transaction.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Revit-Transaktion konnte nicht gestartet werden.");
        transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions().SetForcedModalHandling(true));
    }
    private void Commit()
    {
        verify?.Invoke();
        var status = transaction!.Commit();
        commitAccepted = status is TransactionStatus.Committed or TransactionStatus.Pending;
        if (!commitAccepted) throw new InvalidOperationException("Revit hat die Transaktion nicht übernommen.");
    }

    private void ResolveTransaction()
    {
        var current = transaction;
        if (current == null) return;
        try
        {
            var status = current.GetStatus();
            if (status == TransactionStatus.Started) status = current.RollBack();
            if (status is not (TransactionStatus.Committed or TransactionStatus.RolledBack or TransactionStatus.Uninitialized))
            {
                Report(null, "Revit-Transaktion noch offen; keine Übernahme bestätigt.", true); return;
            }
            string outcome;
            IReadOnlyList<TemporaryViewSnapshot>? rows = null;
            try
            {
                if (status != TransactionStatus.Committed || !commitAccepted)
                    outcome = "Nicht bestätigt: Revit hat die Aktion nicht übernommen.";
                else
                {
                    verify?.Invoke(); rows = store.Load(document); outcome = completion;
                }
            }
            catch (Exception ex) { outcome = "Rückleseprüfung nicht bestätigt: " + ex.Message; }
            current.Dispose();
            transaction = null; verify = null; commitAccepted = false;
            Report(rows, outcome, false);
        }
        catch (Exception ex)
        {
            // Retain unresolved ownership for the next API callback; never dispose Pending/failed rollback.
            Report(null, "Transaktionsbereinigung noch offen: " + ex.Message, true);
        }
    }

    private void OnIdling(object? sender, IdlingEventArgs args)
    {
        if (executing) return;
        executing = true;
        try { ResolveTransaction(); }
        finally { executing = false; Cleanup(); }
        if (!closed && transaction == null && pending != null && !signalled) Signal();
    }
    private void OnDocumentClosing(object? sender, DocumentClosingEventArgs args)
    {
        if (!args.Document.Equals(document)) return;
        var close = closeWindow;
        CloseInApiContext();
        try { close?.Invoke(); } catch { /* Session is already guarded and detached from the window. */ }
    }
    private void Cleanup()
    {
        if (!closed || executing || transaction != null) return;
        if (!disposed) { externalEvent.Dispose(); disposed = true; }
        if (!subscribed) return;
        application.Idling -= OnIdling;
        application.Application.DocumentClosing -= OnDocumentClosing;
        subscribed = false;
        var callback = released; released = null; callback?.Invoke();
    }
    private void Signal()
    {
        try
        {
            var result = externalEvent.Raise();
            signalled = result is ExternalEventRequest.Accepted or ExternalEventRequest.Pending;
            if (!signalled) Report(null, "Revit-Ereignis beschäftigt; Aktion bleibt vorgemerkt (" + result + ").", true);
        }
        catch (Exception ex) { Report(null, "Revit-Ereignis noch nicht bestätigt: " + ex.Message, true); }
    }
    private void Report(IReadOnlyList<TemporaryViewSnapshot>? rows, string message, bool busy)
    {
        try { report?.Invoke(rows, message, busy); } catch { /* A closed UI sink must not interrupt recovery. */ }
    }
    public string GetName() => "BIMassist – temporäre Ansichten";
}
