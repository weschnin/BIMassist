using System.IO;
using System.Text;

using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Core;
using BIMassist.Core;

namespace BIMassist.Commands;

/// <summary>Shared API-context workflow for exact family/type BGK transfer.</summary>
internal static class BgkReferenceImportWorkflow
{
    internal static Result Run(UIApplication uiapp, Document? targetDocument, BgkReferenceImportWriter writer, ref string message,
        Func<UIApplication, IReadOnlyList<Document>, Document?>? selectReference = null,
        Func<string?>? selectReport = null, Func<bool>? isCurrent = null, Action<string>? report = null)
    {
        try
        {
            var activeDocument = uiapp.ActiveUIDocument?.Document
                ?? throw new InvalidOperationException("Zuerst ein Revit-Projekt öffnen.");
            if (targetDocument == null || !targetDocument.IsValidObject || !targetDocument.Equals(activeDocument))
                throw new InvalidOperationException("Das Projekt wurde seit dem Klick gewechselt oder geschlossen. Bitte erneut auslösen.");
            if (activeDocument.IsFamilyDocument)
                throw new InvalidOperationException("Die BGK-Übernahme ist nur in einem Revit-Projekt verfügbar.");
            var references = References(uiapp, activeDocument);
            if (references.Length == 0)
                throw new InvalidOperationException("Es ist kein weiteres geöffnetes Projekt als Referenz verfügbar.");
            var reference = selectReference?.Invoke(uiapp, references);
            if (reference == null || isCurrent?.Invoke() == false) return Result.Cancelled;
            if (!reference.IsValidObject || reference.IsFamilyDocument || !references.Contains(reference))
                throw new InvalidOperationException("Das Referenzprojekt wurde geschlossen oder ist nicht mehr verfügbar.");

            var (targetTypes, plan) = PreparePlan(activeDocument, reference);
            var location = "Referenz: " + DocumentLabel(reference) + "\nAktives Projekt: " + DocumentLabel(activeDocument) + "\n\n";
            var hasChanges = plan.Any(entry => entry.Status == BgkTransferStatus.Copy);
            void ShowResult()
            {
                if (isCurrent?.Invoke() == false) return;
                var resultDialog = new TaskDialog(hasChanges ? "BGK-Übernahme abgeschlossen" : "BGK-Abgleich")
                {
                    MainInstruction = hasChanges ? "Geänderte BGK-Typwerte wurden übernommen und rückgelesen."
                        : "Keine BGK-Typwerte geändert.",
                    MainContent = location + Summary(plan, preview: false),
                    CommonButtons = TaskDialogCommonButtons.Ok
                };
                resultDialog.Show();
                if (isCurrent?.Invoke() == false) return;
                var skipped = plan.Where(x => x.Status is not (BgkTransferStatus.Copy or BgkTransferStatus.AlreadyIdentical)).ToArray();
                if (skipped.Length == 0) return;
                var reportDialog = new TaskDialog("Nicht übernommene Typen")
                {
                    MainInstruction = "Nicht übernommene Familien und Typen als Textdatei speichern?",
                    MainContent = "Der Bericht enthält den Grund pro Typ.",
                    CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                    DefaultButton = TaskDialogResult.No
                };
                if (reportDialog.Show() == TaskDialogResult.Yes && isCurrent?.Invoke() != false)
                {
                    try { SaveSkippedReport(skipped, selectReport ?? ChooseReportPath, activeDocument.PathName, reference.PathName, isCurrent); }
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
                    + "\n\nAbgleich: exakter, eindeutiger Familienname + Typname."
                    + "\nÜbernommen werden abweichende, nicht leere Werte für Baugruppencode, Typnummer und Beschreibung."
                    + "\nDas Referenzprojekt bleibt unverändert.",
                CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                DefaultButton = TaskDialogResult.No
            };
            if (confirm.Show() != TaskDialogResult.Yes) return Result.Cancelled;
            if (isCurrent?.Invoke() == false || !activeDocument.IsValidObject || !activeDocument.Equals(uiapp.ActiveUIDocument?.Document))
                throw new InvalidOperationException("Das Projekt wurde während der Bestätigung gewechselt oder geschlossen. Bitte erneut auslösen.");
            if (!reference.IsValidObject)
                throw new InvalidOperationException("Das Referenzprojekt wurde während der Bestätigung geschlossen. Bitte erneut auslösen.");

            writer.Committed = ShowResult;
            writer.Write(activeDocument, targetTypes, plan);
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            writer.Committed = null;
            message = ex.Message;
            if (isCurrent?.Invoke() != false) TaskDialog.Show("BGK-Übernahme fehlgeschlagen", ex.Message);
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

    private static ElementType[] CollectTypes(Document document) => new FilteredElementCollector(document)
        .WhereElementIsElementType().OfType<ElementType>()
        .Where(type => type is FamilySymbol || (type.Category?.CategoryType == CategoryType.Model
            && BgkReferenceImportWriter.TextParameter(type, BgkTypeField.Code) != null))
        .ToArray();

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

    private static string? ChooseReportPath()
    {
        var save = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Nicht übernommene Familien und Typen als neue Datei speichern",
            Filter = "Tabellarischer Text (*.txt)|*.txt|Alle Dateien (*.*)|*.*", FilterIndex = 1,
            DefaultExt = ".txt", FileName = "BGK-nicht-uebernommen.txt", AddExtension = true,
            CheckPathExists = true, CreateTestFile = false, OverwritePrompt = false
        };
        return save.ShowDialog() == true ? save.FileName : null;
    }

    private static void SaveSkippedReport(IReadOnlyList<BgkTransferDecision> skipped, Func<string?> selectReport,
        string? targetProjectPath, string? referenceProjectPath, Func<bool>? isCurrent)
    {
        var path = selectReport();
        if (path == null || isCurrent?.Invoke() == false) return;
        if (!string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Für den BGK-Bericht bitte eine TXT-Datei auswählen.");
        static string Cell(string value) => value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        var report = new StringBuilder("Familie\tTyp\tGrund\r\n");
        foreach (var entry in skipped)
            report.Append(Cell(entry.Target.FamilyName)).Append('\t').Append(Cell(entry.Target.TypeName)).Append('\t')
                .Append(StatusText(entry)).Append("\r\n");
        var destination = AvaExportDestination.Choose(path,
            AvaExportDestination.UserSettingsPaths().Concat([targetProjectPath, referenceProjectPath]), target =>
        {
            var confirmation = new TaskDialog("BGK – Bericht ersetzen?")
            {
                MainInstruction = "Vorhandene Berichtsdatei ersetzen?",
                MainContent = target,
                CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                DefaultButton = TaskDialogResult.No
            };
            return confirmation.Show() == TaskDialogResult.Yes && isCurrent?.Invoke() != false;
        });
        if (destination == null || isCurrent?.Invoke() == false) return;
        destination.Save(path, temporary => File.WriteAllText(temporary, report.ToString(), new UTF8Encoding(true)));
        TaskDialog.Show("BGK-Übernahme", "Bericht gespeichert: " + path);
    }

    private static string StatusText(BgkTransferDecision entry) => entry.Status switch
    {
        BgkTransferStatus.NoExactMatch => "Kein exakter Familien-/Typ-Treffer",
        BgkTransferStatus.AmbiguousReference => "Familien-/Typ-Schlüssel in Referenz mehrdeutig",
        BgkTransferStatus.AmbiguousTarget => "Familien-/Typ-Schlüssel im aktiven Projekt mehrdeutig",
        BgkTransferStatus.EmptyReferenceValue => "BGK im Referenztyp leer",
        BgkTransferStatus.TargetUnavailable => (entry.BlockedField is { } field ? BgkReferenceImportWriter.FieldName(field) : "BGK-Typparameter")
            + " fehlt, ist schreibgeschützt oder kein Text",
        _ => "Übernommen"
    };

    internal static string DocumentLabel(Document document) => string.IsNullOrWhiteSpace(document.PathName) ? document.Title : document.PathName;
}
