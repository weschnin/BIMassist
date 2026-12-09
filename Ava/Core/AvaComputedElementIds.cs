using System.IO;
using System.Globalization;
using System.Text;

namespace BIMassist.Ava.Core;

/// <summary>Canonical, bounded text chunks for project-stored Revit ElementIds.</summary>
public static class AvaComputedElementIds
{
    public const int MaxChunkCharacters = 60_000;

    public static IReadOnlyList<string> Encode(IEnumerable<long> elementIds)
    {
        ArgumentNullException.ThrowIfNull(elementIds);
        var ids = elementIds.ToHashSet();
        if (ids.Any(id => id <= 0)) throw new ArgumentOutOfRangeException(nameof(elementIds), "Computed model ElementIds must be positive.");
        var chunks = new List<string>();
        var current = new StringBuilder();
        foreach (var id in ids.OrderBy(value => value))
        {
            var token = id.ToString(CultureInfo.InvariantCulture);
            var required = token.Length + (current.Length == 0 ? 0 : 1);
            if (current.Length > 0 && current.Length + required > MaxChunkCharacters)
            {
                chunks.Add(current.ToString());
                current.Clear();
                required = token.Length;
            }
            current.Append(current.Length == 0 ? "" : "\n").Append(token);
        }
        if (current.Length > 0) chunks.Add(current.ToString());
        return chunks;
    }

    public static IReadOnlySet<long> Decode(IEnumerable<string> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        var result = new HashSet<long>();
        long previous = 0;
        foreach (var chunk in chunks)
        {
            if (string.IsNullOrEmpty(chunk) || chunk.Length > MaxChunkCharacters)
                throw new InvalidDataException("Ein Speicherblock der berechneten ElementIDs ist leer oder überschreitet die zulässige Länge.");
            foreach (var token in chunk.Split('\n'))
            {
                if (!long.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                    || id <= 0 || !string.Equals(token, id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                    || id <= previous)
                    throw new InvalidDataException("Die gespeicherten berechneten ElementIDs sind ungültig, doppelt oder nicht kanonisch sortiert.");
                result.Add(id);
                previous = id;
            }
        }
        return result;
    }
}
