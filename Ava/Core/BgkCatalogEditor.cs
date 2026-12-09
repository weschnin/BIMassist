using System.IO;

namespace BIMassist.Ava.Core;

/// <summary>Safe, validated editing operations for the BGK snapshot stored in an AVA template.</summary>
public static class BgkCatalogEditor
{
    public static (Catalog<BgkEntry> Catalog, List<MappingRule> Mappings) UpdateAndRemap(
        Catalog<BgkEntry> catalog, string key, BgkEntry updated,
        IReadOnlyDictionary<string, string> typeNumberRenames, IEnumerable<MappingRule> mappings)
    {
        if (updated.Key == "///") throw new InvalidDataException("Der BGK-Schlüssel '///' ist reserviert und wird im Katalogbaum nicht angezeigt.");
        var existing = catalog.Entries.SingleOrDefault(entry => entry.Key == key)
            ?? throw new InvalidDataException("BGK-Schlüssel nicht gefunden: " + key);
        var branch = catalog.Entries.Where(entry => entry.Key == key || entry.Key.StartsWith(key + "-", StringComparison.Ordinal)).ToArray();
        var keyMap = branch.ToDictionary(entry => entry.Key,
            entry => updated.Key + entry.Key[key.Length..], StringComparer.Ordinal);
        keyMap[key] = updated.Key;
        if (keyMap.Values.Distinct(StringComparer.Ordinal).Count() != keyMap.Count
            || catalog.Entries.Any(entry => !keyMap.ContainsKey(entry.Key) && keyMap.Values.Contains(entry.Key, StringComparer.Ordinal)))
            throw new InvalidDataException("Der neue BGK-Schlüssel oder ein dadurch umbenannter Untereintrag ist bereits vorhanden.");
        var updatedTypeNumbers = updated.Types.Select(type => type.Number).ToHashSet(StringComparer.Ordinal);
        var knownTypeNumbers = existing.Types.Select(type => type.Number).ToHashSet(StringComparer.Ordinal);
        if (typeNumberRenames.Any(pair => !knownTypeNumbers.Contains(pair.Key) || !updatedTypeNumbers.Contains(pair.Value)))
            throw new InvalidDataException("Die Typnummern-Änderung verweist nicht auf einen vorhandenen alten und neuen Typ.");
        if (typeNumberRenames.Values.Distinct(StringComparer.Ordinal).Count() != typeNumberRenames.Count)
            throw new InvalidDataException("Mehrere alte BGK-Typen dürfen nicht auf dieselbe neue Typnummer verweisen.");

        var candidateEntries = catalog.Entries.Select(entry =>
        {
            if (entry.Key == key) return updated;
            return keyMap.TryGetValue(entry.Key, out var newKey) ? entry with { Key = newKey } : entry;
        });
        var candidateCatalog = Manual(catalog, candidateEntries);
        var candidateMappings = new List<MappingRule>();
        foreach (var rule in mappings)
        {
            var copy = TemplateJson.Copy(rule);
            if (keyMap.TryGetValue(rule.BgkKey, out var newKey))
            {
                copy.BgkKey = newKey;
                if (rule.BgkKey == key)
                {
                    string oldNumber = rule.TypeNumber;
                    string nextNumber = typeNumberRenames.GetValueOrDefault(oldNumber, oldNumber);
                    if (typeNumberRenames.Any(pair => pair.Key != oldNumber && pair.Value == nextNumber))
                        throw new InvalidDataException($"Typnummer {oldNumber} kann nicht durch einen anderen Typ ersetzt werden, solange Zuordnungen sie verwenden.");
                    if (!updatedTypeNumbers.Contains(nextNumber))
                        throw new InvalidDataException($"Typnummer {oldNumber} kann nicht entfernt werden, weil Zuordnungen sie verwenden. Ändern Sie die Typnummer oder entfernen Sie zuerst die Zuordnungen.");
                    copy.TypeNumber = nextNumber;
                }
            }
            candidateMappings.Add(copy);
        }
        return (candidateCatalog, candidateMappings);
    }

    public static Catalog<BgkEntry> Add(Catalog<BgkEntry> catalog, BgkEntry entry)
    {
        if (entry.Key == "///") throw new InvalidDataException("Der BGK-Schlüssel '///' ist reserviert und wird im Katalogbaum nicht angezeigt.");
        if (catalog.Entries.Any(existing => existing.Key == entry.Key))
            throw new InvalidDataException("Dieser BGK-Schlüssel ist bereits vorhanden.");
        return Manual(catalog, catalog.Entries.Append(entry));
    }

    public static Catalog<BgkEntry> Update(Catalog<BgkEntry> catalog, string key, BgkEntry updated,
        IEnumerable<MappingRule> mappings)
    {
        if (updated.Key == "///") throw new InvalidDataException("Der BGK-Schlüssel '///' ist reserviert und wird im Katalogbaum nicht angezeigt.");
        if (updated.Key != key)
            throw new InvalidDataException("BGK-Schlüssel können nicht umbenannt werden. Entfernen Sie zuerst alle betroffenen Zuordnungen und fügen Sie den Eintrag mit dem neuen Schlüssel neu hinzu.");
        if (!catalog.Entries.Any(entry => entry.Key == key)) throw new InvalidDataException("BGK-Schlüssel nicht gefunden: " + key);
        var retainedTypes = updated.Types.Select(type => type.Number).ToHashSet(StringComparer.Ordinal);
        var removedTypeNumbers = catalog.Entries.Single(entry => entry.Key == key).Types
            .Select(type => type.Number).Where(number => !retainedTypes.Contains(number)).ToHashSet(StringComparer.Ordinal);
        var references = mappings.Where(rule => rule.BgkKey == key && removedTypeNumbers.Contains(rule.TypeNumber)).ToList();
        if (references.Count > 0)
            throw new InvalidDataException($"Änderung nicht möglich: {references.Count} Zuordnung(en) verwenden entfernte Typnummern ({string.Join(", ", removedTypeNumbers)}). Entfernen Sie zuerst die betroffenen Zuordnungen.");
        var candidate = Manual(catalog, catalog.Entries.Select(entry => entry.Key == key ? updated : entry));
        TemplateEditor.EnsureValid(new AvaTemplate { BgkCatalog = candidate });
        return candidate;
    }

    public static Catalog<BgkEntry> Remove(Catalog<BgkEntry> catalog, string key, string? typeNumber,
        IEnumerable<MappingRule> mappings)
    {
        var affectedKeys = catalog.Entries.Where(entry => entry.Key == key
            || typeNumber == null && entry.Key.StartsWith(key + "-", StringComparison.Ordinal))
            .Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);
        var affectedRules = mappings.Where(rule => affectedKeys.Contains(rule.BgkKey)
            && (typeNumber == null || rule.TypeNumber == typeNumber)).ToList();
        if (affectedRules.Count > 0)
            throw new InvalidDataException($"Löschen nicht möglich: {affectedRules.Count} Zuordnung(en) verwenden diesen BGK-/Typ-Schlüssel. Entfernen Sie zuerst die Zuordnungen im Register 'Zuordnungen'; Mengenregeln werden nicht stillschweigend gelöscht.");
        if (typeNumber == null && affectedKeys.Count == 0) throw new InvalidDataException("BGK-Schlüssel nicht gefunden: " + key);
        if (typeNumber != null && !catalog.Entries.Any(entry => entry.Key == key && entry.Types.Any(type => type.Number == typeNumber)))
            throw new InvalidDataException($"Typnummer {typeNumber} ist in BGK {key} nicht vorhanden.");
        var entries = catalog.Entries
            .Where(entry => !affectedKeys.Contains(entry.Key) || typeNumber != null)
            .Select(entry => typeNumber != null && entry.Key == key
                ? entry with { Types = entry.Types.Where(type => type.Number != typeNumber).ToList() } : entry).ToList();
        return Manual(catalog, entries);
    }

    private static Catalog<BgkEntry> Manual(Catalog<BgkEntry> previous, IEnumerable<BgkEntry> entries)
    {
        var source = previous.Source;
        var result = new Catalog<BgkEntry>(new SourceStamp(source.FileName, "BIMassist manuell bearbeitet", ""), entries.ToList());
        TemplateEditor.EnsureValid(new AvaTemplate { BgkCatalog = result });
        return result;
    }
}
