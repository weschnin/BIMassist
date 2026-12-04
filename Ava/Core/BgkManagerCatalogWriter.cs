using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace BIMassist.Ava.Core;

/// <summary>Serializes the AVA BGK snapshot as the recursive, un-namespaced Baugruppe XML read by BGK Manager.</summary>
public static class BgkManagerCatalogWriter
{
    private const string HiddenRootKey = "///";
    private const int MaxHierarchyDepth = 256;

    public static string Serialize(Catalog<BgkEntry> catalog)
    {
        if (catalog?.Entries == null || catalog.Entries.Count == 0)
            throw new InvalidDataException("Der AVA-BGK-Katalog ist leer.");

        var byKey = new Dictionary<string, BgkEntry>(StringComparer.Ordinal);
        foreach (var entry in catalog.Entries)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Key))
                throw new InvalidDataException("Der BGK-Katalog enthält einen Eintrag ohne Schlüssel.");
            if (!byKey.TryAdd(entry.Key, entry))
                throw new InvalidDataException("Doppelter BGK-Schlüssel: " + entry.Key);
            if (entry.Types == null)
                throw new InvalidDataException("Typmarkierungen fehlen für BGK " + entry.Key + ".");

            var typeNumbers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var type in entry.Types)
            {
                if (type == null || string.IsNullOrWhiteSpace(type.Number))
                    throw new InvalidDataException($"Fehlende Typnummer bei BGK {entry.Key}.");
                if (!typeNumbers.Add(type.Number))
                    throw new InvalidDataException($"Doppelte Typnummer {type.Number} bei BGK {entry.Key}.");
            }
        }

        var regularEntries = byKey.Values.Where(entry => entry.Key != HiddenRootKey).ToArray();
        var regularByKey = regularEntries.ToDictionary(entry => entry.Key, StringComparer.Ordinal);
        var childrenByParent = regularEntries
            .Select(entry => (Entry: entry, Parent: ParentKey(entry.Key)))
            .Where(pair => pair.Parent.Length > 0 && regularByKey.ContainsKey(pair.Parent))
            .GroupBy(pair => pair.Parent, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(pair => pair.Entry).OrderBy(entry => entry.Key, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        var roots = regularEntries
            .Where(entry => ParentKey(entry.Key) is not { Length: > 0 } parent || parent == HiddenRootKey || !regularByKey.ContainsKey(parent))
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .ToArray();

        XElement root;
        if (byKey.TryGetValue(HiddenRootKey, out var catalogRoot))
        {
            root = WriteEntry(catalogRoot, 0, true, roots, childrenByParent, new HashSet<string>(StringComparer.Ordinal));
        }
        else if (roots.Length == 1)
        {
            root = WriteEntry(roots[0], 0, true, null, childrenByParent, new HashSet<string>(StringComparer.Ordinal));
        }
        else
        {
            var hiddenRoot = new BgkEntry(HiddenRootKey, "", "", []);
            root = WriteEntry(hiddenRoot, 0, true, roots, childrenByParent, new HashSet<string>(StringComparer.Ordinal));
        }

        var document = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = true,
            OmitXmlDeclaration = false,
            NewLineChars = "\r\n",
            NewLineHandling = NewLineHandling.Entitize
        }))
        {
            document.Save(writer);
        }
        var xml = Encoding.UTF8.GetString(stream.ToArray());
        if (Encoding.UTF8.GetByteCount(xml) > CatalogReaders.MaxBytes)
            throw new InvalidDataException("Der exportierte BGK-Katalog überschreitet 32 MiB.");
        return xml;
    }

    public static void Save(string path, Catalog<BgkEntry> catalog, IEnumerable<string?>? protectedPaths = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("Kein BGK-Exportpfad ausgewählt.");
        var destination = AvaExportDestination.NewFile(path, protectedPaths ?? []);
        WriteChecked(destination, path, Serialize(catalog));
    }

    /// <summary>Replace only the existing, unlocked Manager file covered by this confirmation.</summary>
    internal static bool ReplaceConfigured(string path, string xml, IEnumerable<string?> protectedPaths,
        Action ensureManagerReady, Func<string, bool> confirm)
    {
        EnsureCanReplace(path, protectedPaths, ensureManagerReady);
        // The AVA XML stores lexical keys, but Typmarkierung.Typnummer in the live Manager
        // is an Int32. A parse alone can silently collapse distinct keys (e.g. 001 and 1).
        using (var input = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
        {
            foreach (var entry in CatalogReaders.ReadBgk(input, path).Entries)
            foreach (var type in entry.Types)
            {
                if (!int.TryParse(type.Number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number)
                    || !string.Equals(type.Number, number.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                    throw new InvalidDataException($"Der BGK-Manager kann die Typnummer „{type.Number}“ bei BGK {entry.Key} nicht unverändert übernehmen. Speichern Sie den Katalog extern als XML.");
            }
        }
        bool confirmed = false;
        var destination = AvaExportDestination.Choose(path, protectedPaths, target =>
        {
            // Choose captures the existing bytes before confirmation. Inspect locks on disk as well
            // as in the Manager: an external edit may not yet be represented in the loaded tree.
            using (var input = File.OpenRead(target)) EnsureUnlockedManagerXml(input);
            return confirmed = confirm(target);
        });
        if (destination == null) return false;
        if (!confirmed) throw new IOException("Die konfigurierte BGK-Datei ist nicht mehr vorhanden.");
        ensureManagerReady(); // A modal confirmation can pump project/window/settings changes.
        WriteChecked(destination, path, xml);
        return true;
    }

    internal static void EnsureCanReplace(string path, IEnumerable<string?> protectedPaths, Action ensureManagerReady)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new InvalidDataException("Keine bestehende BGK-Manager-XML konfiguriert. Wählen Sie zuerst einen Katalog im BGK-Manager oder speichern Sie den AVA-Katalog extern.");
        AvaExportDestination.EnsureNotProtected(path, protectedPaths);
        ensureManagerReady();
    }

    private static void EnsureUnlockedManagerXml(Stream input)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = CatalogReaders.MaxBytes };
        using var reader = XmlReader.Create(input, settings);
        var existing = XDocument.Load(reader);
        if (existing.Root?.Name != "Baugruppe") throw new InvalidDataException("Die konfigurierte Datei ist keine BGK-Manager-XML.");
        if (existing.Descendants("NodeProtection").Any(node => XmlConvert.ToBoolean(node.Value.Trim())))
            throw new InvalidDataException("Die gespeicherte BGK-Manager-Datei enthält geschützte Knoten. Der Katalog kann nicht ersetzt werden.");
    }

    private static void WriteChecked(AvaExportDestination destination, string path, string xml)
    {
        destination.Save(path, temporaryPath =>
        {
            using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var text = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true))
            {
                text.Write(xml);
                text.Flush();
                output.Flush(flushToDisk: true);
            }

            using (var check = File.OpenRead(temporaryPath))
                _ = CatalogReaders.ReadBgk(check, path);
        });
        if (File.ReadAllText(path, Encoding.UTF8) != xml)
            throw new IOException("Der veröffentlichte BGK-Katalog konnte nicht unverändert zurückgelesen werden.");
    }

    private static XElement WriteEntry(BgkEntry entry, int level, bool isRoot, BgkEntry[]? rootChildren,
        IReadOnlyDictionary<string, BgkEntry[]> childrenByParent, HashSet<string> ancestorKeys)
    {
        if (level >= MaxHierarchyDepth)
            throw new InvalidDataException($"Die BGK-Hierarchie überschreitet {MaxHierarchyDepth} Ebenen.");
        if (!ancestorKeys.Add(entry.Key))
            throw new InvalidDataException("Zyklus in der BGK-Hierarchie bei " + entry.Key + ".");

        var children = rootChildren ?? (childrenByParent.TryGetValue(entry.Key, out var nested) ? nested : []);
        var result = new XElement("Baugruppe",
            new XElement("Key", entry.Key),
            new XElement("Description", entry.Description ?? ""),
            new XElement("NodeProtection", false),
            new XElement("RootNode", isRoot),
            new XElement("ExpandNode", isRoot),
            new XElement("IsSelectedNode", false),
            new XElement("Level", level),
            new XElement("Category", entry.Category ?? ""),
            new XElement("Typmarkierungen", entry.Types.Select(type => new XElement("Typmarkierung",
                new XElement("Typnummer", type.Number),
                new XElement("Typbezeichnung", type.Description ?? "")))),
            new XElement("Baugruppen", children.Select(child => WriteEntry(child, level + 1, false, null, childrenByParent,
                new HashSet<string>(ancestorKeys, StringComparer.Ordinal)))));
        return result;
    }

    private static string ParentKey(string key)
    {
        var separator = key.LastIndexOf('-');
        return separator > 0 ? key[..separator] : "";
    }
}
