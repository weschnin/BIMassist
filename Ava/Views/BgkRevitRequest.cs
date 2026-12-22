namespace BIMassist.Ava.Views;

// Only scalar catalog data crosses from the modeless WPF surface into Revit.
internal sealed record BgkRevitType(string Key, string Description, string Number, string TypeDescription);

internal sealed record BgkCatalogSnapshot
{
    internal string TemplateJson { get; }
    internal string Identity { get; }
    internal BgkCatalogSnapshot(string templateJson)
    {
        TemplateJson = templateJson ?? throw new ArgumentNullException(nameof(templateJson));
        // Includes unsaved catalog AND identification-source edits, not just the XML source stamp.
        Identity = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(templateJson)));
    }
}

internal abstract record BgkRevitRequest
{
    internal sealed record Assign(BgkRevitType Type) : BgkRevitRequest;
    internal sealed record Clear : BgkRevitRequest;
    internal sealed record ChooseReference : BgkRevitRequest;
    internal sealed record SelectInvalidBgk(BgkCatalogSnapshot Catalog) : BgkRevitRequest;
    internal sealed record IsolateInvalidBgk(BgkCatalogSnapshot Catalog) : BgkRevitRequest;
    internal sealed record SetQuantityExclusion(bool Exclude) : BgkRevitRequest;
    internal sealed record SelectQuantityExcluded(bool Isolate) : BgkRevitRequest;
    internal sealed record ChooseTextSize : BgkRevitRequest
    {
        internal IReadOnlyList<BgkRevitType> Types { get; }
        internal BgkRevitType Type => Types[0]; // Compatibility for earlier single-type callers.
        internal ChooseTextSize(IEnumerable<BgkRevitType> types) => Types = Array.AsReadOnly(types.ToArray());
        internal ChooseTextSize(BgkRevitType type) : this([type]) { }
        public bool Equals(ChooseTextSize? other) => other != null && Types.SequenceEqual(other.Types);
        public override int GetHashCode() => TypeHash(Types);
    }
    internal sealed record GenerateText : BgkRevitRequest
    {
        internal IReadOnlyList<BgkRevitType> Types { get; }
        internal BgkRevitType Type => Types[0]; // Compatibility for earlier single-type callers.
        internal string Height { get; }
        internal string Depth { get; }
        internal GenerateText(IEnumerable<BgkRevitType> types, string height, string depth)
        {
            Types = Array.AsReadOnly(types.ToArray());
            Height = height;
            Depth = depth;
        }
        internal GenerateText(BgkRevitType type, string height, string depth) : this([type], height, depth) { }
        public bool Equals(GenerateText? other) => other != null && Height == other.Height && Depth == other.Depth
            && Types.SequenceEqual(other.Types);
        public override int GetHashCode() => HashCode.Combine(TypeHash(Types), Height, Depth);
    }

    private static int TypeHash(IEnumerable<BgkRevitType> types)
    {
        var hash = new HashCode();
        foreach (var type in types) hash.Add(type);
        return hash.ToHashCode();
    }
}
