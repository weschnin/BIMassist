using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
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
        return ExecuteCore(commandData.Application, null, null, out _);
    }

    // The ExternalEvent callback has no Revit command error dialog; retain the summary for its window status.
    internal static Result Recalculate(UIApplication application, bool visibleOnly, Action<AvaQuantityRun> present, out string message)
        => ExecuteCore(application, visibleOnly, present, out message);

    // A supplied scope requests a fresh calculation; only ribbon execution reopens the saved run.
    private static Result ExecuteCore(UIApplication application, bool? requestedVisibleOnly, Action<AvaQuantityRun>? present, out string message)
    {
        message = "";
        string? scopeDescription = null;
        string? selectedTemplatePath = null;
        string? templateDiagnostics = null;
        TakeoffResult? result = null;
        var fullSkips = new List<TakeoffSkip>();
        var issues = new List<TakeoffIssue>();
        try
        {
            if (requestedVisibleOnly.HasValue && present == null) throw new ArgumentNullException(nameof(present));
            var uiDocument = application.ActiveUIDocument;
            if (uiDocument == null) throw new InvalidDataException("Zuerst ein Revit-Projekt öffnen.");
            var document = uiDocument.Document;
            if (document.IsFamilyDocument) throw new InvalidDataException("Mengenermittlung steht nur in einem Projekt, nicht im Familieneditor, zur Verfügung.");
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
            AvaTemplate? template = null;
            if (workspace.HasRememberedTemplate)
            {
                try { template = workspace.LoadLast(); }
                catch (InvalidDataException ex)
                {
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
                if (ShowFileDialog(choose, application) != true) return Result.Cancelled;
                selectedTemplatePath = choose.FileName;
                template = TemplateJson.Load(selectedTemplatePath); TemplateEditor.EnsureValid(template);
                workspace.Remember(selectedTemplatePath);
            }
            templateDiagnostics = TemplateDiagnostics(template, workspace);
            var parameterChoices = new AvaParameterChoiceStore();
            var activeView = uiDocument.ActiveView;
            var visibleOnly = requestedVisibleOnly ?? AvaQuantityViewSettingsStorage.Load(document)?.VisibleOnly ?? false;
            scopeDescription = visibleOnly
                ? "Revit-Ansichtssichtbarkeit in „" + activeView.Name + "“ (dauerhaft in Ansicht oder Kategorie sowie temporär ausgeblendete Elemente ausgeschlossen; Zoom-/Pan-Bildausschnitt nicht maßgeblich; Elemente außerhalb des Zuschneidebereichs können dennoch enthalten sein; keine pixelgenaue Sichtbarkeits- oder Verdeckungsprüfung)"
                : "alle Modellelement-Instanzen im aktuellen Hauptmodell";
            var documentIdentity = string.IsNullOrWhiteSpace(document.PathName)
                ? "unsaved:" + document.Title : Path.GetFullPath(document.PathName);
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
                }, visibleOnly ? activeView.Id : null), fullSkips.Add, issues.Add);
            var context = templateDiagnostics + "\n\n" + ResultDiagnostics(result) + "\n\nUmfang: " + scopeDescription
                + "\nVerknüpfte Modelle werden nicht ausgewertet.";
            if (result.Rows.Count == 0)
            {
                if (issues.Count > 0)
                {
                    var errorSummary = "Keine gültige Mengenzeile; ein vorhandener Lauf bleibt unverändert. " + IssueSummary(issues);
                    message = "Mengenermittlung abgebrochen. " + errorSummary;
                    ShowCalculationError(application, "Mengenermittlung abgebrochen", errorSummary, context, result, fullSkips, issues);
                    return Result.Failed;
                }
                var summary = $"Keine Mengen ermittelt. {result.Examined} Bauteil(e) geprüft. Prüfen Sie BGK-/Typkennzeichnung, Zuordnung und Bedingungen.";
                ShowDiagnostic(DialogTitle, "Keine Mengen ermittelt", summary, context + "\n" + SkipDiagnostics(result));
                return Result.Cancelled;
            }
            var run = AvaQuantityRunFactory.Create(template, result, document.Title,
                string.IsNullOrWhiteSpace(document.PathName) ? "" : Path.GetFullPath(document.PathName),
                scopeDescription, Guid.NewGuid(), DateTimeOffset.UtcNow,
                groupingSnapshots: RevitQuantityReader.ReadGroupingSnapshots(document, result.Rows.Select(row => row.ElementId)))
                with { VisibleOnly = visibleOnly };
            using (var storageTransaction = new Transaction(document, "BIMassist AVA letzter Mengenermittlungslauf"))
            {
                if (storageTransaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Die Transaktion zum Speichern des letzten Mengenermittlungslaufs konnte nicht gestartet werden.");
                // Resolve failures before Commit returns; do not leave a modeless Pending transaction.
                storageTransaction.SetFailureHandlingOptions(storageTransaction.GetFailureHandlingOptions().SetForcedModalHandling(true));
                AvaQuantityRunStorage.Save(document, run);
                if (storageTransaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Der letzte Mengenermittlungslauf wurde nicht im Revit-Projekt bestätigt.");
            }
            var persistedRun = AvaQuantityRunStorage.Load(document);
            if (persistedRun?.RunId != run.RunId)
                throw new InvalidDataException("Der gerade gespeicherte Mengenermittlungslauf konnte nicht zurückgelesen werden.");
            var warnings = TemplateValidator.Validate(template).Where(d => d.Severity == DiagnosticSeverity.Warning).ToList();
            if (present != null) present(persistedRun);
            else AvaQuantityRunWindowHost.Show(application, document, persistedRun);

            if (warnings.Count > 0)
            {
                context += "\n\nVorlagenhinweise (gesamte Vorlage; keine zusätzlichen Modellelemente):\n"
                    + string.Join("\n", warnings);
            }
            if (issues.Count > 0)
            {
                var summary = $"{result.Rows.Count} gültige {(result.Rows.Count == 1 ? "Mengenzeile" : "Mengenzeilen")} angezeigt und gespeichert. "
                    + IssueSummary(issues);
                ShowCalculationError(application, "Mengenermittlung – Teilergebnis", summary, context, result, fullSkips, issues);
            }
            else if (warnings.Count > 0 || result.Skipped.Count > 0)
            {
                var summary = "Berechnung abgeschlossen";
                if (result.SkippedTotal > 0)
                    summary += $": {result.SkippedTotal} Element(e) ohne Mengenzeile. Prüfen Sie BGK-/Typkennzeichnung, Zuordnung oder Bedingungen.";
                if (warnings.Count > 0)
                    summary += $" {warnings.Count} Vorlagenhinweis(e); Vorlage prüfen.";
                ShowDiagnostic("AVA – Mengenermittlung Hinweise", "Berechnung mit Hinweisen", summary, context + "\n" + SkipDiagnostics(result));
            }
            return Result.Succeeded;
        }
        catch (OperationCanceledException)
        {
            return Result.Cancelled;
        }
        catch (Exception ex)
        {
            message = "Mengenermittlung fehlgeschlagen. Ursache: " + ConciseText(ex.Message, 130);
            var context = ex + (templateDiagnostics == null
                ? (selectedTemplatePath == null ? "" : "\n\nVorlage: " + selectedTemplatePath)
                : "\n\n" + templateDiagnostics)
                + (scopeDescription == null ? "" : "\n\nUmfang: " + scopeDescription)
                + (result == null ? "" : "\n\n" + ResultDiagnostics(result));
            ShowCalculationError(application, "Berechnung fehlgeschlagen", message, context, result, fullSkips, issues);
            return Result.Failed;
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
        + "\nEin Element kann mehrere Mengenzeilen erzeugen (mehrere Regeln/LV-Positionen); Mengenzeilen sind keine Elementanzahl.";

    private static string SkipDiagnostics(TakeoffResult result) =>
        "Elemente ohne Mengenzeile – Diagnosedetails: " + result.Skipped.Count + " von " + result.SkippedTotal
        + " (maximal 100):\n" + string.Join("\n", result.Skipped.Select(skip => skip.Message))
        + (result.SkippedTotal > result.Skipped.Count
            ? "\n" + (result.SkippedTotal - result.Skipped.Count) + " weitere Elemente ohne Mengenzeile nicht angezeigt." : "");

    private static string TemplateDiagnostics(AvaTemplate template, AvaWorkspace workspace) =>
        "Vorlage (benutzerweit zuletzt gewählt, nicht projektgebunden): " + template.Name + " (" + template.Version + ")\n"
        + workspace.LastTemplatePath + "\nBGK-Quelle: " + template.BgkIdentification
        + "\nTyp-Quelle: " + template.TypeIdentification + "\nKeine automatische Typ-/Instanz-Ausweichsuche.";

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
            AvaExportDestination.NewFile(path).Save(path, temporary =>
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
