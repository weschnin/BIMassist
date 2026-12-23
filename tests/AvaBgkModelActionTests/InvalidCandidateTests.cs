using Autodesk.Revit.DB;
using BIMassist.Ava.Core;
using BIMassist.Ava.Revit;

internal static class InvalidCandidateTests
{
    internal static void Run()
    {
        var template = new AvaTemplate { BgkCatalog = new(new("draft.xml", "BGK", "unchanged-source-hash"),
            [new("101", "Gruppe", "", [new("001", "Erster"), new("002", "Zweiter")])]) };
        var document = new Document();
        var view = new View { Id = new(100), Category = null };
        document.Elements.Add(view); document.ActiveView = view;
        void Add(long id, string? code, string? number, bool visible = true)
        {
            var type = new ElementType { Id = new(id + 1000) };
            if (code != null) type.BuiltIns[BuiltInParameter.ASSEMBLY_CODE] = new("code", SpecTypeId.String.Text, code, StorageType.String);
            if (number != null) type.BuiltIns[BuiltInParameter.ALL_MODEL_TYPE_COMMENTS] = new("number", SpecTypeId.String.Text, number, StorageType.String);
            var element = new FamilyInstance { Id = new(id), TypeId = type.Id };
            if (visible) element.VisibleInViews.Add(view.Id.Value);
            document.Elements.AddRange([type, element]);
        }
        Add(1, "101", "001"); Add(2, "101 Gruppe", "002");
        Add(3, null, null); Add(4, "unbekannt", "001"); Add(5, "101", "099");
        Add(6, "101 Gruppe veraltet", "001"); Add(7, "101", "001 "); Add(8, null, null, visible: false);
        Add(11, "[BIMassist-AVA:Exclude:1]invalid beforehand", "099");
        document.IsModifiable = true;
        AvaQuantityExclusionStorage.Set(document.GetElement(new ElementId(11))!, true);
        document.IsModifiable = false;
        var camera = new Element { Id = new(9), Category = new() { CanAddSubcategory = false } };
        camera.VisibleInViews.Add(100); document.Elements.Add(camera);
        var hidden = new FamilyInstance { Id = new(10) }; hidden.VisibleInViews.Add(100); hidden.HiddenInViews.Add(100); document.Elements.Add(hidden);
        var helper = typeof(AvaBgkRevitActions).Assembly.GetType("BIMassist.Ava.Revit.AvaInvalidBgkCandidates");
        Program.Check(helper != null, "Missing visible physical invalid-BGK catalog validation policy");
        var find = helper!.GetMethod("Find", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var result = (IReadOnlyList<ElementId>)find.Invoke(null, [document, view, TemplateJson.Serialize(template)])!;
        Program.Check(result.Select(id => id.Value).SequenceEqual(new long[] { 3, 4, 5, 6, 7 }),
            "Invalidity must use the exact edited catalog+type contract, not presence, mappings or resource categories");
        template.BgkCatalog.Entries[0].Types.Add(new("099", "Edited type"));
        result = (IReadOnlyList<ElementId>)find.Invoke(null, [document, view, TemplateJson.Serialize(template)])!;
        Program.Check(!result.Any(id => id.Value == 5), "Unsaved catalog edit must be honored without reloading source XML or requiring mappings");
        Console.WriteLine("PASS visible physical candidate selection and edited catalog validity");
    }
}
