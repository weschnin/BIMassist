using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist;

internal static class FamilyActionTests
{
    internal static void Run()
    {
        var doc = new Document { IsFamilyDocument = true };
        var app = new UIApplication { ActiveUIDocument = new UIDocument(doc) };
        var manager = doc.FamilyManager;
        var code = manager.Parameters[BuiltInParameter.ASSEMBLY_CODE];
        var number = manager.Parameters[BuiltInParameter.ALL_MODEL_TYPE_COMMENTS];
        var description = manager.Parameters[BuiltInParameter.ALL_MODEL_DESCRIPTION];
        var sibling = manager.Types.Single();
        sibling.Values[code] = "Existing sibling";
        var current = new FamilyType { Name = "Current B" };
        current.Values[description] = "Existing description";
        manager.Types.Add(current);
        var messages = new List<string>();

        Assign();
        Check(doc.TransactionStarts == 0 && manager.CurrentType == null && sibling.AsString(code) == "Existing sibling",
            "AVA must not fall back to the first family type when no current type exists");

        manager.CurrentType = current;
        description.IsReadOnly = true;
        Assign();
        Check(current.AsString(code) == "67 Baugruppe" && current.AsString(number) == "203"
            && current.AsString(description) == "Existing description" && sibling.AsString(code) == "Existing sibling"
            && messages.Last().Contains("geprüft"), "AVA must read back the current family type only and preserve an unspecified description");

        var starts = doc.TransactionStarts;
        TaskDialog.OnConfirm = dialog =>
        {
            Check(dialog.DefaultButton == TaskDialogResult.No && dialog.MainContent.Contains("Current B"),
                "family assignment consent must default to No and name the current type");
            manager.CurrentType = sibling;
        };
        try { Assign(); }
        finally { TaskDialog.OnConfirm = null; }
        Check(doc.TransactionStarts == starts && sibling.AsString(code) == "Existing sibling",
            "family assignment must not target a different current type after confirmation");

        var foreignDocument = new Document();
        app.ActiveUIDocument = new UIDocument(doc);
        TaskDialog.OnConfirm = _ => app.ActiveUIDocument = new UIDocument(foreignDocument);
        try { Assign(); }
        finally { TaskDialog.OnConfirm = null; }
        Check(doc.TransactionStarts == starts && current.AsString(code) == "67 Baugruppe"
            && messages.Last().Contains("gewechselt"),
            "family assignment must not write the captured family after the active document changes during confirmation");

        Console.WriteLine("PASS AVA family assignment: current type only, absence handling, consent and verified readback");

        void Assign()
        {
            var handler = new BgkAssignExternalEventHandler { Report = messages.Add };
            handler.TrySetRequest(new BgkAssignRequest
            {
                Mode = AssignMode.ActiveFamilyDoc, TargetDocument = doc, AvaProjectTypeOnly = true,
                BgkKey = "67", BgkDescription = "Baugruppe", TypNummer = "203", Typbeschreibung = " "
            });
            handler.Execute(app);
        }
    }

    private static void Check(bool success, string failure)
    {
        if (!success) throw new Exception(failure);
    }
}