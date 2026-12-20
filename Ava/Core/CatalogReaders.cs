using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace BIMassist.Ava.Core;

public sealed record SourceStamp(string FileName, string Format, string Sha256,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? X82SnapshotBase64 = null);
public sealed record Catalog<T>(SourceStamp Source, List<T> Entries);
public sealed record BgkType(string Number, string Description)
{
    public override string ToString() => Number + " — " + Description;
}
public sealed record BgkEntry(string Key, string Description, string Category, List<BgkType> Types)
{
    public override string ToString() => Key + " — " + Description;
}
public sealed record LvEntry(string Id, string BoqId, List<string> NumberParts, string Ordinal, string Text, string Description, string Unit)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public decimal? UnitPrice { get; init; }
    public override string ToString() => Ordinal + " | " + Unit + " | " + Text;
}
public sealed record SharedParameter(Guid Guid, string Name, string Spec, string Group)
{
    public override string ToString() => Name + " | " + Spec + " | " + Guid;
}

/// <summary>Shared effective-price boundary. Imported catalog objects remain immutable.</summary>
public static class AvaPricing
{
    private static readonly XNamespace Ns = "http://www.gaeb.de/GAEB_DA_XML/DA82/3.3";
    private sealed record Snapshot(XElement? Root);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SourceStamp, Snapshot> Snapshots = new();
    private static XElement? Source(AvaTemplate template) => Snapshots.GetValue(template.LvCatalog.Source, stamp =>
    {
        try
        {
            if (stamp.X82SnapshotBase64 is not { } encoded || encoded.Length > ((CatalogReaders.MaxBytes + 2) / 3) * 4) return new(null);
            var bytes = Convert.FromBase64String(encoded);
            if (bytes.Length > CatalogReaders.MaxBytes || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(stamp.Sha256, StringComparison.OrdinalIgnoreCase)) return new(null);
            var root = CatalogReaders.Xml(bytes);
            return new(root.Name == Ns + "GAEB" ? root : null);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException) { return new(null); }
    }).Root;

    internal static string? CanonicalPriceSource(string? digest) =>
        digest is { Length: 64 } && digest.All(char.IsAsciiHexDigit) ? digest.ToUpperInvariant() : null;

    internal static bool MatchesPriceSource(LvPriceOverride price, string? canonicalSource) =>
        canonicalSource != null && CanonicalPriceSource(price.SourceSha256) == canonicalSource;

    internal static IReadOnlyDictionary<(string BoqId, string LvItemId), LvPriceOverride> ActivePriceOverrides(AvaTemplate template)
    {
        var source = CanonicalPriceSource(template.LvCatalog.Source.Sha256);
        return (template.LvPriceOverrides ?? []).Where(price => MatchesPriceSource(price, source))
            .ToDictionary(price => (price.BoqId, price.LvItemId));
    }

    public static IReadOnlyList<LvEntry> WithEffectivePrices(AvaTemplate template, IReadOnlyList<LvEntry> entries)
    {
        var overrides = ActivePriceOverrides(template);
        var sourceItems = Source(template)?.Descendants(Ns + "Item").ToLookup(item =>
            ((string?)item.Ancestors(Ns + "BoQ").FirstOrDefault()?.Attribute("ID"), (string?)item.Attribute("ID")));
        return entries.Select(entry => overrides.TryGetValue((entry.BoqId, entry.Id), out var price)
            ? entry with { UnitPrice = price.UnitPrice }
            : entry.UnitPrice.HasValue ? entry : entry with
            { UnitPrice = CatalogReaders.ReadPrice(sourceItems?[(entry.BoqId, entry.Id)].SingleOrDefault()?.Element(Ns + "UP")) }).ToArray();
    }

    public static decimal? EffectiveUnitPrice(AvaTemplate template, string itemId) =>
        template.EffectiveLvEntries.SingleOrDefault(entry => entry.Id == itemId)?.UnitPrice;

    internal const string UnitPriceInputError = "EP als nichtnegative Zahl bis 9999999999,999 mit höchstens drei Nachkommastellen eingeben.";

    internal static bool IsEditableUnitPrice(decimal value) =>
        value is >= 0 and <= 9999999999.999m && decimal.Round(value, 3) == value;

    public static decimal? ParseUnitPrice(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!decimal.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var value) || !IsEditableUnitPrice(value))
            throw new InvalidDataException(UnitPriceInputError);
        return value;
    }

    public static decimal? EffectiveVat(AvaTemplate template, LvEntry entry)
    {
        var root = Source(template);
        var boq = root?.Descendants(Ns + "BoQ").SingleOrDefault(node => (string?)node.Attribute("ID") == entry.BoqId);
        if (boq == null) return null;
        var item = boq.Descendants(Ns + "Item").SingleOrDefault(node => (string?)node.Attribute("ID") == entry.Id);
        XElement? origin = item;
        if (origin == null && template.LvSupplements?.SingleOrDefault(s => s.Id == entry.Id) is { } supplement)
        {
            var anchor = SourceVatAnchor(supplement.Title, id => template.LvProjectTitles?.SingleOrDefault(t => t.Id == id));
            origin = boq.Descendants(Ns + "BoQCtgy").SingleOrDefault(node => (string?)node.Attribute("ID") == anchor.CategoryId);
        }
        return ReadVat(boq, origin).Rate;
    }

    internal static LvTitleAnchor SourceVatAnchor(LvTitleAnchor anchor, Func<string, LvProjectTitle?> projectTitle)
    {
        // Project titles do not store tax declarations: inherit through them from the source title or BoQ.
        while (projectTitle(anchor.CategoryId) is { } title) anchor = title.Parent;
        return anchor;
    }

    internal readonly record struct Vat(decimal? Rate, bool Invalid = false)
    {
        internal bool Matches(Vat other) => !Invalid && !other.Invalid && Rate == other.Rate;
    }

    internal static Vat ReadVat(XElement boq, XElement? origin)
    {
        foreach (var node in (origin?.AncestorsAndSelf() ?? []).Where(node => node.Name == Ns + "Item" || node.Name == Ns + "BoQCtgy"))
            if (ReadVatDeclaration(node) is { } declared) return declared;
        var infos = boq.Elements(Ns + "BoQInfo").Take(2).ToArray();
        return infos.Length == 1 ? ReadVatDeclaration(infos[0]) ?? default : new(null, Invalid: infos.Length > 1);
    }

    // Missing declarations inherit. A present but invalid/ambiguous declaration must not
    // look like absence to an importing overlay, nor fall back to a surrounding rate.
    internal static Vat? ReadVatDeclaration(XElement node)
    {
        XElement? holder = node;
        if (node.Name != Ns + "Item")
        {
            var totals = node.Elements(Ns + "Totals").Take(2).ToArray();
            if (totals.Length > 1) return new(null, Invalid: true);
            holder = totals.FirstOrDefault();
        }
        var rates = holder?.Elements(Ns + "VAT").Take(2).ToArray();
        if (rates == null || rates.Length == 0) return null;
        return rates.Length == 1 && !rates[0].HasElements && CatalogReaders.TryReadXmlDecimal(rates[0], out var value) && value is >= 0 and <= 100
            ? new(value) : new(null, Invalid: true);
    }

    public static AvaPriceSummary Calculate(AvaTemplate template, IEnumerable<(string ItemId, string Unit, decimal Quantity)> rows)
    {
        var entries = template.EffectiveLvEntries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        decimal net = 0, gross = 0;
        int missing = 0, unknownVat = 0;
        foreach (var row in rows)
        {
            if (!entries.TryGetValue(row.ItemId, out var entry) || entry.Unit != row.Unit || entry.UnitPrice is not { } price)
            { missing++; continue; }
            var amount = row.Quantity * price;
            net += amount;
            if (EffectiveVat(template, entry) is { } vat) gross += amount * (1 + vat / 100);
            else unknownVat++;
        }
        return new(net, unknownVat == 0 ? gross : null, missing, unknownVat);
    }

    public static AvaPriceSummary CalculateAtVatRate(AvaTemplate template,
        IEnumerable<(string ItemId, string Unit, decimal Quantity)> rows, decimal vatPercent)
    {
        if (vatPercent is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(vatPercent), "Der MwSt-Prozentsatz muss zwischen 0 und 100 liegen.");
        var entries = template.EffectiveLvEntries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        decimal net = 0;
        int missing = 0;
        foreach (var row in rows)
        {
            if (!entries.TryGetValue(row.ItemId, out var entry) || entry.Unit != row.Unit || entry.UnitPrice is not { } price)
            { missing++; continue; }
            net = checked(net + checked(row.Quantity * price));
        }
        var vat = checked(net * vatPercent / 100m);
        return new(net, checked(net + vat), missing, 0);
    }
}

public sealed record AvaPriceSummary(decimal Net, decimal? Gross, int MissingPriceRows, int UnknownVatRows);

/// <summary>Read-only readers for the supplied DA82/3.3, Baugruppe XML and Revit definition TXT formats.
/// They do not bind parameters, infer model identity, or validate the full GAEB XSD.</summary>
public static class CatalogReaders
{
    public const int MaxBytes = 32 * 1024 * 1024;
    private const string GaebNamespace = "http://www.gaeb.de/GAEB_DA_XML/DA82/3.3";

    public static Catalog<LvEntry> ReadX82(Stream input, string fileName)
    {
        var bytes = ReadBytes(input);
        var root = Xml(bytes);
        XNamespace ns = GaebNamespace;
        if (root.Name != ns + "GAEB") throw new InvalidDataException("Nur GAEB DA82 / 3.3 wird gelesen.");
        var entries = new List<LvEntry>();
        foreach (var item in root.Descendants(ns + "Item"))
        {
            var boq = item.Ancestors(ns + "BoQ").FirstOrDefault() ?? throw new InvalidDataException("LV-Position ohne BoQ.");
            var parts = item.Ancestors(ns + "BoQCtgy").Reverse().Select(x => RequiredAttribute(x, "RNoPart")).ToList();
            parts.Add(RequiredAttribute(item, "RNoPart"));
            var index = (string?)item.Attribute("RNoIndex");
            if (!string.IsNullOrEmpty(index)) parts.Add(index);
            string outline = Text(item.Descendants(ns + "OutlineText").FirstOrDefault());
            string detail = Text(item.Descendants(ns + "DetailTxt").FirstOrDefault());
            entries.Add(new(RequiredAttribute(item, "ID"), RequiredAttribute(boq, "ID"), parts,
                string.Join(".", parts), string.IsNullOrWhiteSpace(outline) ? detail : outline, detail, item.Element(ns + "QU")?.Value ?? "")
            { UnitPrice = ReadPrice(item.Element(ns + "UP")) });
        }
        Unique(entries.Select(e => e.Id), "LV-ID");
        Unique(entries.Select(e => e.BoqId + "\0" + e.Ordinal), "LV-OZ");
        var catalog = new Catalog<LvEntry>(Stamp(bytes, fileName, "GAEB DA82/3.3") with { X82SnapshotBase64 = Convert.ToBase64String(bytes) }, entries);
        if (entries.Count == 0 && !LvSourceLayout.From(catalog).HasAuthoringTarget)
            throw new InvalidDataException("Keine LV-Positionen oder nutzbaren Titel mit originaler BoQBkdn gefunden.");
        return catalog;
    }

    public static Catalog<BgkEntry> ReadBgk(Stream input, string fileName)
    {
        var bytes = ReadBytes(input);
        var root = Xml(bytes);
        if (root.Name != "Baugruppe") throw new InvalidDataException("Baugruppe-XML erwartet (ohne Namensraum).");
        var entries = root.DescendantsAndSelf("Baugruppe").Select(x => new BgkEntry(
            RequiredValue(x, "Key"), x.Element("Description")?.Value ?? "", x.Element("Category")?.Value ?? "",
            x.Element("Typmarkierungen")?.Elements("Typmarkierung").Select(t => new BgkType(RequiredValue(t, "Typnummer"), t.Element("Typbezeichnung")?.Value ?? "")).ToList() ?? [])).ToList();
        Unique(entries.Select(e => e.Key), "BGK-Schlüssel");
        foreach (var entry in entries) Unique(entry.Types.Select(t => t.Number), "Typnummer in " + entry.Key);
        return new(Stamp(bytes, fileName, "Baugruppe XML"), entries);
    }

    public static Catalog<SharedParameter> ReadSharedParameters(Stream input, string fileName)
    {
        var bytes = ReadBytes(input);
        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true);
        var entries = new List<SharedParameter>();
        Dictionary<string, int>? header = null;
        try
        {
            while (reader.ReadLine() is { } line)
            {
                var cells = line.Split('\t');
                if (cells[0] == "*PARAM")
                {
                    header = cells.Select((v, i) => (v, i)).ToDictionary(x => x.v, x => x.i, StringComparer.Ordinal);
                    continue;
                }
                if (cells[0] != "PARAM") continue;
                string Field(string name) => header != null && header.TryGetValue(name, out var i) && i < cells.Length ? cells[i] : throw new InvalidDataException("Fehlende PARAM-Spalte: " + name);
                if (!Guid.TryParseExact(Field("GUID"), "D", out var guid) || guid == Guid.Empty) throw new InvalidDataException("Ungültige Parameter-GUID.");
                var name = Field("NAME"); var spec = Field("DATATYPE");
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(spec)) throw new InvalidDataException("Parametername / Datentyp fehlt.");
                entries.Add(new(guid, name, spec, Field("GROUP")));
            }
        }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("TXT-Zeichenkodierung ist ungültig.", ex); }
        catch (ArgumentException ex) { throw new InvalidDataException("Doppelte PARAM-Spalten.", ex); }
        if (entries.Count == 0) throw new InvalidDataException("Keine gemeinsamen Parameterdefinitionen gefunden.");
        Unique(entries.Select(e => e.Guid.ToString()), "Parameter-GUID");
        return new(Stamp(bytes, fileName, "Revit shared parameters"), entries);
    }

    internal static decimal? ReadPrice(XElement? element)
    {
        if (element == null) return null;
        if (!TryReadXmlDecimal(element, out var value))
            throw new InvalidDataException("Ungültiger Einheitspreis im Stamm-LV.");
        return value;
    }

    // xs:decimal collapses XML whitespace and allows a sign; editor input uses a separate policy.
    internal static bool TryReadXmlDecimal(XElement element, out decimal value) => decimal.TryParse(
        element.Value.Trim(' ', '\t', '\r', '\n'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
        CultureInfo.InvariantCulture, out value);

    internal static byte[] ReadBytes(Stream input)
    {
        using var buffer = new MemoryStream();
        var block = new byte[8192]; int count;
        while ((count = input.Read(block, 0, block.Length)) != 0)
        {
            if (buffer.Length + count > MaxBytes) throw new InvalidDataException("Datei überschreitet 32 MiB.");
            buffer.Write(block, 0, count);
        }
        return buffer.ToArray();
    }
    internal static XElement Xml(byte[] bytes)
    {
        try
        {
            using var input = new MemoryStream(bytes, false);
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxBytes };
            // Check the whole tree before any recursive layout, schema or markup processing.
            using (var probe = XmlReader.Create(input, settings))
                while (probe.Read())
                    if (probe.NodeType == XmlNodeType.Element && probe.Depth >= 64)
                        throw new InvalidDataException("XML-Verschachtelung überschreitet 64 Elementebenen.");
            input.Position = 0;
            using var reader = XmlReader.Create(input, settings);
            return XDocument.Load(reader).Root ?? throw new InvalidDataException("Leeres XML.");
        }
        catch (XmlException ex) { throw new InvalidDataException("Ungültiges XML: " + ex.Message, ex); }
    }
    private static SourceStamp Stamp(byte[] bytes, string fileName, string format) => new(Path.GetFileName(fileName), format, Convert.ToHexString(SHA256.HashData(bytes)));
    private static string RequiredValue(XElement element, string name) => NotEmpty(element.Element(name)?.Value, name);
    private static string RequiredAttribute(XElement element, string name) => NotEmpty((string?)element.Attribute(name), name);
    private static string NotEmpty(string? value, string name) => !string.IsNullOrWhiteSpace(value) ? value : throw new InvalidDataException("Fehlender Schlüssel: " + name);
    private static string Text(XElement? element) => element == null ? "" : string.Join("\n", element.Descendants().Where(x => x.Name.LocalName == "p").Select(x => x.Value)).Trim() is { Length: > 0 } paragraphs ? paragraphs : element.Value.Trim();
    private static void Unique(IEnumerable<string> keys, string label)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys) if (!set.Add(key)) throw new InvalidDataException("Doppelter " + label + ": " + key);
    }
}

/// <summary>Original GAEB field definitions and semantic OZ keys, shared by placement and export.</summary>
internal sealed class LvBoqBreakdown
{
    internal readonly record struct Field(string Type, int Length, bool Numeric);

    internal IReadOnlyList<Field> Fields { get; }
    internal int ItemDepth { get; }
    internal Field? Index => Fields.Count > ItemDepth + 1 ? Fields[ItemDepth + 1] : null;

    private LvBoqBreakdown(List<Field> fields, int itemDepth) => (Fields, ItemDepth) = (fields, itemDepth);

    internal static LvBoqBreakdown Read(XElement boq)
    {
        var ns = boq.Name.Namespace;
        var breakdown = RequiredElement(boq, "BoQInfo").Elements(ns + "BoQBkdn").ToArray();
        if (breakdown.Length is < 1 or > 7) throw new InvalidDataException("Originale BoQBkdn fehlt oder ist ungültig; bitte das LV erneut importieren.");
        var fields = new List<Field>();
        foreach (var field in breakdown)
        {
            if (field.Descendants().Any(x => x.Name.Namespace != ns)) throw new InvalidDataException("Fremder Namensraum in BoQBkdn.");
            var type = RequiredElement(field, "Type").Value;
            var num = RequiredElement(field, "Num").Value;
            if (!int.TryParse(RequiredElement(field, "Length").Value, NumberStyles.None, CultureInfo.InvariantCulture, out int length) || length is < 1 or > 14 || num is not ("Yes" or "No"))
                throw new InvalidDataException("Ungültige originale BoQBkdn-Länge oder Num.");
            fields.Add(new(type, length, num == "Yes"));
        }
        int itemDepth = fields.FindIndex(x => x.Type == "Item");
        if (itemDepth < 0 || fields.Count(x => x.Type == "Item") != 1 ||
            fields.Take(itemDepth).Where((x, i) => x.Type != "BoQLevel" && !(i == 0 && x.Type == "Lot")).Any() ||
            fields.Skip(itemDepth + 1).Any(x => x.Type != "Index" || x.Length != 1) || fields.Count > itemDepth + 2)
            throw new InvalidDataException("Ungültige Reihenfolge der originalen BoQBkdn.");
        return new(fields, itemDepth);
    }

    internal string CanonicalItem(string part, string? suffix) => CanonicalNumber(part, Fields[ItemDepth], suffix, Index);
    internal string CanonicalLevel(int depth, string part) => CanonicalNumber(part, Fields[depth], null, null);
    internal string LevelSortKey(int depth, string part) => SortKey(part, Fields[depth]);
    internal string ItemSortKey(string part, string? suffix) => SortKey(part, Fields[ItemDepth]) +
        (suffix == null ? "" : "." + (Index is { } index ? SortKey(suffix, index) : "\uffff" + suffix));

    internal static IEnumerable<XElement> NumberedPositions(XElement itemList)
    {
        var ns = itemList.Name.Namespace;
        return itemList.Elements().Where(element => element.Name == ns + "Item" || element.Name == ns + "MarkupItem");
    }

    internal static string CanonicalNumber(string part, Field field, string? suffix, Field? index)
    {
        var canonical = CheckPart(part, field);
        if (suffix == null) return canonical;
        if (index == null) throw new InvalidDataException("RNoIndex ohne originale Index-Gliederung.");
        return canonical + "." + CheckPart(suffix, index.Value);
    }

    private static string CheckPart(string part, Field field)
    {
        if (part.Length == 0 || part.Length > field.Length || part.Any(c => field.Numeric ? c is < '0' or > '9' : !(c is >= '0' and <= '9' or >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_')))
            throw new InvalidDataException("Teil-OZ passt nicht zur originalen BoQBkdn: " + part);
        return field.Numeric ? part.TrimStart('0') : part;
    }

    private static string SortKey(string part, Field field)
    {
        try { CheckPart(part, field); }
        catch (InvalidDataException) { return "\uffff" + part; }
        return field.Numeric ? part.PadLeft(field.Length, '0') : part;
    }

    internal static XElement RequiredElement(XElement parent, string name)
    {
        var matches = parent.Elements(parent.Name.Namespace + name).ToArray();
        return matches.Length == 1 ? matches[0] : throw new InvalidDataException("Fehlendes oder doppeltes " + name + " im X82-Snapshot.");
    }
}

/// <summary>Exact source-title and position placement; no similar text/OZ fallback.</summary>
internal sealed class LvSourceLayout
{
    internal sealed record Title(LvTitleAnchor Anchor, List<string> PositionIds)
    {
        internal HashSet<string> SourceNumbers { get; } = new(StringComparer.Ordinal);
        internal string? SourceNumberError { get; set; }
        internal HashSet<string> ChildNumbers { get; } = new(StringComparer.Ordinal);
        internal bool CanHostTitles { get; set; }
        internal string? StructureError { get; set; }
    }
    internal Dictionary<string, Title> Titles { get; } = new(StringComparer.Ordinal);
    private Dictionary<string, Title> Sections { get; } = new(StringComparer.Ordinal);
    internal List<LvProjectTitle> PlacedProjectTitles { get; } = [];
    internal Dictionary<string, string> ProjectTitleErrors { get; } = new(StringComparer.Ordinal);
    private HashSet<string> ProjectTitleIds { get; } = new(StringComparer.Ordinal);
    private HashSet<string> PlacedProjectTitleIds { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, Title> PositionTitles { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> XmlIds { get; } = new(StringComparer.Ordinal);
    internal string? Error { get; private set; }
    internal string? BreakdownError { get; private set; }
    private LvBoqBreakdown? Breakdown { get; set; }
    internal string PositionSortKey(string number)
    {
        if (Breakdown == null) return number;
        var parts = number.Split('.', 2);
        return Breakdown.ItemSortKey(parts[0], parts.Length == 2 ? parts[1] : null);
    }
    internal bool HasAuthoringTarget => Sections.Values.Any(s => PositionPlacementError(s.Anchor) == null || ProjectTitleParentError(s.Anchor) == null);

    internal static LvSourceLayout From(Catalog<LvEntry> catalog, IEnumerable<LvProjectTitle>? projectTitles = null)
    {
        var result = new LvSourceLayout();
        Title AddSection(LvTitleAnchor anchor)
        {
            var title = new Title(anchor, []);
            if (!result.Sections.TryAdd(anchor.Key, title)) throw new InvalidDataException("LV-Titel ist nicht eindeutig.");
            return title;
        }
        void AddPosition(Title title, string id)
        {
            title.PositionIds.Add(id);
            if (!result.PositionTitles.TryAdd(id, title)) throw new InvalidDataException("LV-Position ist nicht eindeutig.");
        }

        try
        {
            if (catalog.Source.X82SnapshotBase64 is not { } encoded)
            {
                result.BreakdownError = "Eingebetteter X82-Snapshot mit originaler BoQBkdn fehlt; bitte das Stamm-LV erneut importieren.";
                // Legacy templates lack the XML tree. Use only existing exact inferred title paths.
                foreach (var group in catalog.Entries.GroupBy(entry => new LvTitleAnchor(entry.BoqId, "", entry.NumberParts.SkipLast(1).ToList()).Key))
                {
                    var first = group.First();
                    var title = AddSection(new(first.BoqId, "", first.NumberParts.SkipLast(1).ToList()));
                    result.Titles.Add(title.Anchor.Key, title);
                    foreach (var item in group) AddPosition(title, item.Id);
                }
                result.ResolveProjectTitles(projectTitles);
                return result;
            }
            if (encoded.Length > ((CatalogReaders.MaxBytes + 2) / 3) * 4) throw new InvalidDataException("LV-Snapshot überschreitet das Größenlimit.");
            var bytes = Convert.FromBase64String(encoded);
            if (bytes.Length > CatalogReaders.MaxBytes || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(catalog.Source.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("LV-Snapshot hat einen abweichenden SHA-256-Wert.");
            XNamespace ns = "http://www.gaeb.de/GAEB_DA_XML/DA82/3.3";
            var root = CatalogReaders.Xml(bytes);
            if (root.Name != ns + "GAEB") throw new InvalidDataException("Kein DA82-Snapshot.");
            foreach (var value in root.DescendantsAndSelf().Attributes("ID").Select(a => a.Value)) result.XmlIds.Add(value);
            var structuralIds = new HashSet<string>(StringComparer.Ordinal);
            var masterIds = catalog.Entries.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            var boqs = root.Descendants(ns + "BoQ").ToArray();
            if (boqs.Length != 1) result.BreakdownError = "LV-Ergänzungen benötigen genau ein Quell-LV (BoQ) für den GAEB-Export.";
            else
            {
                try { result.Breakdown = LvBoqBreakdown.Read(boqs[0]); }
                catch (InvalidDataException ex) { result.BreakdownError = ex.Message; }
            }
            foreach (var boq in boqs)
            {
                string boqId = (string?)boq.Attribute("ID") ?? "";
                if (boqId.Length == 0) continue;
                Visit(boq, boqId, "", [], null);
            }
            void Visit(XElement section, string boqId, string categoryId, List<string> parts, string? ancestorError)
            {
                if (!structuralIds.Add(categoryId.Length == 0 ? boqId : categoryId)) throw new InvalidDataException("LV-Titel-ID ist nicht eindeutig.");
                var bodies = section.Elements(ns + "BoQBody").ToArray();
                var title = AddSection(new(boqId, categoryId, parts));
                title.StructureError = ancestorError;
                if (bodies.Length > 1 || (bodies.Length == 0 && categoryId.Length == 0))
                {
                    title.StructureError = "Kein eindeutiger Hauptteil im Stamm-LV.";
                    return;
                }
                var body = bodies.SingleOrDefault();
                var subgroups = body?.Elements(ns + "BoQCtgy").ToArray() ?? [];
                var itemLists = body?.Elements(ns + "Itemlist").ToArray() ?? [];
                if (itemLists.Length > 1 || (itemLists.Length > 0 && body!.Elements().Count() != 1)
                    || (body?.Elements().Any(e => e.Name != ns + "BoQCtgy" && e.Name != ns + "Itemlist"
                        && e.Name != ns + "Remark" && e.Name != ns + "PerfDescr") ?? false))
                    title.StructureError = "Mehrdeutiger oder nicht unterstützter Hauptteil im Stamm-LV.";
                if (result.Breakdown is { } sourceBreakdown && subgroups.Length > 0)
                {
                    try
                    {
                        if (parts.Count >= sourceBreakdown.ItemDepth) throw new InvalidDataException("Stamm-LV enthält Titel unterhalb der originalen BoQBkdn.");
                        foreach (var category in subgroups)
                        {
                            var key = sourceBreakdown.CanonicalLevel(parts.Count, (string?)category.Attribute("RNoPart") ?? "");
                            if (!title.ChildNumbers.Add(key)) throw new InvalidDataException("Doppelte semantische Titel-OZ im Stamm-LV.");
                        }
                    }
                    catch (InvalidDataException ex) { title.StructureError = ex.Message; }
                }
                foreach (var category in subgroups)
                    if ((string?)category.Attribute("ID") is { Length: > 0 } id && (string?)category.Attribute("RNoPart") is { Length: > 0 } part)
                        Visit(category, boqId, id, [.. parts, part], title.StructureError);
                    else title.StructureError = "Stamm-LV enthält einen Titel ohne ID oder Teil-OZ.";
                title.CanHostTitles = !itemLists.SelectMany(list => list.Elements()).Any();
                var positions = itemLists.SelectMany(list => list.Elements(ns + "Item"))
                    .Select(item => (string?)item.Attribute("ID") ?? "").ToArray();
                if (itemLists.Length > 1 || subgroups.Length > 0
                    || positions.Any(id => !masterIds.Contains(id))) return;
                result.Titles.Add(title.Anchor.Key, title);
                foreach (var id in positions) AddPosition(title, id);
                if (result.Breakdown is not { } breakdown) return;
                foreach (var item in itemLists.SelectMany(LvBoqBreakdown.NumberedPositions))
                {
                    try
                    {
                        if ((string?)item.Attribute("RNoPart") is not { Length: > 0 } part)
                            throw new InvalidDataException("Fehlendes oder ungültiges RNoPart im Stamm-LV.");
                        if (!title.SourceNumbers.Add(breakdown.CanonicalItem(part, (string?)item.Attribute("RNoIndex"))))
                            throw new InvalidDataException("Doppelte semantische Teil-OZ im Stamm-LV: " + part);
                    }
                    catch (InvalidDataException ex) { title.SourceNumberError = ex.Message; break; }
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException)
        {
            result.Sections.Clear(); result.Titles.Clear(); result.PositionTitles.Clear(); result.Error = ex.Message;
        }
        result.ResolveProjectTitles(projectTitles);
        return result;
    }

    private void ResolveProjectTitles(IEnumerable<LvProjectTitle>? projectTitles)
    {
        if (projectTitles == null) return;
        var declarations = projectTitles.ToArray();
        ProjectTitleIds.UnionWith(declarations.Select(t => t.Id));
        var duplicateIds = declarations.GroupBy(t => t.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        // Resolve parents before children, with project siblings in their declared OZ order.
        foreach (var title in declarations.Where(t => !t.IsUnresolved)
            .OrderBy(t => t.Parent?.NumberParts?.Count ?? -1)
            .ThenBy(t => t.Parent?.Key, StringComparer.Ordinal)
            .ThenBy(ProjectTitleSortKey, StringComparer.Ordinal))
        {
            string id = title.Id ?? "";
            var problem = ProjectTitleInputError(title);
            if (problem == null && (duplicateIds.Contains(id) || XmlIds.Contains(id)))
                problem = "Projekt-Titel-ID ist nicht eindeutig oder bereits im Stamm-LV belegt.";
            problem ??= ProjectTitleParentError(title.Parent);
            if (problem == null)
            {
                var parent = Sections[title.Parent.Key];
                try
                {
                    var key = Breakdown!.CanonicalLevel(title.Parent.NumberParts.Count, title.Number);
                    if (!parent.ChildNumbers.Add(key)) throw new InvalidDataException("Titel-OZ ist unter dem gewählten übergeordneten Titel bereits belegt.");
                    var section = new Title(title.Anchor, []) { CanHostTitles = true };
                    Sections.Add(section.Anchor.Key, section);
                    if (section.Anchor.NumberParts.Count == Breakdown.ItemDepth) Titles.Add(section.Anchor.Key, section);
                    PlacedProjectTitles.Add(title);
                    PlacedProjectTitleIds.Add(id);
                    continue;
                }
                catch (InvalidDataException ex) { problem = ex.Message; }
            }
            ProjectTitleErrors[id] = problem;
        }
    }

    internal string TitleSortKey(LvTitleAnchor parent, string number)
    {
        int depth = parent?.NumberParts?.Count ?? -1;
        return Breakdown is { } breakdown && depth >= 0 && depth < breakdown.ItemDepth
            ? breakdown.LevelSortKey(depth, number)
            : number;
    }

    private string ProjectTitleSortKey(LvProjectTitle title) => TitleSortKey(title.Parent, title.Number);

    internal static string? ProjectTitleInputError(LvProjectTitle title)
    {
        if (string.IsNullOrWhiteSpace(title.Id) || title.Parent?.NumberParts == null || title.Parent.CategoryId == null
            || string.IsNullOrWhiteSpace(title.Parent.BoqId) || string.IsNullOrWhiteSpace(title.Number)
            || string.IsNullOrWhiteSpace(title.Text) || title.Text.Any(char.IsControl))
            return "Titel benötigt eine ID, einen eindeutigen Eltern-Titel, eine Teil-OZ und einen einzeiligen Kurztext.";
        try
        {
            XmlConvert.VerifyNCName(title.Id);
            XmlConvert.VerifyXmlChars(title.Text);
        }
        catch (XmlException) { return "Titel-ID oder Kurztext enthält für GAEB unzulässige Zeichen."; }
        return null;
    }

    private bool IsMissingProjectAnchor(LvTitleAnchor anchor) => ProjectTitleIds.Contains(anchor.CategoryId)
        && !PlacedProjectTitleIds.Contains(anchor.CategoryId);

    internal string? ProjectTitleParentError(LvTitleAnchor anchor)
    {
        if (Error != null || Breakdown == null) return Error ?? BreakdownError;
        if (IsMissingProjectAnchor(anchor) || !Sections.TryGetValue(anchor.Key, out var parent))
            return "Übergeordneter Titel nicht exakt im Stamm-LV oder in den eingeordneten Projekt-Titeln vorhanden.";
        if (parent.StructureError != null) return parent.StructureError;
        if (anchor.NumberParts.Count >= Breakdown.ItemDepth) return "Die originale BoQBkdn sieht hier nur Positionen vor, keinen weiteren Titel.";
        if (Breakdown.Fields[anchor.NumberParts.Count].Type != "BoQLevel") return "Die originale BoQBkdn sieht hier keinen LV-Titel vor.";
        return parent.CanHostTitles ? null : "Ein vorhandener Positionslisteninhalt kann nicht durch Untertitel ersetzt werden.";
    }

    internal string? PositionPlacementError(LvTitleAnchor anchor)
    {
        if (Error != null || Breakdown == null) return Error ?? BreakdownError;
        if (IsMissingProjectAnchor(anchor) || !Sections.TryGetValue(anchor.Key, out var parent))
            return "Ziel-Titel nicht exakt im Stamm-LV oder in den eingeordneten Projekt-Titeln vorhanden.";
        if (parent.StructureError != null) return parent.StructureError;
        if (anchor.NumberParts.Count < Breakdown.ItemDepth)
            return "Die originale BoQBkdn erfordert hier einen Untertitel. Wählen Sie einen passenden Untertitel oder legen Sie ihn ausdrücklich an.";
        if (anchor.NumberParts.Count != Breakdown.ItemDepth || !Titles.ContainsKey(anchor.Key))
            return "In diesem Titel lässt die originale BoQBkdn keine Positionen zu.";
        return null;
    }

    internal bool CanPlace(LvSupplement supplement) => Titles.TryGetValue(supplement.Title.Key, out var title)
        && (supplement.AfterSourceItemId.Length == 0 || title.PositionIds.Contains(supplement.AfterSourceItemId, StringComparer.Ordinal));

    internal (string Code, string Message)? CheckPlacement(LvSupplement supplement, HashSet<(string Title, string Number)> placed)
    {
        if (Error != null) return ("LV_SUPPLEMENT_ANCHOR", Error);
        if (Breakdown == null) return ("LV_SUPPLEMENT_BREAKDOWN", BreakdownError!);
        if (PositionPlacementError(supplement.Title) is { } error) return ("LV_SUPPLEMENT_ANCHOR", error);
        if (!CanPlace(supplement)) return ("LV_SUPPLEMENT_ANCHOR", "Positionsanker nicht exakt im Ziel-Titel vorhanden.");
        var title = Titles[supplement.Title.Key];
        if (title.SourceNumberError != null) return ("LV_SUPPLEMENT_OZ", title.SourceNumberError);

        // The general input check requires one Item part and at most one nonempty Index.
        var parts = supplement.Number.Split('.');
        string number;
        try { number = Breakdown.CanonicalItem(parts[0], parts.Length == 2 ? parts[1] : null); }
        catch (InvalidDataException ex) { return ("LV_SUPPLEMENT_OZ", ex.Message); }
        return title.SourceNumbers.Contains(number) || !placed.Add((title.Anchor.Key, number))
            ? ("LV_SUPPLEMENT_OZ", "OZ ist im Ziel-Titel des LV bereits belegt.") : null;
    }

    internal IEnumerable<LvSupplement> PlacedSupplements(IEnumerable<LvSupplement> supplements)
    {
        var placed = new HashSet<(string Title, string Number)>();
        foreach (var supplement in supplements)
            if (!supplement.IsUnresolved && !XmlIds.Contains(supplement.Id) && TemplateValidator.SupplementInputError(supplement) == null
                && CheckPlacement(supplement, placed) == null)
                yield return supplement;
    }

    internal static IReadOnlyList<LvEntry> EffectiveEntries(AvaTemplate template, LvSourceLayout? layout = null)
    {
        var catalog = template.LvCatalog;
        var supplements = template.LvSupplements;
        if (supplements == null || supplements.All(s => s.IsUnresolved)) return catalog.Entries.AsReadOnly();
        layout ??= From(catalog, template.LvProjectTitles);
        var usable = layout.PlacedSupplements(supplements);
        var groups = usable.GroupBy(s => (s.Title.Key, s.AfterSourceItemId)).ToDictionary(g => g.Key, g => g.Select(s => s.ToEntry()).ToArray());
        var result = new List<LvEntry>();
        var seenTitles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in catalog.Entries)
        {
            layout.PositionTitles.TryGetValue(item.Id, out var title);
            if (title != null && seenTitles.Add(title.Anchor.Key) && groups.TryGetValue((title.Anchor.Key, ""), out var first)) result.AddRange(first);
            result.Add(item);
            if (title != null && groups.TryGetValue((title.Anchor.Key, item.Id), out var after)) result.AddRange(after);
        }
        foreach (var title in layout.Titles.Values)
            if (title.PositionIds.Count == 0 && groups.TryGetValue((title.Anchor.Key, ""), out var positions)) result.AddRange(positions);
        return result.AsReadOnly();
    }
}
