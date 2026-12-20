using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace BIMassist.Ava.Revit;

/// <summary>Owns AVA transaction-recovery callbacks on Revit's API thread, including retired sessions.</summary>
internal sealed class AvaIdlingSubscription
{
    private static readonly HashSet<AvaIdlingSubscription> subscriptions = [];
    internal static bool IsStopping { get; private set; }
    private readonly EventHandler<IdlingEventArgs> callback;
    private bool attached;
    internal UIApplication Application { get; }

    internal AvaIdlingSubscription(UIApplication application, EventHandler<IdlingEventArgs> callback)
    {
        if (IsStopping) throw new InvalidOperationException("Revit wird beendet.");
        Application = application;
        this.callback = callback;
        application.Idling += OnIdling;
        attached = true;
        subscriptions.Add(this);
    }

    private void OnIdling(object? sender, IdlingEventArgs args)
    {
        if (attached && !IsStopping) callback(sender, args);
    }

    internal bool TryDetach()
    {
        if (attached)
        {
            try { Application.Idling -= OnIdling; }
            catch (Exception ex) { Trace.TraceError("AVA Idling cleanup: {0}", ex); return false; }
            attached = false;
        }
        // During shutdown retain the callback target (and any unfinished transaction)
        // until Revit exits. Detaching an event does not complete a transaction.
        if (!IsStopping) subscriptions.Remove(this);
        return true;
    }

    internal static void ShutdownAll()
    {
        IsStopping = true;
        foreach (var subscription in subscriptions.ToArray()) subscription.TryDetach();
    }
}
