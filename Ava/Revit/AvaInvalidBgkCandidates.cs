using System.IO;
using Autodesk.Revit.DB;
using BIMassist.Ava.Core;

namespace BIMassist.Ava.Revit;

/// <summary>Catalog validity is independent of LV mappings, conditions and quantity reads.
/// Uses the same physical/visible/crop candidate policy as the unconsidered-element action.</summary>
internal static class AvaInvalidBgkCandidates
{
    internal static IReadOnlyList<ElementId> Find(Document document, View view, string templateJson)
    {
        var template = TemplateJson.Deserialize(templateJson);
        if (template.BgkIdentification.Spec != "TEXT" || template.TypeIdentification.Spec != "TEXT")
            throw new InvalidDataException("BGK- und Typidentifikation müssen Textquellen sein.");
        var entries = template.BgkCatalog.Entries;
        if (entries.Count == 0 || entries.Any(entry => string.IsNullOrWhiteSpace(entry.Key))
            || entries.Select(entry => entry.Key).Distinct(StringComparer.Ordinal).Count() != entries.Count
            || entries.Any(entry => entry.Types.Any(type => string.IsNullOrWhiteSpace(type.Number))
                || entry.Types.Select(type => type.Number).Distinct(StringComparer.Ordinal).Count() != entry.Types.Count))
            throw new InvalidDataException("Der bearbeitete BGK-Katalog ist leer oder enthält keine eindeutigen BGK-/Typnummern.");
        var byKey = entries.ToDictionary(entry => entry.Key, StringComparer.Ordinal);
        var visible = X31ReviewViewCandidates.Find(document, view, []);
        return visible.Where(id => !HasValidIdentification(document.GetElement(id)!)).ToArray();

        bool HasValidIdentification(Element element)
        {
            try
            {
                var bgk = RevitQuantityReader.Read(document, element, template.BgkIdentification, "", allowMissingText: true).Text;
                var type = RevitQuantityReader.Read(document, element, template.TypeIdentification, "", allowMissingText: true).Text;
                if (string.IsNullOrWhiteSpace(bgk) || string.IsNullOrWhiteSpace(type)) return false;
                // Raw key wins; otherwise only the exact, unique current assignment label.
                if (!byKey.TryGetValue(bgk, out var entry))
                {
                    var matches = entries.Where(candidate => string.Equals(bgk,
                        candidate.Key + " " + candidate.Description, StringComparison.Ordinal)).Take(2).ToArray();
                    if (matches.Length != 1) return false;
                    entry = matches[0];
                }
                return entry.Types.Any(candidate => string.Equals(candidate.Number, type, StringComparison.Ordinal));
            }
            catch (Exception ex) when (ex is InvalidDataException or OverflowException)
            {
                // Missing/ambiguous/wrong-spec identification is invalid, not an LV read failure.
                return false;
            }
        }
    }
}
