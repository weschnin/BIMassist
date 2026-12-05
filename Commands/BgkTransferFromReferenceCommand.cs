using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using WpfComboBox = System.Windows.Controls.ComboBox;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Core;
using BIMassist.Core;

namespace BIMassist.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class BgkTransferFromReferenceCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var session = new BgkReferenceImportSession(commandData.Application, _ => { });
        try { return session.RunInContext(commandData.Application, commandData.Application.ActiveUIDocument?.Document, out message); }
        finally { session.Close(); }
    }
}

/// <summary>Shared API-context workflow, used by the manager and the compatibility command.</summary>
internal static class BgkReferenceImportWorkflow
{
    internal static Result Run(UIApplication uiapp, Document? targetDocument, BgkReferenceImportWriter writer, ref string message,
        Func<UIApplication, IReadOnlyList<Document>, Document?>? selectReference = null,
        Func<string?>? selectReport = null)
    {
        try
        {
            var activeDocument = uiapp.ActiveUIDocument?.Document
                ?? throw new InvalidOperationException("Zuerst ein Revit-Projekt öffnen.");
            if (targetDocument == null || !targetDocument.IsValidObject || !targetDocument.Equals(activeDocument))
                throw new InvalidOperationException("Das Projekt wurde seit dem Klick gewechselt oder geschlossen. Bitte erneut auslösen.");
            if (activeDocument.IsFamilyDocument)
                throw new InvalidOperationException("Die BGK-Übernahme ist nur in einem Revit-Projekt verfügbar.");
            var references = uiapp.Application.Documents.Cast<Document>()
                .Where(document => !document.Equals(activeDocument) && !document.IsFamilyDocument).ToArray();
            if (references.Length == 0)
                throw new InvalidOperationException("Es ist kein weiteres geöffnetes Projekt als Referenz verfügbar.");
            var reference = (selectReference ?? SelectReferenceProject)(uiapp, references);
            if (reference == null) return Result.Cancelled;
            if (!reference.IsValidObject || reference.IsFamilyDocument || !references.Contains(reference))
                throw new InvalidOperationException("Das Referenzprojekt wurde geschlossen oder ist nicht mehr verfügbar.");

            var (targetTypes, plan) = PreparePlan(activeDocument, reference);
            var location = "Referenz: " + DocumentLabel(reference) + "\nAktives Projekt: " + DocumentLabel(activeDocument) + "\n\n";
            var hasChanges = plan.Any(entry => entry.Status == BgkTransferStatus.Copy);
            void ShowResult()
            {
                var resultDialog = new TaskDialog(hasChanges ? "BGK-Übernahme abgeschlossen" : "BGK-Abgleich")
                {
                    MainInstruction = hasChanges ? "Geänderte BGK-Typwerte wurden übernommen und rückgelesen."
                        : "Keine BGK-Typwerte geändert.",
                    MainContent = location + Summary(plan, preview: false),
                    CommonButtons = TaskDialogCommonButtons.Ok
                };
                resultDialog.Show();
                var skipped = plan.Where(x => x.Status is not (BgkTransferStatus.Copy or BgkTransferStatus.AlreadyIdentical)).ToArray();
                if (skipped.Length == 0) return;
                var report = new TaskDialog("Nicht übernommene Typen")
                {
                    MainInstruction = "Nicht übernommene Familien und Typen als Textdatei speichern?",
                    MainContent = "Der Bericht enthält den Grund pro Typ.",
                    CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                    DefaultButton = TaskDialogResult.No
                };
                if (report.Show() == TaskDialogResult.Yes)
                {
                    try { SaveSkippedReport(skipped, selectReport ?? ChooseReportPath); }
                    catch (Exception ex) { TaskDialog.Show("Bericht konnte nicht gespeichert werden", ex.Message); }
                }
            }
            if (!hasChanges) { ShowResult(); return Result.Succeeded; }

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
            if (!activeDocument.IsValidObject || !activeDocument.Equals(uiapp.ActiveUIDocument?.Document))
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
            TaskDialog.Show("BGK-Übernahme fehlgeschlagen", ex.Message);
            return Result.Failed;
        }
    }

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

    private static Document? SelectReferenceProject(UIApplication application, IReadOnlyList<Document> documents)
    {
        var choices = documents.Select((document, index) => new ProjectChoice(document,
            $"{document.Title} — {DocumentLabel(document)}")).ToArray();
        var window = new Window
        {
            Title = "BGK-Referenzprojekt auswählen", Width = 640, Height = 190, MinWidth = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, FontFamily = new System.Windows.Media.FontFamily("Segoe UI"), FontSize = 13
        };
        BIMassist.UI.Services.ThemeService.Apply(window);
        if (application.MainWindowHandle != IntPtr.Zero)
            new System.Windows.Interop.WindowInteropHelper(window).Owner = application.MainWindowHandle;
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "Geöffnetes Referenzprojekt auswählen (das aktive Projekt ist ausgeschlossen):", Margin = new Thickness(0, 0, 0, 8) });
        var combo = new WpfComboBox { ItemsSource = choices, DisplayMemberPath = nameof(ProjectChoice.Label), SelectedIndex = 0, MinHeight = 30 };
        panel.Children.Add(combo);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var select = new Button { Content = "Auswählen", IsDefault = true, MinWidth = 100, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Abbrechen", IsCancel = true, MinWidth = 100 };
        select.Click += (_, _) => { if (combo.SelectedItem is ProjectChoice) window.DialogResult = true; };
        buttons.Children.Add(select); buttons.Children.Add(cancel); panel.Children.Add(buttons);
        window.Content = panel;
        return window.ShowDialog() == true ? (combo.SelectedItem as ProjectChoice)?.Document : null;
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

    private static void SaveSkippedReport(IReadOnlyList<BgkTransferDecision> skipped, Func<string?> selectReport)
    {
        var path = selectReport();
        if (path == null) return;
        if (!string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Für den BGK-Bericht bitte eine TXT-Datei auswählen.");
        static string Cell(string value) => value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        var report = new StringBuilder("Familie\tTyp\tGrund\r\n");
        foreach (var entry in skipped)
            report.Append(Cell(entry.Target.FamilyName)).Append('\t').Append(Cell(entry.Target.TypeName)).Append('\t')
                .Append(StatusText(entry)).Append("\r\n");
        try
        {
            AvaExportDestination.NewFile(path).Save(path,
                temporary => File.WriteAllText(temporary, report.ToString(), new UTF8Encoding(true)));
        }
        catch (IOException ex) when (File.Exists(path))
        {
            throw new IOException("Die gewählte Datei existiert bereits und wurde nicht überschrieben. Bitte einen neuen Dateinamen wählen.", ex);
        }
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

    private static string DocumentLabel(Document document) => string.IsNullOrWhiteSpace(document.PathName) ? document.Title : document.PathName;
    private sealed record ProjectChoice(Document Document, string Label);
}
