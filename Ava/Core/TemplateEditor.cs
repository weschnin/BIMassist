using System.IO;

namespace BIMassist.Ava.Core;

public enum LvSupplementReplacement { Keep, Discard, Cancel }
public sealed record LvSupplementRemovalImpact(int Positions, int Rules, int QuantityRules, int EmptiedRules, int RemovedConditions);
public sealed record LvProjectTitleRemovalImpact(int Titles, int Supplements, LvSupplementRemovalImpact Mappings)
{
    internal string? BlockReason => Mappings.Positions == 0 ? null
        : $"Der Projekt-Titel kann nicht gelöscht werden: {Mappings.Positions} Leistungsposition(en) in {Mappings.Rules} Zuordnung(en) verweisen auf diesen Teilbaum. Entfernen Sie diese Verweise zuerst unter Zuordnungen.";
}

/// <summary>File-based editor state. Structurally valid drafts can be opened with semantic errors for repair; writes remain semantically validated.
/// The UI owns discard prompts. Mutable metadata is included in the dirty-state comparison.</summary>
public sealed class TemplateEditor
{
    public AvaTemplate Document { get; private set; } = new();
    public string? FilePath { get; private set; }
    internal string? WorkingFileHash { get; private set; }
    private bool allowInvalidDraft;
    internal bool AllowsInvalidDraft => allowInvalidDraft;
    private string baseline;
    public bool IsDirty => TemplateJson.Serialize(Document) != baseline;
    public TemplateEditor() { baseline = TemplateJson.Serialize(Document); }
    public void New() { Document = new(); FilePath = null; WorkingFileHash = null; allowInvalidDraft = false; baseline = TemplateJson.Serialize(Document); }
    public void Open(string path)
    {
        var (candidate, hash) = TemplateJson.LoadSnapshot(path); EnsureValid(candidate);
        Document = candidate; FilePath = path; WorkingFileHash = hash; allowInvalidDraft = false; baseline = TemplateJson.Serialize(candidate);
    }
    internal void OpenDraft((AvaTemplate Template, string Hash) snapshot, string path)
    {
        var draft = snapshot.Template;
        EnsureStructurallyValid(draft);
        Document = draft; FilePath = path; WorkingFileHash = snapshot.Hash; allowInvalidDraft = HasErrors(draft); baseline = TemplateJson.Serialize(draft);
    }
    public void ImportJson(string json)
    {
        var candidate = TemplateJson.Deserialize(json); EnsureValid(candidate);
        Document = candidate; FilePath = null; WorkingFileHash = null; allowInvalidDraft = false; baseline = "";
    }
    internal void ImportDraftJson(string json)
    {
        var candidate = TemplateJson.Deserialize(json);
        EnsureStructurallyValid(candidate);
        Document = candidate; FilePath = null; WorkingFileHash = null; allowInvalidDraft = HasErrors(candidate); baseline = "";
    }
    public void SaveAs(string path) => SaveAs(path, null, []);

    internal void SaveAs(string path, AvaTemplateDestination? destination, IEnumerable<string?> protectedPaths)
    {
        EnsureValid(Document); WorkingFileHash = TemplateJson.SaveChecked(path, Document, destination, protectedPaths);
        FilePath = path; allowInvalidDraft = false; baseline = TemplateJson.Serialize(Document);
    }

    // Publishing and updating per-user settings are separate writes. Remember the bytes we wrote
    // to the established path even if a settings failure keeps the pending-edit guard in place.
    internal void NoteWorkingFilePublication(TemplateEditor saved) => WorkingFileHash = saved.WorkingFileHash;
    public void Export(string path) => Export(path, null, []);

    internal void Export(string path, AvaTemplateDestination? destination, IEnumerable<string?> protectedPaths)
    {
        EnsureValid(Document); TemplateJson.SaveChecked(path, Document, destination, protectedPaths.Append(FilePath));
    }
    public void ReplaceBgk(Catalog<BgkEntry> catalog) => Change(p => p.BgkCatalog = TemplateJson.Copy(catalog));
    public void ReplaceLv(Catalog<LvEntry> catalog)
    {
        if (Document.LvSupplements is { Count: > 0 } || Document.LvProjectTitles is { Count: > 0 })
            throw new InvalidDataException("Beim Ersetzen des Stamm-LV bitte ausdrücklich über die Projekt-Ergänzungen entscheiden.");
        ReplaceLv(catalog, LvSupplementReplacement.Keep);
    }

    public int ReplaceLv(Catalog<LvEntry> catalog, LvSupplementReplacement choice)
    {
        if (choice == LvSupplementReplacement.Cancel) return 0;
        if (choice is not (LvSupplementReplacement.Keep or LvSupplementReplacement.Discard)) throw new ArgumentOutOfRangeException(nameof(choice));
        int unresolvedCount = 0;
        Change(p =>
        {
            var old = p.LvCatalog;
            p.LvCatalog = TemplateJson.Copy(catalog);
            var supplements = p.LvSupplements ?? [];
            if (choice == LvSupplementReplacement.Discard)
            {
                RemoveMappedSupplementPositions(p, supplements.Select(s => s.Id).ToHashSet(StringComparer.Ordinal));
                p.LvSupplements = null;
                p.LvProjectTitles = null;
                return;
            }
            if (supplements.Count == 0 && p.LvProjectTitles is not { Count: > 0 }) return;
            var oldEntries = old.Entries.ToDictionary(l => l.Id, StringComparer.Ordinal);
            var newEntries = p.LvCatalog.Entries.ToDictionary(l => l.Id, StringComparer.Ordinal);
            var placed = new HashSet<(string Title, string Number)>();
            var oldLayout = LvSourceLayout.From(old, p.LvProjectTitles);
            var layout = LvSourceLayout.From(p.LvCatalog, p.LvProjectTitles);
            if (p.LvProjectTitles is { } titles)
            {
                // Exact ID + OZ parent match only. A matching label or reused OZ cannot relocate a project branch.
                var placedTitleIds = layout.PlacedProjectTitles.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
                for (int i = 0; i < titles.Count; i++)
                    if (!placedTitleIds.Contains(titles[i].Id))
                    {
                        titles[i] = titles[i] with { IsUnresolved = true };
                        unresolvedCount++;
                    }
            }
            // A previously unresolved draft must not displace a compatible, already placed supplement.
            // Keep the saved list order even though we check the placed supplements first.
            foreach (int i in Enumerable.Range(0, supplements.Count).OrderBy(i => supplements[i].IsUnresolved))
            {
                var s = supplements[i];
                if (newEntries.ContainsKey(s.Id))
                    throw new InvalidDataException($"Die neue Quelle verwendet die Projekt-ID der Ergänzung {s.ToEntry().Ordinal}. Import abgebrochen, keine Zuordnung wurde geändert.");
                var migrated = s;
                bool anchorFound = s.AfterSourceItemId.Length == 0;
                if (!anchorFound && oldEntries.TryGetValue(s.AfterSourceItemId, out var previous)
                    && oldLayout.PositionTitles.TryGetValue(s.AfterSourceItemId, out var previousTitle)
                    && previousTitle.Anchor.Key == s.Title.Key)
                {
                    var samePosition = p.LvCatalog.Entries.Where(replacement =>
                        replacement.BoqId == previous.BoqId && replacement.Ordinal == previous.Ordinal
                        && replacement.NumberParts.SequenceEqual(previous.NumberParts, StringComparer.Ordinal)).Take(2).ToArray();
                    if (samePosition.Length == 1 && layout.PositionTitles.TryGetValue(samePosition[0].Id, out var replacementTitle)
                        && replacementTitle.Anchor.Key == s.Title.Key)
                    {
                        migrated = s with { AfterSourceItemId = samePosition[0].Id };
                        anchorFound = true;
                    }
                }
                bool unresolved = !anchorFound || layout.XmlIds.Contains(s.Id) || layout.CheckPlacement(migrated, placed) != null;
                if (unresolved) unresolvedCount++;
                supplements[i] = unresolved ? s with { IsUnresolved = true } : migrated with { IsUnresolved = false };
            }
        });
        return unresolvedCount;
    }

    public void SetLvUnitPrice(string id, decimal? unitPrice) => Change(p =>
    {
        if (unitPrice is { } value && !AvaPricing.IsEditableUnitPrice(value))
            throw new InvalidDataException(AvaPricing.UnitPriceInputError);
        var supplement = p.LvSupplements?.SingleOrDefault(item => item.Id == id);
        if (supplement != null)
        {
            p.LvSupplements![p.LvSupplements.IndexOf(supplement)] = supplement with { UnitPrice = unitPrice };
            return;
        }
        var entry = p.LvCatalog.Entries.SingleOrDefault(item => item.Id == id)
            ?? throw new InvalidDataException("LV-Position für den Einheitspreis nicht gefunden.");
        var source = AvaPricing.CanonicalPriceSource(p.LvCatalog.Source.Sha256)
            ?? throw new InvalidDataException("Für Preisänderungen das Stamm-LV erneut als X82 importieren. Der Vorlage fehlt ein gültiger SHA-256 der Quelle.");
        p.LvPriceOverrides ??= [];
        p.LvPriceOverrides.RemoveAll(price => AvaPricing.MatchesPriceSource(price, source) && price.BoqId == entry.BoqId && price.LvItemId == id);
        if (unitPrice.HasValue) p.LvPriceOverrides.Add(new(source, entry.BoqId, id, unitPrice.Value));
        if (p.LvPriceOverrides.Count == 0) p.LvPriceOverrides = null;
    });

    public void AddLvProjectTitle(LvProjectTitle title) => Change(p => AddProjectTitle(p, title));

    public void EditLvProjectTitle(string id, string number, string text) => Change(p => EditProjectTitle(p, id, number, text));

    internal void ValidateLvProjectTitleChange(LvProjectTitle title, bool create) => _ = CheckedChange(p =>
    {
        if (create) AddProjectTitle(p, title);
        else EditProjectTitle(p, title.Id, title.Number, title.Text);
    });

    private static void AddProjectTitle(AvaTemplate template, LvProjectTitle title)
    {
        if (title.IsUnresolved) throw new InvalidDataException("Ein neuer Projekt-Titel benötigt eine gültige Einordnung.");
        (template.LvProjectTitles ??= []).Add(TemplateJson.Copy(title));
    }

    private static void EditProjectTitle(AvaTemplate template, string id, string number, string text)
    {
        var existing = RequireProjectTitle(template, id);
        var update = existing with { Number = number, Text = text };
        if (LvSourceLayout.ProjectTitleInputError(update) is { } problem) throw new InvalidDataException(problem);
        if (existing.IsUnresolved && number != existing.Number)
            throw new InvalidDataException("Die Teil-OZ eines nicht eingeordneten Projekt-Titels kann ohne gültigen Eltern-Titel nicht geändert werden.");

        var titles = template.LvProjectTitles!;
        if (number == existing.Number) { titles[titles.IndexOf(existing)] = update; return; }
        var branch = ProjectTitleBranch(template, existing);
        var replacements = new Dictionary<string, LvTitleAnchor>(StringComparer.Ordinal);
        var titleIndices = Enumerable.Range(0, titles.Count).ToDictionary(i => titles[i].Id, StringComparer.Ordinal);
        foreach (var old in branch)
        {
            var replacement = old.Id == id ? update : old with { Parent = replacements[old.Parent.Key] };
            replacements.Add(old.Anchor.Key, replacement.Anchor);
            titles[titleIndices[old.Id]] = replacement;
        }
        if (template.LvSupplements is { } supplements)
            for (int i = 0; i < supplements.Count; i++)
                if (replacements.TryGetValue(supplements[i].Title.Key, out var anchor))
                    supplements[i] = supplements[i] with { Title = anchor };
    }

    public LvProjectTitleRemovalImpact ProjectTitleRemovalImpact(string id)
    {
        var branch = ProjectTitleBranch(Document, RequireProjectTitle(Document, id));
        var positions = ProjectBranchPositionIds(Document, branch);
        return ProjectTitleRemovalImpact(Document, branch, positions);
    }

    private static LvProjectTitleRemovalImpact ProjectTitleRemovalImpact(AvaTemplate template, List<LvProjectTitle> branch, HashSet<string> positions) =>
        new(branch.Count, positions.Count, LvRemovalImpact(template, positions));

    public void RemoveLvProjectTitle(string id, bool removeSubtree = false) => Change(p =>
    {
        var branch = ProjectTitleBranch(p, RequireProjectTitle(p, id));
        var positions = ProjectBranchPositionIds(p, branch);
        if (ProjectTitleRemovalImpact(p, branch, positions).BlockReason is { } problem) throw new InvalidDataException(problem);
        if (!removeSubtree && (branch.Count > 1 || positions.Count > 0))
            throw new InvalidDataException("Das Löschen der Untertitel und Projekt-Positionen erfordert eine ausdrückliche Bestätigung.");
        var titleIds = branch.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        p.LvProjectTitles!.RemoveAll(t => titleIds.Contains(t.Id));
        if (p.LvProjectTitles.Count == 0) p.LvProjectTitles = null;
        if (p.LvSupplements is { } supplements)
        {
            supplements.RemoveAll(s => positions.Contains(s.Id));
            if (supplements.Count == 0) p.LvSupplements = null;
        }
    });

    private static LvProjectTitle RequireProjectTitle(AvaTemplate template, string id) => template.LvProjectTitles?.SingleOrDefault(t => t.Id == id)
        ?? throw new InvalidDataException("Nur Projekt-Titel können geändert oder gelöscht werden.");

    private static List<LvProjectTitle> ProjectTitleBranch(AvaTemplate template, LvProjectTitle root)
    {
        // Include unresolved descendants only when their full saved anchor matches, never by similar OZ or text.
        var children = template.LvProjectTitles!.ToLookup(t => t.Parent.Key, StringComparer.Ordinal);
        var branch = new List<LvProjectTitle> { root };
        for (int i = 0; i < branch.Count; i++) branch.AddRange(children[branch[i].Anchor.Key]);
        return branch;
    }

    private static HashSet<string> ProjectBranchPositionIds(AvaTemplate template, IEnumerable<LvProjectTitle> branch)
    {
        var anchors = branch.Select(t => t.Anchor.Key).ToHashSet(StringComparer.Ordinal);
        return (template.LvSupplements ?? []).Where(s => anchors.Contains(s.Title.Key)).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
    }

    internal void ValidateLvSupplementChange(LvSupplement value, bool create, string? afterSupplementId = null)
    {
        var preview = new TemplateEditor { Document = TemplateJson.Copy(Document), allowInvalidDraft = allowInvalidDraft };
        if (create) preview.AddLvSupplement(value, afterSupplementId);
        else preview.EditLvSupplement(value);
    }

    public void AddLvSupplement(LvSupplement addition, string? afterSupplementId = null) => Change(p =>
    {
        var supplements = p.LvSupplements ??= [];
        if (addition.IsUnresolved || supplements.Any(s => s.Id == addition.Id))
            throw new InvalidDataException("Neue LV-Ergänzungen benötigen einen eindeutigen Schlüssel und eine gültige Einordnung.");
        bool AtSameAnchor(LvSupplement s) => !s.IsUnresolved && s.Title.Key == addition.Title.Key && s.AfterSourceItemId == addition.AfterSourceItemId;
        int index = supplements.FindIndex(AtSameAnchor);
        if (afterSupplementId != null && !supplements.Any(s => s.Id == afterSupplementId && AtSameAnchor(s)))
            throw new InvalidDataException("Die ausgewählte LV-Ergänzung ist kein gültiger Anker.");
        var layout = LvSourceLayout.From(p.LvCatalog, p.LvProjectTitles);
        var ordered = supplements.Where(AtSameAnchor).Append(TemplateJson.Copy(addition))
            .OrderBy(s => layout.PositionSortKey(s.Number), StringComparer.Ordinal).ToArray();
        supplements.RemoveAll(AtSameAnchor);
        supplements.InsertRange(index < 0 ? supplements.Count : Math.Min(index, supplements.Count), ordered);
    });

    public void EditLvSupplement(LvSupplement update) => Change(p =>
    {
        var existing = RequireSupplement(p, update.Id);
        if (update.Unit != existing.Unit) throw new InvalidDataException("Die Einheit einer bestehenden LV-Position bleibt unverändert.");
        if (!existing.IsUnresolved && (update.IsUnresolved || update.Title.Key != existing.Title.Key || update.AfterSourceItemId != existing.AfterSourceItemId))
            throw new InvalidDataException("Ergänzung nur innerhalb ihres Titels verschieben.");
        p.LvSupplements![p.LvSupplements.IndexOf(existing)] = TemplateJson.Copy(update);
    });

    public bool CanMoveLvSupplement(string id, int offset) => FindSupplementMove(Document, id, offset) != null;

    public void MoveLvSupplement(string id, int offset)
    {
        if (!CanMoveLvSupplement(id, offset)) return;
        Change(p =>
        {
            var (ordered, from, to) = FindSupplementMove(p, id, offset)!.Value;
            (ordered[from], ordered[to]) = (ordered[to], ordered[from]);
            var supplements = p.LvSupplements!;
            var byId = supplements.ToDictionary(s => s.Id, StringComparer.Ordinal);
            string after = "";
            var reordered = new List<LvSupplement>();
            foreach (var item in ordered)
                if (byId.TryGetValue(item, out var addition)) reordered.Add(addition with { AfterSourceItemId = after });
                else after = item;
            var movedIds = reordered.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
            var positions = Enumerable.Range(0, supplements.Count).Where(i => movedIds.Contains(supplements[i].Id)).ToArray();
            for (int i = 0; i < positions.Length; i++) supplements[positions[i]] = reordered[i];
        });
    }

    private static (List<string> Ordered, int From, int To)? FindSupplementMove(AvaTemplate template, string id, int offset)
    {
        if (offset is not (-1 or 1) || template.LvSupplements?.SingleOrDefault(s => s.Id == id && !s.IsUnresolved) is not { } target) return null;
        var layout = LvSourceLayout.From(template.LvCatalog, template.LvProjectTitles);
        if (!layout.Titles.TryGetValue(target.Title.Key, out var title)) return null;
        var attached = template.LvSupplements.Where(s => !s.IsUnresolved && s.Title.Key == target.Title.Key)
            .ToLookup(s => s.AfterSourceItemId, StringComparer.Ordinal);
        var ordered = new List<string>(attached[""].Select(s => s.Id));
        foreach (var sourceId in title.PositionIds)
        {
            ordered.Add(sourceId); ordered.AddRange(attached[sourceId].Select(s => s.Id));
        }
        int from = ordered.IndexOf(id), to = from + offset;
        return from >= 0 && to >= 0 && to < ordered.Count ? (ordered, from, to) : null;
    }

    public LvSupplementRemovalImpact LvRemovalImpact(IEnumerable<string> ids) => LvRemovalImpact(Document, ids.ToHashSet(StringComparer.Ordinal));

    private static LvSupplementRemovalImpact LvRemovalImpact(AvaTemplate template, HashSet<string> keys)
    {
        int positions = 0, rules = 0, quantities = 0, emptied = 0, conditions = 0;
        foreach (var rule in template.Mappings)
        {
            var affected = rule.Positions.Where(p => keys.Contains(p.LvItemId)).ToArray();
            if (affected.Length == 0) continue;
            rules++; positions += affected.Length; quantities += affected.Count(p => p.Quantity != null);
            if (affected.Length == rule.Positions.Count) { emptied++; conditions += rule.Conditions.Count; }
        }
        return new(positions, rules, quantities, emptied, conditions);
    }

    public void RemoveLvSupplement(string id, bool removeMappedPositions = false) => Change(p =>
    {
        var existing = RequireSupplement(p, id);
        var keys = new HashSet<string>(StringComparer.Ordinal) { id };
        if (!removeMappedPositions && p.Mappings.Any(m => m.Positions.Any(position => keys.Contains(position.LvItemId))))
            throw new InvalidDataException("Löschen erfordert ausdrückliche Bestätigung der betroffenen Zuordnungen.");
        if (removeMappedPositions) RemoveMappedSupplementPositions(p, keys);
        p.LvSupplements!.Remove(existing);
        if (p.LvSupplements.Count == 0) p.LvSupplements = null;
    });

    private static LvSupplement RequireSupplement(AvaTemplate template, string id) => template.LvSupplements?.SingleOrDefault(s => s.Id == id)
        ?? throw new InvalidDataException("Nur Projekt-Ergänzungen können geändert oder gelöscht werden.");

    private static void RemoveMappedSupplementPositions(AvaTemplate template, HashSet<string> ids)
    {
        template.Mappings.RemoveAll(rule => rule.Positions.RemoveAll(p => ids.Contains(p.LvItemId)) > 0 && rule.Positions.Count == 0);
    }
    public void ReplaceParameters(Catalog<SharedParameter> catalog) => Change(p => p.ParameterCatalog = TemplateJson.Copy(catalog));
    public void UpdateBgkEntry(string key, BgkEntry updated, IReadOnlyDictionary<string, string>? typeNumberRenames = null) => Change(p =>
    {
        var result = BgkCatalogEditor.UpdateAndRemap(p.BgkCatalog, key, updated,
            typeNumberRenames ?? new Dictionary<string, string>(StringComparer.Ordinal), p.Mappings);
        p.BgkCatalog = result.Catalog;
        p.Mappings = result.Mappings;
    });
    public void UpsertMapping(MappingRule rule) => Change(p =>
    {
        int index = p.Mappings.FindIndex(m => m.Id == rule.Id);
        if (index < 0) p.Mappings.Add(TemplateJson.Copy(rule)); else p.Mappings[index] = TemplateJson.Copy(rule);
    });
    internal static RuleCondition DuplicateCondition(RuleCondition source)
    {
        var copy = TemplateJson.Copy(source);
        copy.Id = Guid.NewGuid();
        return copy;
    }
    public void RemoveMapping(Guid id) => Change(p => p.Mappings.RemoveAll(m => m.Id == id));
    public void RemoveMappings(IEnumerable<Guid> ids)
    {
        var selected = ids.ToHashSet();
        if (selected.Count == 0) return;
        Change(p => p.Mappings.RemoveAll(mapping => selected.Contains(mapping.Id)));
    }
    public void SetIdentification(bool bgk, ParameterSource source) => Change(p =>
    {
        if (bgk) p.BgkIdentification = TemplateJson.Copy(source); else p.TypeIdentification = TemplateJson.Copy(source);
    });
    public static void EnsureValid(AvaTemplate candidate)
    {
        var errors = TemplateValidator.Validate(candidate).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0) throw new InvalidDataException(string.Join(Environment.NewLine, errors.Take(20)) + (errors.Count > 20 ? $"\n… insgesamt {errors.Count} Fehler." : ""));
    }
    internal void EnsureEditableCandidate(AvaTemplate candidate) => EnsureEditableCandidate(Document, candidate, allowInvalidDraft);
    internal static void EnsureEditableCandidate(AvaTemplate current, AvaTemplate candidate, bool allowInvalidDraft)
    {
        if (allowInvalidDraft && HasErrors(current)) EnsureStructurallyValid(candidate);
        else EnsureValid(candidate);
    }
    private static bool HasErrors(AvaTemplate candidate) => TemplateValidator.Validate(candidate).Any(d => d.Severity == DiagnosticSeverity.Error);
    private static void EnsureStructurallyValid(AvaTemplate candidate) => _ = TemplateJson.Deserialize(TemplateJson.Serialize(candidate));
    private void Change(Action<AvaTemplate> change)
    {
        Document = CheckedChange(change);
        if (!HasErrors(Document)) allowInvalidDraft = false;
    }

    private AvaTemplate CheckedChange(Action<AvaTemplate> change)
    {
        var candidate = TemplateJson.Copy(Document);
        change(candidate); EnsureEditableCandidate(Document, candidate, allowInvalidDraft); return candidate;
    }

    internal void ApplyLvImport(AvaTemplate expected, string expectedJson, string? expectedPath, AvaTemplate prepared)
    {
        if (!ReferenceEquals(expected, Document) || FilePath != expectedPath || TemplateJson.Serialize(Document) != expectedJson)
            throw new InvalidDataException("Die Vorlage wurde seit der X82-Vorschau geändert. Bitte den Import neu starten.");
        if (!HasErrors(prepared)) allowInvalidDraft = false;
        Document = prepared;
    }
}
