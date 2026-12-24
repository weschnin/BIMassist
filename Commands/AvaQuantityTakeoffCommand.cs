using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using BIMassist.Ava.Core;
using BIMassist.Ava.Revit;
using BIMassist.Ava.Views;

namespace BIMassist.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class AvaQuantityTakeoffCommand : IExternalCommand
{
    private const string DialogTitle = "AVA – Mengenermittlung";
    private const int ErrorLimit = 15;

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        // This entry point already shows its own error dialog. A non-empty message would make Revit show another.
        message = "";
        return ExecuteCore(commandData.Application, null, null, out _, false, out _);
    }

    // Shared host-boundary entry point for the AVA editor's ExternalEvent.
    internal static Result Open(UIApplication application)
        => ExecuteCore(application, null, null, out _, false, out _);

    // The ExternalEvent callback has no Revit command error dialog; retain the summary for its window status.
    internal static Result Recalculate(UIApplication application, bool visibleOnly, Action<AvaQuantityRun> present, out string message)
        => ExecuteCore(application, visibleOnly, present, out message, false, out _);

    internal static Result Recalculate(UIApplication application, bool visibleOnly, Action<AvaQuantityRun> present,
        out string message, out AvaQuantityAttemptReport report, AvaTakeoffTemplateSnapshot? snapshot = null,
        Action<IReadOnlySet<long>>? presentComputed = null, Func<bool>? isCurrent = null)
    {
        var outcome = ExecuteCore(application, visibleOnly, present, out message, true, out var attempt, snapshot,
            presentComputed, isCurrent: isCurrent);
        report = attempt!;
        return outcome;
    }

    internal static Result Update(UIApplication application, Action<AvaQuantityRun> present,
        out string message, out AvaQuantityAttemptReport report, AvaTakeoffTemplateSnapshot? snapshot = null,
        Action<IReadOnlySet<long>>? presentComputed = null, Func<bool>? isCurrent = null, bool visibleOnly = false)
    {
        var outcome = ExecuteCore(application, visibleOnly, present, out message, true, out var attempt, snapshot,
            presentComputed, incremental: true, isCurrent: isCurrent);
        report = attempt!;
        return outcome;
    }

    // A supplied scope requests a fresh calculation; only ribbon execution reopens the saved run.
    private static Result ExecuteCore(UIApplication application, bool? requestedVisibleOnly, Action<AvaQuantityRun>? present,
        out string message, bool captureReport, out AvaQuantityAttemptReport? report, AvaTakeoffTemplateSnapshot? snapshot = null,
        Action<IReadOnlySet<long>>? presentComputed = null, bool incremental = false, Func<bool>? isCurrent = null)
    {
        message = "";
        report = null;
        var attemptedAt = DateTimeOffset.UtcNow;
        string? projectTitle = null, projectPath = null, warningContext = null, attemptFailure = null;
        string? previousTemplateFailure = null, storageStatus = null;
        AvaTemplate? template = null;
        string? scopeDescription = null;
        string? selectedTemplatePath = null;
        string? templateDiagnostics = null;
        IReadOnlySet<long>? computedElementIds = null;
        TakeoffResult? result = null;
        var fullSkips = new List<TakeoffSkip>();
        var reportSkips = new List<TakeoffSkip>();
        var reportRows = new List<TakeoffLine>();
        var issues = new List<TakeoffIssue>();
        try
        {
            if (requestedVisibleOnly.HasValue && present == null) throw new ArgumentNullException(nameof(present));
            var uiDocument = application.ActiveUIDocument;
            if (uiDocument == null) throw new InvalidDataException("Zuerst ein Revit-Projekt öffnen.");
            var document = uiDocument.Document;
            if (!document.IsValidObject || document.IsLinked) throw new InvalidDataException("Mengenermittlung benötigt das aktive Hauptmodell.");
            if (document.IsFamilyDocument) throw new InvalidDataException("Mengenermittlung steht nur in einem Projekt, nicht im Familieneditor, zur Verfügung.");
            var replacingRun = requestedVisibleOnly.HasValue;
            var previous = replacingRun ? AvaQuantityRunStorage.Load(document) : null;
            if (captureReport)
            {
                projectTitle = document.Title;
                projectPath = string.IsNullOrWhiteSpace(document.PathName) ? null : Path.GetFullPath(document.PathName);
            }
            if (!requestedVisibleOnly.HasValue)
            {
                var savedRun = AvaQuantityRunStorage.Load(document);
                if (savedRun != null)
                {
                    AvaQuantityRunWindowHost.Show(application, document, savedRun);
                    return Result.Succeeded;
                }
            }
            var workspace = new AvaWorkspace();
            selectedTemplatePath = snapshot is null ? workspace.LastTemplatePath : snapshot.Path;
            if (snapshot != null)
            {
                template = TemplateJson.Deserialize(snapshot.Json);
                templateDiagnostics = TemplateDiagnostics(template, selectedTemplatePath,
                    snapshot.IsDirty ? "ungespeicherter Bearbeitungsstand in LV/AVA" : "Bearbeitungsstand in LV/AVA");
                TemplateEditor.EnsureValid(template);
            }
            else if (workspace.HasRememberedTemplate)
            {
                try { template = workspace.LoadLast(); }
                catch (InvalidDataException ex)
                {
                    previousTemplateFailure = ex.ToString();
                    TaskDialog.Show(DialogTitle, "Die gespeicherte AVA-Vorlage ist nicht verfügbar oder ungültig. Wählen Sie eine gültige Vorlage.\n\n" + ex.Message);
                }
            }
            if (template == null)
            {
                var choose = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "AVA-Vorlage für die Mengenermittlung wählen", Filter = "AVA-Vorlage (*.json)|*.json|Alle Dateien (*.*)|*.*",
                    DefaultExt = ".json", FilterIndex = 1, CheckFileExists = true, Multiselect = false
                };
                if (ShowFileDialog(choose, application) != true)
                {
                    message = "Neuberechnung nicht gestartet: Vorlagenauswahl abgebrochen.";
                    if (previousTemplateFailure != null) attemptFailure = previousTemplateFailure;
                    return Result.Cancelled;
                }
                selectedTemplatePath = choose.FileName;
                template = TemplateJson.Load(selectedTemplatePath); TemplateEditor.EnsureValid(template);
                workspace.Remember(selectedTemplatePath);
            }
            templateDiagnostics ??= TemplateDiagnostics(template, selectedTemplatePath, "benutzerweit zuletzt gewählt, nicht projektgebunden");
            var parameterChoices = new AvaParameterChoiceStore();
            var activeView = uiDocument.ActiveView;
            var visibleOnly = requestedVisibleOnly ?? AvaQuantityViewSettingsStorage.Load(document)?.VisibleOnly ?? false;
            // A run has one template/catalog for every row and for export. Rebuild the
            // entire main model when those rules no longer describe the saved rows.
            var selected = incremental ? uiDocument.Selection.GetElementIds().Distinct().ToArray() : [];
            var rebuild = incremental && previous != null
                && !AvaQuantityRunFactory.CanMergeTemplates(previous.TemplateJson, TemplateJson.Serialize(template));
            if (rebuild && selected.Length > 0)
                throw new InvalidDataException("Die AVA-Vorlage oder der LV/BGK-Katalog wurde seit dem letzten Lauf geändert. Eine Aktualisierung nur der ausgewählten Elemente würde Ergebnisse aus unterschiedlichen Vorlagen mischen; deshalb wurde nichts aktualisiert. Heben Sie die Revit-Auswahl auf und wählen Sie „Neu berechnen“, um den gewählten Ansichts- oder Modellumfang konsistent neu zu berechnen.");
            const string rebuildReason = "AVA-Vorlage oder LV/BGK-Katalog geändert; das gesamte Hauptmodell wird neu berechnet, damit keine Mengen aus unterschiedlichen Vorlagen gemischt werden.";
            var scopedUpdate = incremental && !rebuild;
            var addressed = !scopedUpdate ? null : selected.Length > 0 ? selected
                : visibleOnly ? X31ReviewViewCandidates.FindAddressable(document, activeView).ToArray()
                : RevitQuantityReader.ModelInstances(document).Select(element => element.Id).ToArray();
            // Omitting a previously measured row outside the requested view is not
            // a change to that element's results. Freeze the same physical scope used
            // by takeoff, including in-scope elements that now yield no quantity.
            var scopedCandidates = addressed ?? (replacingRun
                ? (visibleOnly ? RevitQuantityReader.ModelInstances(document, activeView.Id) : RevitQuantityReader.ModelInstances(document))
                    .Select(element => element.Id).ToArray()
                : null);
            var addressedValues = scopedCandidates?.Select(id => id.Value).ToHashSet();
            scopeDescription = visibleOnly
                ? "Revit-Ansichtssichtbarkeit in „" + activeView.Name + "“ (dauerhaft in Ansicht oder Kategorie sowie temporär ausgeblendete Elemente ausgeschlossen; Zoom-/Pan-Bildausschnitt nicht maßgeblich; Elemente außerhalb des Zuschneidebereichs können dennoch enthalten sein; keine pixelgenaue Sichtbarkeits- oder Verdeckungsprüfung)"
                : "alle Modellelement-Instanzen im aktuellen Hauptmodell";
            if (scopedUpdate)
                scopeDescription = $"Mengen aktualisieren ({addressed!.Length} Revit-ID(s)): " +
                    (selected.Length > 0 ? "ausgewählte Elemente"
                        : visibleOnly ? $"potenziell sichtbare Bauteile in „{activeView.Name}“ (Ansichts-/Zuschneidebereich; keine Verdeckungsprüfung)"
                        : "alle Modellelement-Instanzen im aktuellen Hauptmodell");
            else if (rebuild) scopeDescription = rebuildReason + " " + scopeDescription;
            var documentIdentity = string.IsNullOrWhiteSpace(document.PathName)
                ? "unsaved:" + document.Title : Path.GetFullPath(document.PathName);
            var transactions = new TakeoffTransactions(application, document);
            var defaults = new SharedDefaults(document, transactions);
            var cumulativeRun = previous ?? AvaQuantityRunStorage.Load(document);
            var cumulativeLvQuantities = new Lazy<Dictionary<string, (decimal Value, string Ordinal, string Unit, bool Consistent)>>(() => (cumulativeRun?.Records ?? [])
                .GroupBy(row => row.LvItemId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group =>
                {
                    var first = group.First();
                    return (group.Sum(row => row.Result), first.Ordinal, first.Unit,
                        group.All(row => row.Ordinal == first.Ordinal && row.Unit == first.Unit));
                }, StringComparer.Ordinal));
            var savedLv = new Lazy<(bool SameSource, Dictionary<string, LvEntry> ById)>(() =>
            {
                var savedTemplate = TemplateJson.Deserialize(cumulativeRun!.TemplateJson);
                string digest = template.LvCatalog.Source.Sha256;
                bool sameSource = digest is { Length: 64 } && digest.All(char.IsAsciiHexDigit)
                    && string.Equals(digest, savedTemplate.LvCatalog.Source.Sha256, StringComparison.OrdinalIgnoreCase);
                return (sameSource, savedTemplate.EffectiveLvEntries.ToDictionary(entry => entry.Id, StringComparer.Ordinal));
            });
            var currentLv = new Lazy<Dictionary<string, LvEntry>>(() => template.EffectiveLvEntries.ToDictionary(entry => entry.Id, StringComparer.Ordinal));
            var sourceRules = new Lazy<ILookup<string, (MappingRule Rule, QuantitySource Quantity)>>(() => template.Mappings
                .SelectMany(rule => rule.Positions.Where(position => position.Quantity != null)
                    .Select(position => (position.LvItemId, Rule: rule, Quantity: position.Quantity!)))
                .ToLookup(item => item.LvItemId, item => (item.Rule, item.Quantity), StringComparer.Ordinal));
            TakeoffValue ReadCumulativeLvQuantity(ParameterSource source, string requestedUnit)
            {
                if (!cumulativeLvQuantities.Value.TryGetValue(source.LvItemId, out var aggregate))
                {
                    string missing = cumulativeRun == null ? "In diesem Projekt ist noch kein Mengenlauf gespeichert."
                        : "Im letzten gespeicherten Mengenlauf fehlt eine Mengenzeile für diese Position.";
                    var rules = sourceRules.Value[source.LvItemId].ToArray();
                    string remedy = rules.Length > 0
                        ? "BGK-/Typzuordnung, Bedingungen und Berechnungsumfang der Quellposition prüfen."
                        : "Die Position ist in der aktuellen AVA-Vorlage keiner Mengenermittlung zugeordnet. Zuerst eine Zuordnung mit Mengenregel anlegen.";
                    string evidence = cumulativeRun == null ? "" : $"\nLetzter gespeicherter Lauf: {cumulativeRun.CreatedUtc:O}; Umfang: {cumulativeRun.ScopeDescription}.";
                    if (rules.Length > 0)
                    {
                        evidence += "\nZuordnungen der Quellposition in der aktuellen Vorlage:\n" + string.Join("\n", rules.Take(5).Select(item =>
                            $"Quellregel: BGK {item.Rule.BgkKey} / Typ {item.Rule.TypeNumber} – {TemplateValidator.DescribeConditions(item.Rule.Conditions)}; Menge: {item.Quantity}."));
                        if (rules.Length > 5) evidence += $"\nWeitere Zuordnungen: {rules.Length - 5}.";
                    }
                    throw new InvalidDataException($"Kumulierte LV-Menge [{source.Name}]: {missing} {remedy} "
                        + "Die Quellposition berechnen und im Ergebnis prüfen. Sobald ihre Menge im gespeicherten Lauf vorliegt, die abhängige Position erneut berechnen."
                        + evidence);
                }
                if (!savedLv.Value.SameSource || !savedLv.Value.ById.TryGetValue(source.LvItemId, out var saved)
                    || !currentLv.Value.TryGetValue(source.LvItemId, out var current) || saved.BoqId != current.BoqId
                    || saved.Ordinal != current.Ordinal || !saved.NumberParts.SequenceEqual(current.NumberParts, StringComparer.Ordinal)
                    || !aggregate.Consistent || aggregate.Ordinal != current.Ordinal || saved.Unit != current.Unit || aggregate.Unit != current.Unit)
                    throw new InvalidDataException($"Die LV-Position [{source.Name}] stimmt nicht mit der gespeicherten Position überein (Quell-LV, OZ oder Einheit). Zuerst ihre Menge mit dem aktuellen LV ermitteln und speichern.");
                if (source.Name != current.Ordinal || source.LvUnit != current.Unit)
                    throw new InvalidDataException($"Die gebundene LV-Position [{source.Name}] stimmt nicht mit der aktuellen Position [{current.Ordinal}] überein. Bitte die LV-Quelle in der Mengenregel neu auswählen.");
                return new(Number: UnitCatalog.Convert(aggregate.Value, aggregate.Unit, requestedUnit));
            }
            result = QuantityTakeoff.Calculate(template, RevitQuantityReader.Elements(document, template,
                (element, source, candidates) =>
                {
                    var type = document.GetElement(element.GetTypeId());
                    var key = AvaParameterChoiceStore.Key(documentIdentity, template.ProfileId,
                        type?.UniqueId ?? element.UniqueId, source);
                    var remembered = parameterChoices.FindAvailable(key, candidates);
                    if (remembered != null) return remembered;

                    var dialog = new ParameterChoiceWindow(source.Name, candidates);
                    var handle = application.MainWindowHandle;
                    if (handle != IntPtr.Zero) new System.Windows.Interop.WindowInteropHelper(dialog).Owner = handle;
                    if (dialog.ShowDialog() != true || dialog.SelectedIdentity == null)
                        throw new OperationCanceledException("Parameterauswahl abgebrochen.");
                    if (dialog.RememberSelection) parameterChoices.Remember(key, dialog.SelectedIdentity);
                    return dialog.SelectedIdentity;
                }, visibleOnly ? activeView.Id : null, incremental ? null : defaults.Initialize, scopedCandidates),
                skip =>
                {
                    if (!captureReport) fullSkips.Add(skip);
                    else reportSkips.Add(skip);
                }, issues.Add, null, captureReport ? reportRows.Add : null, ReadCumulativeLvQuantity);
            if (captureReport) warningContext = WarningContext(template);
            if (replacingRun) computedElementIds = AvaComputedElementStorage.Load(document);
            var context = templateDiagnostics + "\n\n" + ResultDiagnostics(result) + "\n\nUmfang: " + scopeDescription
                + "\nVerknüpfte Modelle werden nicht ausgewertet.";
            var replacesOldRows = scopedUpdate && previous != null
                && previous.Records.Any(row => addressedValues!.Contains(AvaQuantityRunFactory.ParseElementId(row)));
            if (result.Rows.Count == 0 && (!replacesOldRows || issues.Count > 0))
            {
                if (issues.Count > 0)
                {
                    var errorSummary = "Keine gültige Mengenzeile; ein vorhandener Lauf bleibt unverändert. " + IssueSummary(issues);
                    message = "Mengenermittlung abgebrochen. " + errorSummary;
                    if (!captureReport) ShowCalculationError(application, "Mengenermittlung abgebrochen", errorSummary, context, result, fullSkips, issues);
                    return Result.Failed;
                }
                message = "Keine Mengen ermittelt. Ein vorhandener Lauf bleibt unverändert."
                    + (result.SkippedTotal > 0 ? " " + ExclusionStatistics(result) : $" {result.Examined} Bauteil(e) geprüft.");
                if (!captureReport) ShowDiagnostic(DialogTitle, "Keine Mengen ermittelt", message, context + "\n" + SkipDiagnostics(result));
                // Revit would undo the ribbon command's committed defaults if it returned Cancelled.
                // A condition evaluating to the newly stored false/zero can legitimately emit no rows.
                return defaults.InitializedAny ? Result.Succeeded : Result.Cancelled;
            }
            var path = string.IsNullOrWhiteSpace(document.PathName) ? "" : Path.GetFullPath(document.PathName);
            var snapshots = RevitQuantityReader.ReadGroupingSnapshots(document, result.Rows.Select(row => row.ElementId));
            var runId = Guid.NewGuid();
            var created = DateTimeOffset.UtcNow;
            var run = (scopedUpdate
                ? AvaQuantityRunFactory.CreateUpdate(template, result, document.Title, path, scopeDescription, runId, created, snapshots)
                : AvaQuantityRunFactory.Create(template, result, document.Title, path, scopeDescription, runId, created, groupingSnapshots: snapshots))
                with { VisibleOnly = visibleOnly };
            if (scopedUpdate && previous != null) run = AvaQuantityRunFactory.Upsert(previous, run, addressedValues!);

            void EnsureCurrentRun()
            {
                var active = application.ActiveUIDocument;
                if (AvaIdlingSubscription.IsStopping || isCurrent?.Invoke() == false || active == null
                    || !document.IsValidObject || !document.Equals(active.Document)
                    || (visibleOnly && !activeView.Id.Equals(active.ActiveView.Id)) || document.IsReadOnly || document.IsModifiable)
                    throw new InvalidDataException("Das ursprüngliche Revit-Projekt oder die Ansicht ist nicht mehr zum Schreiben verfügbar. Bitte erneut versuchen.");
                var current = AvaQuantityRunStorage.Load(document);
                if ((previous == null) != (current == null) || (previous != null && current != null
                    && (previous.RunId != current.RunId || AvaQuantityRunCodec.Serialize(previous) != AvaQuantityRunCodec.Serialize(current))))
                    throw new InvalidDataException("Der gespeicherte Mengenlauf wurde während der Aktualisierung geändert. Bitte erneut versuchen.");
            }

            IReadOnlySet<long>? expectedComputed = computedElementIds;
            var clearedCount = 0;
            if (replacingRun)
            {
                EnsureCurrentRun();
                var invalidated = AvaQuantityRunFactory.ChangedCheckedElements(previous, run, computedElementIds!, addressedValues);
                if (invalidated.Count > 0)
                {
                    var clear = ConfirmClearChecked(invalidated.Count);
                    // The modal answer applies to the exact run and checked set used by the prompt.
                    EnsureCurrentRun();
                    if (!AvaComputedElementStorage.Load(document).SetEquals(computedElementIds!))
                        throw new InvalidDataException("Die Prüfmarkierungen wurden während der Berechnung geändert. Bitte erneut versuchen.");
                    if (clear)
                    {
                        expectedComputed = computedElementIds!.Where(id => !invalidated.Contains(id)).ToHashSet();
                        clearedCount = invalidated.Count;
                    }
                }
            }
            storageStatus = "Speicherung des neuen Mengenlaufs nicht durch Rücklesen bestätigt.";
            transactions.Commit("BIMassist AVA letzter Mengenermittlungslauf", () =>
            {
                AvaQuantityRunStorage.Save(document, run);
                if (clearedCount > 0) AvaComputedElementStorage.Save(document, expectedComputed!);
            });
            var persistedRun = AvaQuantityRunStorage.Load(document);
            if (persistedRun?.RunId != run.RunId || (replacingRun && AvaQuantityRunCodec.Serialize(persistedRun) != AvaQuantityRunCodec.Serialize(run)))
                throw new InvalidDataException("Der gerade gespeicherte Mengenermittlungslauf konnte nicht zurückgelesen werden.");
            if (expectedComputed != null)
            {
                var persistedComputed = AvaComputedElementStorage.Load(document);
                if (!persistedComputed.SetEquals(expectedComputed))
                    throw new InvalidDataException("Die Prüfmarkierungen konnten nach dem Speichern nicht bestätigt werden.");
                computedElementIds = persistedComputed;
            }
            storageStatus = $"Neuer Mengenlauf im Revit-Projekt bestätigt (Lauf-ID {persistedRun.RunId}). Dies bestätigt kein Speichern der RVT-Datei.";
            if (clearedCount > 0) storageStatus += $" Prüfmarkierungen für {clearedCount} Revit-Element(e) zurückgesetzt.";
            if (!captureReport) warningContext = WarningContext(template);
            if (computedElementIds != null) presentComputed?.Invoke(computedElementIds);
            if (present != null) present(persistedRun);
            else AvaQuantityRunWindowHost.Show(application, document, persistedRun);

            if (warningContext != null) context += "\n\n" + warningContext;
            if (issues.Count > 0)
            {
                var summary = $"{result.Rows.Count} gültige {(result.Rows.Count == 1 ? "Mengenzeile" : "Mengenzeilen")} angezeigt und gespeichert. "
                    + IssueSummary(issues);
                if (captureReport || result.SkippedTotal > 0)
                    message = $"Teilergebnis: {result.Rows.Count} Mengenzeile(n), {issues.Count} Fehler."
                        + (result.SkippedTotal > 0 ? " " + ExclusionStatistics(result) : "");
                if (!captureReport) ShowCalculationError(application, "Mengenermittlung – Teilergebnis", summary, context, result, fullSkips, issues);
            }
            else if (warningContext != null || result.SkippedTotal > 0)
            {
                message = $"{result.Rows.Count} {(result.Rows.Count == 1 ? "Mengenzeile ermittelt" : "Mengenzeilen ermittelt")}.";
                if (result.SkippedTotal > 0)
                    message += " " + ExclusionStatistics(result);
                if (warningContext != null) message += " Vorlagenhinweise vorhanden; Vorlage prüfen.";
                if (!captureReport) ShowDiagnostic(DialogTitle, warningContext != null ? "Berechnung mit Vorlagenhinweisen" : "Berechnungsstatistik",
                    message, context + "\n" + SkipDiagnostics(result));
            }
            if (scopedUpdate)
                message = $"Mengen aktualisiert: {addressed!.Length} Revit-ID(s), {result.Rows.Count} neue Mengenzeile(n) für diesen Umfang, {persistedRun.Records.Count} insgesamt gespeichert."
                    + (issues.Count > 0 ? " " + IssueSummary(issues) : "");
            else if (rebuild)
                message = rebuildReason + " " + (string.IsNullOrEmpty(message) ? $"{persistedRun.Records.Count} Mengenzeile(n) gespeichert." : message);
            return Result.Succeeded;
        }
        catch (OperationCanceledException ex)
        {
            if (captureReport) message = "Neuberechnung abgebrochen. " + ex.Message;
            return Result.Cancelled;
        }
        catch (UnfinishedTakeoffTransactionException ex)
        {
            // No further model reads/writes or modal choice UI while Revit resolves the transaction.
            message = ex.Message;
            attemptFailure = ex.ToString();
            return Result.Failed;
        }
        catch (Exception ex)
        {
            message = "Mengenermittlung fehlgeschlagen. Ursache: " + ConciseText(ex.Message, 130);
            attemptFailure = ex.ToString();
            var context = ex + (templateDiagnostics == null
                ? (selectedTemplatePath == null ? "" : "\n\nVorlage: " + selectedTemplatePath)
                : "\n\n" + templateDiagnostics)
                + (scopeDescription == null ? "" : "\n\nUmfang: " + scopeDescription)
                + (result == null ? "" : "\n\n" + ResultDiagnostics(result));
            if (!captureReport) ShowCalculationError(application, "Berechnung fehlgeschlagen", message, context, result, fullSkips, issues);
            return Result.Failed;
        }
        finally
        {
            if (captureReport)
            {
                var context = string.Join("\n\n", new[] { templateDiagnostics, warningContext,
                    previousTemplateFailure == attemptFailure || previousTemplateFailure == null ? null
                        : "Vorherige Vorlagenauswahl nicht verwendbar:\n" + previousTemplateFailure }.OfType<string>());
                report = new AvaQuantityAttemptReport(string.IsNullOrWhiteSpace(message)
                        ? $"{reportRows.Count} Mengenzeile(n) ermittelt." : message,
                    attemptedAt, storageStatus ?? "Dieser Versuch hat keinen neuen Mengenlauf gespeichert.",
                    projectTitle, projectPath, scopeDescription ?? (requestedVisibleOnly == true ? "aktive Ansicht (angefordert)" : "gesamtes Hauptmodell (angefordert)"),
                    selectedTemplatePath, context, template, result, reportRows, reportSkips, issues, attemptFailure,
                    computedElementIds);
            }
        }
    }

    private static bool ConfirmClearChecked(int count) => new TaskDialog(DialogTitle)
    {
        MainInstruction = "Prüfmarkierungen für geänderte Mengen zurücksetzen?",
        MainContent = $"Für {count} Revit-Element(e) mit Prüfmarkierung haben sich Ergebnisdaten geändert.\n\n"
            + "Ja: Die Markierung wird für alle Zeilen dieser Elemente zurückgesetzt.\n"
            + "Nein: Die neuen Mengen werden gespeichert, die Markierungen bleiben erhalten.\n\n"
            + "Unveränderte und nicht betroffene Elemente behalten ihre Markierung.",
        CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
        DefaultButton = TaskDialogResult.No
    }.Show() == TaskDialogResult.Yes;

    private sealed class SharedDefaults(Document document, TakeoffTransactions transactions)
    {
        private readonly Dictionary<(long Owner, Guid Guid), InvalidDataException?> attempts = new();
        internal bool InitializedAny { get; private set; }

        internal Parameter Initialize(RevitQuantityReader.SharedDefaultTarget target, Parameter current)
        {
            var key = (target.OwnerId.Value, target.Guid);
            var attempted = attempts.TryGetValue(key, out var failure);
            if (failure != null) throw failure;
            try
            {
                if (current.HasValue) return current;
                if (attempted)
                    throw new InvalidDataException("Der bestätigte Parameterwert ist nicht mehr verfügbar; keine erneute Initialisierung in diesem Lauf.");
                if (current.IsReadOnly) throw new InvalidDataException("Der Revit-Parameter ist schreibgeschützt.");
                var parameter = target.Resolve(document);
                if (parameter.HasValue) return parameter;
                var wroteDefault = false;
                transactions.Commit("BIMassist AVA Parameter initialisieren: " + target.Name, () =>
                {
                    var targetParameter = target.Resolve(document);
                    // Recheck identity, writeability and HasValue inside the transaction, never overwrite a value.
                    if (targetParameter.HasValue) return;
                    if (targetParameter.IsReadOnly) throw new InvalidDataException("Der Revit-Parameter ist schreibgeschützt.");
                    bool changed = target.Storage switch
                    {
                        StorageType.Integer => targetParameter.Set(0),
                        StorageType.Double => targetParameter.Set(0d),
                        _ => throw new InvalidDataException("Nicht unterstützter Parameterspeicher.")
                    };
                    if (!changed || !HasDefault(targetParameter, target.Storage))
                        throw new InvalidDataException("Revit hat den Standardwert beim Schreiben nicht bestätigt.");
                    wroteDefault = true;
                }, rejectRevitFailures: true);
                var persisted = target.Resolve(document);
                if (wroteDefault && !HasDefault(persisted, target.Storage))
                    throw new InvalidDataException("Der Standardwert konnte nach Commit nicht zurückgelesen werden.");
                if (wroteDefault)
                {
                    attempts.Add(key, null);
                    InitializedAny = true;
                }
                return persisted;
            }
            catch (Exception ex) when (ex is not UnfinishedTakeoffTransactionException
                and not (OutOfMemoryException or StackOverflowException or AccessViolationException))
            {
                var issue = new InvalidDataException("Initialisierung des gemeinsam genutzten Parameters „" + target.Name
                    + "“ am Revit-Element " + target.OwnerId.Value + " (GUID " + target.Guid + ") nicht bestätigt: " + ex.Message, ex);
                attempts[key] = issue;
                throw issue;
            }
        }

        private static bool HasDefault(Parameter parameter, StorageType storage) => parameter.HasValue
            && (storage == StorageType.Integer ? parameter.AsInteger() == 0 : parameter.AsDouble() == 0d);
    }

    private sealed class UnfinishedTakeoffTransactionException(string transactionName) : InvalidOperationException(
        "Revit-Transaktion noch nicht bestätigt: " + transactionName
        + ". Dieser Lauf wird nicht angezeigt; nach Abschluss der Revit-Fehlerbehandlung erneut berechnen.");

    private sealed class TakeoffTransactions(UIApplication application, Document document)
    {
        private Transaction? current;
        private UnfinishedTakeoffTransactionException? deferredError;
        private bool executing;
        private AvaIdlingSubscription? idling;

        internal void Commit(string name, Action change, bool rejectRevitFailures = false)
        {
            if (!document.IsValidObject || document.IsLinked || document.IsFamilyDocument
                || application.ActiveUIDocument?.Document.Equals(document) != true
                || document.IsReadOnly || document.IsModifiable)
                throw new InvalidOperationException("Das aktive Revit-Hauptmodell ist für diese Änderung nicht verfügbar.");
            // Subscribe in the valid API callback before taking ownership of any transaction.
            idling ??= new(application, OnIdling);
            executing = true;
            try
            {
                current = new Transaction(document, name);
                if (current.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit konnte die Transaktion nicht starten: " + name);
                var options = current.GetFailureHandlingOptions().SetForcedModalHandling(true);
                var failures = rejectRevitFailures ? new RejectParameterFailures() : null;
                if (failures != null)
                    options.SetFailuresPreprocessor(failures).SetClearAfterRollback(true);
                current.SetFailureHandlingOptions(options);
                change();
                var committed = current.Commit();
                if (committed != TransactionStatus.Committed || current.GetStatus() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Die Transaktion wurde nicht im Revit-Projekt bestätigt: " + name
                        + " (" + committed + "). " + failures?.Reason);
            }
            finally
            {
                try
                {
                    if (!ReleaseTerminalTransaction())
                    {
                        deferredError = new UnfinishedTakeoffTransactionException(name);
                        throw deferredError;
                    }
                    TryUnsubscribe();
                }
                finally { executing = false; }
            }
        }

        private bool ReleaseTerminalTransaction()
        {
            if (current == null) return true;
            if (AvaIdlingSubscription.IsStopping) return false;
            var transaction = current;
            try
            {
                var status = transaction.GetStatus();
                if (status == TransactionStatus.Started)
                {
                    transaction.RollBack();
                    status = transaction.GetStatus();
                }
                if (status is not (TransactionStatus.Committed or TransactionStatus.RolledBack or TransactionStatus.Uninitialized))
                    return false;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError("AVA Revit transaction recovery: " + ex);
                return false;
            }
            current = null;
            try { transaction.Dispose(); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceError("AVA Revit transaction cleanup: " + ex); }
            return true;
        }

        private void OnIdling(object? sender, IdlingEventArgs args)
        {
            if (executing) return;
            executing = true;
            try
            {
                if (!ReleaseTerminalTransaction()) return;
                TryUnsubscribe();
                var error = deferredError;
                deferredError = null;
                if (error != null) TaskDialog.Show(DialogTitle, error.Message);
            }
            finally { executing = false; }
        }

        private void TryUnsubscribe()
        {
            // Event cleanup must not overwrite an already confirmed transaction outcome.
            if (!AvaIdlingSubscription.IsStopping && idling?.TryDetach() == true) idling = null;
        }
    }

    // Never use Revit's failure resolution to make unrelated model changes for a default value.
    private sealed class RejectParameterFailures : IFailuresPreprocessor
    {
        internal string? Reason { get; private set; }

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            var failures = accessor.GetFailureMessages();
            if (failures.Count == 0) return FailureProcessingResult.Continue;
            Reason = string.Join("; ", failures.Take(3).Select(failure => failure.GetDescriptionText()));
            return FailureProcessingResult.ProceedWithRollBack;
        }
    }

    private static string ResultDiagnostics(TakeoffResult result) =>
        "Untersuchte Modellelemente: " + result.Examined + " (verschiedene ElementIDs)"
        + "\nMit passender BGK-/Typzuordnung: " + result.MatchedElements + " (vor Bedingungsprüfung)"
        + "\nElemente mit Mengenzeile: " + result.MeasuredElements + " (verschiedene ElementIDs)"
        + "\nErmittelte Mengenzeilen: " + result.Rows.Count
        + "\nElemente ohne Mengenzeile: " + (result.Examined - result.MeasuredElements)
        + "\nOhne vollständige BGK-/Typkennzeichnung: " + result.Unmarked
        + "\nOhne passende BGK-/Typzuordnung: " + result.Unmapped
        + "\nOhne erfüllte Bedingung: " + result.ConditionExcludedElements
        + "\nEin Element kann mehrere Mengenzeilen erzeugen (mehrere Regeln/LV-Positionen); Mengenzeilen sind keine Elementanzahl.";

    private static string ExclusionStatistics(TakeoffResult result) =>
        $"BGK-Statistik: {result.Unmarked} ohne vollständige BGK-/Typkennzeichnung, {result.Unmapped} ohne passende BGK-/Typzuordnung."
        + (result.ConditionExcludedElements > 0 ? $" {result.ConditionExcludedElements} ohne erfüllte Bedingung." : "");

    private static string SkipDiagnostics(TakeoffResult result) =>
        "Elemente ohne Mengenzeile – Diagnosedetails: " + result.Skipped.Count + " von " + result.SkippedTotal
        + " (maximal 100):\n" + string.Join("\n", result.Skipped.Select(skip => skip.Message))
        + (result.SkippedTotal > result.Skipped.Count
            ? "\n" + (result.SkippedTotal - result.Skipped.Count) + " weitere Elemente ohne Mengenzeile nicht angezeigt." : "");

    private static string TemplateDiagnostics(AvaTemplate template, string? path, string provenance) =>
        "Vorlage (" + provenance + "): " + template.Name + " (" + template.Version + ")\n"
        + (path ?? "Keine Vorlagendatei gespeichert") + "\nBGK-Quelle: " + template.BgkIdentification
        + "\nTyp-Quelle: " + template.TypeIdentification + "\nKeine automatische Typ-/Instanz-Ausweichsuche.";

    private static string? WarningContext(AvaTemplate template)
    {
        var warnings = TemplateValidator.Validate(template).Where(d => d.Severity == DiagnosticSeverity.Warning).ToList();
        return warnings.Count == 0 ? null : $"Vorlagenhinweise ({warnings.Count}; gesamte Vorlage; keine zusätzlichen Modellelemente):\n"
            + string.Join("\n", warnings);
    }

    private static string IssueSummary(IReadOnlyList<TakeoffIssue> issues)
    {
        var elementCount = issues.Select(issue => issue.ElementId).Distinct(StringComparer.Ordinal).Count();
        return $"{issues.Count} Fehler in {elementCount} {(elementCount == 1 ? "Element" : "Elementen")}. Ursache: "
            + ConciseCause(issues[0]);
    }

    private static void ShowCalculationError(UIApplication application, string instruction, string summary, string context,
        TakeoffResult? result, IReadOnlyList<TakeoffSkip> fullSkips, IReadOnlyList<TakeoffIssue> issues)
    {
        var details = context + (result is { SkippedTotal: > 0 } ? "\n\n" + SkipDiagnostics(result) : "");
        if (issues.Count > 0)
        {
            details += $"\n\nFehlerdetails (erste {Math.Min(ErrorLimit, issues.Count)} von {issues.Count}, maximal {ErrorLimit}):\n"
                + string.Join("\n\n", issues.Take(ErrorLimit).Select(issue => issue.Message))
                + (issues.Count > ErrorLimit ? $"\n{issues.Count - ErrorLimit} weitere Fehler nicht angezeigt." : "");
        }
        var dialog = new TaskDialog(DialogTitle)
        {
            MainInstruction = instruction,
            MainContent = summary,
            ExpandedContent = details,
            CommonButtons = TaskDialogCommonButtons.Close
        };
        dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Fehlerdetails speichern …");
        if (dialog.Show() != TaskDialogResult.CommandLink1) return;

        IEnumerable<string> Report()
        {
            yield return instruction;
            yield return summary;
            yield return "\n" + context;
            yield return $"\nFehlerdetails ({issues.Count}):";
            foreach (var issue in issues) yield return issue.Message + "\n";
            yield return $"\nElemente ohne Mengenzeile – Diagnosedetails ({fullSkips.Count}):";
            foreach (var skip in fullSkips) yield return skip.Message;
        }
        SaveErrorReport(application, Report());
    }

    private static void SaveErrorReport(UIApplication application, IEnumerable<string> report)
    {
        try
        {
            var picker = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Fehlerdetails der Mengenermittlung speichern", Filter = "Textdatei (*.txt)|*.txt",
                DefaultExt = ".txt", FileName = "Mengenermittlung-Fehlerdetails.txt", FilterIndex = 1,
                AddExtension = true, CheckPathExists = true, CreateTestFile = false, OverwritePrompt = false
            };
            if (ShowFileDialog(picker, application) != true) return;
            var path = picker.FileName;
            if (!string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Für Fehlerdetails einen Dateinamen mit der Erweiterung .txt wählen.");
            var activePath = application.ActiveUIDocument?.Document.PathName;
            var workspace = new AvaWorkspace();
            var protectedPaths = AvaExportDestination.UserSettingsPaths().Append(activePath).Append(workspace.LastTemplatePath);
            var destination = AvaExportDestination.Choose(path, protectedPaths, target =>
            {
                var confirmation = new TaskDialog("AVA – Fehlerbericht ersetzen?")
                {
                    MainInstruction = "Vorhandene Datei ersetzen?",
                    MainContent = target,
                    CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                    DefaultButton = TaskDialogResult.No
                };
                return confirmation.Show() == TaskDialogResult.Yes;
            });
            if (destination == null) return;
            destination.Save(path, temporary =>
            {
                using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                foreach (var line in report) writer.WriteLine(line);
            });
        }
        catch (Exception ex)
        {
            TaskDialog.Show(DialogTitle, "Fehlerdetails konnten nicht gespeichert werden. Wählen Sie einen neuen Dateinamen.\n\n" + ex.Message);
        }
    }

    private static string ConciseCause(TakeoffIssue issue)
    {
        var lines = issue.Message.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var detail = lines.Length > 1 ? lines[1] : lines[0];
        if (detail.StartsWith("Parameter ", StringComparison.Ordinal))
        {
            var parameter = detail["Parameter ".Length..].Split(" | ", 2, StringSplitOptions.None)[0];
            if (parameter.Length > 42) parameter = parameter[..41] + "…";
            if (detail.Contains("nicht vorhanden", StringComparison.Ordinal)) return $"Parameter „{parameter}“ fehlt im gewählten Geltungsbereich.";
            if (detail.Contains("mehrdeutig", StringComparison.Ordinal)) return $"Parameter „{parameter}“ ist im gewählten Geltungsbereich nicht eindeutig.";
            if (detail.Contains("keinen Wert", StringComparison.Ordinal) || detail.Contains("kein Wert", StringComparison.Ordinal))
                return $"Parameter „{parameter}“ enthält keinen verwendbaren Wert.";
        }
        return ConciseText(detail, 110);
    }

    private static string ConciseText(string text, int maxLength)
    {
        var endOfSentence = text.IndexOf(". ", StringComparison.Ordinal);
        var firstSentence = (endOfSentence < 0 ? text : text[..(endOfSentence + 1)]).Trim();
        return firstSentence.Length <= maxLength ? firstSentence : firstSentence[..(maxLength - 1)] + "…";
    }

    private static void ShowDiagnostic(string title, string instruction, string summary, string details)
    {
        var dialog = new TaskDialog(title)
        {
            MainInstruction = instruction,
            MainContent = summary,
            ExpandedContent = details
        };
        dialog.Show();
    }

    // Mirror WpfOwner's Revit HWND ownership without showing a second window.
    // WPF CommonDialog accepts a Window, not an arbitrary external HWND.
    private static bool? ShowFileDialog(Microsoft.Win32.CommonDialog dialog, UIApplication application)
    {
        var handle = application.MainWindowHandle;
        if (handle == IntPtr.Zero) return dialog.ShowDialog();
        var owner = new System.Windows.Window();
        try
        {
            var interop = new System.Windows.Interop.WindowInteropHelper(owner) { Owner = handle };
            // An unshown Window has no HWND yet; CommonDialog needs its HWND, not the Owner property.
            interop.EnsureHandle();
            return dialog.ShowDialog(owner);
        }
        finally { owner.Close(); }
    }
}
