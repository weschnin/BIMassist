using System;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using BIMassist.Ava.Revit;

namespace BIMassist.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class InvertTemporaryViewCommand : IExternalCommand
{
    private const string Caption = "BIMassist – Temporäreansicht invertieren";
    private const TemporaryViewMode Mode = TemporaryViewMode.TemporaryHideIsolate;
    private static PendingOperation? pending;

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        if (pending != null)
        {
            message = "Die vorherige Ansichtsaktion ist noch nicht abgeschlossen. Bitte Revit-Meldungen prüfen.";
            return Result.Failed;
        }
        try
        {
            var app = commandData.Application;
            var (document, view) = ActiveModelView(app);
            // Revit checks for open transactions when a manual ribbon command returns.
            // Run from Idling instead so even a Pending commit has a safe owner.
            var operation = new PendingOperation(app, document, view.Id);
            operation.Subscribe();
            pending = operation;
            return Result.Succeeded; // The action was queued, not yet committed.
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return Result.Failed;
        }
    }

    private static (Document Document, View View) ActiveModelView(UIApplication app)
    {
        var uiDocument = app.ActiveUIDocument;
        var document = uiDocument?.Document;
        if (document == null || !document.IsValidObject || document.IsFamilyDocument)
            throw new InvalidOperationException("Bitte ein gültiges Revit-Projekt öffnen.");
        if (document.IsReadOnly || document.IsModifiable)
            throw new InvalidOperationException("Das Projekt ist schreibgeschützt oder Revit ist beschäftigt.");
        var view = uiDocument!.ActiveView;
        if (view == null || view.IsTemplate || !view.CanUseTemporaryVisibilityModes()
            || !FilteredElementCollector.IsViewValidForElementIteration(document, view.Id))
            throw new InvalidOperationException("Bitte eine grafische Modellansicht mit temporärer Sichtbarkeit aktivieren.");
        return (document, view);
    }

    // The host-view collector reports potential graphics, not pixels: it can include
    // cropped or occluded elements. Leave model/detail and annotation crops to Revit;
    // a common bounding-box test would not respect their different clipping rules.
    private static ElementId[] CollectPotentiallyVisibleHostIds(Document document, View view)
    {
        var temporary = view.IsInTemporaryViewMode(Mode);
        using var collector = new FilteredElementCollector(document, view.Id);
        return collector.WhereElementIsNotElementType()
            .Where(element => element.Id.Value > 0 && element.Id.Value != view.Id.Value
                && !element.IsHidden(view)
                && (element.Category is not { } category || !view.GetCategoryHidden(category.Id))
                && (!temporary || view.IsElementVisibleInTemporaryViewMode(Mode, element.Id)))
            .Select(element => element.Id).DistinctBy(id => id.Value).ToArray();
    }

    private sealed class PendingOperation(UIApplication app, Document source, ElementId viewId)
    {
        private Transaction? transaction;
        private bool started, executing, announced;
        private int count;
        private string? failure;

        internal void Subscribe() => app.Idling += OnIdling;

        private void OnIdling(object? sender, IdlingEventArgs args)
        {
            if (executing) return;
            executing = true;
            try
            {
                if (!started)
                {
                    started = true;
                    try { Invert(); }
                    catch (Exception ex) { failure = ex.Message; }
                }
                var status = TransactionStatus.Uninitialized;
                if (transaction is { } current)
                {
                    var recovery = X31ReviewTransactionRecovery.Resolve(current.GetStatus, current.RollBack,
                        TransactionStatus.Started, TransactionStatus.Pending,
                        s => s is TransactionStatus.Uninitialized or TransactionStatus.Committed or TransactionStatus.RolledBack);
                    if (!recovery.CanDispose) return;
                    status = recovery.Status;
                    current.Dispose();
                    transaction = null;
                }
                var text = status == TransactionStatus.Committed && count > 0
                    ? $"{count} Elemente temporär isoliert. Die dauerhafte Sichtbarkeit bleibt unverändert.\n"
                        + "Der Zuschnitt und Verdeckungen werden bei der Elementermittlung nicht exakt geprüft."
                    : "Temporäre Ansicht nicht invertiert: " + (failure ?? "Revit hat die Transaktion zurückgenommen.");
                try
                {
                    app.Idling -= OnIdling;
                    pending = null;
                }
                finally
                {
                    if (!announced)
                    {
                        announced = true;
                        TaskDialog.Show(Caption, text);
                    }
                }
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(Caption + ": " + ex.Message); }
            finally { executing = false; }
        }

        private void Invert()
        {
            var (document, view) = ActiveModelView(app);
            if (!source.IsValidObject || !source.Equals(document) || view.Id.Value != viewId.Value)
                throw new InvalidOperationException("Das aktive Projekt oder die Ansicht wurde gewechselt.");
            if (!view.IsInTemporaryViewMode(Mode))
                throw new InvalidOperationException("Temporäres Ausblenden/Isolieren ist in dieser Ansicht nicht aktiv.");

            var visible = CollectPotentiallyVisibleHostIds(document, view).Select(id => id.Value).ToHashSet();

            transaction = new Transaction(document, Caption);
            if (transaction.Start() != TransactionStatus.Started)
                throw new InvalidOperationException("Die Revit-Transaktion konnte nicht gestartet werden.");
            transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions().SetForcedModalHandling(true));
            view.DisableTemporaryViewMode(Mode);
            document.Regenerate();
            var inverse = CollectPotentiallyVisibleHostIds(document, view).Where(id => !visible.Contains(id.Value)).ToArray();
            if (inverse.Length == 0)
                throw new InvalidOperationException("Keine invertierbaren Elemente. Die ursprüngliche temporäre Ansicht bleibt erhalten.");
            view.IsolateElementsTemporary(inverse);
            count = inverse.Length;
            transaction.Commit(); // Announce only a terminal outcome, now or on a later Idling callback.
        }
    }
}
