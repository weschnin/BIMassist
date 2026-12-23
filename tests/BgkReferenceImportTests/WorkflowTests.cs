using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Commands;
using BIMassist.Core;
using System.IO;

internal static class WorkflowTests
{
    internal static void Run()
    {
        OnlyTypesOfPhysicalInstances();
        var target = new Document(); target.Symbols.Add(new FamilySymbol());
        var reference = new Document(); reference.Symbols.Add(new FamilySymbol { Bgk = new Parameter { Value = "09-25" } });
        target.PlaceTypes(); reference.PlaceTypes();
        var other = new Document();
        var app = new UIApplication { ActiveUIDocument = new(target) };
        app.Application.Documents.AddRange([target, reference, other]);
        TaskDialog.Reset();
        TaskDialog.OnShow = dialog => { if (dialog.Title == "BGK aus Referenzprojekt übernehmen") app.ActiveUIDocument = new(other); };
        string message = "";
        var result = BgkReferenceImportWorkflow.Run(app, target, new(), ref message, (_, _) => reference);
        if (result != Result.Failed || target.Symbols[0].Bgk!.SetCount != 0 || other.LastTransaction != null)
            throw new Exception("A project switch during confirmation must prevent writes to both projects");
        Console.WriteLine("PASS BGK import rechecks the bound target after confirmation");
        foreach (var changedDocument in new[] { target, reference })
        {
            app.ActiveUIDocument = new(target);
            TaskDialog.Reset();
            var placed = changedDocument.Instances.Single();
            TaskDialog.OnShow = d => { if (d.Title == "BGK aus Referenzprojekt übernehmen") changedDocument.Instances.Remove(placed); };
            result = BgkReferenceImportWorkflow.Run(app, target, new(), ref message, (_, _) => reference);
            changedDocument.Instances.Add(placed);
            if (result != Result.Failed || target.LastTransaction != null)
                throw new Exception("If either project's geometry membership changes during consent, the old transfer plan must not write.");
        }
        Console.WriteLine("PASS BGK import invalidates stale physical candidate plans after consent");
        CompleteBgkFieldsAndReport();
        TaskDialog.Reset(); app.ActiveUIDocument = new(target); reference.IsValidObject = false;
        result = BgkReferenceImportWorkflow.Run(app, target, new(), ref message, (_, _) => reference);
        if (result != Result.Failed || target.Symbols[0].Bgk!.SetCount != 0)
            throw new Exception("A closed reference selected by a stale picker must be rejected before collection/write");
        Console.WriteLine("PASS BGK import rejects a closed reference");
        reference.IsValidObject = true;
        TaskDialog.Reset(); TaskDialog.Confirmation = TaskDialogResult.No;
        result = BgkReferenceImportWorkflow.Run(app, target, new(), ref message, (_, _) => reference);
        if (result != Result.Cancelled || target.LastTransaction != null) throw new Exception("Declined confirmation must not start a transaction");
        TaskDialog.Reset();
        result = BgkReferenceImportWorkflow.Run(app, target, new(), ref message, (_, _) => null);
        if (result != Result.Cancelled || target.LastTransaction != null) throw new Exception("Cancelled picker must not start a transaction");
        Console.WriteLine("PASS BGK import confirmation/picker cancellation is model-read-only");

        TaskDialog.Reset();
        bool defaultNo = false;
        TaskDialog.OnShow = dialog => { if (dialog.Title == "BGK aus Referenzprojekt übernehmen") defaultNo = dialog.DefaultButton == TaskDialogResult.No; };
        result = BgkReferenceImportWorkflow.Run(app, target, new(), ref message, (_, choices) =>
        {
            if (choices.Contains(target)) throw new Exception("The target project was offered as reference");
            return reference;
        });
        if (result != Result.Succeeded || !defaultNo || target.Symbols[0].Bgk!.Value != "09-25"
            || target.Symbols[0].Other.SetCount != 0 || reference.Symbols[0].Bgk!.SetCount != 0
            || !TaskDialog.Shown.Contains("BGK-Übernahme abgeschlossen"))
            throw new Exception("Confirmed exact-match import must write only target ASSEMBLY_CODE and show completion after readback");
        Console.WriteLine("PASS BGK import default-No confirmation, exact import, source preservation and ASSEMBLY_CODE-only writes");

        var wrapperTarget = new Document(); wrapperTarget.Symbols.Add(new FamilySymbol());
        var targetAlias = new Document { Identity = wrapperTarget.Identity };
        var wrapperReference = new Document();
        wrapperReference.Symbols.Add(new FamilySymbol { Bgk = new Parameter { Value = "09-25" } });
        wrapperTarget.PlaceTypes(); wrapperReference.PlaceTypes();
        var wrapperApp = new UIApplication { ActiveUIDocument = new(wrapperTarget) };
        wrapperApp.Application.Documents.AddRange([targetAlias, wrapperReference]);
        TaskDialog.Reset();
        result = BgkReferenceImportWorkflow.Run(wrapperApp, wrapperTarget, new(), ref message, (_, choices) =>
        {
            if (choices.Any(choice => choice.Equals(wrapperTarget)))
                throw new Exception("A separate managed wrapper for the active target must not appear as a reference");
            return wrapperReference;
        });
        if (result != Result.Succeeded || wrapperTarget.Symbols[0].Bgk!.Value != "09-25")
            throw new Exception("Equivalent target wrappers must be excluded while valid references remain importable");
        Console.WriteLine("PASS BGK reference list excludes equivalent active-document wrappers");

        TaskDialog.Reset(); target.CorruptAfterCommit = true; target.Symbols[0].Bgk!.Value = "old";
        result = BgkReferenceImportWorkflow.Run(app, target, new(), ref message, (_, _) => reference);
        if (result != Result.Failed || TaskDialog.Shown.Contains("BGK-Übernahme abgeschlossen")) throw new Exception("Failed readback must never show completion");
        Console.WriteLine("PASS BGK import with failed readback never shows success");
        ReportRequiresOverwriteConsent();
    }

    private static void OnlyTypesOfPhysicalInstances()
    {
        var target = new Document();
        var reference = new Document();
        var modelCategory = new Category { HasMaterialQuantities = true };
        foreach (var doc in new[] { target, reference })
        {
            doc.Symbols.AddRange([
                new() { Name = "Physisch" },
                new() { Id = new(2), Name = "Physisch" }, // Duplicate key, but only a resource refers to it.
                new() { Id = new(3), Name = "Ungenutzt" },
                new() { Id = new(4), Name = "Detail" },
                new() { Id = new(5), Name = "Nur im Ziel platziert" },
                new() { Id = new(6), Name = "Nur in Referenz platziert" },
                new() { Id = new(8), Name = "Skizze" },
                new() { Id = new(9), Name = "Link" },
                new() { Id = new(10), Name = "Zone" }]);
            doc.SystemTypes.Add(new() { Id = new(7), Name = "Wand", Category = modelCategory, Bgk = doc == target ? null : new() });
            doc.Instances.AddRange([
                new FamilyInstance { Id = new(101), TypeId = new(1) },
                new FamilyInstance { Id = new(102), TypeId = new(1) }, // Must not duplicate a real type.
                new Element { Id = new(103), TypeId = new(2) },
                new FamilyInstance { Id = new(104), TypeId = new(4), ViewSpecific = true },
                new FamilyInstance { Id = new(105), TypeId = new(doc == target ? 5 : 6) },
                new Element { Id = new(106), TypeId = new(7), Category = modelCategory },
                new CurveElement { Id = new(107), TypeId = new(8), Category = modelCategory },
                new ImportInstance { Id = new(108), TypeId = new(9), Category = modelCategory, IsLinked = true },
                new DirectShape { Id = new(109) }, // Physical but typeless.
                new Autodesk.Revit.DB.Mechanical.Zone { Id = new(110), TypeId = new(10), Category = modelCategory }]);
        }
        foreach (var type in reference.Types) type.Bgk!.Value = "new";
        var app = new UIApplication { ActiveUIDocument = new(target) };
        app.Application.Documents.AddRange([target, reference]);
        TaskDialog.Reset();
        string message = "";
        var outcome = BgkReferenceImportWorkflow.Run(app, target, new(), ref message, (_, _) => reference);
        if (outcome != Result.Succeeded || target.Symbols[0].Bgk!.Value != "new" || target.Symbols[0].Bgk!.SetCount != 1
            || target.Symbols.Skip(1).Any(t => t.Bgk!.SetCount != 0) || reference.Types.Any(t => t.Bgk!.SetCount != 0))
            throw new Exception("Only types reached through eligible physical instances in both projects may match or receive writes; resources cannot introduce ambiguity.");
        var (types, plan) = BgkReferenceImportWorkflow.PreparePlan(target, reference);
        if (!types.Select(t => t.Id.Value).Order().SequenceEqual(new long[] { 1, 5, 7 })
            || !plan.Any(d => d.Target.TypeName == "Wand" && d.Status == BIMassist.Ava.Core.BgkTransferStatus.TargetUnavailable))
            throw new Exception("The plan must retain blocked geometric types and omit resources and unplaced types.");
        Console.WriteLine("PASS BGK plans on distinct placed physical type IDs in both projects");
    }

    private static void CompleteBgkFieldsAndReport()
    {
        var target = new Document();
        var matching = new FamilySymbol { Bgk = new() { Value = "09-25" }, Other = new() { Value = "1" }, Description = new() { Value = "alt" } };
        var alreadyCorrect = new FamilySymbol { Id = new(2), Name = "Gleich", Bgk = new() { Value = "02" }, Description = new() { Value = "behalten" } };
        var noMatch = new FamilySymbol { Id = new(3), Name = "Nur im Ziel" };
        var blocked = new FamilySymbol { Id = new(5), Name = "Gesperrt", Other = new() { IsReadOnly = true } };
        target.Symbols.AddRange([matching, alreadyCorrect, noMatch, blocked]);
        var system = new ElementType { Id = new(4), Name = "Wand" };
        target.SystemTypes.Add(system);
        var reference = new Document();
        reference.Symbols.AddRange([
            new() { Bgk = new() { Value = "09-25" }, Other = new() { Value = "2" }, Description = new() { Value = "neu" } },
            new() { Id = new(2), Name = "Gleich", Bgk = new() { Value = "02" }, Description = new() { Value = " " } },
            new() { Id = new(5), Name = "Gesperrt", Bgk = new() { Value = "03" }, Other = new() { Value = "4" } }]);
        reference.SystemTypes.Add(new() { Id = new(4), Name = "Wand", Bgk = new() { Value = "04" } });
        target.PlaceTypes(); reference.PlaceTypes();
        var app = new UIApplication { ActiveUIDocument = new(target) };
        app.Application.Documents.AddRange([target, reference]);
        TaskDialog.Reset();
        TaskDialog? preview = null, completed = null, report = null;
        TaskDialog.OnShow = d =>
        {
            if (d.Title == "BGK aus Referenzprojekt übernehmen") preview = d;
            if (d.Title == "BGK-Übernahme abgeschlossen") completed = d;
            if (d.Title == "BGK-Ergebnisbericht") report = d;
        };
        string message = "";
        var scratch = Directory.CreateTempSubdirectory("bimassist-bgk-full-report-");
        var fullReport = Path.Combine(scratch.FullName, "result.txt");
        TaskDialog.ReportConfirmation = TaskDialogResult.Yes;
        var result = BgkReferenceImportWorkflow.Run(app, target, new(), ref message, (_, _) => reference, () => fullReport);
        try
        {
            var text = File.ReadAllText(fullReport);
            if (!text.Contains("Übernommen und rückgelesen (2)") || !text.Contains("Bereits identisch (1)")
                || !text.Contains("Nicht übernommen (2)") || !text.Contains("Typnummer (Typkommentare): \"1\" → \"2\"")
                || !text.Contains("Nur im Ziel") || !text.Contains("Gesperrt"))
                throw new Exception("A saved BGK outcome report must contain verified changes with before/after fields, unchanged types and skipped reasons.");
        }
        finally { scratch.Delete(recursive: true); }
        if (result != Result.Succeeded || matching.Other.Value != "2" || matching.Description.Value != "neu"
            || matching.Bgk!.SetCount != 0 || system.Bgk!.Value != "04" || alreadyCorrect.Bgk!.SetCount != 0
            || alreadyCorrect.Description.Value != "behalten" || blocked.Bgk!.SetCount != 0 || noMatch.Bgk!.SetCount != 0
            || reference.Types.Any(t => t.Bgk!.SetCount != 0 || t.Other.SetCount != 0 || t.Description.SetCount != 0))
            throw new Exception("Only differing, populated BGK fields of exact, writable family/type matches (including system types) may change.");
        if (preview?.MainContent.Contains("Zur Übernahme: 2") != true || completed?.MainContent.Contains("Übernommen: 2") != true
            || completed.MainContent.Contains("Bereits identisch: 1") != true || report?.CommonButtons != (TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No)
            || report.DefaultButton != TaskDialogResult.No)
            throw new Exception("Preview, confirmed changes, unchanged types and optional report must be distinguished.");
        var firstTransaction = target.LastTransaction;
        TaskDialog.Reset();
        result = BgkReferenceImportWorkflow.Run(app, target, new(), ref message, (_, _) => reference);
        if (result != Result.Succeeded || target.LastTransaction != firstTransaction || matching.Other.SetCount != 1)
            throw new Exception("A repeated import of already-identical values must not start a new transaction.");
        Console.WriteLine("PASS BGK exact family/type import includes system types, protects blank values and counts verified changes only");
    }

    private static void ReportRequiresOverwriteConsent()
    {
        var target = new Document(); target.Symbols.Add(new FamilySymbol { Name = "Ohne Treffer" });
        target.PlaceTypes();
        var reference = new Document();
        var app = new UIApplication { ActiveUIDocument = new(target) };
        app.Application.Documents.AddRange([target, reference]);
        var scratch = Directory.CreateTempSubdirectory("bimassist-bgk-report-");
        try
        {
            var collision = Path.Combine(scratch.FullName, "collision.txt");
            var fresh = Path.Combine(scratch.FullName, "fresh.txt");
            byte[] existing = [0, 1, 235, 255];
            string message = "";
            File.WriteAllBytes(collision, existing);
            TaskDialog.Reset();
            TaskDialog.ReportConfirmation = TaskDialogResult.Yes;
            TaskDialog.Confirmation = TaskDialogResult.No;
            bool exactDefaultNo = false;
            TaskDialog.OnShow = dialog =>
            {
                if (dialog.Title == "BGK – Bericht ersetzen?" && dialog.DefaultButton == TaskDialogResult.No && dialog.MainContent.Contains(collision))
                    exactDefaultNo = true;
            };
            var result = BgkReferenceImportWorkflow.Run(app, target, new(), ref message, (_, _) => reference, () => collision);
            if (result != Result.Succeeded || !File.ReadAllBytes(collision).SequenceEqual(existing)
                || !exactDefaultNo || TaskDialog.Shown.Contains("Bericht konnte nicht gespeichert werden"))
                throw new Exception("Report save must preserve bytes when replacement at the exact target is declined.");
            if (scratch.GetFiles().Length != 1) throw new Exception("Collision left temporary report files behind.");
            TaskDialog.Reset();
            TaskDialog.ReportConfirmation = TaskDialogResult.Yes;
            result = BgkReferenceImportWorkflow.Run(app, target, new(), ref message, (_, _) => reference, () => collision);
            if (result != Result.Succeeded || !File.ReadAllText(collision).Contains("Family / Ohne Treffer [Typ-ID 1] — Kein exakter Familien-/Typ-Treffer")
                || !File.ReadAllBytes(collision).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }))
                throw new Exception("Confirmed replacement must publish the actual BGK text report with its UTF-8 BOM.");
            TaskDialog.Reset();
            TaskDialog.ReportConfirmation = TaskDialogResult.Yes;
            reference.PathName = collision;
            var saved = File.ReadAllBytes(collision);
            result = BgkReferenceImportWorkflow.Run(app, target, new(), ref message, (_, _) => reference, () => collision);
            if (result != Result.Succeeded || TaskDialog.Shown.Contains("BGK – Bericht ersetzen?") ||
                !TaskDialog.Shown.Contains("Bericht konnte nicht gespeichert werden") || !File.ReadAllBytes(collision).SequenceEqual(saved))
                throw new Exception("The reference path must not be offered for report replacement.");
            reference.PathName = "";
            TaskDialog.Reset();
            TaskDialog.ReportConfirmation = TaskDialogResult.Yes;
            saved = File.ReadAllBytes(collision);
            string? oldWorkspaceSetting = Environment.GetEnvironmentVariable("BIMASSIST_AVA_WORKSPACE_SETTINGS");
            Environment.SetEnvironmentVariable("BIMASSIST_AVA_WORKSPACE_SETTINGS", collision);
            try
            {
                result = BgkReferenceImportWorkflow.Run(app, target, new(), ref message, (_, _) => reference, () => collision);
            }
            finally { Environment.SetEnvironmentVariable("BIMASSIST_AVA_WORKSPACE_SETTINGS", oldWorkspaceSetting); }
            if (result != Result.Succeeded || TaskDialog.Shown.Contains("BGK – Bericht ersetzen?")
                || !TaskDialog.Shown.Contains("Bericht konnte nicht gespeichert werden") || !File.ReadAllBytes(collision).SequenceEqual(saved))
                throw new Exception("An AVA workspace settings file must not be offered for BGK report replacement.");
            TaskDialog.Reset();
            TaskDialog.ReportConfirmation = TaskDialogResult.Yes;
            result = BgkReferenceImportWorkflow.Run(app, target, new(), ref message, (_, _) => reference, () => fresh);
            if (result != Result.Succeeded || !File.ReadAllText(fresh).Contains("Family / Ohne Treffer [Typ-ID 1] — Kein exakter Familien-/Typ-Treffer")
                || TaskDialog.Shown.Contains("Bericht konnte nicht gespeichert werden") || scratch.GetFiles().Length != 2)
                throw new Exception("A new report must publish the actual skipped family and reason, without temporary files.");

            foreach (bool retireDuringPicker in new[] { true, false })
            {
                TaskDialog.Reset();
                TaskDialog.ReportConfirmation = TaskDialogResult.Yes;
                bool isCurrent = true;
                File.WriteAllBytes(collision, existing);
                TaskDialog.OnShow = dialog =>
                {
                    if (dialog.Title == "BGK – Bericht ersetzen?") isCurrent = false;
                };
                string PickPath()
                {
                    if (retireDuringPicker) isCurrent = false;
                    return collision;
                }
                BgkReferenceImportWorkflow.Run(app, target, new(), ref message, (_, _) => reference, PickPath, () => isCurrent);
                if (!File.ReadAllBytes(collision).SequenceEqual(existing) || TaskDialog.Shown.Contains("BGK-Übernahme")
                    || (retireDuringPicker && TaskDialog.Shown.Contains("BGK – Bericht ersetzen?")))
                    throw new Exception("A retired reference report must not ask, publish, or reopen a Revit dialog after the native picker or overwrite confirmation returns.");
            }
        }
        finally { scratch.Delete(recursive: true); }
        Console.WriteLine("PASS BGK report creates and replaces TXT after consent, preserves bytes on decline and protects the reference");
    }
}