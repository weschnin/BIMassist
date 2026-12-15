using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist;

static class Test
{
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    static (Document doc, UIApplication app, Element instance, ElementType type, List<string> messages) Setup(bool family = true)
    {
        var doc = new Document();
        var type = family ? new FamilySymbol { Id = new(7), Name = "Type A" } : new ElementType { Id = new(7) };
        var instance = family ? new FamilyInstance { Id = new(11), TypeId = type.Id, Symbol = (FamilySymbol)type } : new Element { Id = new(11), TypeId = type.Id };
        doc.Elements[type.Id] = type; doc.Elements[instance.Id] = instance;
        return (doc, new UIApplication { ActiveUIDocument = new UIDocument(doc) }, instance, type, []);
    }
    static void Run(Document doc, UIApplication app, List<string> messages, bool ava = true, string bgk = "67",
        string? typeDescription = "Typtext", params ElementId[] ids)
    {
        var handler = new BgkAssignExternalEventHandler { Report = messages.Add };
        handler.TrySetRequest(new BgkAssignRequest { Mode = AssignMode.ProjectSelection, TargetDocument = doc, ElementIds = ids.ToList(),
            AvaProjectTypeOnly = ava, BgkKey = bgk, BgkDescription = "Baugruppe", TypNummer = "203", Typbeschreibung = typeDescription! });
        handler.Execute(app);
    }
    static void Main()
    {
        var (doc, app, instance, type, messages) = Setup();
        const string explicitDescription = " Typtext ";
        Run(doc, app, messages, typeDescription: explicitDescription, ids: [instance.Id]);
        Check(doc.EditFamilyCalls == 0, "AVA must not open the family definition");
        Check(type.get_Parameter(BuiltInParameter.ASSEMBLY_CODE)!.AsString() == "67 Baugruppe", "project type missing BGK");
        Check(type.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_COMMENTS)!.AsString() == "203", "project type missing number");
        Check(type.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION)!.AsString() == explicitDescription,
            "explicit catalog description must be written verbatim");
        Check(messages.Last().Contains("1 Element"), "successful assignment not reported");
        Console.WriteLine("PASS AVA loadable family project symbol assignment");

        var absentDescriptions = new (string Name, string? Text, bool ReadOnly)[]
        {
            ("missing", null, false), ("empty", "", false), ("whitespace", " \t\r\n", false),
            ("blank with read-only project description", "", true)
        };
        foreach (var (name, text, readOnly) in absentDescriptions)
        {
            (doc, app, instance, type, messages) = Setup();
            var description = type.Parameters[BuiltInParameter.ALL_MODEL_DESCRIPTION];
            description.Value = "Existing project description";
            description.IsReadOnly = readOnly;
            Run(doc, app, messages, typeDescription: text, ids: [instance.Id]);
            Check(description.AsString() == "Existing project description",
                $"{name} catalog description must not overwrite the project description");
            Check(type.Parameters[BuiltInParameter.ASSEMBLY_CODE].AsString() == "67 Baugruppe"
                && type.Parameters[BuiltInParameter.ALL_MODEL_TYPE_COMMENTS].AsString() == "203"
                && doc.LastTransaction?.GetStatus() == TransactionStatus.Committed
                && messages.Last().Contains("gespeichert und geprüft"),
                $"{name} catalog description must not block a verified BGK and type number assignment");
            Console.WriteLine($"PASS AVA {name} catalog description is skipped");
        }

        (doc, app, instance, type, messages) = Setup();
        doc.AfterCommit = _ => type.Parameters[BuiltInParameter.ALL_MODEL_DESCRIPTION].Value = explicitDescription.Trim();
        Run(doc, app, messages, typeDescription: explicitDescription, ids: [instance.Id]);
        Check(messages.Last().Contains("Beschreibung") && messages.Last().Contains("nach dem Commit")
            && !messages.Last().Contains("gespeichert und geprüft"),
            "an explicit description changed after commit must not pass exact readback");
        Console.WriteLine("PASS explicit description exact post-commit readback");

        (doc, app, instance, type, messages) = Setup();
        type.Parameters[BuiltInParameter.ALL_MODEL_DESCRIPTION].IsReadOnly = true;
        Run(doc, app, messages, ids: [instance.Id]);
        Check(messages.Last().Contains("Beschreibung") && doc.TransactionStarts == 0,
            "an explicit description still requires a writeable project description field");
        Console.WriteLine("PASS explicit description requires a writeable field");

        (doc, app, instance, type, messages) = Setup();
        doc.AfterCommit = _ => type.get_Parameter(BuiltInParameter.ASSEMBLY_CODE)!.Value = "not persisted";
        Run(doc, app, messages, ids: [instance.Id]);
        Check(messages.Last().Contains("nach dem Commit") && !messages.Last().Contains("1 Element(e) übertragen"),
            "commit without project readback must never report success");
        Console.WriteLine("PASS post-commit readback failure");

        (doc, app, instance, type, messages) = Setup();
        type.get_Parameter(BuiltInParameter.ASSEMBLY_CODE)!.IgnoreSet = true;
        Run(doc, app, messages, ids: [instance.Id]);
        Check(messages.Last().Contains("vor dem Commit") && doc.LastTransaction?.GetStatus() == TransactionStatus.RolledBack,
            "Set returning true without persisting the value must not report success");
        Console.WriteLine("PASS ignored Set cannot manufacture success");

        (doc, app, instance, type, messages) = Setup();
        doc.CommitResult = TransactionStatus.RolledBack;
        Run(doc, app, messages, ids: [instance.Id]);
        Check(messages.Last().Contains("nicht gespeichert") && !messages.Last().Contains("1 Element(e) übertragen"),
            "uncommitted transaction must not report success");
        Console.WriteLine("PASS rejected commit");

        (doc, app, instance, type, messages) = Setup();
        type.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_COMMENTS)!.IsReadOnly = true;
        Run(doc, app, messages, ids: [instance.Id]);
        Check(messages.Last().Contains("Typkommentare") && type.get_Parameter(BuiltInParameter.ASSEMBLY_CODE)!.AsString() == null,
            "read-only type must be rejected before writes");
        Console.WriteLine("PASS blocked type parameter");

        (doc, app, instance, type, messages) = Setup();
        ((FamilySymbol)type).Family.IsInPlace = true;
        Run(doc, app, messages, ids: [instance.Id]);
        Check(messages.Last().Contains("In-Place") && doc.EditFamilyCalls == 0, "in-place limitation not reported");
        Console.WriteLine("PASS unsupported in-place family");

        (doc, app, instance, type, messages) = Setup();
        Run(doc, app, messages, ids: [new ElementId(999)]);
        Check(messages.Last().Contains("999") && !messages.Last().Contains("1 Element(e) übertragen"), "stale selection not explained");
        Console.WriteLine("PASS stale selection");

        (doc, app, instance, type, messages) = Setup();
        Run(doc, app, messages, ids: [instance.Id, new ElementId(999)]);
        Check(type.get_Parameter(BuiltInParameter.ASSEMBLY_CODE)!.AsString() == null,
            "preflight must reject stale selection before changing another element");
        Console.WriteLine("PASS stale mixed selection preflight");

        (doc, app, instance, type, messages) = Setup();
        var siblingType = new FamilySymbol { Id = new(8) };
        var sibling = new FamilyInstance { Id = new(12), TypeId = siblingType.Id, Symbol = siblingType };
        doc.Elements.Add(siblingType.Id, siblingType);
        doc.Elements.Add(sibling.Id, sibling);
        siblingType.Parameters[BuiltInParameter.ALL_MODEL_TYPE_COMMENTS].RejectSet = true;
        Run(doc, app, messages, ids: [instance.Id, sibling.Id]);
        Check(type.Parameters[BuiltInParameter.ASSEMBLY_CODE].AsString() == null && doc.TransactionStarts == 1,
            "A failed write at the second selected type must also roll back the first type");
        Console.WriteLine("PASS failed multi-type assignment is atomic");

        (doc, app, instance, type, messages) = Setup();
        doc.CommitResult = TransactionStatus.Pending;
        Run(doc, app, messages, ids: [instance.Id]);
        Check(doc.LastTransaction is { Disposed: false } && app.IdlingSubscriptions == 1
            && messages.Last().Contains("nicht bestätigt"), "An unresolved BGK commit must retain its transaction and not report success");
        doc.LastTransaction!.Complete(TransactionStatus.Committed);
        app.Idle();
        Check(doc.LastTransaction.Disposed && app.IdlingSubscriptions == 0 && messages.Last().Contains("1 Element"),
            "Terminal BGK commit must verify the project and detach the completion callback");
        Console.WriteLine("PASS BGK pending completion");

        (doc, app, instance, type, messages) = Setup(false);
        Run(doc, app, messages, ids: [instance.Id]);
        Check(type.get_Parameter(BuiltInParameter.ASSEMBLY_CODE)!.AsString() == "67 Baugruppe", "system type not written");
        Console.WriteLine("PASS system type");

        (doc, app, instance, type, messages) = Setup();
        Run(doc, app, messages, ava: false, ids: [instance.Id]);
        Check(doc.EditFamilyCalls == 1, "BGK Manager family-edit route changed");
        Console.WriteLine("PASS manager family route preserved");

        (doc, app, instance, type, messages) = Setup(false);
        type.Parameters[BuiltInParameter.ALL_MODEL_DESCRIPTION].Value = "Existing project description";
        Run(doc, app, messages, ava: false, typeDescription: "", ids: [instance.Id]);
        Check(type.Parameters[BuiltInParameter.ALL_MODEL_DESCRIPTION].AsString() == ""
            && messages.Last().Contains("1 Element(e) übertragen"),
            "the historical non-AVA project type route must still write a blank description");
        Console.WriteLine("PASS manager system type description write preserved");

        (doc, app, instance, type, messages) = Setup();
        app.ActiveUIDocument = new UIDocument(new Document { Identity = doc.Identity, Elements = doc.Elements });
        Run(doc, app, messages, ids: [instance.Id]);
        Check(messages.Last().Contains("1 Element") && doc.EditFamilyCalls == 0, "Document.Equals wrapper identity rejected");
        Console.WriteLine("PASS equivalent document wrapper");

        (doc, app, instance, type, messages) = Setup();
        Run(doc, app, messages, bgk: " ", ids: [instance.Id]);
        Check(messages.Last().Contains("BGK-Schlüssel") && type.get_Parameter(BuiltInParameter.ASSEMBLY_CODE)!.AsString() == null,
            "blank BGK key must not be reported as assigned");
        Console.WriteLine("PASS invalid BGK key");
        FamilyActionTests.Run();
        (doc, app, instance, type, messages) = Setup();
        TaskDialog.OnConfirm = dialog =>
        {
            Check(dialog.DefaultButton == TaskDialogResult.No, "project assignment must default to No");
            app.ActiveUIDocument = new UIDocument(new Document());
        };
        try { Run(doc, app, messages, ids: [instance.Id]); }
        finally { TaskDialog.OnConfirm = null; }
        Check(doc.TransactionStarts == 0 && type.Parameters[BuiltInParameter.ASSEMBLY_CODE].AsString() == null,
            "project assignment wrote after the active document changed during consent");
        Console.WriteLine("PASS assignment revalidates the project after consent");
    }
}
