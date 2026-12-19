using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Views;
using BIMassist.Commands;
using BIMassist.Views;

namespace BIMassist.Ava.Revit;

/// <summary>Hosts one file editor; Revit actions run only in its ExternalEvent.</summary>
internal static class AvaTemplateWindowHost
{
    private static Session? current;
    private static bool shuttingDown;
    private static bool IsStopping => shuttingDown || AvaQuantityRunWindowHost.IsShuttingDown;

    internal static Result Show(UIApplication application, AvaQuantityRunWindow? owner)
    {
        if (IsStopping || owner?.IsVisible == false) return Result.Cancelled;
        var hostHandle = application.MainWindowHandle;
        if (hostHandle == IntPtr.Zero) return Result.Cancelled;

        var document = application.ActiveUIDocument?.Document;
        var localPath = document is { IsValidObject: true } ? document.PathName : null;
        var origin = new Origin(IsProject(document) ? document : null,
            owner is null ? null : new WeakReference<AvaQuantityRunWindow>(owner), hostHandle,
            !string.IsNullOrEmpty(localPath) && Path.IsPathFullyQualified(localPath) ? localPath : null);
        if (current is { } existing)
        {
            if (!existing.TryReopen(origin)) return Result.Cancelled;
            existing.CaptureBgkTarget(document);
            return Result.Succeeded;
        }

        var window = new AvaTemplateWindow(RevitUnitCatalog.GetManualUnitChoices());
        Session? session = null;
        try
        {
            session = new Session(window, origin);
            current = session;
            session.CaptureBgkTarget(document);
            // Independently owned by Revit even when opened from Mengenermittlung. Closing
            // the quantity window must not implicitly close a dirty editor without its guard.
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

    private sealed record Origin(Document? Document, WeakReference<AvaQuantityRunWindow>? QuantityOwner, IntPtr RevitOwner, string? ProjectPath)
    {
        internal bool HasLiveQuantityOwner => QuantityOwner is null ||
            (QuantityOwner.TryGetTarget(out var owner) && owner.IsVisible);
    }

    private sealed record Request(Origin Target, BgkRevitRequest? Bgk, Document? ActiveBgkTarget);

    private sealed class Session : IExternalEventHandler
    {
        private const string DialogTitle = "AVA – Mengenermittlung";
        private const string InactiveProject = "Das ursprüngliche Revit-Projekt ist nicht aktiv. Öffnen Sie den Vorlageneditor im gewünschten Projekt erneut.";
        private const string MissingOwner = "Das ursprüngliche Mengenfenster wurde geschlossen. Klicken Sie erneut auf „Zur Mengenermittlung“.";
        private AvaTemplateWindow? window;
        private Origin? origin;
        private Document? activeBgkTarget;
        private Request? pending;
        private ExternalEvent? externalEvent;
        private AvaBgkRevitActions? bgkActions;
        private bool executing;

        internal Session(AvaTemplateWindow window, Origin origin)
        {
            this.window = window;
            this.origin = origin;
            window.TakeoffNavigationEnabled = origin.Document != null;
            window.BgkRevitActionsEnabled = origin.Document != null;
            window.LvExportProjectPath = origin.ProjectPath;
            externalEvent = ExternalEvent.Create(this);
            window.PostTakeoffNavigation = () => Post(null);
            window.PostBgkRevitAction = request => Post(request);
            window.Closed += OnClosed;
        }

        internal bool TryReopen(Origin newOrigin)
        {
            if (window is not { IsStopping: false } editor || origin?.RevitOwner != newOrigin.RevitOwner) return false;
            // An explicit new opening may point to a different project/quantity window.
            // A queued click must never be repurposed for this new navigation context.
            if (!executing)
            {
                pending = null;
                CloseBgkActions(inApiContext: true);
                origin = newOrigin;
                editor.TakeoffNavigationEnabled = newOrigin.Document != null;
                editor.BgkRevitActionsEnabled = newOrigin.Document != null;
                editor.LvExportProjectPath = newOrigin.ProjectPath;
            }
            if (editor.WindowState == WindowState.Minimized) editor.WindowState = WindowState.Normal;
            editor.Activate();
            return true;
        }

        internal void CaptureBgkTarget(Document? document)
        {
            activeBgkTarget = IsLocalDocument(document) ? document : null;
            if (window is { } editor) editor.BgkAssignmentActionsEnabled = activeBgkTarget != null;
        }

        private void Post(BgkRevitRequest? bgk)
        {
            // WPF only copies the opaque document captured in an API callback.
            if (IsStopping || executing || pending != null || window is not { IsVisible: true, IsStopping: false } editor
                || externalEvent is not { } signal || origin is not { } target) return;
            bool followsActive = bgk is BgkRevitRequest.Assign or BgkRevitRequest.Clear;
            if (followsActive ? activeBgkTarget == null : target.Document == null) return;
            // A new click after the old quantity window closed may reopen it in the same project.
            // Do not change the editor binding or transfer a request queued while that window was live.
            if (bgk == null && !target.HasLiveQuantityOwner)
                target = target with { QuantityOwner = null };

            pending = new Request(target, bgk, followsActive ? activeBgkTarget : null);
            void Status(string message)
            {
                if (bgk == null) editor.ShowStatus(message);
                else editor.ShowBgkStatus(message);
            }
            try
            {
                if (signal.Raise() is ExternalEventRequest.Accepted or ExternalEventRequest.Pending) return;
                pending = null;
                Status("Revit hat die Anforderung nicht angenommen. Bitte erneut versuchen.");
            }
            catch (Exception ex)
            {
                pending = null;
                Status("Die Anforderung konnte nicht gesendet werden: " + ex.Message);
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
                if (request.Bgk is { } bgk)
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
                    bgkActions.Execute(application, bgk, IsCurrent, next => { if (IsBound()) Post(next); });
                    return;
                }
                if (!target.HasLiveQuantityOwner) { editor.ShowStatus(MissingOwner); return; }
                if (!IsActiveOrigin(application, target)) { editor.ShowStatus(InactiveProject); return; }
                if (!editor.TryCloseForTakeoff()) return;

                // Dirty/save dialogs can pump messages. Revalidate after the actual close.
                if (IsStopping || editor.IsStopping || !target.HasLiveQuantityOwner) return;
                if (!IsActiveOrigin(application, target)) { TaskDialog.Show(DialogTitle, InactiveProject); return; }
                AvaQuantityTakeoffCommand.Open(application);
            }
            catch (Exception ex)
            {
                if (IsStopping || editor.IsStopping) return;
                if (request.Bgk != null)
                {
                    if (editor.IsVisible) editor.ShowBgkStatus("BGK-Modellaktion fehlgeschlagen: " + ex.Message);
                    return;
                }
                var message = "Die Mengenermittlung konnte nicht geöffnet werden.\n\n" + ex.Message;
                if (editor.IsVisible) editor.ShowStatus(message);
                else TaskDialog.Show(DialogTitle, message);
            }
            finally
            {
                executing = false;
                // Closed has already cleared the target. Free the native event only after
                // Execute (including any nested takeoff dialogs) has returned to Revit.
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
                editor.PostTakeoffNavigation = null;
                editor.PostBgkRevitAction = null;
            }
            window = null;
            origin = null;
            activeBgkTarget = null;
            pending = null;
            if (ReferenceEquals(current, this)) current = null;
            CloseBgkActions(inApiContext: IsStopping);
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

        public string GetName() => "AVA-Vorlageneditor – Mengenermittlung / BGK-Katalog";
    }
}
