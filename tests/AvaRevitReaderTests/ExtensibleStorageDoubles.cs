using Autodesk.Revit.DB.ExtensibleStorage;

namespace Autodesk.Revit.DB
{
    public partial class Element
    {
        private readonly Dictionary<Guid, Entity> entities = [];

        public Entity GetEntity(Schema schema) => entities.TryGetValue(schema.GUID, out var entity) ? entity.Copy() : new();

        public void SetEntity(Entity entity)
        {
            var schema = entity.Schema!;
            TrackChange(schema);
            entities[schema.GUID] = entity.Copy();
        }

        public bool DeleteEntity(Schema schema)
        {
            TrackChange(schema);
            return entities.Remove(schema.GUID);
        }

        private void TrackChange(Schema schema)
        {
            if (Document is not { IsModifiable: true }) throw new InvalidOperationException("Entity write requires a transaction.");
            var previous = GetEntity(schema);
            Document.RegisterRollback?.Invoke(() =>
            {
                if (previous.IsValid()) entities[schema.GUID] = previous;
                else entities.Remove(schema.GUID);
            });
        }
    }
}

namespace Autodesk.Revit.DB.ExtensibleStorage
{
    public enum AccessLevel { Public, Vendor }

    public sealed class Schema(Guid guid, AccessLevel writeAccessLevel = AccessLevel.Public, string? vendorId = null)
    {
        private static readonly Dictionary<Guid, Schema> registry = [];
        public Guid GUID => guid;
        public AccessLevel WriteAccessLevel { get; } = writeAccessLevel;
        public string? VendorId { get; } = vendorId;
        public static Schema? Lookup(Guid id) => registry.GetValueOrDefault(id);
        internal static Schema Add(Guid id, AccessLevel access, string? vendorId) => registry[id] = new(id, access, vendorId);
    }

    public sealed class SchemaBuilder(Guid guid)
    {
        private AccessLevel writeAccess = AccessLevel.Public;
        private string? vendorId;
        public void SetSchemaName(string name) { }
        public void SetReadAccessLevel(AccessLevel access) { }
        public void SetWriteAccessLevel(AccessLevel access) => writeAccess = access;
        public void SetVendorId(string value) => vendorId = value;
        public void AddSimpleField(string name, Type type) { }
        public Schema Finish() => Schema.Add(guid, writeAccess, vendorId);
    }

    public sealed class Entity(Schema? schema = null) : IDisposable
    {
        private readonly Dictionary<string, object> values = [];
        public Schema? Schema => schema;
        public bool IsValid() => Schema != null;
        public T Get<T>(string field) => (T)values[field];
        public void Set<T>(string field, T value) where T : notnull => values[field] = value;
        internal Entity Copy()
        {
            var copy = new Entity(Schema);
            foreach (var pair in values) copy.values.Add(pair.Key, pair.Value);
            return copy;
        }
        public void Dispose() { }
    }
}