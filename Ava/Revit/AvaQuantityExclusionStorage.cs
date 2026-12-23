using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace BIMassist.Ava.Revit;

/// <summary>Project data owned by each excluded instance. Deletion removes the entity in the same
/// Revit transaction, so Undo/Redo restores or removes both together without a cleanup transaction.</summary>
internal static class AvaQuantityExclusionStorage
{
    private static readonly Guid SchemaId = new("16B0BA2F-FFBC-46FB-9E9F-C49989256F84");
    internal const string LegacyTypeMarker = "[BIMassist-AVA:Exclude:1]";
    private const string IdField = "InstanceElementId";
    private const string UniqueIdField = "InstanceUniqueId";

    internal static Schema? FindSchema() => Schema.Lookup(SchemaId);

    internal static bool IsExcluded(Element element, Schema? schema)
    {
        if (schema != null && element.Id.Value > 0)
        {
            using var entity = element.GetEntity(schema);
            // Revit can copy an entity when duplicating/splitting an element. It is not consent
            // to exclude the new instance, even if an ElementId reference is remapped on copy.
            if (entity.IsValid() && entity.Get<ElementId>(IdField) == element.Id
                && string.Equals(entity.Get<string>(UniqueIdField), element.UniqueId, StringComparison.Ordinal))
                return true;
        }
        return IsLegacyExcluded(element.Document, element);
    }

    internal static bool IsLegacyExcluded(Document document, Element element)
    {
        var type = document.GetElement(element.GetTypeId()) as ElementType;
        var parameter = type?.get_Parameter(BuiltInParameter.ASSEMBLY_CODE);
        return parameter?.StorageType == StorageType.String
            && parameter.AsString()?.StartsWith(LegacyTypeMarker, StringComparison.Ordinal) == true;
    }

    internal static void MigrateLegacyTypeExclusion(Document document, Element element)
    {
        var type = document.GetElement(element.GetTypeId()) as ElementType;
        var parameter = type?.get_Parameter(BuiltInParameter.ASSEMBLY_CODE);
        var value = parameter?.StorageType == StorageType.String ? parameter.AsString() : null;
        if (string.IsNullOrEmpty(value) || !value.StartsWith(LegacyTypeMarker, StringComparison.Ordinal)) return;

        using var collector = new FilteredElementCollector(document);
        foreach (var instance in collector.WhereElementIsNotElementType()
            .Where(AvaPhysicalModelCandidates.IsCandidate)
            .Where(candidate => candidate.GetTypeId() == type!.Id))
            Set(instance, true);
        if (parameter == null || !parameter.Set(value[LegacyTypeMarker.Length..]))
            throw new InvalidOperationException($"Der alte Mengenausschluss für Typ {type!.Id.Value} konnte nicht migriert werden.");
    }

    internal static void Set(Element element, bool exclude)
    {
        if (!element.Document.IsModifiable || element.Id.Value <= 0 || !AvaPhysicalModelCandidates.IsCandidate(element)
            || string.IsNullOrEmpty(element.UniqueId))
            throw new InvalidOperationException("Der Mengenausschluss erfordert ein Bauteil mit gültiger Instanz-ID und eine aktive Revit-Transaktion.");

        if (!exclude)
        {
            if (FindSchema() is not { } existing || !element.DeleteEntity(existing))
                throw new InvalidOperationException($"Mengenausschluss für Element {element.Id.Value} konnte nicht entfernt werden.");
            return;
        }

        var schema = FindSchema() ?? CreateSchema();
        using var entity = new Entity(schema);
        entity.Set(IdField, element.Id);
        entity.Set(UniqueIdField, element.UniqueId);
        element.SetEntity(entity);
    }

    private static Schema CreateSchema()
    {
        var builder = new SchemaBuilder(SchemaId);
        builder.SetSchemaName("BIMassistAVAQuantityExcludedInstance");
        builder.SetReadAccessLevel(AccessLevel.Public);
        builder.SetWriteAccessLevel(AccessLevel.Vendor);
        builder.SetVendorId("github.com.weschnin");
        builder.AddSimpleField(IdField, typeof(ElementId));
        builder.AddSimpleField(UniqueIdField, typeof(string));
        return builder.Finish();
    }
}