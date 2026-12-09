using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.UI;
using BIMassist.Views;

namespace BIMassist.Services;

/// <summary>Ribbon/shutdown integration seam. Construct and shut down only in a Revit API callback.</summary>
public static class TemporaryViewHost
{
    private static readonly List<TemporaryViewSession> sessions = new();
    private static TemporaryViewManagerWindow? window;
    private static TemporaryViewSession? activeSession;
    public static bool IsShuttingDown { get; private set; }

    public static Result Open(UIApplication application, bool saving, ref string message)
    {
        if (IsShuttingDown) return Result.Cancelled;
        TemporaryViewSession? session = null;
        TemporaryViewManagerWindow? next = null;
        try
        {
            var document = application.ActiveUIDocument?.Document;
            if (document == null || !document.IsValidObject || document.IsFamilyDocument)
                throw new InvalidOperationException("Bitte ein Revit-Projekt öffnen.");
            // No second live manager or undelivered action from the previous project/window.
            activeSession?.CloseInApiContext();
            window?.Close();
            next = new TemporaryViewManagerWindow(saving,
                request => session?.Queue(request),
                () =>
                {
                    session?.Close();
                    if (ReferenceEquals(window, next)) { window = null; activeSession = null; }
                });
            session = new TemporaryViewSession(application, document, next.Update, next.Close,
                () => { if (session != null) sessions.Remove(session); });
            sessions.Add(session);
            window = next; activeSession = session;
            WpfOwner.ShowModeless(next, application);
            session.Queue(new(TemporaryViewAction.Refresh));
            return Result.Succeeded; // The window opened; this does NOT claim a model operation succeeded.
        }
        catch (Exception ex)
        {
            message = ex.Message;
            try { session?.CloseInApiContext(); } catch (Exception cleanup) { Trace.TraceError(cleanup.ToString()); }
            try { next?.Close(); } catch (Exception cleanup) { Trace.TraceError(cleanup.ToString()); }
            return Result.Failed;
        }
    }

    /// <summary>Register in App.OnShutdown BEFORE the generic WPF window sweep.</summary>
    public static void Shutdown()
    {
        IsShuttingDown = true; // Guard before any Close callback can reenter a ribbon command.
        foreach (var session in sessions.ToArray())
        {
            try { session.CloseInApiContext(); } catch (Exception ex) { Trace.TraceError(ex.ToString()); }
        }
        var closing = window; window = null; activeSession = null;
        try { closing?.Close(); } catch (Exception ex) { Trace.TraceError(ex.ToString()); }
    }
}
