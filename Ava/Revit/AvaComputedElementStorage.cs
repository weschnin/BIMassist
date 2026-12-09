using System.IO;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using BIMassist.Ava.Core;

namespace BIMassist.Ava.Revit;

/// <summary>Stores computed model ElementIds in the active Revit project, never in the AVA template.</summary>
internal static class AvaComputedElementStorage
{
    private const int SchemaVersion = 1;

    internal static IReadOnlySet<long> Load(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var schema = AvaComputedElementStorageSchema.GetStorageSchema();
        var stores = FindStores(document, schema);
        if (stores.Count == 0) return new HashSet<long>();
        if (stores.Count != 1)
            throw new InvalidDataException("Das Revit-Projekt enthält mehrere Speicher für berechnete AVA-ElementIDs.");
        var entity = stores[0].GetEntity(schema);
        if (entity.Get<int>("SchemaVersion") != SchemaVersion)
            throw new InvalidDataException("Die gespeicherten berechneten AVA-ElementIDs verwenden eine unbekannte Version.");
        var expectedCount = entity.Get<int>("ChunkCount");
        var chunkEntities = entity.Get<IList<Entity>>("PayloadChunks");
        if (expectedCount < 0 || chunkEntities == null || chunkEntities.Count != expectedCount)
            throw new InvalidDataException("Der Speicher der berechneten AVA-ElementIDs ist unvollständig.");
        var ordered = chunkEntities.Select(chunk => (Index: chunk.Get<int>("Index"), Payload: chunk.Get<string>("Payload")))
            .OrderBy(chunk => chunk.Index).ToArray();
        if (ordered.Where((chunk, index) => chunk.Index != index).Any())
            throw new InvalidDataException("Die Datenblöcke der berechneten AVA-ElementIDs sind doppelt oder fehlen.");
        return AvaComputedElementIds.Decode(ordered.Select(chunk => chunk.Payload));
    }

    /// <summary>Must be called inside the caller's explicit Revit transaction.</summary>
    internal static void Save(Document document, IEnumerable<long> elementIds)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(elementIds);
        if (!document.IsModifiable)
            throw new InvalidOperationException("Berechnete AVA-ElementIDs dürfen nur innerhalb einer ausdrücklich gestarteten Revit-Transaktion gespeichert werden.");
        var chunks = AvaComputedElementIds.Encode(elementIds);
        var schema = AvaComputedElementStorageSchema.GetStorageSchema();
        var chunkSchema = AvaComputedElementStorageSchema.GetChunkSchema();
        var stores = FindStores(document, schema);
        if (stores.Count > 1)
            throw new InvalidDataException("Das Revit-Projekt enthält mehrere Speicher für berechnete AVA-ElementIDs; der vorhandene Zustand bleibt unverändert.");
        var chunkEntities = new List<Entity>(chunks.Count);
        for (var index = 0; index < chunks.Count; index++)
        {
            var chunk = new Entity(chunkSchema);
            chunk.Set("Index", index);
            chunk.Set("Payload", chunks[index]);
            chunkEntities.Add(chunk);
        }
        var entity = new Entity(schema);
        entity.Set("SchemaVersion", SchemaVersion);
        entity.Set("ChunkCount", chunkEntities.Count);
        entity.Set<IList<Entity>>("PayloadChunks", chunkEntities);
        (stores.SingleOrDefault() ?? DataStorage.Create(document)).SetEntity(entity);
        if (!Load(document).SetEquals(AvaComputedElementIds.Decode(chunks)))
            throw new InvalidOperationException("Die Rückleseprüfung der berechneten ElementIDs im Revit-Projekt ist fehlgeschlagen.");
    }

    private static List<DataStorage> FindStores(Document document, Schema schema) =>
        new FilteredElementCollector(document).OfClass(typeof(DataStorage)).Cast<DataStorage>()
            .Where(store => store.GetEntity(schema).IsValid()).ToList();
}
