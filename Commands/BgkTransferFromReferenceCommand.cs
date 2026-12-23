using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Core;
using BIMassist.Ava.Revit;
using BIMassist.Core;

namespace BIMassist.Commands;

/// <summary>Shared API-context workflow for exact family/type BGK transfer.</summary>
internal static class BgkReferenceImportWorkflow
{
    internal static Result Run(UIApplication uiapp, Document? targetDocument, BgkReferenceImportWriter writer, ref string message,
        Func<UIApplication, IReadOnlyList<Document>, Document?>? selectReference = null,
        Func<string?>? selectReport = null, Func<bool>? isCurrent = null, Action<string>? report = null,
        Action<BgkReferenceTransferReport, Result>? present = null)
    {
        var attemptedAt = DateTimeOffset.UtcNow;
        string? targetLabel = null, targetPath = null, referenceLabel = null, referencePath = null;
        (long TypeId, BgkTransferDecision Decision)[] rows = [];
        void Present(Result result, string summary, bool verified = false, string? reason = null)
        {
            if (present == null || isCurrent?.Invoke() == false) return;
            try { present(Snapshot(summary, verified, reason), result); }
            catch (Exception ex) { report?.Invoke("BGK-Ergebnisbericht konnte nicht angezeigt werden: " + ex.Message); }
        }
        BgkReferenceTransferReport Snapshot(string summary, bool verified, string? reason = null) =>
            new(summary, attemptedAt, targetLabel, targetPath, referenceLabel, referencePath, rows, verified, reason);
        try
        {
            var activeDocument = uiapp.ActiveUIDocument?.Document
                ?? throw new InvalidOperationException("Zuerst ein Revit-Projekt öffnen.");
            if (targetDocument == null || !targetDocument.IsValidObject || !targetDocument.Equals(activeDocument))
                throw new InvalidOperationException("Das Projekt wurde seit dem Klick gewechselt oder geschlossen. Bitte erneut auslösen.");
            if (activeDocument.IsFamilyDocument)
                throw new InvalidOperationException("Die BGK-Übernahme ist nur in einem Revit-Projekt verfügbar.");
            targetLabel = DocumentLabel(activeDocument); targetPath = activeDocument.PathName;
            var references = References(uiapp, activeDocument);
            if (references.Length == 0)
                throw new InvalidOperationException("Es ist kein weiteres geöffnetes Projekt als Referenz verfügbar.");
            var reference = selectReference?.Invoke(uiapp, references);
            if (reference == null || isCurrent?.Invoke() == false) return Result.Cancelled;
            if (!reference.IsValidObject || reference.IsFamilyDocument || !references.Contains(reference))
                throw new InvalidOperationException("Das Referenzprojekt wurde geschlossen oder ist nicht mehr verfügbar.");
            referenceLabel = DocumentLabel(reference); referencePath = reference.PathName;

            var (targetTypes, plan) = PreparePlan(activeDocument, reference);
            var targetKeys = targetTypes.Select(type => (type.Id.Value, type.UniqueId)).ToArray();
            rows = targetTypes.Zip(plan, (type, decision) => (type.Id.Value, decision)).ToArray();
            var location = "Referenz: " + referenceLabel + "\nAktives Projekt: " + targetLabel + "\n\n";
            var hasChanges = plan.Any(entry => entry.Status == BgkTransferStatus.Copy);
            bool verified = false;
            void ShowResult()
            {
                if (isCurrent?.Invoke() == false) return;
                var summary = hasChanges ? "Geänderte BGK-Typwerte wurden übernommen und rückgelesen."
                    : "Keine BGK-Typwerte geändert.";
                if (present != null)
                {
                    Present(Result.Succeeded, summary, verified);
                    return;
                }
                var resultDialog = new TaskDialog(hasChanges ? "BGK-Übernahme abgeschlossen" : "BGK-Abgleich")
                {
                    MainInstruction = summary,
                    MainContent = location + Summary(plan, preview: false),
                    CommonButtons = TaskDialogCommonButtons.Ok
                };
                resultDialog.Show();
                if (isCurrent?.Invoke() == false) return;
                var reportDialog = new TaskDialog("BGK-Ergebnisbericht")
                {
                    MainInstruction = "Vollständigen BGK-Ergebnisbericht als Textdatei speichern?",
                    MainContent = "Der Bericht enthält geprüfte Änderungen, unveränderte Typen und Gründe für nicht übernommene Typen.",
                    CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                    DefaultButton = TaskDialogResult.No
                };
                if (reportDialog.Show() == TaskDialogResult.Yes && isCurrent?.Invoke() != false)
                {
                    try { SaveLegacyReport(Snapshot(summary, verified), selectReport ?? ChooseReportPath, isCurrent); }
                    catch (Exception ex)
                    {
                        if (isCurrent?.Invoke() != false) TaskDialog.Show("Bericht konnte nicht gespeichert werden", ex.Message);
                    }
                }
            }
            if (!hasChanges)
            {
                ShowResult();
                if (isCurrent?.Invoke() == false) return Result.Cancelled;
                report?.Invoke("BGK-Abgleich abgeschlossen. Keine BGK-Typwerte geändert.");
                return Result.Succeeded;
            }

            var confirm = new TaskDialog("BGK aus Referenzprojekt übernehmen")
            {
                MainInstruction = "BGK-Werte aus dem Referenzprojekt übernehmen?",
                MainContent = location + Summary(plan, preview: true)
                    + "\n\nAbgleich: exakter, eindeutiger Familienname + Typname platzierter geometrischer Elemente."
                    + "\nÜbernommen werden abweichende, nicht leere Werte für Baugruppencode, Typnummer und Beschreibung."
                    + "\nDie Werte gelten für alle Instanzen des jeweiligen Typs. Das Referenzprojekt bleibt unverändert.",
                CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                DefaultButton = TaskDialogResult.No
            };
            if (confirm.Show() != TaskDialogResult.Yes)
            {
                Present(Result.Cancelled, "BGK-Übernahme abgebrochen.", reason: "Die Übernahme wurde nicht bestätigt. Keine Werte wurden geschrieben.");
                return Result.Cancelled;
            }
            if (isCurrent?.Invoke() == false || !activeDocument.IsValidObject || !activeDocument.Equals(uiapp.ActiveUIDocument?.Document))
                throw new InvalidOperationException("Das Projekt wurde während der Bestätigung gewechselt oder geschlossen. Bitte erneut auslösen.");
            if (!reference.IsValidObject)
                throw new InvalidOperationException("Das Referenzprojekt wurde während der Bestätigung geschlossen. Bitte erneut auslösen.");
            var (currentTypes, currentPlan) = PreparePlan(activeDocument, reference);
            if (!targetKeys.SequenceEqual(currentTypes.Select(type => (type.Id.Value, type.UniqueId)))
                || plan.Count != currentPlan.Count
                || !plan.Zip(currentPlan).All(pair => pair.First.Target == pair.Second.Target
                    && pair.First.Status == pair.Second.Status && pair.First.BlockedField == pair.Second.BlockedField
                    && pair.First.Updates.SequenceEqual(pair.Second.Updates)))
                throw new InvalidOperationException("Geometrische Typen oder BGK-Werte wurden während der Bestätigung geändert. Bitte erneut abgleichen.");

            writer.Committed = () => { verified = true; ShowResult(); };
            writer.Write(activeDocument, currentTypes, currentPlan);
            if (verified) return Result.Succeeded;
            if (!AvaIdlingSubscription.IsStopping)
                writer.Unconfirmed = error => Present(Result.Failed, "BGK-Übernahme nicht bestätigt.", reason: error);
            message = "BGK-Transaktion noch nicht bestätigt; Revit prüft den Abschluss weiter.";
            return Result.Cancelled; // Not a success; Idling still owns the unresolved transaction.
        }
        catch (Exception ex)
        {
            writer.Committed = null;
            writer.Unconfirmed = null;
            message = ex.Message;
            if (present != null)
                Present(Result.Failed, "BGK-Übernahme nicht bestätigt.", reason: ex.Message + (writer.IsBusy
                    ? " Die Revit-Transaktion wird weiter geprüft." : ""));
            else if (isCurrent?.Invoke() != false) TaskDialog.Show("BGK-Übernahme fehlgeschlagen", ex.Message);
            return Result.Failed;
        }
    }

    internal static Document[] References(UIApplication uiapp, Document activeDocument) => uiapp.Application.Documents.Cast<Document>()
        .Where(document => document.IsValidObject && !document.Equals(activeDocument) && !document.IsFamilyDocument && !document.IsLinked).ToArray();

    internal static (ElementType[] Types, IReadOnlyList<BgkTransferDecision> Decisions) PreparePlan(Document target, Document reference)
    {
        var types = CollectTypes(target);
        var targets = types.Select(type =>
        {
            var (family, name) = BgkReferenceImportWriter.Key(type);
            var code = ReadField(type, BgkTypeField.Code);
            return new BgkTargetType(family, name, code.CanWrite, code.Value,
                ReadField(type, BgkTypeField.TypeNumber), ReadField(type, BgkTypeField.TypeDescription));
        });
        var source = CollectTypes(reference).Select(type =>
        {
            var (family, name) = BgkReferenceImportWriter.Key(type);
            return new BgkReferenceType(family, name, ReadField(type, BgkTypeField.Code).Value,
                ReadField(type, BgkTypeField.TypeNumber).Value, ReadField(type, BgkTypeField.TypeDescription).Value);
        });
        return (types, BgkReferenceTransfer.CreatePlan(targets, source));
    }

    private static ElementType[] CollectTypes(Document document)
    {
        // Type parameters affect all instances of that type, but only a placed physical
        // instance can bring a type into the transfer on either side of the match.
        using var elements = new FilteredElementCollector(document);
        return elements.WhereElementIsNotElementType()
            .Where(AvaPhysicalModelCandidates.IsCandidate)
            .Select(element => element.GetTypeId())
            .Where(id => id != ElementId.InvalidElementId)
            .Distinct().OrderBy(id => id.Value)
            .Select(id => document.GetElement(id)).OfType<ElementType>().ToArray();
    }

    private static BgkTargetField ReadField(ElementType type, BgkTypeField field)
    {
        var parameter = BgkReferenceImportWriter.TextParameter(type, field);
        return new(parameter is { HasValue: true } ? parameter.AsString() : null, parameter is { IsReadOnly: false });
    }



    private static string Summary(IReadOnlyList<BgkTransferDecision> plan, bool preview) =>
        "Familien-/Typen im aktiven Projekt: " + plan.Count
        + (preview ? "\nZur Übernahme: " : "\nÜbernommen: ") + plan.Count(x => x.Status == BgkTransferStatus.Copy)
        + "\nBereits identisch: " + plan.Count(x => x.Status == BgkTransferStatus.AlreadyIdentical)
        + "\nKein exakter Referenztreffer: " + plan.Count(x => x.Status == BgkTransferStatus.NoExactMatch)
        + "\nMehrdeutige Referenz: " + plan.Count(x => x.Status == BgkTransferStatus.AmbiguousReference)
        + "\nMehrdeutiger aktiver Schlüssel: " + plan.Count(x => x.Status == BgkTransferStatus.AmbiguousTarget)
        + "\nBGK im Referenztyp leer: " + plan.Count(x => x.Status == BgkTransferStatus.EmptyReferenceValue)
        + "\nBGK-Typparameter fehlt/ist nicht beschreibbar: " + plan.Count(x => x.Status == BgkTransferStatus.TargetUnavailable);

    internal static Microsoft.Win32.SaveFileDialog ReportPicker() => new()
    {
        Title = "BGK-Ergebnisbericht speichern", Filter = "Textdatei (*.txt)|*.txt", FilterIndex = 1,
        DefaultExt = ".txt", FileName = "BGK-Ergebnisbericht.txt", AddExtension = true,
        CheckPathExists = true, CheckFileExists = false, CreatePrompt = false, CreateTestFile = false, OverwritePrompt = false
    };

    private static string? ChooseReportPath()
    {
        var save = ReportPicker();
        return save.ShowDialog() == true ? save.FileName : null;
    }

    private static void SaveLegacyReport(BgkReferenceTransferReport report, Func<string?> selectReport, Func<bool>? isCurrent)
    {
        var path = selectReport();
        if (path == null || isCurrent?.Invoke() == false) return;
        if (report.Save(path, target =>
        {
            var confirmation = new TaskDialog("BGK – Bericht ersetzen?")
            {
                MainInstruction = "Vorhandene Berichtsdatei ersetzen?",
                MainContent = target,
                CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                DefaultButton = TaskDialogResult.No
            };
            return confirmation.Show() == TaskDialogResult.Yes;
        }, isCurrent)) TaskDialog.Show("BGK-Übernahme", "Bericht gespeichert: " + path);
    }

    internal static string DocumentLabel(Document document) => string.IsNullOrWhiteSpace(document.PathName) ? document.Title : document.PathName;
}
