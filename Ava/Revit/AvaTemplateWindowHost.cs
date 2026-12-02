using System;
using System.Diagnostics;
using System.Windows;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Views;
using BIMassist.Commands;
using BIMassist.Views;

namespace BIMassist.Ava.Revit;

/// <summary>Hosts one file editor; only its ExternalEvent can return to the Revit project.</summary>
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
        var origin = new Origin(IsProject(document) ? document : null,
            owner is null ? null : new WeakReference<AvaQuantityRunWindow>(owner), hostHandle);
        if (current is { } existing)
            return existing.TryReopen(origin) ? Result.Succeeded : Result.Cancelled;

        var window = new AvaTemplateWindow(RevitUnitCatalog.GetManualUnitChoices())
        {
            BgkManagerCatalogPathProvider = () => BIMassist.Properties.Settings.Default.PfadBGKDatei
        };
        Session? session = null;
        try
        {
            session = new Session(window, origin);
            current = session;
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

    private static bool IsProject(Document? document)
        => document is { IsValidObject: true, IsFamilyDocument: false, IsLinked: false };

    private sealed record Origin(Document? Document, WeakReference<AvaQuantityRunWindow>? QuantityOwner, IntPtr RevitOwner)
    {
        internal bool HasLiveQuantityOwner => QuantityOwner is null ||
            (QuantityOwner.TryGetTarget(out var owner) && owner.IsVisible);
    }

    private sealed class Session : IExternalEventHandler
    {
        private const string DialogTitle = "AVA – Mengenermittlung";
        private const string InactiveProject = "Das ursprüngliche Revit-Projekt ist nicht aktiv. Öffnen Sie den Vorlageneditor im gewünschten Projekt erneut.";
        private const string MissingOwner = "Das ursprüngliche Mengenfenster ist geschlossen. Öffnen Sie den Vorlageneditor über das Ribbon erneut.";
        private AvaTemplateWindow? window;
        private Origin? origin;
        private Origin? pending;
        private ExternalEvent? externalEvent;
        private bool executing;

        internal Session(AvaTemplateWindow window, Origin origin)
        {
            this.window = window;
            this.origin = origin;
            window.TakeoffNavigationEnabled = origin.Document != null;
            externalEvent = ExternalEvent.Create(this);
            window.PostTakeoffNavigation = Post;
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
                origin = newOrigin;
                editor.TakeoffNavigationEnabled = newOrigin.Document != null;
            }
            if (editor.WindowState == WindowState.Minimized) editor.WindowState = WindowState.Normal;
            editor.Activate();
            return true;
        }

        private void Post()
        {
            // WPF can only queue and Raise; all document/host API access is in Execute.
            if (IsStopping || executing || pending != null || window is not { IsVisible: true, IsStopping: false } editor
                || externalEvent is not { } signal || origin is not { Document: not null } target) return;
            if (!target.HasLiveQuantityOwner)
            {
                editor.ShowStatus(MissingOwner);
                return;
            }

            pending = target;
            try
            {
                if (signal.Raise() is ExternalEventRequest.Accepted or ExternalEventRequest.Pending) return;
                pending = null;
                editor.ShowStatus("Revit hat die Anforderung nicht angenommen. Bitte erneut versuchen.");
            }
            catch (Exception ex)
            {
                pending = null;
                editor.ShowStatus("Die Anforderung konnte nicht gesendet werden: " + ex.Message);
            }
        }

        public void Execute(UIApplication application)
        {
            var target = pending;
            pending = null;
            if (target == null || IsStopping || executing || window is not { IsVisible: true, IsStopping: false } editor) return;

            executing = true;
            try
            {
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

        internal void CloseForShutdown() => window?.CloseForShutdown();
        private void OnClosed(object? sender, EventArgs e) => Detach();

        internal void Detach()
        {
            if (window is { } editor)
            {
                editor.Closed -= OnClosed;
                editor.PostTakeoffNavigation = null;
            }
            window = null;
            origin = null;
            pending = null;
            if (ReferenceEquals(current, this)) current = null;
            if (!executing) DisposeEvent();
        }

        private void DisposeEvent()
        {
            var signal = externalEvent;
            externalEvent = null;
            try { signal?.Dispose(); }
            catch (Exception ex) { Trace.TraceError("Disposing AVA template navigation event: {0}", ex); }
        }

        public string GetName() => "AVA-Vorlageneditor – Mengenermittlung öffnen";
    }
}
