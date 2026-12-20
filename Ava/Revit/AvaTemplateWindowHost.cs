using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Core;
using BIMassist.Ava.Views;
using BIMassist.Views;

namespace BIMassist.Ava.Revit;

/// <summary>Owns the single modeless LV/AVA workspace and its project-bound actions.</summary>
internal static class AvaTemplateWindowHost
{
    private static Session? current;
    private static bool shuttingDown;
    internal static bool IsShuttingDown => shuttingDown;
    private static bool IsStopping => shuttingDown;

    internal static Result Show(UIApplication application, bool showQuantities = false, AvaQuantityRun? run = null)
    {
        if (IsStopping) return Result.Cancelled;
        var hostHandle = application.MainWindowHandle;
        if (hostHandle == IntPtr.Zero) return Result.Cancelled;

        var document = application.ActiveUIDocument?.Document;
        var localPath = document is { IsValidObject: true } ? document.PathName : null;
        var origin = new Origin(IsProject(document) ? document : null,
            hostHandle,
            !string.IsNullOrEmpty(localPath) && Path.IsPathFullyQualified(localPath) ? localPath : null);
        if (current is { } existing)
        {
            if (!existing.TryReopen(origin, run, showQuantities)) return Result.Cancelled;
            existing.CaptureBgkTarget(document);
            return Result.Succeeded;
        }

        var window = new AvaTemplateWindow(RevitUnitCatalog.GetManualUnitChoices());
        Session? session = null;
        try
        {
            session = new Session(window, origin);
            current = session;
            session.BindQuantity(origin.Document, run);
            session.CaptureBgkTarget(document);
            if (showQuantities) window.ShowQuantityTab();
            WpfOwner.ShowModeless(window, application);
            return Result.Succeeded;
        }
        catch
        {
            try { window.CloseForShutdown(); }
            catch (Exception ex) { Trace.TraceError("Closing failed AVA template editor: {0}", ex); }
            finally { session?.Detach(); }
            throw;
        }
    }

    internal static void CloseForShutdown()
    {
        shuttingDown = true;
        AvaIdlingSubscription.ShutdownAll();
        AvaQuantityViewSettingsSession.ShutdownAll();
        if (current is not { } session) return;
        try { session.CloseForShutdown(); }
        finally { session.Detach(); }
    }

    // ViewActivated can report a failed activation. Read the actual active document.
    internal static void CaptureActiveDocument(UIApplication application)
    {
        if (!IsStopping && current is { } session)
            session.CaptureBgkTarget(application.ActiveUIDocument?.Document);
    }

    private static bool IsLocalDocument(Document? document)
        => document is { IsValidObject: true, IsLinked: false };

    private static bool IsProject(Document? document)
        => document is { IsValidObject: true, IsFamilyDocument: false, IsLinked: false };

    private sealed record Origin(Document? Document, IntPtr RevitOwner, string? ProjectPath);

    private sealed record Request(Origin Target, BgkRevitRequest Bgk, Document? ActiveBgkTarget);

    private sealed class Session : IExternalEventHandler
    {
        private const string InactiveProject = "Das ursprüngliche Revit-Projekt ist nicht aktiv. Öffnen Sie den Vorlageneditor im gewünschten Projekt erneut.";
        private AvaTemplateWindow? window;
        private Origin? origin;
        private Document? activeBgkTarget;
        private Request? pending;
        private ExternalEvent? externalEvent;
        private AvaBgkRevitActions? bgkActions;
        private AvaQuantityRunWindowHost? quantity;
        private bool executing;

        internal Session(AvaTemplateWindow window, Origin origin)
        {
            this.window = window;
            this.origin = origin;

            window.BgkRevitActionsEnabled = origin.Document != null;
            window.LvExportProjectPath = origin.ProjectPath;
            externalEvent = ExternalEvent.Create(this);
            window.PostBgkRevitAction = request => Post(request);
            window.Closed += OnClosed;
        }

        internal bool TryReopen(Origin newOrigin, AvaQuantityRun? run, bool showQuantities)
        {
            if (window is not { IsStopping: false } editor || origin?.RevitOwner != newOrigin.RevitOwner) return false;
            // Never rebind while a callback may resume after a nested Revit dialog.
            if (!executing && quantity?.IsExecuting != true)
            {
                pending = null;
                CloseBgkActions(inApiContext: true);
                BindQuantity(newOrigin.Document, run);
                origin = newOrigin;
                editor.BgkRevitActionsEnabled = newOrigin.Document != null;
                editor.LvExportProjectPath = newOrigin.ProjectPath;
            }
            else return false;
            if (showQuantities) editor.ShowQuantityTab();
            if (editor.WindowState == WindowState.Minimized) editor.WindowState = WindowState.Normal;
            editor.Activate();
            return true;
        }

        internal void BindQuantity(Document? document, AvaQuantityRun? run)
        {
            if (window is not { } editor) return;
            string? loadWarning = null;
            if (document != null && run == null)
            {
                try { run = AvaQuantityRunStorage.Load(document); }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
                { loadWarning = "Der gespeicherte Mengenlauf konnte nicht geladen werden: " + ex.Message; }
            }
            if (quantity?.Matches(document) == true)
            {
                if (document != null) quantity.Reload(document, run, loadWarning);
            }
            else
            {
                var previous = quantity;
                var replacement = new AvaQuantityRunWindowHost(editor, document, run, loadWarning);
                // Let the old pane flush its settled settings while still attached
                // to its old project session; the replacement never receives that layout.
                CloseQuantity(previous);
                quantity = replacement;
                editor.SetQuantityContent(replacement.Pane);
            }
        }

        internal void CaptureBgkTarget(Document? document)
        {
            activeBgkTarget = IsLocalDocument(document) ? document : null;
            if (window is { } editor) editor.BgkAssignmentActionsEnabled = activeBgkTarget != null;
        }

        private void Post(BgkRevitRequest bgk)
        {
            // WPF only copies the opaque document captured in an API callback.
            if (IsStopping || executing || pending != null || window is not { IsVisible: true, IsStopping: false } editor
                || externalEvent is not { } signal || origin is not { } target) return;
            bool followsActive = bgk is BgkRevitRequest.Assign or BgkRevitRequest.Clear;
            if (followsActive ? activeBgkTarget == null : target.Document == null) return;
            pending = new Request(target, bgk, followsActive ? activeBgkTarget : null);
            try
            {
                if (signal.Raise() is ExternalEventRequest.Accepted or ExternalEventRequest.Pending) return;
                pending = null;
                editor.ShowBgkStatus("Revit hat die Anforderung nicht angenommen. Bitte erneut versuchen.");
            }
            catch (Exception ex)
            {
                pending = null;
                editor.ShowBgkStatus("Die Anforderung konnte nicht gesendet werden: " + ex.Message);
            }
        }

        public void Execute(UIApplication application)
        {
            var request = pending;
            pending = null;
            if (request == null || IsStopping || executing || window is not { IsVisible: true, IsStopping: false } editor) return;
            var target = request.Target;

            executing = true;
            try
            {
                // A modeless option result may enqueue only for the exact editor binding
                // which showed it. This identity check intentionally uses no Revit API.
                bool IsBound() => !IsStopping && ReferenceEquals(origin, target)
                    && ReferenceEquals(window, editor) && editor.IsVisible && !editor.IsStopping;
                bool IsCurrent() => IsBound() && (request.ActiveBgkTarget is { } clickedDocument
                    ? IsActiveBgkTarget(application, target.RevitOwner, clickedDocument)
                    : IsActiveOrigin(application, target));
                if (!IsCurrent())
                {
                    editor.ShowBgkStatus(request.ActiveBgkTarget == null ? InactiveProject
                        : "Das beim Klick aktive Revit-Dokument ist nicht aktiv. Bitte die BGK-Aktion erneut auslösen.");
                    return;
                }
                bgkActions ??= new AvaBgkRevitActions(editor);
                bgkActions.Execute(application, request.Bgk, IsCurrent, next => { if (IsBound()) Post(next); });
            }
            catch (Exception ex)
            {
                if (!IsStopping && !editor.IsStopping && editor.IsVisible)
                    editor.ShowBgkStatus("BGK-Modellaktion fehlgeschlagen: " + ex.Message);
            }
            finally
            {
                executing = false;
                // Closed has already cleared the target. Free the native event only after
                // Execute (including any nested BGK dialogs) has returned to Revit.
                if (window == null) editor.Dispatcher.BeginInvoke(new Action(DisposeEvent));
            }
        }

        private static bool IsActiveOrigin(UIApplication application, Origin target)
        {
            if (application.MainWindowHandle != target.RevitOwner || !IsProject(target.Document)) return false;
            var activeDocument = application.ActiveUIDocument?.Document;
            return IsProject(activeDocument) && target.Document!.Equals(activeDocument);
        }

        private static bool IsActiveBgkTarget(UIApplication application, IntPtr host, Document target)
        {
            if (application.MainWindowHandle != host || !IsLocalDocument(target)) return false;
            var active = application.ActiveUIDocument?.Document;
            return IsLocalDocument(active) && target.Equals(active);
        }

        internal void CloseForShutdown() => window?.CloseForShutdown();
        private void OnClosed(object? sender, EventArgs e) => Detach();

        internal void Detach()
        {
            if (window is { } editor)
            {
                editor.Closed -= OnClosed;
                editor.PostBgkRevitAction = null;
            }
            window = null;
            origin = null;
            activeBgkTarget = null;
            pending = null;
            if (ReferenceEquals(current, this)) current = null;
            var oldQuantity = quantity;
            quantity = null;
            CloseQuantity(oldQuantity);
            // Normal WPF close leaves unfinished BGK transactions to Idling.
            // On application shutdown the registry has already disabled and detached
            // recovery, including subscriptions belonging to retired BGK actions.
            CloseBgkActions(inApiContext: false);
            if (!executing) DisposeEvent();
        }

        private void CloseBgkActions(bool inApiContext)
        {
            var actions = bgkActions;
            bgkActions = null;
            try { actions?.Close(inApiContext); }
            catch (Exception ex) { Trace.TraceError("Closing AVA BGK actions: {0}", ex); }
        }

        private void DisposeEvent()
        {
            var signal = externalEvent;
            externalEvent = null;
            try { signal?.Dispose(); }
            catch (Exception ex) { Trace.TraceError("Disposing AVA template event: {0}", ex); }
        }

        private static void CloseQuantity(AvaQuantityRunWindowHost? old)
        {
            try { old?.Dispose(); }
            catch (Exception ex) { Trace.TraceError("Closing LV/AVA quantity pane: {0}", ex); }
        }

        public string GetName() => "LV/AVA – BGK-Katalog";
    }
}
