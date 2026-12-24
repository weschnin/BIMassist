using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using BIMassist.Ava.Core;
using BIMassist.Ava.Revit;
using BIMassist.Ava.Views;
using BIMassist.Views;

namespace BIMassist.Commands;

[Transaction(TransactionMode.ReadOnly)]
public sealed class AvaX31ReviewCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        try
        {
            var uiapp = commandData.Application;
            var uiDocument = uiapp.ActiveUIDocument;
            if (uiDocument == null) throw new InvalidOperationException("Zuerst ein Revit-Projekt öffnen.");
            if (uiDocument.Document.IsFamilyDocument) throw new InvalidOperationException("Die X31-Prüfung steht nur in einem Revit-Projekt zur Verfügung.");

            var dialog = AvaFileDialogs.OpenX31();
            if (dialog.ShowDialog() != true) return Result.Cancelled;
            var workspace = new AvaWorkspace();
            IReadOnlyDictionary<string, X31ReviewPosition>? positions = null;
            string? templateWarning = null;
            try
            {
                var template = workspace.LoadLast();
                positions = template.EffectiveLvEntries.ToDictionary(item => item.Id,
                    item => new X31ReviewPosition(item.Ordinal, item.Text, item.Unit, item.BoqId), StringComparer.Ordinal);
            }
            catch (System.IO.InvalidDataException ex)
            {
                templateWarning = "AVA-Vorlage nicht verfügbar; Kurztext und Einheit können nicht ergänzt werden. " + ex.Message;
            }
            var review = X31ReviewReader.ReadFile(dialog.FileName, positions, X31Writer.EvaluateReb91);
            if (templateWarning != null)
                review = review with { Warnings = review.Warnings.Concat([templateWarning]).ToArray() };
            else review = review with { TemplateSource = workspace.LastTemplatePath ?? "" };
            var missingIds = X31ReviewReader.FindMissingElementIds(review, text =>
                long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
                && uiDocument.Document.GetElement(new ElementId(value)) != null);
            if (missingIds.Count > 0)
            {
                var shown = string.Join(", ", missingIds.Take(100));
                if (missingIds.Count > 100) shown += $", … und {missingIds.Count - 100} weitere";
                TaskDialog.Show("AVA – X31 prüfen", $"Die X31-Mengenermittlung enthält ElementIDs, die im aktiven Revit-Modell nicht vorhanden sind. Die Prüfansicht wird nicht geladen.\n\nFehlende ElementIDs ({missingIds.Count}):\n{shown}");
                return Result.Cancelled;
            }
            var includedIds = review.Rows.SelectMany(row => row.ElementIdsForSelection)
                .Select(id => long.Parse(id, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture))
                .ToHashSet();
            var handler = new X31ReviewExternalEventHandler(uiDocument.Document, includedIds);
            var externalEvent = ExternalEvent.Create(handler);
            void Post(Action setRequest)
            {
                try
                {
                    setRequest();
                    if (externalEvent.Raise() != ExternalEventRequest.Accepted)
                    {
                        handler.CancelRequest();
                        handler.Window?.ShowStatus("Revit hat die Anforderung nicht angenommen. Bitte erneut versuchen.");
                    }
                }
                catch (Exception ex) { handler.Window?.ShowStatus("Die Anforderung konnte nicht gesendet werden: " + ex.Message); }
            }
            var window = new X31ReviewWindow(review,
                (plan, isolate) => Post(() => handler.SetRequest(plan, isolate)),
                isolate => Post(() => handler.SetMissingRequest(isolate)));
            handler.Window = window;
            window.Closed += (_, _) =>
            {
                handler.Window = null;
                externalEvent.Dispose();
            };
            WpfOwner.ShowModeless(window, uiapp);
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            message = "Die X31-Prüfung konnte nicht geöffnet werden.\n\n" + ex.Message;
            TaskDialog.Show("AVA – X31 prüfen", message);
            return Result.Failed;
        }
    }

    internal sealed class X31ReviewExternalEventHandler(Document sourceDocument, IReadOnlySet<long> includedIds) : IExternalEventHandler
    {
        private AvaQuantityRun? quantityRun;
        private X31SelectionPlan? request;
        private bool isolate;
        private bool missingRequest;
        private bool readSelectionRequest;
        private ComputedStatusRequest? computedRequest;
        private bool uncomputedRequest;
        private bool resetIsolationRequest;
        private bool x31ExportRequest;

        private bool x82ExportRequest;
        private bool recalculateRequest;
        private bool incrementalRequest;
        private bool excludedRequest;
        private bool recalculateVisibleOnly;
        private AvaTakeoffTemplateSnapshot? recalculateTemplate;
        private AvaQuantityTable? excelRequest;
        internal bool IsExecuting { get; private set; }
        internal Action? AfterExecute { get; set; }
        private Transaction? pendingIsolationTransaction;
        private UIApplication? pendingIsolationApplication;
        private AvaIdlingSubscription? isolationIdling;
        private string? pendingIsolationFailure;
        private int pendingIsolationCount;
        private bool pendingIsolationStatusErrorReported;
        private TransactionStatus? pendingIsolationFinalStatus;
        private bool pendingReset;
        private bool pendingStandaloneReset;
        private IReadOnlySet<long>? pendingComputedIds;
        private bool pendingComputedOperation;
        private ViewIsolationSelection? pendingViewSelection;

        private sealed record ViewIsolationSelection(ElementId ViewId, ElementId[] Ids);
        private sealed record ComputedStatusRequest(IReadOnlySet<long> Ids, bool IsComputed, IReadOnlySet<long>? DisplayedComputedIds);

        public X31ReviewWindow? Window { get; set; }
        public AvaQuantityRunWindow? RunWindow { get; set; }
        internal Func<(SourceStamp Stamp, string? KnownPath, string? TemplatePath, string? ImportedTemplatePath)>? CaptureEditorExportSource { get; set; }

        // Called only by the command/host inside a valid Revit API context.
        internal bool IsForDocument(Document document) => sourceDocument.IsValidObject && sourceDocument.Equals(document);

        internal const string StaleRunAction = "Der gespeicherte Mengenlauf wurde geändert. Die vorgemerkte Aktion wurde nicht ausgeführt. Bitte erneut versuchen.";

        internal bool UpdateRun(AvaQuantityRun? run)
        {
            var ids = new HashSet<long>();
            foreach (var record in run?.Records ?? [])
            {
                if (!long.TryParse(record.RevitElementId, NumberStyles.AllowLeadingSign,
                        CultureInfo.InvariantCulture, out var id))
                    throw new InvalidDataException($"Ungültige Revit-ElementID im gespeicherten Lauf: {record.RevitElementId}");
                ids.Add(id);
            }
            // Validate every ID before replacing either export or missing-element state.
            var cancelled = InvalidateStagedRunAction(run);
            quantityRun = run;
            includedIds = ids;
            return cancelled;
        }

        private bool InvalidateStagedRunAction(AvaQuantityRun? run)
        {
            // These requests came from the displayed snapshot; the other actions ask for
            // fresh Revit state, a reset, or a separately captured recalculation draft.
            if (!HasRunBoundRequest || SameRunSnapshot(quantityRun, run)) return false;
            // The one-slot request queue cannot contain an independent action at the same time.
            CancelRequest();
            return true;
        }

        private bool HasRunBoundRequest => request != null || missingRequest || computedRequest != null
            || uncomputedRequest || x31ExportRequest || x82ExportRequest || excelRequest != null;

        private static bool SameRunSnapshot(AvaQuantityRun? left, AvaQuantityRun? right) => ReferenceEquals(left, right)
            || (left != null && right != null && left.RunId == right.RunId
                && System.Text.Json.JsonSerializer.Serialize(left) == System.Text.Json.JsonSerializer.Serialize(right));

        public string GetName() => "BIMassist X31 review selection and active-view difference";

        public void SetRequest(X31SelectionPlan plan, bool isolateRequest)
        {
            if (HasRequest) throw new InvalidOperationException("Eine Revit-Anforderung wartet bereits auf Ausführung.");
            request = plan ?? throw new ArgumentNullException(nameof(plan));
            isolate = isolateRequest;
        }

        public void SetMissingRequest(bool isolateRequest)
        {
            if (HasRequest) throw new InvalidOperationException("Eine Revit-Anforderung wartet bereits auf Ausführung.");
            missingRequest = true;
            isolate = isolateRequest;
        }

        public void SetComputedRequest(IEnumerable<string> elementIdTexts, bool isComputed, bool fromCheckbox)
        {
            ArgumentNullException.ThrowIfNull(elementIdTexts);
            if (HasRequest) throw new InvalidOperationException("Eine Revit-Anforderung wartet bereits auf Ausführung.");
            if (RunWindow is not { } pane || quantityRun == null)
                throw new InvalidOperationException("Die Mengenermittlungsansicht oder der gespeicherte Lauf ist nicht verfügbar.");
            var ids = new HashSet<long>();
            foreach (var text in elementIdTexts)
            {
                if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
                    throw new InvalidDataException("Ungültige Revit-ElementID im Mengenermittlungslauf: " + text);
                ids.Add(id);
            }
            if (ids.Count == 0) throw new InvalidOperationException("Der Mengenermittlungslauf enthält keine ElementIDs.");
            // Only a checkbox derives its intent from what is displayed. The explicit bulk
            // buttons set a fixed value even if another writer has changed the stored markers.
            computedRequest = new ComputedStatusRequest(ids, isComputed,
                fromCheckbox ? ids.Where(pane.IsComputedElementId).ToHashSet() : null);
        }

        public void SetUncomputedRequest(bool isolateRequest)
        {
            if (HasRequest) throw new InvalidOperationException("Eine Revit-Anforderung wartet bereits auf Ausführung.");
            uncomputedRequest = true;
            isolate = isolateRequest;
        }

        public void SetUncomputedIsolationRequest() => SetUncomputedRequest(true);

        public void SetResetIsolationRequest()
        {
            if (RunWindow == null) throw new InvalidOperationException("Die Mengenermittlungsansicht ist geschlossen.");
            if (HasRequest) throw new InvalidOperationException("Eine Revit-Anforderung wartet bereits auf Ausführung.");
            resetIsolationRequest = true;
        }

        public void SetReadSelectionRequest()
        {
            if (RunWindow == null) throw new InvalidOperationException("Die Mengenermittlungsansicht ist geschlossen.");
            if (HasRequest) throw new InvalidOperationException("Eine Revit-Anforderung wartet bereits auf Ausführung.");
            readSelectionRequest = true;
        }

        public void SetX31Request()
        {
            if (quantityRun == null) throw new InvalidOperationException("Für den X31-Export ist kein gespeicherter Lauf verfügbar.");
            if (HasRequest)
                throw new InvalidOperationException("Eine Revit-Anforderung wartet bereits auf Ausführung.");
            x31ExportRequest = true;
        }

        public void SetX82Request()
        {
            if (quantityRun == null) throw new InvalidOperationException("Für den X82-Export ist kein gespeicherter Lauf verfügbar.");
            if (HasRequest)
                throw new InvalidOperationException("Eine Revit-Anforderung wartet bereits auf Ausführung.");
            x82ExportRequest = true;
        }

        private bool HasRequest => request != null || missingRequest || readSelectionRequest || computedRequest != null || uncomputedRequest || x31ExportRequest || x82ExportRequest || recalculateRequest
            || excelRequest != null || resetIsolationRequest || excludedRequest;

        public void SetExcelRequest(AvaQuantityTable table)
        {
            ArgumentNullException.ThrowIfNull(table);
            if (HasRequest) throw new InvalidOperationException("Eine Revit-Anforderung wartet bereits auf Ausführung.");
            // Freeze the actual visible/sorted WPF table at the user's export click.
            excelRequest = new AvaQuantityTable(table.Columns.ToArray(),
                table.Rows.Select(row => (IReadOnlyList<object?>)row.ToArray()).ToArray());
        }

        public void SetRecalculateRequest(bool visibleOnly, AvaTakeoffTemplateSnapshot? template = null)
        {
            if (HasRequest) throw new InvalidOperationException("Eine Revit-Anforderung wartet bereits auf Ausführung.");
            recalculateRequest = true;
            recalculateVisibleOnly = visibleOnly;
            recalculateTemplate = template;
        }

        internal void SetUpdateRequest(AvaTakeoffTemplateSnapshot template, bool visibleOnly = false)
        {
            SetRecalculateRequest(visibleOnly, template);
            incrementalRequest = true;
        }

        internal void SetExcludedRequest(bool isolateRequest)
        {
            if (HasRequest) throw new InvalidOperationException("Eine Revit-Anforderung wartet bereits auf Ausführung.");
            excludedRequest = true;
            isolate = isolateRequest;
        }

        public void CancelRequest()
        {
            request = null;
            missingRequest = false;
            readSelectionRequest = false;
            computedRequest = null;
            uncomputedRequest = false;
            resetIsolationRequest = false;
            isolate = false;
            x31ExportRequest = false;
            x82ExportRequest = false;
            recalculateRequest = false;
            incrementalRequest = false;
            excludedRequest = false;
            recalculateVisibleOnly = false;
            recalculateTemplate = null;
            excelRequest = null;
        }

        public void Execute(UIApplication app)
        {
            if (IsExecuting || !HasRequest || AvaTemplateWindowHost.IsShuttingDown) return;
            var plan = request;
            var isolateRequest = isolate;
            var selectMissing = missingRequest;
            var readSelection = readSelectionRequest;
            var saveComputed = computedRequest;
            var reviewUncomputed = uncomputedRequest;
            var resetIsolation = resetIsolationRequest;
            var exportX31 = x31ExportRequest;
            var exportX82 = x82ExportRequest;
            var recalculate = recalculateRequest;
            var incremental = incrementalRequest;
            var showExcluded = excludedRequest;
            var visibleOnly = recalculateVisibleOnly;
            var template = recalculateTemplate;
            var exportExcel = excelRequest;
            // UpdateRun cancels staged run-bound requests before replacing their
            // snapshot, so this is still the run against which the click was staged.
            var runPane = HasRunBoundRequest ? RunWindow : null;
            var actionRun = quantityRun;
            CancelRequest();
            IsExecuting = true;
            try
            {
                void ReportPreflight(string reason)
                {
                    if (recalculate && RunWindow is { } window)
                    {
                        var report = AvaQuantityAttemptReport.NotStarted(quantityRun, visibleOnly, reason);
                        window.SetAttemptReport(report.Summary, report.Text, report.Save);
                    }
                    else ReportIsolationStatus(reason);
                }

                if (pendingIsolationTransaction != null)
                {
                    ReportPreflight("Revit verarbeitet noch die vorherige Anforderung. Bitte warten Sie auf das Ergebnis.");
                    return;
                }
                if (isolationIdling != null)
                {
                    TryUnsubscribeFromIdling();
                    if (isolationIdling != null)
                    {
                        ReportPreflight("Revit konnte die vorherige Ereignisüberwachung noch nicht beenden.");
                        return;
                    }
                }
                var uiDocument = app.ActiveUIDocument;
                if (uiDocument == null)
                {
                    ReportPreflight("Es ist kein Revit-Projektdokument aktiv. Öffnen Sie eines und starten Sie die X31-Prüfung erneut.");
                    return;
                }
                if (!sourceDocument.IsValidObject)
                {
                    ReportPreflight("Das Revit-Dokument, für das diese X31-Prüfung geöffnet wurde, ist nicht mehr gültig. Öffnen Sie die Prüfung für das aktuelle Dokument erneut.");
                    return;
                }
                var activeDocument = uiDocument.Document;
                if (!activeDocument.IsValidObject)
                {
                    ReportPreflight("Das aktive Revit-Dokument ist nicht mehr gültig. Öffnen Sie die X31-Prüfung für das aktuelle Dokument erneut.");
                    return;
                }
                if (!sourceDocument.Equals(activeDocument))
                {
                    ReportPreflight($"Die X31-Prüfung gehört zu '{sourceDocument.Title}', aktiv ist '{activeDocument.Title}'. Öffnen Sie die Prüfung für das aktive Dokument erneut.");
                    return;
                }
                if (runPane != null)
                {
                    try
                    {
                        var persistedRun = AvaQuantityRunStorage.Load(activeDocument);
                        if (!SameRunSnapshot(actionRun, persistedRun))
                        {
                            UpdateRun(persistedRun);
                            runPane.SetRun(persistedRun);
                            ReportIsolationStatus(StaleRunAction);
                            return;
                        }
                    }
                    catch (Exception ex)
                    {
                        ReportIsolationStatus("Der gespeicherte Mengenlauf konnte nicht geprüft werden. Prüfen Sie den Projektspeicher und öffnen Sie LV/AVA erneut: " + ex.Message);
                        return;
                    }
                }
                if (readSelection)
                {
                    if (RunWindow is { } window)
                        window.MarkRevitSelection(uiDocument.Selection.GetElementIds().Select(id => id.Value).ToArray());
                    return;
                }
                if (resetIsolation)
                {
                    if (RunWindow != null) ClearPreviousTemporaryIsolation(app, uiDocument, activeDocument, standalone: true);
                    return;
                }
                if (saveComputed != null)
                {
                    if (RunWindow == null) return;
                    if (quantityRun == null || !saveComputed.Ids.All(includedIds.Contains))
                    {
                        ReportIsolationStatus("Der Mengenermittlungslauf hat sich geändert oder enthält nicht alle angeforderten ElementIDs. Bitte erneut versuchen.");
                        return;
                    }
                    SaveComputedElementIds(app, activeDocument, saveComputed);
                    return;
                }

                if (exportExcel != null)
                {
                    ExportConfiguredExcel(activeDocument, exportExcel);
                    return;
                }
                if (recalculate)
                {
                    if (RunWindow is not { } targetPane) return;
                    bool IsCurrent() => ReferenceEquals(RunWindow, targetPane) && !AvaTemplateWindowHost.IsShuttingDown;
                    void PresentComputed(IReadOnlySet<long> ids)
                    {
                        if (IsCurrent()) targetPane.SetComputedElementIds(ids);
                    }
                    void Present(AvaQuantityRun updated)
                    {
                        if (!IsCurrent()) return;
                        UpdateRun(updated);
                        targetPane.SetRun(updated);
                    }
                    AvaQuantityAttemptReport report;
                    if (incremental)
                        AvaQuantityTakeoffCommand.Update(app, Present, out _, out report, template, PresentComputed, IsCurrent, visibleOnly);
                    else
                        AvaQuantityTakeoffCommand.Recalculate(app, visibleOnly, Present, out _, out report, template, PresentComputed, IsCurrent);
                    if (IsCurrent()) targetPane.SetAttemptReport(report.Summary, report.Text, report.Save);
                    return;
                }
                if (exportX31)
                {
                    ExportMeasuredX31(activeDocument);
                    return;
                }
                if (exportX82)
                {
                    ExportMeasuredX82(activeDocument);
                    return;
                }
                if (!selectMissing && !showExcluded && !reviewUncomputed && (plan == null || plan.ElementIds.Count == 0))
                {
                    ReportIsolationStatus("Keine gültigen ElementIDs zum Auswählen vorhanden.");
                    return;
                }

                var document = activeDocument;
                if ((selectMissing || showExcluded || reviewUncomputed) && (uiDocument.ActiveView.IsTemplate
                    || !FilteredElementCollector.IsViewValidForElementIteration(document, uiDocument.ActiveView.Id)))
                {
                    ReportIsolationStatus("Die aktive Projektansicht unterstützt keine elementbasierte Auswahl. Bitte eine gültige Modellansicht aktivieren.");
                    return;
                }
                // Clear stale Revit selection first. For Select, commit the reset before
                // collecting; otherwise Revit may reject selection of temporarily hidden IDs.
                // Isolate resets and collects atomically in the isolation transaction below.
                // The legacy file review retains its current-view scope.
                var regularViewAction = (selectMissing || showExcluded || reviewUncomputed && !isolateRequest) && RunWindow != null;
                if (regularViewAction)
                {
                    var sourceViewId = uiDocument.ActiveView.Id;
                    uiDocument.Selection.SetElementIds(Array.Empty<ElementId>());
                    if (!isolateRequest && (!ClearPreviousTemporaryIsolation(app, uiDocument, document)
                        || AvaIdlingSubscription.IsStopping || RunWindow == null || app.ActiveUIDocument is not { } current
                        || !document.Equals(current.Document) || !sourceViewId.Equals(current.ActiveView.Id))) return;
                }
                var collectInTransaction = reviewUncomputed && isolateRequest || (regularViewAction && isolateRequest);
                var computedIds = reviewUncomputed ? AvaComputedElementStorage.Load(document) : null;
                var missingCandidates = collectInTransaction ? Array.Empty<ElementId>()
                    : showExcluded ? X31ReviewViewCandidates.FindExcluded(document, uiDocument.ActiveView)
                    : selectMissing ? X31ReviewViewCandidates.Find(document, uiDocument.ActiveView, includedIds)
                    : reviewUncomputed ? X31ReviewViewCandidates.Find(document, uiDocument.ActiveView, computedIds ?? includedIds)
                        .Where(id => includedIds.Contains(id.Value)).ToArray()
                    : Array.Empty<ElementId>();
                // This window's Select action affects only selection, never the active
                // view. Keep the existing reset policy for explicit isolation and the legacy X31 review.
                var preserveView = RunWindow != null && !isolateRequest;
                if (!preserveView && !collectInTransaction)
                {
                    uiDocument.Selection.SetElementIds(Array.Empty<ElementId>());
                    if (!ClearPreviousTemporaryIsolation(app, uiDocument, document)
                        || AvaIdlingSubscription.IsStopping || (Window == null && RunWindow == null)) return;
                }
                var seeds = new List<ElementId>();
                var missing = new List<string>();
                if (selectMissing || showExcluded || reviewUncomputed)
                    seeds.AddRange(missingCandidates);
                else foreach (var text in plan!.ElementIds)
                {
                    if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
                    {
                        missing.Add(text);
                        continue;
                    }
                    var id = new ElementId(value);
                    if (document.GetElement(id) == null) missing.Add(text);
                    else seeds.Add(id);
                }
                seeds = seeds.Distinct().ToList();
                if (!collectInTransaction && seeds.Count == 0)
                {
                    if (preserveView && !regularViewAction) uiDocument.Selection.SetElementIds(seeds);
                    ReportIsolationStatus(showExcluded ? "Keine Modellelemente mit Mengenausschluss im Ansichtsbereich."
                        : selectMissing || reviewUncomputed
                        ? "Keine passenden Modellkandidaten im Ansichts- und Zuschneidebereich gefunden (Bounding-Box-Prüfung; keine Garantie für tatsächliche Sichtbarkeit)."
                        : "Keine der ausgewählten ElementIDs ist im aktiven Revit-Dokument vorhanden.");
                    return;
                }

                if (!isolateRequest)
                {
                    uiDocument.Selection.SetElementIds(seeds);
                    if (regularViewAction && !uiDocument.Selection.GetElementIds().Select(id => id.Value).ToHashSet()
                        .SetEquals(seeds.Select(id => id.Value)))
                    {
                        ReportIsolationStatus("Revit hat nicht alle Modellelemente in die Auswahl übernommen.");
                        return;
                    }
                    ReportIsolationStatus($"{seeds.Count} Revit-Element(e) selektiert." + (missing.Count > 0 ? $" {missing.Count} IDs fehlen im Dokument." : string.Empty));
                    return;
                }
                if (!selectMissing && !showExcluded && !reviewUncomputed && (plan!.SelectionIncomplete || missing.Count > 0))
                {
                    uiDocument.Selection.SetElementIds(seeds);
                    ReportIsolationStatus("Teil-Isolation verhindert: Die X31-Zuordnung ist unvollständig oder ElementIDs fehlen. Vorhandene Elemente wurden nur selektiert.");
                    return;
                }

                var allIds = selectMissing || showExcluded || reviewUncomputed ? seeds : X31ElementSelectionPlanner.ExpandGroupMembers(seeds.Select(id => id.Value), rawId =>
                {
                    var element = document.GetElement(new ElementId(rawId));
                    return element is Group group ? group.GetMemberIds().Select(member => member.Value) : null;
                }).Select(id => new ElementId(id)).ToList();
                if (!collectInTransaction) uiDocument.Selection.SetElementIds(seeds);
                // Temporary view isolation changes view state and requires a transaction;
                // selection alone remains outside it and the takeoff/export stays read-only.
                var transaction = new Transaction(document, "AVA – X31 temporär isolieren");
                var retained = false;
                var subscribed = false;
                var committed = false;
                try
                {
                    // Register before starting: a failed subscription can never leave
                    // an unresolved Pending transaction without a completion callback.
                    isolationIdling = new(app, OnIsolationTransactionIdling);
                    subscribed = true;
                    // Modal failure handling finishes synchronously in Revit. Retain the
                    // transaction until Idling nevertheless if the API reports Pending.
                    try
                    {
                        if (transaction.Start() != TransactionStatus.Started)
                            throw new InvalidOperationException("Die Revit-Transaktion für die temporäre Isolation konnte nicht gestartet werden.");
                        var options = transaction.GetFailureHandlingOptions().SetForcedModalHandling(true);
                        transaction.SetFailureHandlingOptions(options);
                        ElementId? candidateViewId = null;
                        if (collectInTransaction)
                        {
                            var view = uiDocument.ActiveView;
                            const TemporaryViewMode mode = TemporaryViewMode.TemporaryHideIsolate;
                            if (view.IsInTemporaryViewMode(mode))
                            {
                                view.DisableTemporaryViewMode(mode);
                                document.Regenerate();
                            }
                            var candidates = showExcluded ? X31ReviewViewCandidates.FindExcluded(document, view)
                                : X31ReviewViewCandidates.Find(document, view, computedIds ?? includedIds);
                            allIds.AddRange(reviewUncomputed ? candidates.Where(id => includedIds.Contains(id.Value)) : candidates);

                            if (allIds.Count == 0)
                            {
                                if (transaction.RollBack() != TransactionStatus.RolledBack
                                    || transaction.GetStatus() != TransactionStatus.RolledBack)
                                    throw new InvalidOperationException("Die Rücknahme der temporären Ansicht ist nicht bestätigt.");
                                ReportIsolationStatus(reviewUncomputed
                                    ? "Keine nicht geprüften Elemente aus dem Lauf im Ansichtsbereich. Die Ansicht bleibt unverändert."
                                    : showExcluded ? "Keine Modellelemente mit Mengenausschluss im Ansichtsbereich. Die Ansicht bleibt unverändert."
                                    : "Keine fehlenden Elemente im Ansichtsbereich. Die Ansicht bleibt unverändert.");
                                return;
                            }
                            candidateViewId = view.Id;
                            view.IsolateElementsTemporary(allIds);
                        }
                        else uiDocument.ActiveView.IsolateElementsTemporary(allIds);
                        var commitStatus = transaction.Commit();
                        if (commitStatus == TransactionStatus.Pending)
                        {
                            RetainPendingIsolation(app, transaction, allIds.Count, null,
                                candidateViewId == null ? null : new ViewIsolationSelection(candidateViewId, allIds.ToArray()));
                            retained = true;
                            ReportIsolationStatus("Revit verarbeitet die temporäre Isolation noch. Das Ergebnis ist nicht bestätigt; bitte Revit-Meldungen prüfen.");
                            return;
                        }
                        if (commitStatus != TransactionStatus.Committed)
                            throw new InvalidOperationException("Die temporäre Isolation konnte nicht in Revit übernommen werden.");
                        committed = true;
                        if (collectInTransaction)
                        {
                            if (RunWindow == null || AvaIdlingSubscription.IsStopping) return;
                            try { uiDocument.Selection.SetElementIds(allIds); }
                            catch (Exception ex)
                            {
                                ReportIsolationStatus($"{allIds.Count} Revit-Element(e) temporär isoliert; Auswahl nicht geändert: " + ex.Message);
                                return;
                            }
                        }
                        ReportIsolationStatus($"{allIds.Count} Revit-Element(e) temporär isoliert.");
                    }
                    catch (Exception ex)
                    {
                        if (AvaIdlingSubscription.IsStopping) return;
                        var recovery = X31ReviewTransactionRecovery.Resolve(
                            transaction.GetStatus, transaction.RollBack, TransactionStatus.Started, TransactionStatus.Pending,
                            status => status is TransactionStatus.Committed or TransactionStatus.RolledBack or TransactionStatus.Uninitialized);
                        if (!recovery.CanDispose)
                        {
                            RetainPendingIsolation(app, transaction, allIds.Count, ex.Message);
                            retained = true;
                            ReportIsolationStatus("Status oder Rücknahme der Isolation unbestätigt: "
                                + (recovery.Error?.Message ?? recovery.Status.ToString()) + ". Bitte Revit-Meldungen prüfen.");
                            return;
                        }
                        throw;
                    }
                }
                finally
                {
                    if (!retained)
                    {
                        try
                        {
                            if (subscribed) TryUnsubscribeFromIdling();
                        }
                        catch (Exception cleanupError)
                        {
                            pendingIsolationApplication = app;
                            ReportIsolationStatus("Revit konnte die Ereignisüberwachung nicht entfernen: " + cleanupError.Message);
                        }
                        finally
                        {
                            try
                            {
                                ReleaseOrRetainAtShutdown(transaction);
                            }
                            catch (Exception cleanupError)
                            {
                                ReportIsolationStatus(committed
                                    ? "Revit hat die Isolation übernommen; die Transaktion konnte nicht freigegeben werden: " + cleanupError.Message
                                    : "Revit konnte die Transaktion nicht freigeben; Rücknahme nicht bestätigt: " + cleanupError.Message);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (recalculate && RunWindow is { } window)
                {
                    var report = AvaQuantityAttemptReport.NotStarted(quantityRun, visibleOnly, ex.Message);
                    window.SetAttemptReport(report.Summary, report.Text, report.Save);
                    return;
                }
                ReportIsolationStatus(saveComputed != null
                    ? "Der Berechnungsstatus konnte nicht bestätigt werden: " + ex.Message
                    : exportExcel != null
                    ? "Der Excel-Export ist fehlgeschlagen: " + ex.Message
                    : exportX31
                    ? "Der X31-Export des gespeicherten Laufs ist fehlgeschlagen: " + ex.Message
                    : exportX82
                        ? "Der X82-Export des gespeicherten Laufs ist fehlgeschlagen: " + ex.Message
                        : "Revit konnte die Auswahl/Isolation nicht ausführen: " + ex.Message);
            }
            finally
            {
                IsExecuting = false;
                var completion = AfterExecute;
                AfterExecute = null;
                completion?.Invoke();
            }
        }

        private void SaveComputedElementIds(UIApplication app, Document document, ComputedStatusRequest request)
        {
            var stored = AvaComputedElementStorage.Load(document);
            if (request.DisplayedComputedIds is { } displayed
                && request.Ids.Any(id => stored.Contains(id) != displayed.Contains(id)))
            {
                RunWindow?.SetComputedElementIds(stored);
                ReportIsolationStatus("Die Prüfmarkierungen im Projekt haben sich geändert. Die Tabelle wurde aktualisiert. Bitte erneut klicken.");
                return;
            }
            var combined = stored.ToHashSet();
            if (request.IsComputed) combined.UnionWith(request.Ids);
            else combined.ExceptWith(request.Ids);
            if (combined.SetEquals(stored))
            {
                RunWindow?.SetComputedElementIds(stored);
                ReportIsolationStatus("Die angeforderten Prüfmarkierungen sind bereits im Projekt gespeichert.");
                return;
            }
            if (document.IsReadOnly) throw new InvalidOperationException("Das aktive Revit-Projekt ist schreibgeschützt.");
            var transaction = new Transaction(document, "AVA – Berechnungsstatus speichern");
            var retained = false;
            var subscribed = false;
            var committed = false;
            try
            {
                isolationIdling = new(app, OnIsolationTransactionIdling);
                subscribed = true;
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Die Revit-Transaktion zum Speichern der ElementIDs konnte nicht gestartet werden.");
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions().SetForcedModalHandling(true));
                AvaComputedElementStorage.Save(document, combined);
                var result = transaction.Commit();
                if (result == TransactionStatus.Pending)
                {
                    pendingComputedIds = combined;
                    pendingComputedOperation = true;
                    RetainPendingIsolation(app, transaction, combined.Count, null);
                    retained = true;
                    ReportIsolationStatus("Revit speichert den Prüfstatus noch; die Tabelle wird erst nach Rückleseprüfung aktualisiert.");
                    return;
                }
                if (result != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit hat das Speichern des Prüfstatus nicht bestätigt.");
                committed = true;
                if (RunWindow == null || AvaIdlingSubscription.IsStopping) return;
                var readback = AvaComputedElementStorage.Load(document);
                if (!readback.SetEquals(combined))
                    throw new InvalidOperationException("Die Rückleseprüfung der gespeicherten ElementIDs ist fehlgeschlagen.");
                RunWindow?.SetComputedElementIds(readback);
                var state = request.IsComputed ? "als geprüft markiert" : "nicht mehr als geprüft markiert";
                ReportIsolationStatus($"{request.Ids.Count} ElementID(s) {state}; insgesamt {readback.Count} ElementID(s) im Projekt als geprüft markiert.");
            }
            catch (Exception ex)
            {
                if (AvaIdlingSubscription.IsStopping) return;
                var recovery = X31ReviewTransactionRecovery.Resolve(
                    transaction.GetStatus, transaction.RollBack, TransactionStatus.Started, TransactionStatus.Pending,
                    state => state is TransactionStatus.Committed or TransactionStatus.RolledBack or TransactionStatus.Uninitialized);
                if (!recovery.CanDispose)
                {
                    pendingComputedIds = null;
                    pendingComputedOperation = true;
                    RetainPendingIsolation(app, transaction, 0, "Speichern fehlgeschlagen: " + ex.Message);
                    retained = true;
                    ReportIsolationStatus("Status oder Rücknahme der ElementID-Speicherung unbestätigt: "
                        + (recovery.Error?.Message ?? recovery.Status.ToString()) + ". Bitte Revit-Meldungen prüfen.");
                    return;
                }
                throw;
            }
            finally
            {
                if (!retained)
                {
                    try { if (subscribed) TryUnsubscribeFromIdling(); }
                    finally
                    {
                        try { ReleaseOrRetainAtShutdown(transaction); }
                        catch (Exception cleanupError)
                        {
                            ReportIsolationStatus(committed
                                ? "ElementIDs wurden gespeichert, aber die Transaktion konnte nicht freigegeben werden: " + cleanupError.Message
                                : "Die ElementID-Transaktion konnte nicht freigegeben werden; Rücknahme nicht bestätigt: " + cleanupError.Message);
                        }
                    }
                }
            }
        }

        private void ExportMeasuredX31(Document document)
        {
            if (quantityRun == null) throw new InvalidOperationException("Der gespeicherte Mengenermittlungslauf ist nicht verfügbar.");
            foreach (var record in quantityRun.Records) X31Writer.RevitIdForMeasuredRemark(record.RevitElementId);
            var save = CreateExportPicker("GAEB-Mengenermittlung (*.x31)|*.x31|Alle Dateien (*.*)|*.*",
                "Gemessene Mengen als X31 speichern", ".x31");
            if (save.ShowDialog() != true)
            {
                ReportIsolationStatus("X31-Export abgebrochen. Der gespeicherte Mengenermittlungslauf bleibt unverändert.");
                return;
            }
            var outputPath = Path.GetFullPath(save.FileName);
            EnsureGaebExtension(outputPath, ".x31");
            var destination = ChooseExportDestination(document, outputPath);
            if (destination == null)
            {
                ReportIsolationStatus("X31-Export abgebrochen. Die vorhandene Datei bleibt unverändert.");
                return;
            }
            AvaQuantityRunExport.SaveX31(outputPath, quantityRun, destination);
            ReportIsolationStatus("X31-Datei gespeichert und gelesen geprüft.\n" + outputPath);
        }

        private void ExportMeasuredX82(Document document)
        {
            var run = quantityRun ?? throw new InvalidOperationException("Der gespeicherte Mengenermittlungslauf ist nicht verfügbar.");
            var pane = RunWindow;
            bool Current() => !AvaIdlingSubscription.IsStopping && ReferenceEquals(RunWindow, pane) && ReferenceEquals(quantityRun, run);
            if (pane?.PromptX82Quantities() is not { } includeQuantities || !Current())
            {
                ReportIsolationStatus("X82-Export abgebrochen. Der gespeicherte Mengenermittlungslauf bleibt unverändert.");
                return;
            }
            var scope = includeQuantities ? "mit kumulierten Mengen" : "ohne Mengen";
            var save = CreateExportPicker("GAEB-LV (*.x82)|*.x82|Alle Dateien (*.*)|*.*",
                "Ermittelte LV-Positionen " + scope + " als X82 speichern", ".x82");
            if (save.ShowDialog() != true)
            {
                ReportIsolationStatus("X82-Export abgebrochen. Der gespeicherte Mengenermittlungslauf bleibt unverändert.");
                return;
            }
            var outputPath = Path.GetFullPath(save.FileName);
            EnsureGaebExtension(outputPath, ".x82");
            if (!Current()) throw new InvalidOperationException(StaleRunAction);
            var destination = ChooseExportDestination(document, outputPath);
            if (destination == null)
            {
                ReportIsolationStatus("X82-Export abgebrochen. Die vorhandene Datei bleibt unverändert.");
                return;
            }
            if (!Current()) throw new InvalidOperationException(StaleRunAction);
            AvaQuantityRunExport.SaveX82(outputPath, run, destination, includeQuantities, out var vatNotice);
            ReportIsolationStatus("X82-Datei mit den ermittelten LV-Positionen " + scope + " gespeichert und geprüft. Die LV-Einheiten bleiben unverändert.\n"
                + (vatNotice == null ? "" : vatNotice + "\n") + outputPath);
        }

        private void ExportConfiguredExcel(Document document, AvaQuantityTable table)
        {
            if (table.Columns.Count == 0) throw new InvalidDataException("Für den Excel-Export muss mindestens eine Spalte sichtbar sein.");
            var save = CreateExportPicker("Excel-Arbeitsmappe (*.xlsx)|*.xlsx|Alle Dateien (*.*)|*.*",
                "Konfigurierte Mengenermittlung als Excel speichern", ".xlsx");
            if (save.ShowDialog() != true)
            {
                ReportIsolationStatus("Excel-Export abgebrochen. Die Mengenermittlung bleibt unverändert.");
                return;
            }
            var path = Path.GetFullPath(save.FileName);
            if (!string.Equals(Path.GetExtension(path), ".xlsx", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Für den Excel-Export einen Dateinamen mit der Erweiterung .xlsx wählen.");
            var destination = ChooseExportDestination(document, path);
            if (destination == null)
            {
                ReportIsolationStatus("Excel-Export abgebrochen. Die vorhandene Datei bleibt unverändert.");
                return;
            }
            var textIds = AvaQuantityXlsxWriter.CountTextRevitIds(table);
            destination.SavePrepared(path, output => AvaQuantityXlsxWriter.WriteAndVerify(output, table));
            var precisionNotice = textIds == 0 ? "" : $"\n{textIds} Revit-ID-Zelle(n) als unveränderter Text gespeichert (Excel-Zahlengenauigkeit oder ID-Schreibweise).";
            ReportIsolationStatus($"Excel-Datei mit {table.Rows.Count} Zeilen und {table.Columns.Count} sichtbaren Spalten erstellt und geprüft."
                + precisionNotice + "\n" + path);
        }

        private static Microsoft.Win32.SaveFileDialog CreateExportPicker(string filter, string title, string extension) => new()
        {
            Filter = filter,
            Title = title,
            DefaultExt = extension,
            FileName = "Mengenermittlung" + extension,
            FilterIndex = 1,
            AddExtension = true,
            CheckPathExists = true,
            // Choosing a name must not create a placeholder or authorize replacement.
            CheckFileExists = false,
            CreatePrompt = false,
            CreateTestFile = false,
            OverwritePrompt = false
        };

        private static void EnsureGaebExtension(string path, string extension)
        {
            if (!string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Wählen Sie einen Dateinamen mit der Erweiterung " + extension + ".");
        }

        private SourceStamp? SourceLv() => quantityRun == null ? null : TemplateJson.Deserialize(quantityRun.TemplateJson).LvCatalog.Source;

        private string?[] ProtectedExportPaths(Document document, SourceStamp? sourceLv,
            (SourceStamp Stamp, string? KnownPath, string? TemplatePath, string? ImportedTemplatePath)? editorSource)
        {
            var workspace = new AvaWorkspace();
            return new[] { document.PathName, quantityRun?.ProjectPath, workspace.LastTemplatePath,
                AvaWorkspace.DefaultSettingsPath, sourceLv?.FileName, editorSource?.KnownPath,
                editorSource?.TemplatePath, editorSource?.ImportedTemplatePath }
                .Concat(AvaExportDestination.UserSettingsPaths())
                .Where(candidate => !string.IsNullOrEmpty(candidate) && Path.IsPathFullyQualified(candidate))
                .ToArray();
        }

        private AvaExportDestination? ChooseExportDestination(Document document, string path)
        {
            // The picker can pump a workspace close. No editor binding is never a
            // valid export context, even for a brand-new destination.
            var captureEditorSource = CaptureEditorExportSource
                ?? throw new InvalidDataException("Der LV/AVA-Arbeitsbereich ist geschlossen. Starten Sie den Export erneut.");
            var editorSource = captureEditorSource();
            var sourceLv = SourceLv();
            void EnsureEditorSourceUnchanged()
            {
                if (!ReferenceEquals(CaptureEditorExportSource, captureEditorSource))
                    throw new InvalidDataException("Der LV/AVA-Arbeitsbereich ist geschlossen. Starten Sie den Export erneut.");
                if (captureEditorSource() != editorSource)
                    throw new InvalidDataException("Die LV-Quelle oder AVA-Vorlage im Editor wurde geändert. Wählen und bestätigen Sie die Exportdatei erneut.");
            }
            return AvaExportDestination.Choose(path, ProtectedExportPaths(document, sourceLv, editorSource), existingPath =>
            {
                var dialog = new TaskDialog("AVA – vorhandene Exportdatei ersetzen?")
                {
                    MainInstruction = "Die ausgewählte Datei ist bereits vorhanden. Soll sie ersetzt werden?",
                    MainContent = existingPath + "\n\nErst nach erfolgreicher Prüfung wird die vorhandene Datei ersetzt. Falls die ursprüngliche Datei nicht am Ziel wiederhergestellt werden kann, wird ihr Sicherungspfad angezeigt.",
                    CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                    DefaultButton = TaskDialogResult.No
                };
                if (dialog.Show() != TaskDialogResult.Yes) return false;
                EnsureEditorSourceUnchanged();
                return true;
            }, currentProtectedPaths: () =>
            {
                EnsureEditorSourceUnchanged();
                return ProtectedExportPaths(document, sourceLv, editorSource);
            }, sources: new[] { sourceLv, editorSource.Stamp }.OfType<SourceStamp>().ToArray());
        }

        private bool ClearPreviousTemporaryIsolation(UIApplication app, UIDocument uiDocument, Document document, bool standalone = false)
        {
            if (!uiDocument.ActiveView.IsInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate))
            {
                if (standalone) ReportIsolationStatus("Temporäres Ausblenden/Isolieren ist bereits ausgeschaltet.");
                return true;
            }
            var transaction = new Transaction(document, "AVA – vorherige temporäre Isolation aufheben");
            var retained = false;
            var subscribed = false;
            var committed = false;
            try
            {
                // The callback must exist before a Commit/RollBack can become Pending.
                isolationIdling = new(app, OnIsolationTransactionIdling);
                subscribed = true;
                try
                {
                    if (transaction.Start() != TransactionStatus.Started)
                        throw new InvalidOperationException("Die vorherige temporäre Isolation konnte nicht aufgehoben werden.");
                    transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions().SetForcedModalHandling(true));
                    var view = uiDocument.ActiveView;
                    view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                    document.Regenerate();
                    var status = transaction.Commit();
                    if (status == TransactionStatus.Pending)
                    {
                        RetainPendingIsolation(app, transaction, 0, null);
                        pendingReset = true;
                        pendingStandaloneReset = standalone;
                        retained = true;
                        ReportIsolationStatus(standalone ? "Revit verarbeitet das Aufheben der Isolation noch. Das Ergebnis ist nicht bestätigt."
                            : "Revit verarbeitet das Aufheben der vorherigen Isolation noch. Ergebnis unbestätigt; nach Abschluss bitte erneut versuchen.");
                        return false;
                    }
                    if (status != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit hat das Aufheben der vorherigen temporären Isolation nicht bestätigt.");
                    committed = true;
                    if (AvaIdlingSubscription.IsStopping) return false;
                    if (view.IsInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate))
                        throw new InvalidOperationException("Der temporäre Ansichtsmodus ist nach dem Zurücksetzen noch aktiv.");
                    if (standalone) ReportIsolationStatus("Temporäres Ausblenden/Isolieren ist ausgeschaltet.");
                    return true;
                }
                catch (Exception ex)
                {
                    if (AvaIdlingSubscription.IsStopping) return false;
                    var recovery = X31ReviewTransactionRecovery.Resolve(
                        transaction.GetStatus, transaction.RollBack, TransactionStatus.Started, TransactionStatus.Pending,
                        status => status is TransactionStatus.Committed or TransactionStatus.RolledBack or TransactionStatus.Uninitialized);
                    if (!recovery.CanDispose)
                    {
                        RetainPendingIsolation(app, transaction, 0, ex.Message);
                        pendingReset = retained = true;
                        pendingStandaloneReset = standalone;
                        ReportIsolationStatus("Status oder Rücknahme der vorherigen Isolation unbestätigt: "
                            + (recovery.Error?.Message ?? recovery.Status.ToString()) + ". Bitte Revit-Meldungen prüfen.");
                        return false;
                    }
                    throw;
                }
            }
            finally
            {
                if (!retained)
                {
                    try
                    {
                        if (subscribed) TryUnsubscribeFromIdling();
                    }
                    catch (Exception cleanupError)
                    {
                        pendingIsolationApplication = app;
                        ReportIsolationStatus("Revit konnte die Ereignisüberwachung nicht entfernen: " + cleanupError.Message);
                    }
                    try { ReleaseOrRetainAtShutdown(transaction); }
                    catch (Exception cleanupError)
                    {
                        ReportIsolationStatus(committed
                            ? "Revit hat das Aufheben der Isolation übernommen; die Transaktion konnte nicht freigegeben werden: " + cleanupError.Message
                            : "Revit konnte die Rücknahme der vorherigen Isolation nicht bestätigen: " + cleanupError.Message);
                    }
                }
            }
        }

        private void RetainPendingIsolation(UIApplication app, Transaction transaction, int count, string? failure,
            ViewIsolationSelection? viewSelection = null)
        {
            pendingIsolationTransaction = transaction;
            pendingIsolationApplication = app;
            pendingIsolationCount = count;
            pendingIsolationFailure = failure;
            pendingViewSelection = viewSelection;
            pendingIsolationStatusErrorReported = false;
            pendingIsolationFinalStatus = null;
        }

        private void ReleaseOrRetainAtShutdown(Transaction transaction)
        {
            if (AvaIdlingSubscription.IsStopping) pendingIsolationTransaction = transaction;
            else transaction.Dispose();
        }

        private void OnIsolationTransactionIdling(object? sender, IdlingEventArgs args)
        {
            var transaction = pendingIsolationTransaction;
            if (transaction == null)
            {
                TryUnsubscribeFromIdling();
                return;
            }
            var recovery = X31ReviewTransactionRecovery.Resolve(
                () => pendingIsolationFinalStatus ?? transaction.GetStatus(), transaction.RollBack,
                TransactionStatus.Started, TransactionStatus.Pending,
                candidate => candidate is TransactionStatus.Committed or TransactionStatus.RolledBack or TransactionStatus.Uninitialized);
            if (recovery.Error is { } recoveryError)
            {
                // Keep the transaction and retry status/rollback on a later idle event.
                ReportIsolationErrorOnce("Revit konnte die Isolationstransaktion noch nicht abschließen: " + recoveryError.Message);
                return;
            }
            if (!recovery.CanDispose) return;
            var status = recovery.Status;
            pendingIsolationFinalStatus = status;

            try
            {
                transaction.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Already closed after Revit completed failure handling.
            }
            catch (Exception cleanupError)
            {
                ReportIsolationErrorOnce("Revit konnte die abgeschlossene Isolation noch nicht freigeben: " + cleanupError.Message);
                return;
            }
            pendingIsolationTransaction = null;
            var failure = pendingIsolationFailure;
            var wasReset = pendingReset;
            var wasStandaloneReset = pendingStandaloneReset;
            var wasComputed = pendingComputedOperation;
            var savedComputedIds = pendingComputedIds;
            var viewSelection = pendingViewSelection;
            var app = pendingIsolationApplication;
            pendingReset = false;
            pendingStandaloneReset = false;
            pendingComputedOperation = false;
            pendingComputedIds = null;
            pendingViewSelection = null;
            pendingIsolationFailure = null;
            pendingIsolationFinalStatus = null;
            pendingIsolationStatusErrorReported = false;
            TryUnsubscribeFromIdling();
            if (AvaIdlingSubscription.IsStopping || (Window == null && RunWindow == null)) return;
            if (wasComputed)
            {
                if (failure != null || status != TransactionStatus.Committed)
                    ReportIsolationStatus("Der Prüfstatus wurde nicht bestätigt; " + (failure ?? "Revit hat die Transaktion nicht übernommen."));
                else try
                {
                    var readback = AvaComputedElementStorage.Load(sourceDocument);
                    if (savedComputedIds == null || !readback.SetEquals(savedComputedIds))
                        throw new InvalidOperationException("Die Rückleseprüfung des Prüfstatus ist fehlgeschlagen.");
                    RunWindow?.SetComputedElementIds(readback);
                    ReportIsolationStatus($"Prüfstatus im Projekt gespeichert und rückgelesen ({readback.Count} als geprüft markiert).");
                }
                catch (Exception ex) { ReportIsolationStatus("Speicherung des Prüfstatus nicht bestätigt: " + ex.Message); }
                return;
            }
            if (wasReset)
            {
                ReportIsolationStatus(failure != null
                    ? "Das Aufheben der vorherigen Isolation wurde nicht bestätigt: " + failure + ". Bitte Revit-Meldungen prüfen und danach erneut versuchen."
                    : status == TransactionStatus.Committed
                        ? (wasStandaloneReset ? "Temporäres Ausblenden/Isolieren ist ausgeschaltet."
                            : "Die vorherige Isolation wurde aufgehoben. Bitte die Auswahl/Isolation erneut ausführen.")
                        : "Die vorherige Isolation wurde nicht aufgehoben. Bitte Revit-Meldungen prüfen und danach erneut versuchen.");
            }
            else if (failure != null)
                ReportIsolationStatus("Revit konnte die Isolation nicht ausführen: " + failure);
            else if (status == TransactionStatus.Committed)
            {
                if (viewSelection != null) CompleteViewIsolationSelection(app, viewSelection);
                else ReportIsolationStatus($"{pendingIsolationCount} Revit-Element(e) temporär isoliert.");
            }
            else
                ReportIsolationStatus("Die temporäre Isolation wurde von Revit nicht übernommen.");
        }

        private void CompleteViewIsolationSelection(UIApplication? app, ViewIsolationSelection selection)
        {
            var committed = $"{selection.Ids.Length} Revit-Element(e) temporär isoliert";
            try
            {
                var uiDocument = app?.ActiveUIDocument;
                if (uiDocument?.Document is not { IsValidObject: true } activeDocument || !IsForDocument(activeDocument)
                    || uiDocument.ActiveView?.Id.Equals(selection.ViewId) != true)
                {
                    ReportIsolationStatus(committed + "; Auswahl nicht geändert: Das ursprüngliche Projekt oder die ursprüngliche Ansicht ist nicht mehr aktiv.");
                    return;
                }
                uiDocument.Selection.SetElementIds(selection.Ids);
            }
            catch (Exception ex)
            {
                ReportIsolationStatus(committed + "; Auswahl konnte nicht aktualisiert werden: " + ex.Message);
                return;
            }
            ReportIsolationStatus(committed + ".");
        }

        private void TryUnsubscribeFromIdling()
        {
            if (isolationIdling == null || AvaIdlingSubscription.IsStopping) return;
            if (isolationIdling.TryDetach())
            {
                isolationIdling = null;
                pendingIsolationApplication = null;
            }
            else ReportIsolationErrorOnce("Revit konnte die Ereignisüberwachung noch nicht entfernen.");
        }

        private void ReportIsolationErrorOnce(string message)
        {
            if (pendingIsolationStatusErrorReported) return;
            pendingIsolationStatusErrorReported = true;
            ReportIsolationStatus(message);
        }

        private void ReportIsolationStatus(string message)
        {
            if (AvaIdlingSubscription.IsStopping) return;
            try
            {
                Window?.ShowStatus(message);
                RunWindow?.ShowStatus(message);
            }
            catch (Exception) { /* The modeless window may be closing during Idling. */ }
        }
    }
}