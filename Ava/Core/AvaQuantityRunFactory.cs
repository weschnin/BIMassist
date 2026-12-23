using System.IO;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BIMassist.Ava.Core;

/// <summary>Builds the persisted last-run snapshot from independently measured quantity rows.</summary>
public static class AvaQuantityRunFactory
{
    public static AvaQuantityRun Create(AvaTemplate template, TakeoffResult takeoff, string projectTitle,
        string projectPath, string scopeDescription, Guid runId, DateTimeOffset createdUtc,
        string groupingParameter = "", IReadOnlyDictionary<string, string>? groupingValues = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? groupingSnapshots = null)
        => CreateCore(template, takeoff, projectTitle, projectPath, scopeDescription, runId, createdUtc,
            groupingParameter, groupingValues, groupingSnapshots, allowEmpty: false);

    internal static AvaQuantityRun CreateUpdate(AvaTemplate template, TakeoffResult takeoff, string projectTitle,
        string projectPath, string scopeDescription, Guid runId, DateTimeOffset createdUtc,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> groupingSnapshots)
        => CreateCore(template, takeoff, projectTitle, projectPath, scopeDescription, runId, createdUtc,
            "", null, groupingSnapshots, allowEmpty: true);

    private static AvaQuantityRun CreateCore(AvaTemplate template, TakeoffResult takeoff, string projectTitle,
        string projectPath, string scopeDescription, Guid runId, DateTimeOffset createdUtc,
        string groupingParameter, IReadOnlyDictionary<string, string>? groupingValues,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? groupingSnapshots, bool allowEmpty)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(takeoff);
        if (takeoff.Rows.Count == 0 && !allowEmpty)
            throw new InvalidDataException("Ein Lauf ohne ermittelte Mengenzeilen kann nicht gespeichert werden.");

        var records = new List<AvaQuantityRecord>(takeoff.Rows.Count);
        var lvById = template.EffectiveLvEntries.ToLookup(entry => entry.Id, StringComparer.Ordinal);
        var rulesById = template.Mappings.ToLookup(rule => rule.Id);
        var catalogTypes = template.BgkCatalog.Entries.SelectMany(entry => entry.Types.Select(type => (entry.Key, Type: type)))
            .ToLookup(entry => (entry.Key, entry.Type.Number), entry => entry.Type);
        for (var index = 0; index < takeoff.Rows.Count; index++)
        {
            var row = takeoff.Rows[index];
            var lv = lvById[row.LvItemId].SingleOrDefault()
                ?? throw new InvalidDataException($"LV-Position '{row.LvItemId}' fehlt beim Erstellen des Mengenermittlungslaufs.");
            MappingRule? rule = null;
            BgkType? bgkType = null;
            if (row.MatchedRuleId is { } ruleId)
            {
                rule = rulesById[ruleId].SingleOrDefault()
                    ?? throw new InvalidDataException($"Die ermittelte Zuordnung '{ruleId}' fehlt im Mengenermittlungslauf.");
                bgkType = catalogTypes[(rule.BgkKey, rule.TypeNumber)].SingleOrDefault()
                    ?? throw new InvalidDataException($"BGK '{rule.BgkKey}' / Typ '{rule.TypeNumber}' fehlt im Quellkatalog.");
            }
            var groupingValue = "";
            if (!string.IsNullOrWhiteSpace(groupingParameter)
                && (groupingValues == null || !groupingValues.TryGetValue(row.ElementId, out groupingValue!)))
                throw new InvalidDataException($"Gruppierungswert für Revit-Element {row.ElementId} fehlt.");
            records.Add(new AvaQuantityRecord(Guid.NewGuid(), AvaQuantityRunCodec.CreateBimassistId(index + 1),
                row.LvItemId, lv.Ordinal, lv.Text, lv.Unit, row.ElementId,
                row.FormulaWithParameters, row.FormulaWithValues, groupingParameter, groupingValue, row.FamilyName, row.TypeName, row.Value)
            {
                Bgk = rule?.BgkKey,
                BgkTypeNumber = bgkType?.Number,
                BgkTypeDescription = bgkType?.Description,
                MatchedRuleId = row.MatchedRuleId,
                MatchedPositionId = row.MatchedPositionId,
                RevitElementUniqueId = string.IsNullOrEmpty(row.ElementUniqueId) ? null : row.ElementUniqueId,
                GroupingValues = groupingSnapshots?.ToDictionary(snapshot => snapshot.Key,
                    snapshot => snapshot.Value.TryGetValue(row.ElementId, out var value) ? value : "", StringComparer.Ordinal)
                    ?? new Dictionary<string, string>(StringComparer.Ordinal)
            });
        }

        // Keep incompleteness visible even when the persisted run is reopened, without a new storage schema.
        if (takeoff.Errors.Count > 0)
            scopeDescription = $"Teilergebnis ({takeoff.Errors.Count} Fehler) — " + scopeDescription;
        var run = new AvaQuantityRun(AvaQuantityRunCodec.CurrentSchemaVersion, runId, createdUtc,
            projectTitle, projectPath, scopeDescription, TemplateJson.Serialize(template), records.AsReadOnly());
        _ = AvaQuantityRunCodec.Serialize(run);
        return run;
    }

    internal static long ParseElementId(AvaQuantityRecord row)
    {
        if (!long.TryParse(row.RevitElementId, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            || value <= 0 || row.RevitElementId != value.ToString(CultureInfo.InvariantCulture))
            throw new InvalidDataException($"Ungültige Revit-ElementID '{row.RevitElementId}'. Bitte vollständig neu berechnen.");
        return value;
    }

    internal static bool CanMergeTemplates(string previousJson, string currentJson)
    {
        if (previousJson == currentJson) return true;
        return JsonNode.DeepEquals(TakeoffFields(previousJson), TakeoffFields(currentJson));

        static JsonObject TakeoffFields(string json)
        {
            var fields = JsonNode.Parse(json)!.AsObject();
            // These labels/preferences are not used in measurement, saved row data or exports.
            fields.Remove(nameof(AvaTemplate.Name));
            fields.Remove(nameof(AvaTemplate.Version));
            fields.Remove(nameof(AvaTemplate.ReviewScope));
            fields.Remove(nameof(AvaTemplate.HiddenMappingGroups));
            return fields;
        }
    }

    internal static HashSet<long> ChangedCheckedElements(AvaQuantityRun? previous, AvaQuantityRun current,
        IReadOnlySet<long> checkedIds, IReadOnlySet<long>? affectedIds)
    {
        if (checkedIds.Count == 0) return [];
        var candidates = checkedIds.Where(id => affectedIds == null || affectedIds.Contains(id))
            .ToDictionary(id => id.ToString(CultureInfo.InvariantCulture), StringComparer.Ordinal);
        if (candidates.Count == 0) return [];
        var compareCatalogs = previous != null && !CanMergeTemplates(previous.TemplateJson, current.TemplateJson);
        var before = Results(previous);
        var after = Results(current);
        return before.Select(group => group.Key).Concat(after.Select(group => group.Key)).Distinct(StringComparer.Ordinal)
            .Where(id => !SameResults(before[id], after[id])).Select(id => candidates[id]).ToHashSet();

        ILookup<string, (AvaQuantityRecord Row, string Groups, string? Description, decimal? Price)> Results(AvaQuantityRun? run)
        {
            var lv = !compareCatalogs || run == null ? null : TemplateJson.Deserialize(run.TemplateJson).EffectiveLvEntries
                .ToDictionary(entry => entry.Id, StringComparer.Ordinal);
            return (run?.Records ?? []).Where(row => candidates.ContainsKey(row.RevitElementId))
                .ToLookup(row => row.RevitElementId, row =>
                {
                    var entry = lv?.GetValueOrDefault(row.LvItemId);
                    // Auto-generated IDs and the order of rows/grouping labels are not result changes.
                    // A missing grouping key and a blank value render identically.
                    var groups = JsonSerializer.Serialize(row.GroupingValues.Where(pair => pair.Value.Length > 0)
                        .OrderBy(pair => pair.Key, StringComparer.Ordinal));
                    return (row with { RecordId = Guid.Empty, BimassistId = "", GroupingValues = EmptyGroups },
                        groups, entry?.Description, entry?.UnitPrice);
                }, StringComparer.Ordinal);
        }

        static bool SameResults<T>(IEnumerable<T> oldRows, IEnumerable<T> newRows) where T : notnull
        {
            var counts = oldRows.GroupBy(row => row).ToDictionary(group => group.Key, group => group.Count());
            foreach (var row in newRows)
            {
                if (!counts.TryGetValue(row, out var count)) return false;
                if (count == 1) counts.Remove(row);
                else counts[row] = count - 1;
            }
            return counts.Count == 0;
        }
    }

    private static readonly IReadOnlyDictionary<string, string> EmptyGroups = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Replace all outcomes for the addressed elements, not just elements yielding a new row.</summary>
    public static AvaQuantityRun Upsert(AvaQuantityRun previous, AvaQuantityRun measured, IReadOnlySet<long> addressedIds)
    {
        if (measured.Records.Any(row => !addressedIds.Contains(ParseElementId(row))))
            throw new InvalidDataException("Die Aktualisierung enthält Mengen für nicht angeforderte Revit-Elemente.");
        var oldRows = previous.Records.ToLookup(row => addressedIds.Contains(ParseElementId(row)));
        var retained = oldRows[false].ToArray();
        // The run has one template snapshot for display, pricing and export. Never
        // reinterpret frozen rows using a different catalog, overlay or mapping.
        var compatible = CanMergeTemplates(previous.TemplateJson, measured.TemplateJson);
        if (retained.Length != 0 && !compatible)
            throw new InvalidDataException("Die AVA-Vorlage oder der Katalog wurde seit dem gespeicherten Lauf geändert. Bitte vollständig neu berechnen; der vorhandene Lauf bleibt unverändert.");

        var oldByKey = oldRows[true].ToLookup(Key);
        var freshByKey = measured.Records.ToLookup(Key);
        var newRows = new List<AvaQuantityRecord>();
        var replacements = new Dictionary<Guid, AvaQuantityRecord>();
        var usedIds = previous.Records.Select(row => row.BimassistId).ToHashSet(StringComparer.Ordinal);
        int ordinal = 0;
        foreach (var row in measured.Records)
        {
            var key = Key(row);
            // Legacy or ambiguous provenance cannot safely transfer a row identity.
            if (compatible && key.MatchedPositionId.HasValue
                && oldByKey[key].Count() == 1 && freshByKey[key].Count() == 1)
            {
                var old = oldByKey[key].Single();
                replacements.Add(old.RecordId, row with { RecordId = old.RecordId, BimassistId = old.BimassistId });
            }
            else
            {
                string id;
                do { id = AvaQuantityRunCodec.CreateBimassistId(++ordinal); } while (!usedIds.Add(id));
                newRows.Add(row with { BimassistId = id });
            }
        }
        var merged = new List<AvaQuantityRecord>(retained.Length + measured.Records.Count);
        foreach (var row in previous.Records)
        {
            if (!addressedIds.Contains(ParseElementId(row))) merged.Add(row);
            else if (replacements.TryGetValue(row.RecordId, out var replacement)) merged.Add(replacement);
        }
        merged.AddRange(newRows);
        var scope = measured.ScopeDescription + $"; {retained.Length} bisherige Mengenzeile(n) unverändert";
        if (retained.Length != 0 && previous.ScopeDescription.Contains("Teilergebnis", StringComparison.Ordinal))
            scope += "; übernommene Zeilen stammen aus einem Teilergebnis";
        var run = measured with { Records = merged.AsReadOnly(), ScopeDescription = scope };
        _ = AvaQuantityRunCodec.Serialize(run);
        return run;

        static (string RevitElementId, string? RevitElementUniqueId, string LvItemId, Guid? MatchedRuleId, Guid? MatchedPositionId)
            Key(AvaQuantityRecord row) => (row.RevitElementId, row.RevitElementUniqueId, row.LvItemId, row.MatchedRuleId, row.MatchedPositionId);
    }
}
