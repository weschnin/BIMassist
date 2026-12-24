using System.Globalization;
using System.IO;
using System.Xml.Linq;

namespace BIMassist.Ava.Core;

/// <summary>Builds a complete X82 change on a copy. Confirmation can only install that exact candidate.</summary>
internal sealed class LvCatalogImport
{
    private static readonly XNamespace Ns = "http://www.gaeb.de/GAEB_DA_XML/DA82/3.3";
    private readonly AvaTemplate original;
    private readonly string originalJson;
    private readonly string? originalPath;
    private readonly AvaTemplate candidate;
    private AvaTemplate? prepared;
    internal string Preview { get; private set; } = "";
    internal bool HasChanges => prepared != null;
    internal bool HasConflicts { get; private set; }
    internal string? FirstImportedPositionId { get; private set; }
    internal string? FirstImportedTitleId { get; private set; }

    private LvCatalogImport(TemplateEditor editor)
    {
        original = editor.Document;
        originalJson = TemplateJson.Serialize(original);
        originalPath = editor.FilePath;
        candidate = TemplateJson.Deserialize(originalJson);
    }

    internal void Apply(TemplateEditor editor)
    {
        if (prepared != null) editor.ApplyLvImport(original, originalJson, originalPath, prepared);
    }

    private void Prepare(TemplateEditor editor, string preview)
    {
        editor.EnsureEditableCandidate(candidate);
        var json = TemplateJson.Serialize(candidate);
        if (json != originalJson) prepared = TemplateJson.Deserialize(json);
        Preview = preview;
    }

    internal static LvCatalogImport ReplaceSource(TemplateEditor editor, Catalog<LvEntry> incoming)
    {
        var plan = new LvCatalogImport(editor);
        var next = plan.candidate;
        var old = next.LvCatalog;
        var incomingDocument = X82QuantityWriter.ReadCatalogImportSnapshot(incoming, requireOfficialSchema: true);
        var target = new SourceTree(incomingDocument);
        var sourceDigest = AvaPricing.CanonicalPriceSource(old.Source.Sha256);
        var targetDigest = AvaPricing.CanonicalPriceSource(incoming.Source.Sha256);
        bool sameSource = sourceDigest != null && sourceDigest == targetDigest;
        if (old.Source.X82SnapshotBase64 != null && sameSource)
        {
            _ = X82QuantityWriter.ReadCatalogImportSnapshot(old, requireOfficialSchema: false);
            plan.Preview = "Die gewählte X82-Datei ist bereits das aktuelle Quell-LV. Keine Änderung.";
            return plan;
        }
        var activePrices = (next.LvPriceOverrides ?? []).Where(p => AvaPricing.MatchesPriceSource(p, sourceDigest)).ToArray();
        if (old.Source.X82SnapshotBase64 == null)
        {
            if (sameSource)
                old = old with { Source = old.Source with { X82SnapshotBase64 = incoming.Source.X82SnapshotBase64 } };
            else if (next.Mappings.Any(rule => rule.Positions.Count != 0) || next.LvProjectTitles?.Count > 0
                || next.LvSupplements?.Count > 0 || activePrices.Length != 0)
                throw new InvalidDataException("Die bisherigen Zuordnungen, Projekt-Ergänzungen oder lokalen Preise sind ohne das Original-X82 nicht überprüfbar. "
                    + "Bitte zuerst die unveränderte Originaldatei erneut importieren. Kein Import.");
        }
        var previous = old.Source.X82SnapshotBase64 == null ? null : new SourceTree(
            X82QuantityWriter.ReadCatalogImportSnapshot(old, requireOfficialSchema: false));
        if ((previous != null && previous.BoqId != target.BoqId) || old.Entries.Any(e => e.BoqId != target.BoqId))
            throw new InvalidDataException("Die BoQ-ID der X82-Datei stimmt nicht mit dem bisherigen Quell-LV überein. Kein Import.");
        previous?.RequireConsistentHeader(target);
        if (!sameSource && (activePrices.Length != 0 || (next.LvSupplements?.Any(s => s.UnitPrice.HasValue) ?? false))
            && !(previous?.ReadCurrency().Matches(target.ReadCurrency()) ?? false))
            throw new InvalidDataException("Quell-LV nicht ersetzt: Währung für lokale Einheitspreise oder bepreiste Ergänzungen nicht eindeutig gleich. Keine Preisumrechnung.");

        var oldItems = old.Entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var newItems = incoming.Entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var newByOz = incoming.Entries.ToLookup(e => e.Ordinal, StringComparer.Ordinal);
        var targetLayout = LvSourceLayout.From(incoming);
        var oldLayout = LvSourceLayout.From(old, next.LvProjectTitles);
        var oldProjectTitles = (next.LvProjectTitles ?? []).ToDictionary(t => t.Id, StringComparer.Ordinal);
        var oldSupplementIds = (next.LvSupplements ?? []).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var details = new List<string>();
        var problems = new List<string>();
        var vatSource = sameSource ? null : previous;

        bool KeepPriceVat(string dependency, AvaPricing.Vat before, AvaPricing.Vat after)
        {
            if (before.Matches(after)) return true;
            problems.Add($"{dependency}: effektiver MwSt-Satz ändert sich oder ist nicht eindeutig ({VatLabel(before)} → {VatLabel(after)}).");
            return false;

            static string VatLabel(AvaPricing.Vat vat) => vat.Invalid ? "nicht eindeutig"
                : vat.Rate is { } rate ? rate.ToString("G29", CultureInfo.GetCultureInfo("de-DE")) + " %" : "nicht angegeben";
        }

        var matches = new Dictionary<string, LvEntry>(StringComparer.Ordinal);
        foreach (var item in old.Entries)
        {
            var oldTitle = oldLayout.PositionTitles.GetValueOrDefault(item.Id);
            bool stableId = newItems.TryGetValue(item.Id, out var sameId);
            var replacement = stableId ? sameId : newByOz[item.Ordinal].SingleOrDefault();
            if (replacement == null || !item.NumberParts.SequenceEqual(replacement.NumberParts, StringComparer.Ordinal)) continue;
            var newTitle = targetLayout.PositionTitles.GetValueOrDefault(replacement.Id);
            if (newTitle == null || oldTitle is not { StructureError: null, SourceNumberError: null }) continue;
            if (previous != null ? MatchSourceTitle(oldTitle.Anchor)?.Key != newTitle.Anchor.Key : !stableId) continue;
            if (!stableId && (oldItems.ContainsKey(replacement.Id) || string.IsNullOrWhiteSpace(item.Text) || item.Text != replacement.Text)) continue;
            matches.Add(item.Id, replacement);
        }
        // A reused generic BoQ ID alone is not evidence that an otherwise unrelated source is a revision.
        if (old.Entries.Count > 0 && !matches.Any(pair => Compatible(oldItems[pair.Key].Unit, pair.Value.Unit)))
            problems.Add("Keine Position mit nachweislich gleicher Identität und sicherer Einheit im bisherigen Quell-LV gefunden.");

        LvTitleAnchor? MatchSourceTitle(LvTitleAnchor anchor)
        {
            if (anchor.BoqId != target.BoqId) return null;
            if (anchor.CategoryId.Length == 0) return anchor.NumberParts.Count == 0 ? target.Root : null;
            if (previous == null || !previous.ById.TryGetValue(anchor.CategoryId, out var before) || anchor.Key != before.Anchor.Key
                || !target.ByPath.TryGetValue(PathKey(anchor), out var after)) return null;
            for (var a = before; a != null; a = a.Parent)
            {
                if (a.Anchor.CategoryId.Length == 0) break;
                if (!target.ByPath.TryGetValue(PathKey(a.Anchor), out var b)) return null;
                if (a.Anchor.CategoryId == b.Anchor.CategoryId) continue;
                if (target.ById.ContainsKey(a.Anchor.CategoryId) || previous.ById.ContainsKey(b.Anchor.CategoryId)
                    || string.IsNullOrWhiteSpace(a.Label) || a.Label != b.Label) return null;
            }
            return after.Anchor;
        }

        LvEntry? RequireMatch(string id, string dependency, bool sameScale = false)
        {
            if (!oldItems.TryGetValue(id, out var item) || !matches.TryGetValue(id, out var replacement))
            {
                problems.Add($"{dependency}: Quellposition {item?.Ordinal ?? id} ({id}) fehlt oder ist nicht eindeutig identisch.");
                return null;
            }
            if (!Compatible(item.Unit, replacement.Unit) || (sameScale && !SameScale(item.Unit, replacement.Unit)))
            {
                problems.Add($"{dependency}: OZ {item.Ordinal}, unsichere Einheit „{item.Unit}“ → „{replacement.Unit}“.");
                return null;
            }
            if (replacement.Id != item.Id || replacement.Unit != item.Unit)
                details.Add($"{dependency} — OZ {item.Ordinal}: {item.Id} ({item.Unit}) → {replacement.Id} ({replacement.Unit}).");
            return replacement;
        }

        next.LvCatalog = TemplateJson.Copy(incoming);
        foreach (var rule in next.Mappings)
        foreach (var position in rule.Positions.Where(p => !oldSupplementIds.Contains(p.LvItemId)))
        {
            var dependency = $"Zuordnung {rule.BgkKey}/{rule.TypeNumber}";
            if (RequireMatch(position.LvItemId, dependency, sameScale: position.Quantity == null) is not { } replacement) continue;
            if (position.Quantity is { } q && (q.AllowCustomUnit ? q.Unit != replacement.Unit : !Compatible(q.Unit, replacement.Unit)))
            {
                problems.Add($"{dependency}: Mengenregel für OZ {replacement.Ordinal} mit Einheit „{q.Unit}“ ist für „{replacement.Unit}“ nicht sicher.");
                continue;
            }
            position.LvItemId = replacement.Id;
        }

        var targetPrices = (next.LvPriceOverrides ?? []).Where(p => AvaPricing.MatchesPriceSource(p, targetDigest))
            .ToDictionary(p => (p.BoqId, p.LvItemId));
        foreach (var price in activePrices)
        {
            if (RequireMatch(price.LvItemId, "Lokaler Einheitspreis", sameScale: true) is not { } replacement) continue;
            if (vatSource != null && !KeepPriceVat($"Lokaler Einheitspreis — OZ {replacement.Ordinal}",
                AvaPricing.ReadVat(vatSource.Boq, vatSource.Items[price.LvItemId]),
                AvaPricing.ReadVat(target.Boq, target.Items[replacement.Id]))) continue;
            if (targetPrices.TryGetValue((replacement.BoqId, replacement.Id), out var existing))
            {
                if (existing.UnitPrice != price.UnitPrice)
                    problems.Add($"OZ {replacement.Ordinal}: unterschiedliche lokale Einheitspreise für alte und neue Quelle.");
            }
            else next.LvPriceOverrides!.Add(new(incoming.Source.Sha256, replacement.BoqId, replacement.Id, price.UnitPrice));
        }

        var titleAnchors = new Dictionary<string, LvTitleAnchor>(StringComparer.Ordinal);
        LvTitleAnchor? MatchAnchor(LvTitleAnchor anchor) => oldProjectTitles.ContainsKey(anchor.CategoryId)
            ? titleAnchors.GetValueOrDefault(anchor.Key) : MatchSourceTitle(anchor);
        if (next.LvProjectTitles is { } titles)
        {
            foreach (int i in Enumerable.Range(0, titles.Count).OrderBy(i => titles[i].Parent.NumberParts.Count))
            {
                var title = titles[i];
                if (targetLayout.XmlIds.Contains(title.Id)) problems.Add($"Projekt-Titel {title.Text}: ID {title.Id} wird in der neuen Quelle verwendet.");
                if (title.IsUnresolved) continue;
                if (MatchAnchor(title.Parent) is not { } parent)
                {
                    problems.Add($"Projekt-Titel {title.Text}: der bisherige Eltern-Titel ist nicht eindeutig vorhanden.");
                    continue;
                }
                var migrated = title with { Parent = parent };
                titleAnchors.Add(title.Anchor.Key, migrated.Anchor);
                titles[i] = migrated;
                if (parent.Key != title.Parent.Key) details.Add($"Projekt-Titel {title.Text}: Elternanker {title.Parent.CategoryId} → {parent.CategoryId}.");
            }
        }
        var layout = LvSourceLayout.From(next.LvCatalog, next.LvProjectTitles);
        if (next.LvProjectTitles is { } projectTitles)
            foreach (var title in projectTitles.Where(t => !t.IsUnresolved))
                if (layout.ProjectTitleErrors.TryGetValue(title.Id, out var error)) problems.Add($"Projekt-Titel {title.Text}: {error}");
        var placement = new HashSet<(string Title, string Number)>();
        if (next.LvSupplements is { } supplements)
        {
            var newProjectTitles = (next.LvProjectTitles ?? []).ToDictionary(t => t.Id, StringComparer.Ordinal);
            for (int i = 0; i < supplements.Count; i++)
            {
                var supplement = supplements[i];
                var label = $"Ergänzung {supplement.ToEntry().Ordinal} {supplement.Text}";
                if (layout.XmlIds.Contains(supplement.Id)) problems.Add($"{label}: ID {supplement.Id} wird in der neuen Quelle verwendet.");
                if (supplement.IsUnresolved) continue;
                if (MatchAnchor(supplement.Title) is not { } anchor)
                {
                    problems.Add($"{label}: der bisherige Titel ist nicht eindeutig vorhanden.");
                    continue;
                }
                var after = supplement.AfterSourceItemId;
                if (after.Length != 0)
                {
                    if (RequireMatch(after, label + " (Positionsanker)") is not { } item) continue;
                    after = item.Id;
                }
                var migrated = supplement with { Title = anchor, AfterSourceItemId = after };
                if (layout.CheckPlacement(migrated, placement) is { } issue)
                {
                    problems.Add($"{label}: {issue.Message}");
                    continue;
                }
                if (supplement.UnitPrice.HasValue && vatSource != null && !KeepPriceVat(label,
                    vatSource.ReadTitleVat(supplement.Title, oldProjectTitles), target.ReadTitleVat(anchor, newProjectTitles))) continue;
                supplements[i] = migrated;
                if (anchor.Key != supplement.Title.Key) details.Add($"{label}: Titelanker {supplement.Title.CategoryId} → {anchor.CategoryId}.");
            }
        }
        var cumulativeInputs = next.Mappings.SelectMany(rule => rule.Positions
            .SelectMany(position => CumulativeSources(position.Quantity))
            .Select(source => (Rule: rule, Source: source))).ToArray();
        if (problems.Count == 0 && cumulativeInputs.Length > 0)
        {
            var oldEffective = plan.original.EffectiveLvEntries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
            var newEffective = next.EffectiveLvEntries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
            foreach (var (rule, source) in cumulativeInputs)
            {
                string dependency = $"Kumulierte LV-Menge [{source.Name}] in Zuordnung {rule.BgkKey}/{rule.TypeNumber}";
                if (!oldEffective.TryGetValue(source.LvItemId, out var before) || before.Ordinal != source.Name || before.Unit != source.LvUnit)
                {
                    problems.Add($"{dependency}: bisherige Referenz nicht eindeutig. Bitte die LV-Quelle neu auswählen.");
                    continue;
                }
                string id = before.Id;
                if (!oldSupplementIds.Contains(id))
                {
                    if (RequireMatch(id, dependency, sameScale: true) is not { } replacement) continue;
                    id = replacement.Id;
                }
                if (!newEffective.TryGetValue(id, out var after) || before.BoqId != after.BoqId || before.Ordinal != after.Ordinal
                    || !before.NumberParts.SequenceEqual(after.NumberParts, StringComparer.Ordinal) || before.Unit != after.Unit)
                {
                    problems.Add($"{dependency}: OZ oder Einheit der referenzierten Position ist nicht unverändert. Bitte die LV-Quelle neu auswählen.");
                    continue;
                }
                source.LvItemId = after.Id;
            }
        }
        if (problems.Count != 0) throw new InvalidDataException("Quell-LV nicht ersetzt:\n" + string.Join("\n", problems.Distinct(StringComparer.Ordinal)));
        int revised = matches.Count(pair => !SameEntry(oldItems[pair.Key], pair.Value));
        int positions = next.Mappings.Sum(rule => rule.Positions.Count);
        int quantities = next.Mappings.Sum(rule => rule.Positions.Count(p => p.Quantity != null));
        int unresolved = (next.LvProjectTitles?.Count(t => t.IsUnresolved) ?? 0) + (next.LvSupplements?.Count(s => s.IsUnresolved) ?? 0);
        plan.Prepare(editor,
            $"Quell-LV: {DisplayFile(old.Source)} → {DisplayFile(incoming.Source)}.\n"
            + $"Quellpositionen: {matches.Count} wiedererkannt ({revised} geändert), {incoming.Entries.Count - matches.Count} neu, {old.Entries.Count - matches.Count} entfallen.\n"
            + $"Erhalten: {next.Mappings.Count} BGK-Zuordnung(en), {positions} Positionszuordnung(en), {quantities} Mengenregel(n), "
            + $"{next.LvProjectTitles?.Count ?? 0} Projekt-Titel, {next.LvSupplements?.Count ?? 0} Ergänzung(en), {activePrices.Length} aktiver/aktive lokale Einheitspreis(e).\n"
            + (unresolved == 0 ? "" : $"Bereits ungeklärte Projekt-Einträge bleiben unverändert ({unresolved}).\n")
            + (details.Count == 0 ? "" : "\nNachgewiesene Referenz-/Einheitenänderungen:\n" + string.Join("\n", details.Distinct(StringComparer.Ordinal)) + "\n")
            + "\nDie Änderung bleibt bis zum Speichern ein Entwurf. Die Quelldatei bleibt unverändert.");
        return plan;

        static IEnumerable<ParameterSource> CumulativeSources(QuantitySource? quantity)
        {
            if (quantity is { Kind: QuantityKind.Parameter, Source.Kind: ParameterKind.CumulativeLvQuantity }) yield return quantity.Source;
            if (quantity is { Kind: QuantityKind.Formula })
                foreach (var variable in quantity.Variables)
                    if (variable.Source.Kind == ParameterKind.CumulativeLvQuantity) yield return variable.Source;
        }
    }

    internal static LvCatalogImport AddSupplements(TemplateEditor editor, Catalog<LvEntry> incoming)
    {
        var plan = new LvCatalogImport(editor);
        var next = plan.candidate;
        var source = new SourceTree(X82QuantityWriter.ReadCatalogImportSnapshot(next.LvCatalog, requireOfficialSchema: false));
        var donor = new SourceTree(X82QuantityWriter.ReadCatalogImportSnapshot(incoming, requireOfficialSchema: true));
        if (donor.BoqId != source.BoqId)
            throw new InvalidDataException("Die Ergänzungsdatei hat eine andere BoQ-ID. Sie kann nicht sicher in dieses Quell-LV eingeordnet werden.");
        source.RequireConsistentHeader(donor);
        var breakdown = LvBoqBreakdown.Read(source.Boq);
        if (!breakdown.Fields.SequenceEqual(LvBoqBreakdown.Read(donor.Boq).Fields))
            throw new InvalidDataException("Die OZ-Gliederung (BoQBkdn) der Ergänzungsdatei stimmt nicht genau mit dem Quell-LV überein.");

        var existingTitles = next.LvProjectTitles ?? [];
        var existingSupplements = next.LvSupplements ?? [];
        var originalLayout = LvSourceLayout.From(next.LvCatalog, existingTitles);
        if (originalLayout.Error is { } problem) throw new InvalidDataException(problem);
        var originalPlacedTitles = originalLayout.PlacedProjectTitles.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var existingTitlesById = existingTitles.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var usedIds = originalLayout.XmlIds.Concat(existingTitlesById.Keys).Concat(existingSupplements.Select(s => s.Id))
            .Concat(next.Mappings.SelectMany(rule => rule.Positions).Select(p => p.LvItemId)).ToHashSet(StringComparer.Ordinal);
        var conflicts = new List<string>();
        var accepted = new List<string>();
        int identical = 0;
        string CanonicalPath(LvTitleAnchor anchor)
        {
            if (anchor.NumberParts.Count > breakdown.ItemDepth) throw new InvalidDataException("Titel liegt unterhalb der Positionsebene: " + PathKey(anchor));
            return string.Join(".", anchor.NumberParts.Select((part, depth) => breakdown.CanonicalLevel(depth, part)));
        }
        var usedTitlePaths = source.ById.Values.Select(section => CanonicalPath(section.Anchor))
            .Concat(existingTitles.Where(t => !t.IsUnresolved).Select(t => CanonicalPath(t.Anchor))).ToHashSet(StringComparer.Ordinal);
        foreach (var draft in existingTitles.Where(t => t.IsUnresolved))
        {
            if (draft.Parent.BoqId != source.BoqId) continue;
            try { usedTitlePaths.Add(CanonicalPath(draft.Anchor)); }
            catch (InvalidDataException) { /* An invalid old draft path cannot equal a valid new path. */ }
        }
        var incomingSections = new Dictionary<string, (LvTitleAnchor Anchor, AvaPricing.Vat Vat)>(StringComparer.Ordinal)
            { [""] = (source.Root, AvaPricing.ReadVat(source.Boq, null)) };
        var proposed = new List<LvProjectTitle>();
        const string vatConflict = "MwSt-Satz ist nicht derselbe wie im Ziel und kann in der Projekt-Ergänzung nicht gespeichert werden.";
        foreach (var section in donor.ById.Values.OrderBy(s => s.Anchor.NumberParts.Count))
        {
            string id = section.Anchor.CategoryId;
            string label = $"Titel {PathKey(section.Anchor)} {section.Label} ({id})";
            string? why;
            if (!incomingSections.TryGetValue(section.Parent!.Anchor.CategoryId, out var destination))
                why = "Kein sicherer Elternanker.";
            else if (source.ById.TryGetValue(id, out var targetSection))
            {
                why = targetSection.Anchor.Key == section.Anchor.Key && targetSection.Parent!.Anchor.Key == destination.Anchor.Key
                    && targetSection.Label == section.Label ? null : "Quell-Titel mit derselben ID hat einen anderen Pfad oder Kurztext.";
                if (why == null) incomingSections.Add(id, (targetSection.Anchor, AvaPricing.ReadVat(source.Boq, targetSection.Element)));
            }
            else if (existingTitlesById.TryGetValue(id, out var existing))
            {
                why = originalPlacedTitles.Contains(id) && existing.Parent.Key == destination.Anchor.Key && existing.Anchor.Key == section.Anchor.Key
                    && existing.Text == section.Label ? null : "Vorhandener Projekt-Titel ist ungeklärt oder hat einen anderen Pfad/Kurztext.";
                if (why == null && !AcceptTitleVat(section.Element, destination.Vat)) why = vatConflict;
                if (why == null) incomingSections.Add(id, (existing.Anchor, destination.Vat));
            }
            else
            {
                var draft = new LvProjectTitle(id, destination.Anchor, section.Anchor.NumberParts[^1], section.Label);
                why = usedIds.Contains(id) ? "Die ID ist bereits in der Vorlage oder Quelle belegt."
                    : usedTitlePaths.Contains(CanonicalPath(draft.Anchor)) ? "OZ ist durch einen anderen Titel belegt; kein eindeutiger Titelanker."
                    : !PlainTitle(section.Element) ? "Titel enthält keinen darstellbaren Kurztext oder zusätzliche GAEB-Daten."
                    : !AcceptTitleVat(section.Element, destination.Vat) ? vatConflict
                    : LvSourceLayout.ProjectTitleInputError(draft);
                if (why == null)
                {
                    proposed.Add(draft);
                    usedIds.Add(id);
                    usedTitlePaths.Add(CanonicalPath(draft.Anchor));
                    incomingSections.Add(id, (draft.Anchor, destination.Vat));
                }
            }
            if (why != null) conflicts.Add($"{label}: {why}");
        }

        var layout = LvSourceLayout.From(next.LvCatalog, existingTitles.Concat(proposed));
        var newTitles = new List<LvProjectTitle>();
        foreach (var title in proposed)
        {
            if (layout.ProjectTitleErrors.TryGetValue(title.Id, out var error))
            {
                conflicts.Add($"Titel {PathKey(title.Anchor)} {title.Text} ({title.Id}): {error}");
                incomingSections.Remove(title.Id);
            }
            else
            {
                newTitles.Add(title);
                accepted.Add($"Titel {PathKey(title.Anchor)} {title.Text} ({title.Id})");
            }
        }
        if (newTitles.Count != 0) next.LvProjectTitles = [.. existingTitles, .. newTitles];

        var master = next.LvCatalog.Entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var current = existingSupplements.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var placed = new HashSet<(string Title, string Number)>();
        foreach (var supplement in existingSupplements.Where(s => !s.IsUnresolved))
            if (layout.CheckPlacement(supplement, placed) is { } error)
                throw new InvalidDataException($"Bestehende Ergänzung {supplement.ToEntry().Ordinal} ist nicht sicher eingeordnet: {error.Message}");
        // An unresolved overlay still reserves its declared position when it names this exact title.
        foreach (var supplement in existingSupplements.Where(s => s.IsUnresolved && layout.Titles.ContainsKey(s.Title.Key)))
        {
            try { placed.Add((supplement.Title.Key, CanonicalNumber(supplement.Number))); }
            catch (InvalidDataException) { /* An invalid old draft number cannot equal a valid new OZ. */ }
        }

        var sourceOrder = layout.Titles.Values.ToDictionary(t => t.Anchor.Key, t => t.PositionIds
            .Select(id => (Key: layout.PositionSortKey(string.Join(".", master[id].NumberParts.Skip(t.Anchor.NumberParts.Count))), Id: id))
            .OrderBy(item => item.Key, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var sourceOrderComparer = Comparer<(string Key, string Id)>.Create((a, b) => string.CompareOrdinal(a.Key, b.Key));

        var entries = new List<LvSupplement>();
        const string currencyConflict = "Währung des Einheitspreises stimmt nicht eindeutig mit dem Quell-LV überein. Keine Preisumrechnung.";
        var currencies = new Lazy<(bool Match, bool BothOmitted)>(() =>
        {
            var a = source.ReadCurrency();
            var b = donor.ReadCurrency();
            return (a.Matches(b), a.Undeclared && b.Undeclared);
        });
        int ignoredQuantities = 0;
        foreach (var node in donor.Boq.Descendants().Where(e => e.Name.Namespace == Ns
            && e.Name.LocalName is "MarkupItem" or "Remark" or "PerfDescr"))
        {
            var positionPath = node.Ancestors(Ns + "BoQCtgy").Reverse().Select(e => Attr(e, "RNoPart"));
            conflicts.Add($"GAEB-{node.Name.LocalName} ({string.Join(".", positionPath.Append(Attr(node, "RNoPart")).Where(p => p.Length != 0))}, ID {Attr(node, "ID")}): kein darstellbarer Projekt-Eintrag.");
        }
        foreach (var item in incoming.Entries)
        {
            var node = donor.Items[item.Id];
            string categoryId = node.Ancestors(Ns + "BoQCtgy").FirstOrDefault() is { } category ? Attr(category, "ID") : "";
            var label = $"Position {item.Ordinal} {item.Text} ({item.Id})";
            bool matchingCurrency = !item.UnitPrice.HasValue || currencies.Value.Match;
            // Omitting both currencies cannot establish a monetary transfer, but does not
            // prevent recognizing an exact duplicate that leaves all data untouched.
            string? existingCurrencyConflict = matchingCurrency || currencies.Value.BothOmitted ? null : currencyConflict;
            var incomingVat = AvaPricing.ReadVat(donor.Boq, node);
            string? why;
            if (!incomingSections.TryGetValue(categoryId, out var destination)) why = "Kein sicherer Titelanker.";
            else if (master.TryGetValue(item.Id, out var sourceItem))
            {
                why = layout.PositionTitles.GetValueOrDefault(item.Id)?.Anchor.Key == destination.Anchor.Key && SamePosition(sourceItem, item)
                    ? existingCurrencyConflict ?? (incomingVat.Matches(AvaPricing.ReadVat(source.Boq, source.Items[item.Id])) ? null : vatConflict)
                    : "Quellposition mit derselben ID weicht ab; Quell-LV bleibt unverändert.";
                if (why == null) identical++;
            }
            else if (current.TryGetValue(item.Id, out var existing))
            {
                why = !existing.IsUnresolved && existing.Title.Key == destination.Anchor.Key && SamePosition(existing.ToEntry(), item) && PlainItem(node)
                    ? existingCurrencyConflict ?? (incomingVat.Matches(destination.Vat) ? null : vatConflict)
                    : "Vorhandene Ergänzung mit derselben ID ist ungeklärt oder weicht ab.";
                if (why == null) identical++;
            }
            else
            {
                var title = destination.Anchor;
                string number = string.Join(".", item.NumberParts.Skip(title.NumberParts.Count));
                string after = "";
                if (sourceOrder.TryGetValue(title.Key, out var order))
                {
                    int index = order.BinarySearch((layout.PositionSortKey(number), ""), sourceOrderComparer);
                    index = index < 0 ? ~index : index;
                    if (index > 0) after = order[index - 1].Id;
                }
                var draft = new LvSupplement(item.Id, title, after, number, item.Text, item.Unit, item.Description) { UnitPrice = item.UnitPrice };
                why = usedIds.Contains(item.Id) ? "Die ID ist bereits in der Vorlage oder Quelle belegt."
                    : !PlainItem(node) ? "Position enthält GAEB-Daten, die die Projekt-Ergänzung nicht verlustfrei speichern kann."
                    : !matchingCurrency ? currencyConflict
                    : !incomingVat.Matches(destination.Vat) ? vatConflict
                    : TemplateValidator.SupplementInputError(draft) ?? layout.CheckPlacement(draft, placed)?.Message;
                if (why == null)
                {
                    entries.Add(draft);
                    accepted.Add(label + (after.Length == 0 ? "" : $" — nach Quellposition {after}"));
                    if (node.Element(Ns + "Qty") != null) ignoredQuantities++;
                }
            }
            if (why != null) conflicts.Add($"{label}: {why}");
        }

        if (entries.Count != 0) next.LvSupplements = [.. existingSupplements, .. entries];
        if (newTitles.Count != 0 || entries.Count != 0)
        {
            // Validate what the overlay will actually emit and read it back through the app reader.
            // Old unresolved drafts remain in the editor but are not part of this export probe.
            var probe = TemplateJson.Copy(next);
            probe.LvProjectTitles?.RemoveAll(t => t.IsUnresolved);
            probe.LvSupplements = entries;
            var output = X82QuantityWriter.SerializeCatalog(probe, supplementsOnly: entries.Count != 0 && newTitles.Count == 0);
            using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(output), false);
            var exported = CatalogReaders.ReadX82(stream, incoming.Source.FileName).Entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
            foreach (var entry in entries)
                if (!exported.TryGetValue(entry.Id, out var emitted) || !SamePosition(entry.ToEntry(), emitted))
                    throw new InvalidDataException($"Position {entry.ToEntry().Ordinal} ist nach dem X82-Export nicht unverändert lesbar. Kein Import.");
        }

        plan.HasConflicts = conflicts.Count != 0;
        plan.FirstImportedPositionId = entries.FirstOrDefault()?.Id;
        plan.FirstImportedTitleId = newTitles.FirstOrDefault()?.Id;
        string preview = $"Ergänzungsdatei: {DisplayFile(incoming.Source)}.\n"
            + $"{newTitles.Count} neue Titel, {entries.Count} neue Position(en), {identical} bereits identische Position(en), {conflicts.Count} Konflikt(e).\n"
            + "Quell-LV, bestehende Projekt-Einträge und BGK-/Mengenzuordnungen werden nicht geändert. Dateikopf und LV-Summen werden nicht übernommen."
            + (ignoredQuantities == 0 ? "" : $" X82-Quellmengen für {ignoredQuantities} neue Position(en) werden nicht übernommen.")
            + (accepted.Count == 0 ? "\nKeine neuen Einträge." : "\n\nNeue Projekt-Einträge:\n" + string.Join("\n", accepted))
            + (conflicts.Count == 0 ? "" : "\n\nKonflikte (werden übersprungen; vorhandene Daten bleiben erhalten):\n" + string.Join("\n", conflicts))
            + (accepted.Count == 0 ? "" : "\n\nNur die genannten neuen Einträge in den Entwurf übernehmen? Die AVA-Vorlage bleibt bis zum Speichern unverändert.");
        if (accepted.Count == 0) plan.Preview = preview;
        else plan.Prepare(editor, preview);
        return plan;

        string CanonicalNumber(string number)
        {
            var parts = number.Split('.');
            if (parts.Length is < 1 or > 2) throw new InvalidDataException("Ungültige Ergänzungs-OZ.");
            return breakdown.CanonicalItem(parts[0], parts.Length == 2 ? parts[1] : null);
        }
    }

    private static bool SamePosition(LvEntry a, LvEntry b) => a.BoqId == b.BoqId
        && a.NumberParts.SequenceEqual(b.NumberParts, StringComparer.Ordinal) && SameEntry(a, b);

    private static bool PlainTitle(XElement title) => title.Attributes().Where(a => !a.IsNamespaceDeclaration).All(a => a.Name.Namespace == XNamespace.None
        && a.Name.LocalName is "ID" or "RNoPart") && title.Elements().All(e => e.Name == Ns + "BoQBody" || e.Name == Ns + "LblTx"
            || e.Name == Ns + "Totals" && e.Elements().All(total => total.Name == Ns + "Total" || total.Name == Ns + "VAT"))
        && title.Element(Ns + "LblTx") is { } label && label.Elements(Ns + "p").Count() == 1
        && PlainMarkup(label, "LblTx", "p", "span");

    private static bool AcceptTitleVat(XElement title, AvaPricing.Vat destination) =>
        AvaPricing.ReadVatDeclaration(title) is not { } explicitVat || explicitVat.Matches(destination);

    private static bool PlainItem(XElement item) => item.Attributes().Where(a => !a.IsNamespaceDeclaration).All(a => a.Name.Namespace == XNamespace.None
        && a.Name.LocalName is "ID" or "RNoPart" or "RNoIndex")
        && item.Elements().All(e => e.Name == Ns + "QU" || e.Name == Ns + "UP" || e.Name == Ns + "Qty" || e.Name == Ns + "VAT" || e.Name == Ns + "Description")
        && (item.Element(Ns + "Description") is not { } description
            || PlainMarkup(description, "Description", "CompleteText", "DetailTxt", "Text", "OutlineText", "OutlTxt", "TextOutlTxt", "p", "span"));

    private static bool PlainMarkup(XElement markup, params string[] allowed) => markup.DescendantsAndSelf().All(e =>
        e.Name.Namespace == Ns && allowed.Contains(e.Name.LocalName, StringComparer.Ordinal)
        && e.Attributes().All(a => a.IsNamespaceDeclaration));

    private static string DisplayFile(SourceStamp stamp) => string.IsNullOrEmpty(stamp.FileName) ? "(keine)" : stamp.FileName;
    private static bool Compatible(string before, string after) => !string.IsNullOrWhiteSpace(before)
        && (before == after || UnitCatalog.Compatible(before, after));
    private static bool SameScale(string before, string after) => before == after || (before, after) is ("m2", "m²") or ("m²", "m2") or ("m3", "m³") or ("m³", "m3");
    private static bool SameEntry(LvEntry a, LvEntry b) => a.Id == b.Id && a.Text == b.Text && a.Description == b.Description
        && a.Unit == b.Unit && a.UnitPrice == b.UnitPrice;
    private static string PathKey(LvTitleAnchor anchor) => string.Join(".", anchor.NumberParts);
    private static string Attr(XElement node, string name) => (string?)node.Attribute(name) ?? "";

    private sealed record Section(LvTitleAnchor Anchor, XElement Element, string Label, Section? Parent);

    private readonly record struct Currency(string? Code, bool Undeclared)
    {
        internal bool Matches(Currency other) => Code != null && Code == other.Code;
    }

    private sealed class SourceTree
    {
        internal XElement Boq { get; }
        private readonly XElement root;
        internal string BoqId => Root.BoqId;
        internal LvTitleAnchor Root { get; }
        internal Dictionary<string, Section> ById { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, Section> ByPath { get; } = new(StringComparer.Ordinal);
        private IReadOnlyDictionary<string, XElement>? items;
        internal IReadOnlyDictionary<string, XElement> Items => items ??= Boq.Descendants(Ns + "Item")
            .ToDictionary(item => Attr(item, "ID"), StringComparer.Ordinal);

        internal SourceTree(XDocument document)
        {
            root = document.Root!;
            var boqs = document.Descendants(Ns + "BoQ").ToArray();
            if (boqs.Length != 1) throw new InvalidDataException("Für den sicheren X82-Import ist genau ein Quell-LV (BoQ) erforderlich.");
            Boq = boqs[0];
            Root = new(Attr(Boq, "ID"), "", []);
            Visit(Boq, Root, null);
        }

        internal AvaPricing.Vat ReadTitleVat(LvTitleAnchor anchor, IReadOnlyDictionary<string, LvProjectTitle> projectTitles)
        {
            var sourceAnchor = AvaPricing.SourceVatAnchor(anchor, id => projectTitles.GetValueOrDefault(id));
            return AvaPricing.ReadVat(Boq, ById.GetValueOrDefault(sourceAnchor.CategoryId)?.Element);
        }

        internal void RequireConsistentHeader(SourceTree other)
        {
            Check("AwardInfo/BoQID", ReadAwardId(), other.ReadAwardId());
            Check("PrjInfo/PrjID", ReadProjectId(), other.ReadProjectId());

            static void Check(string field, string? before, string? after)
            {
                if (before != null && after != null && before != after)
                    throw new InvalidDataException($"Die X82-Datei widerspricht dem Quell-LV in {field}. Kein Import.");
            }
        }

        internal Currency ReadCurrency()
        {
            // DA82 tgCur is a max-length-4 normalizedString, not a token or an ISO-only code.
            // Without precedence evidence, differing project/award declarations are ambiguous.
            string? project = NormalizedHeaderValue(OptionalHeader(root, "PrjInfo"), "Cur");
            string? award = NormalizedHeaderValue(OptionalHeader(Boq.Parent, "AwardInfo"), "Cur");
            if (project == null && award == null) return new(null, true);
            if (Invalid(project) || Invalid(award) || (project != null && award != null && project != award)) return new(null, false);
            return new(award ?? project, false);

            static bool Invalid(string? code) => code != null && (code.Length > 4 || code.All(c => c == ' '));
        }

        private string? ReadAwardId() => OptionalHeaderValue(OptionalHeader(Boq.Parent, "AwardInfo"), "BoQID");
        private string? ReadProjectId() => OptionalHeaderValue(OptionalHeader(root, "PrjInfo"), "PrjID");

        private static XElement? OptionalHeader(XElement? parent, string name)
        {
            if (parent == null) return null;
            var matches = parent.Elements(Ns + name).Take(2).ToArray();
            if (matches.Length > 1) throw new InvalidDataException($"Mehrdeutige X82-Kopfangabe {name}. Kein Import.");
            return matches.FirstOrDefault();
        }

        private static string? OptionalHeaderValue(XElement? parent, string name)
        {
            // tgGUID32 derives from tgNormalizedString, not xs:token: replace XML whitespace, do not collapse it.
            var value = NormalizedHeaderValue(parent, name);
            return value == null || value.All(c => c == ' ') ? null : value;
        }

        private static string? NormalizedHeaderValue(XElement? parent, string name) =>
            OptionalHeader(parent, name)?.Value.Replace('\t', ' ').Replace('\u000D', ' ').Replace('\n', ' ');

        private void Visit(XElement node, LvTitleAnchor anchor, Section? parent)
        {
            var section = new Section(anchor, node, node.Element(Ns + "LblTx")?.Value.Trim() ?? "", parent);
            if (anchor.CategoryId.Length != 0 && (!ById.TryAdd(anchor.CategoryId, section) || !ByPath.TryAdd(PathKey(anchor), section)))
                throw new InvalidDataException("Der Titelpfad im Quell-LV ist nicht eindeutig: " + PathKey(anchor));
            foreach (var child in node.Elements(Ns + "BoQBody").Elements(Ns + "BoQCtgy"))
                Visit(child, new(BoqId, Attr(child, "ID"), [.. anchor.NumberParts, Attr(child, "RNoPart")]), section);
        }
    }
}
