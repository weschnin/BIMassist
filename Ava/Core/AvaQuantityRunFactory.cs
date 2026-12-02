using System.IO;

namespace BIMassist.Ava.Core;

/// <summary>Builds the persisted last-run snapshot from independently measured quantity rows.</summary>
public static class AvaQuantityRunFactory
{
    public static AvaQuantityRun Create(AvaTemplate template, TakeoffResult takeoff, string projectTitle,
        string projectPath, string scopeDescription, Guid runId, DateTimeOffset createdUtc,
        string groupingParameter = "", IReadOnlyDictionary<string, string>? groupingValues = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? groupingSnapshots = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(takeoff);
        if (takeoff.Rows.Count == 0)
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
}
