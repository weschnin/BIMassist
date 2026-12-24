using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Core;
using BIMassist.Ava.Views;
using BIMassist.Commands;
using RevitExceptions = Autodesk.Revit.Exceptions;

namespace BIMassist.Ava.Revit;

/// <summary>Project-bound session for the embedded Mengen pane. Does not open a window.</summary>
internal sealed class AvaQuantityRunWindowHost : IDisposable
{
    private AvaTemplateWindow? owner;
    private readonly AvaX31ReviewCommand.X31ReviewExternalEventHandler? handler;
    private readonly ExternalEvent? externalEvent;
    private readonly AvaQuantityViewSettingsSession? settingsSession;
    private readonly AvaFileViewerSession fileViewers;
    private bool markersAvailable;
    internal AvaQuantityRunWindow Pane { get; }
    internal bool IsExecuting => handler?.IsExecuting == true;

    // Legacy callers of the takeoff command still land in the same workspace.
    public static void Show(UIApplication application, Document document, AvaQuantityRun run)
    {
        if (document.Equals(application.ActiveUIDocument?.Document))
            AvaTemplateWindowHost.Show(application, showQuantities: true, run: run);
    }

    internal AvaQuantityRunWindowHost(AvaTemplateWindow owner, Document? document, AvaQuantityRun? run, string? loadWarning = null)
    {
        this.owner = owner;
        AvaQuantityRunWindow? pane = null;
        AvaQuantityViewSettingsSession? settings = null;
        ExternalEvent? external = null;
        AvaFileViewerSession? viewers = null;
        try
        {
            var computedIds = document == null ? null : LoadComputedIds(document, ref loadWarning);
            markersAvailable = computedIds != null;
            AvaQuantityViewSettings? layout = null;
            if (document != null)
            {
                handler = new AvaX31ReviewCommand.X31ReviewExternalEventHandler(document, new HashSet<long>())
                {
                    CaptureEditorExportSource = () => this.owner is { IsStopping: false } editor
                        ? editor.CaptureQuantityExportSource()
                        : throw new InvalidDataException("Der LV/AVA-Arbeitsbereich ist geschlossen. Starten Sie den Export erneut.")
                };
                handler.UpdateRun(run);
                externalEvent = external = ExternalEvent.Create(handler);
                try
                {
                    settingsSession = settings = AvaQuantityViewSettingsSession.Attach(document, message =>
                    {
                        if (this.owner is { } editor && !editor.IsStopping && message != AvaQuantityViewSettingsSession.SavedMessage)
                            pane?.ShowStatus(message);
                    }, out layout);
                }
                catch (Exception ex) when (IsStoreReadFailure(ex))
                {
                    layout = null;
                    AddWarning(ref loadWarning, "Ansichtseinstellungen konnten nicht geladen werden. Änderungen bleiben temporär; prüfen Sie den Projektspeicher: " + ex.Message);
                }
            }
            var live = handler != null;
            Pane = pane = new AvaQuantityRunWindow(run, [],
                (ids, isolate) => Post(h => h.SetRequest(new X31SelectionPlan(ids, SelectionIncomplete: false), isolate)),
                () => Post(h => h.SetX31Request()), () => Post(h => h.SetX82Request()), _ => { },
                visibleOnly => Post(h => h.SetRecalculateRequest(visibleOnly, owner.CaptureTakeoffTemplate()), visibleOnly),
                actionsEnabled: live, selectionActionsEnabled: live, x31ExportEnabled: live, x82ExportEnabled: live,
                settings: layout, postSettings: settings != null ? QueueSettings : null,
                postMissing: isolate => Post(h => h.SetMissingRequest(isolate)),
                postReadSelection: () => Post(h => h.SetReadSelectionRequest()),
                postExcel: table => Post(h => h.SetExcelRequest(table)),
                openX31Viewer: () => fileViewers!.OpenX31(), openX82Viewer: () => fileViewers!.OpenX82(),
                postSetComputed: markersAvailable ? (Action<IReadOnlyList<string>, bool, bool>)((ids, computed, fromCheckbox) =>
                    PostMarkerAction(h => h.SetComputedRequest(ids, computed, fromCheckbox))) : null,
                initiallyComputedElementIds: computedIds,
                postUncomputedIsolation: markersAvailable
                    ? (Action<bool>)(isolate => PostMarkerAction(h => h.SetUncomputedRequest(isolate))) : null,
                postResetIsolation: () => Post(h => h.SetResetIsolationRequest()),
                postUpdate: visibleOnly => Post(h => h.SetUpdateRequest(owner.CaptureTakeoffTemplate(), visibleOnly), true),
                postExcluded: isolate => Post(h => h.SetExcludedRequest(isolate)));
            fileViewers = viewers = new AvaFileViewerSession(owner, Pane.ShowStatus,
                templateSnapshot: () => Pane.CurrentRun?.TemplateJson ?? owner.CaptureTakeoffTemplate().Json);
            if (handler != null) handler.RunWindow = Pane;
            else Pane.ShowStatus("Kein Revit-Projekt für die Berechnung aktiv. Die Dateibetrachter können weiterhin verwendet werden.");
            if (loadWarning != null) Pane.ShowStatus(loadWarning);
        }
        catch
        {
            this.owner = null;
            viewers?.Dispose();
            pane?.ClosePresentation();
            settings?.Close();
            external?.Dispose();
            throw;
        }
    }

    internal bool Matches(Document? document) => document == null ? handler == null : handler?.IsForDocument(document) == true;

    internal void Reload(Document document, AvaQuantityRun? run, string? loadWarning)
    {
        if (IsExecuting) return;
        var computedIds = LoadComputedIds(document, ref loadWarning);
        markersAvailable = computedIds != null;
        var cancelled = handler!.UpdateRun(run);
        if (computedIds != null) Pane.SetComputedElementIds(computedIds);
        if (!ReferenceEquals(run, Pane.CurrentRun)) Pane.SetRun(run);
        if (cancelled)
        {
            var retry = AvaX31ReviewCommand.X31ReviewExternalEventHandler.StaleRunAction;
            loadWarning = loadWarning == null ? retry : loadWarning + "\n" + retry;
        }
        if (loadWarning != null) Pane.ShowStatus(loadWarning);
    }

    // Schema/ListFields and Entity/GetEntity/Get report incompatible or inaccessible data
    // through Autodesk's exception hierarchy. CLR argument/state failures and Autodesk's
    // argument-null or transaction failures are not evidence of an unreadable store.
    private static bool IsStoreReadFailure(Exception error) => error is InvalidDataException or IOException
        or RevitExceptions.InvalidObjectException or RevitExceptions.SchemaException
        || error.GetType() == typeof(RevitExceptions.ArgumentException)
        || error.GetType() == typeof(RevitExceptions.InvalidOperationException);

    private static void AddWarning(ref string? warning, string detail)
        => warning = warning == null ? detail : warning + "\n" + detail;

    private static IReadOnlySet<long>? LoadComputedIds(Document document, ref string? warning)
    {
        try { return AvaComputedElementStorage.Load(document); }
        catch (Exception ex) when (IsStoreReadFailure(ex))
        {
            AddWarning(ref warning, "Prüfmarkierungen sind nicht verfügbar. Prüfen Sie den Projektspeicher und öffnen Sie LV/AVA erneut: " + ex.Message);
            return null;
        }
    }

    private void PostMarkerAction(Action<AvaX31ReviewCommand.X31ReviewExternalEventHandler> queue)
    {
        if (markersAvailable) Post(queue);
        else Pane.ShowStatus("Prüfmarkierungen sind nicht verfügbar. Öffnen Sie LV/AVA nach der Prüfung des Projektspeichers erneut.");
    }

    private void QueueSettings(AvaQuantityViewSettings state)
    {
        if (owner?.IsStopping != false) return;
        try { settingsSession!.Queue(state); }
        catch (Exception ex) { Pane.ShowStatus("Ansichtseinstellungen konnten nicht vorgemerkt werden: " + ex.Message); }
    }

    private void Post(Action<AvaX31ReviewCommand.X31ReviewExternalEventHandler> queue, bool? recalculation = null)
    {
        if (owner is not { IsVisible: true, IsStopping: false } || handler == null || externalEvent == null) return;
        void Rejected(string message)
        {
            if (recalculation is { } visibleOnly)
            {
                var report = AvaQuantityAttemptReport.NotStarted(Pane.CurrentRun, visibleOnly, message);
                Pane.SetAttemptReport(report.Summary, report.Text, report.Save);
            }
            else Pane.ShowStatus(message);
        }
        bool queued = false;
        try
        {
            if (handler.IsExecuting)
            {
                Rejected("Revit verarbeitet noch die vorherige Anforderung. Bitte erneut versuchen.");
                return;
            }
            queue(handler);
            queued = true;
            if (externalEvent.Raise() is ExternalEventRequest.Accepted or ExternalEventRequest.Pending) return;
            handler.CancelRequest();
            Rejected("Revit hat die Anforderung nicht angenommen. Bitte erneut versuchen.");
        }
        catch (Exception ex)
        {
            if (queued) handler.CancelRequest();
            Rejected("Die Anforderung konnte nicht gesendet werden: " + ex.Message);
        }
    }

    public void Dispose()
    {
        if (owner is not { } editor) return;
        // Detach the pane before freeing the event. An unfinished transaction remains
        // owned by its existing Idling recovery, with no route back to the closed UI.
        if (handler != null)
        {
            handler.RunWindow = null;
            handler.CaptureEditorExportSource = null;
            handler.CancelRequest();
        }
        try { Pane.ClosePresentation(); }
        finally
        {
            owner = null;
            try { fileViewers.Dispose(); }
            finally
            {
                try { settingsSession?.Close(); }
                finally
                {
                    void FreeEvent()
                    {
                        try { externalEvent?.Dispose(); }
                        catch (Exception ex) { Trace.TraceError("Closing LV/AVA quantity event: {0}", ex); }
                    }
                    if (handler?.IsExecuting == true)
                        handler.AfterExecute = () => editor.Dispatcher.BeginInvoke(new Action(FreeEvent));
                    else FreeEvent();
                }
            }
        }
    }
}
