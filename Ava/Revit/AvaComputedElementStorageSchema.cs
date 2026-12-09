using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace BIMassist.Ava.Revit;

internal static class AvaComputedElementStorageSchema
{
    private static readonly Guid StorageSchemaGuid = new("7e20d6e0-17cc-4bc8-94c5-91edb8fdc49a");
    private static readonly Guid ChunkSchemaGuid = new("eb9b89ae-3f70-4b2f-baf0-ef96d3a6e671");

    internal static Schema GetStorageSchema()
    {
        var existing = Schema.Lookup(StorageSchemaGuid);
        if (existing != null) return existing;
        var chunkSchema = GetChunkSchema();
        var builder = new SchemaBuilder(StorageSchemaGuid);
        builder.SetSchemaName("BIMassist_AVA_ComputedElementIds_v1");
        builder.SetReadAccessLevel(AccessLevel.Public);
        builder.SetWriteAccessLevel(AccessLevel.Public);
        builder.SetVendorId("github.com.weschnin");
        builder.AddSimpleField("SchemaVersion", typeof(int));
        builder.AddSimpleField("ChunkCount", typeof(int));
        var chunks = builder.AddArrayField("PayloadChunks", typeof(Entity));
        chunks.SetSubSchemaGUID(chunkSchema.GUID);
        return builder.Finish();
    }

    internal static Schema GetChunkSchema()
    {
        var existing = Schema.Lookup(ChunkSchemaGuid);
        if (existing != null) return existing;
        var builder = new SchemaBuilder(ChunkSchemaGuid);
        builder.SetSchemaName("BIMassist_AVA_ComputedElementIdsChunk_v1");
        builder.SetReadAccessLevel(AccessLevel.Public);
        builder.SetWriteAccessLevel(AccessLevel.Public);
        builder.SetVendorId("github.com.weschnin");
        builder.AddSimpleField("Index", typeof(int));
        builder.AddSimpleField("Payload", typeof(string));
        return builder.Finish();
    }
}
