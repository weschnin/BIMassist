using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Core;
using BIMassist.Ava.Revit;
using BIMassist.Ava.Views;

internal static class SelectionTests
{
    internal static void Run()
    {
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
            Reject(() => Send(change));
            Program.Check(Transaction.Created == 0 && TaskDialog.Shown == 0, "Partial selection must not modify the type or prompt");
            selection.SetElementIds([first.Id, second.Id]);
            TaskDialog.Answer = TaskDialogResult.No;
            Send(change);
            Program.Check(Transaction.Created == 0 && TaskDialog.Shown == 1, "No must leave the parameter unchanged");
            TaskDialog.Answer = TaskDialogResult.Yes;
            TaskDialog.DuringShow = () => selection.SetElementIds([first.Id]);
            Reject(() => Send(change));
            Program.Check(Transaction.Created == 0, "A changed selection invalidates consent");
            TaskDialog.DuringShow = null;
            selection.SetElementIds([first.Id, second.Id]);
            Send(change);
            Program.Check(type.get_Parameter(BuiltInParameter.ASSEMBLY_CODE)!.AsString() == "[BIMassist-AVA:Exclude:1]" + original
                && type.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_COMMENTS)!.AsString() == "003",
                "Only the exact built-in code changes; the previous code must be recoverable");
            Send(new BgkRevitRequest.SelectQuantityExcluded(false));
            Program.Check(selection.Ids.SequenceEqual([first.Id]), "Excluded selection must honor visibility");
            selection.SetElementIds([first.Id, second.Id]);
            Send(new BgkRevitRequest.SetQuantityExclusion(false));
            Program.Check(type.get_Parameter(BuiltInParameter.ASSEMBLY_CODE)!.AsString() == original
                && Transaction.Last is { DisposeCalls: 1, CommitCalls: 1 }, "Restore must round-trip the exact BGK and verify commit");
        }
        finally { TaskDialog.DuringShow = null; actions.Close(false); editor.Close(); application.Idle(); }
        Console.WriteLine("PASS confirmed reversible BGK quantity exclusion and explicit selection");
    }
}
