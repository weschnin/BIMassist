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
    }
}
