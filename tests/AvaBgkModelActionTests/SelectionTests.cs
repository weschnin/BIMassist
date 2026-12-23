using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Core;
using BIMassist.Ava.Revit;
using BIMassist.Ava.Views;

internal static class SelectionTests
{
    internal static void Run()
    {
        LegacyTypeMarkerRemainsExcludedForReadCompatibility();
        var template = new AvaTemplate { BgkCatalog = new(new("draft.xml", "BGK", "hash"),
            [new("101", "Gruppe", "", [new("001", "Typ")])]) };
        var snapshot = new BgkCatalogSnapshot(TemplateJson.Serialize(template));
        var document = new Document();
        var view = new View { Id = new(100), Category = null };
        var invalid = new FamilyInstance { Id = new(1), TypeId = new(2) };
        invalid.VisibleInViews.Add(100);
        document.Elements.AddRange([view, invalid]); document.ActiveView = view;
        var application = new UIApplication { ActiveUIDocument = new(document) };
        application.ActiveUIDocument.Selection.SetElementIds([new(99)]);
        var editor = new AvaTemplateWindow { BgkRevitCatalogIdentity = snapshot.Identity }; editor.Show();
        var actions = new AvaBgkRevitActions(editor);
        try
        {
            actions.Execute(application, new BgkRevitRequest.SelectInvalidBgk(snapshot), () => true, _ => { });
            Program.Check(application.ActiveUIDocument.Selection.Ids.SequenceEqual([new ElementId(1)]), "Select invalid must replace selection with current visible physical invalid IDs");
            Program.Check(!view.TemporaryHideIsolateActive, "Select must not implicitly isolate the selection");
            Program.Check(editor.Status.Contains("1") && editor.IsVisible, "Selection must report count without closing editor");
            application.ActiveUIDocument.Selection.SetElementIds([new(99)]);
            template.TypeIdentification.Scope = ParameterScope.Instance;
            editor.BgkRevitCatalogIdentity = new BgkCatalogSnapshot(TemplateJson.Serialize(template)).Identity;
            actions.Execute(application, new BgkRevitRequest.SelectInvalidBgk(snapshot), () => true, _ => { });
            Program.Check(application.ActiveUIDocument.Selection.Ids.SequenceEqual([new ElementId(99)]) && editor.Status.Contains("geändert"),
                "A source or edited-catalog change after Queue must invalidate the captured request before selecting");
            editor.BgkRevitCatalogIdentity = snapshot.Identity;
            document.Application = application;
            Transaction.Reset();
            actions.Execute(application, new BgkRevitRequest.IsolateInvalidBgk(snapshot), () => true, _ => { });
            Program.Check(view.TemporaryHideIsolateActive && view.TemporaryVisibleElementIds.SetEquals([1]),
                "Isolate invalid must temporarily isolate the matching IDs");
            Program.Check(application.ActiveUIDocument.Selection.Ids.Count == 0 && Transaction.Last is { DisposeCalls: 1, CommitCalls: 1 },
                "Isolate must clear selection and verify a checked terminal transaction, not implicitly select");
            document.IsReadOnly = true;
            actions.Execute(application, new BgkRevitRequest.SelectInvalidBgk(snapshot), () => true, _ => { });
            Program.Check(application.ActiveUIDocument.Selection.Ids.SequenceEqual([new ElementId(1)]) && Transaction.Created == 1,
                "Read-only projects must support selection without starting a model transaction");
        }
        finally { actions.Close(false); editor.Close(); application.Idle(); }
        Console.WriteLine("PASS independent select-invalid model action");
        ExclusionWritesOnlyConfirmedCompleteTypeSelection();
    }

    private static void LegacyTypeMarkerRemainsExcludedForReadCompatibility()
    {
        var document = new Document();
        var view = new View { Id = new(100), Category = null };
        var type = new ElementType { Id = new(10) };
        type.BuiltIns[BuiltInParameter.ASSEMBLY_CODE] = new("code", SpecTypeId.String.Text,
            "[BIMassist-AVA:Exclude:1]101", StorageType.String) { Document = document };
        var instance = new FamilyInstance { Id = new(1), TypeId = type.Id };
        instance.VisibleInViews.Add(100);
        document.Elements.AddRange([view, type, instance]); document.ActiveView = view;
        Program.Check(X31ReviewViewCandidates.FindExcluded(document, view).SequenceEqual([instance.Id]),
            "Legacy type-level exclusions must remain excluded until they are explicitly migrated");
        document.IsModifiable = true;
        AvaQuantityExclusionStorage.MigrateLegacyTypeExclusion(document, document.GetElement(instance.Id)!);
        document.IsModifiable = false;
        Program.Check(type.get_Parameter(BuiltInParameter.ASSEMBLY_CODE)!.AsString() == "101"
            && AvaQuantityExclusionStorage.IsExcluded(instance, AvaQuantityExclusionStorage.FindSchema()),
            "Migrating a legacy exclusion must remove the type marker and preserve the excluded instance in project data");
    }

    private static void ExclusionWritesOnlyConfirmedCompleteTypeSelection()
    {
        var document = new Document();
        var view = new View { Id = new(100), Category = null };
        var type = new ElementType { Id = new(10), UniqueId = "type" };
        const string original = "101 Katalog ä ";
        type.BuiltIns[BuiltInParameter.ASSEMBLY_CODE] = new("code", SpecTypeId.String.Text, original, StorageType.String) { Document = document };
        type.BuiltIns[BuiltInParameter.ALL_MODEL_TYPE_COMMENTS] = new("number", SpecTypeId.String.Text, "003", StorageType.String);
        var first = new FamilyInstance { Id = new(1), UniqueId = "first", TypeId = type.Id };
        var second = new FamilyInstance { Id = new(2), UniqueId = "second", TypeId = type.Id };
        first.VisibleInViews.Add(100);
        document.Elements.AddRange([view, type, first, second]); document.ActiveView = view;
        var application = new UIApplication { ActiveUIDocument = new(document) };
        document.Application = application;
        var selection = application.ActiveUIDocument.Selection;
        var editor = new AvaTemplateWindow(); editor.Show();
        var actions = new AvaBgkRevitActions(editor);
        try
        {
            Transaction.Reset(); TaskDialog.Shown = 0;
            selection.SetElementIds([first.Id]);
            void Send(BgkRevitRequest request) => actions.Execute(application, request, () => true, _ => { });
            void Reject(Action action)
            {
                try { action(); }
                catch (InvalidOperationException) { return; }
                throw new Exception("An unsafe BGK exclusion was accepted.");
            }
            var change = new BgkRevitRequest.SetQuantityExclusion(true);
            TaskDialog.Answer = TaskDialogResult.No;
            Send(change);
            Program.Check(Transaction.Created == 0 && TaskDialog.Shown == 1
                && !AvaQuantityExclusionStorage.IsExcluded(first, AvaQuantityExclusionStorage.FindSchema()),
                "No must leave the selected instance unchanged");
            selection.SetElementIds([first.Id]);
            TaskDialog.Answer = TaskDialogResult.Yes;
            TaskDialog.DuringShow = () => selection.SetElementIds([second.Id]);
            Reject(() => Send(change));
            Program.Check(Transaction.Created == 0 && !AvaQuantityExclusionStorage.IsExcluded(first, AvaQuantityExclusionStorage.FindSchema())
                && !AvaQuantityExclusionStorage.IsExcluded(second, AvaQuantityExclusionStorage.FindSchema()),
                "A changed selection invalidates instance consent");
            TaskDialog.DuringShow = null;
            selection.SetElementIds([first.Id]);
            Send(change);
            Program.Check(AvaQuantityExclusionStorage.IsExcluded(first, AvaQuantityExclusionStorage.FindSchema())
                && !AvaQuantityExclusionStorage.IsExcluded(second, AvaQuantityExclusionStorage.FindSchema())
                && type.get_Parameter(BuiltInParameter.ASSEMBLY_CODE)!.AsString() == original
                && type.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_COMMENTS)!.AsString() == "003",
                "Only the selected instance receives the exclusion; type parameters remain unchanged");
            var schema = AvaQuantityExclusionStorage.FindSchema();
            Program.Check(schema?.GetType().GetProperty("WriteAccessLevel")?.GetValue(schema)?.ToString() == "Vendor"
                && schema.GetType().GetProperty("VendorId")?.GetValue(schema)?.ToString() == "github.com.weschnin",
                "Exclusion storage must restrict writes to the BIMassist vendor");
            Send(new BgkRevitRequest.SelectQuantityExcluded(false));
            Program.Check(selection.Ids.SequenceEqual([first.Id]), "Excluded selection must honor visibility");
            selection.SetElementIds([first.Id, second.Id]);
            Send(new BgkRevitRequest.SetQuantityExclusion(false));
            Program.Check(!AvaQuantityExclusionStorage.IsExcluded(first, AvaQuantityExclusionStorage.FindSchema())
                && !AvaQuantityExclusionStorage.IsExcluded(second, AvaQuantityExclusionStorage.FindSchema())
                && type.get_Parameter(BuiltInParameter.ASSEMBLY_CODE)!.AsString() == original
                && Transaction.Last is { DisposeCalls: 1, CommitCalls: 1 }, "Restore must round-trip the exact BGK and verify commit");
        }
        finally { TaskDialog.DuringShow = null; actions.Close(false); editor.Close(); application.Idle(); }
        Console.WriteLine("PASS confirmed reversible BGK quantity exclusion and explicit selection");
    }
}
