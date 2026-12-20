using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace BIMassist.Ava.Core;

/// <summary>File-only snapshot of a recalculation attempt, independent of the committed quantity table.</summary>
internal sealed class AvaQuantityAttemptReport(string summary, DateTimeOffset attemptedAt, string storage,
    string? projectTitle, string? projectPath, string scope, string? templatePath, string? templateContext,
    AvaTemplate? template, TakeoffResult? result, IReadOnlyList<TakeoffLine> rows,
    IReadOnlyList<TakeoffSkip> skips, IReadOnlyList<TakeoffIssue> issues, string? failure,
    IReadOnlySet<long>? computedElementIds = null)
{
    private const string SectionRule = "────────────────────────────────────────────────────────";

    internal string Summary { get; } = summary;
    internal string Text => string.Join(Environment.NewLine, Lines());

    internal static AvaQuantityAttemptReport NotStarted(AvaQuantityRun? displayedRun, bool visibleOnly, string reason) => new(
        "Neuberechnung nicht gestartet: " + reason, DateTimeOffset.UtcNow,
        "Dieser Versuch hat keinen neuen Mengenlauf gespeichert.", displayedRun?.ProjectTitle,
        displayedRun?.ProjectPath, visibleOnly ? "aktive Ansicht (angefordert)" : "gesamtes Hauptmodell (angefordert)",
        null, null, null, null, [], [], [], reason);

    internal IEnumerable<string> Lines()
    {
        yield return "AVA – Ergebnisbericht der Neuberechnung";
        yield return "Versuch gestartet: " + attemptedAt.ToString("O", CultureInfo.InvariantCulture);
        yield return Summary;
        yield return "Revit-Mengenstand: " + storage;
        yield return "";
        yield return "Kontext und Herkunft";
        yield return "Projekt: " + (projectTitle ?? "nicht verfügbar");
        yield return "Projektdatei: " + (string.IsNullOrWhiteSpace(projectPath) ? "nicht verfügbar oder noch nicht gespeichert" : projectPath);
        yield return "Umfang: " + scope;
        yield return "Verknüpfte Modelle werden nicht ausgewertet.";
        yield return "Versuchte AVA-Vorlage: " + (templatePath ?? "kein Pfad ausgewählt");
        if (templateContext != null) yield return templateContext;
        if (template != null)
        {
            yield return $"Vorlagenprofil: {template.ProfileId}";
            yield return SourceDescription("LV-Quelle", template.LvCatalog.Source);
            yield return SourceDescription("BGK-Katalogquelle", template.BgkCatalog.Source);
        }
        if (result != null)
        {
            yield return $"Geprüfte Elemente: {result.Examined}; passende BGK-/Typzuordnung: {result.MatchedElements}; Elemente mit Mengenzeile: {result.MeasuredElements}.";
        }
        else yield return "Keine vollständige Berechnungsstatistik verfügbar.";

        foreach (var line in Section($"Erfolgreich berechnete LV-Positionen ({CountLabel(rows.Count, "Mengenzeile", "Mengenzeilen")}; {CountLabel(MeasuredElementIds().Count, "Element", "Elemente")})"))
            yield return line;
        if (rows.Count > 0)
        {
            var lv = template?.EffectiveLvEntries.ToLookup(entry => entry.Id, StringComparer.Ordinal);
            foreach (var position in rows.GroupBy(row => row.LvItemId, StringComparer.Ordinal))
            {
                var entry = lv?[position.Key].FirstOrDefault();
                var elementIds = CompactIds(position.Select(row => row.ElementId));
                yield return $"LV {entry?.Ordinal ?? position.Key} {entry?.Text}: {CountLabel(position.Count(), "Mengenzeile", "Mengenzeilen")} / {CountLabel(elementIds.Count, "Element", "Elemente")} (ElementIDs: {string.Join(", ", elementIds)})";
            }
        }
        else yield return "Keine Mengenzeilen.";

        var measuredIds = MeasuredElementIds();
        if (computedElementIds != null)
        {
            var checkedIds = measuredIds.Where(id => long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var numericId)
                && computedElementIds.Contains(numericId)).ToArray();
            var uncheckedIds = measuredIds.Except(checkedIds, StringComparer.Ordinal).ToArray();
            foreach (var line in Section($"In der Mengenermittlung enthalten und geprüft ({CountLabel(checkedIds.Length, "Element", "Elemente")})")) yield return line;
            yield return checkedIds.Length == 0 ? "Keine Elemente." : "ElementIDs: " + string.Join(", ", checkedIds);
            foreach (var line in Section($"In der Mengenermittlung enthalten, aber nicht geprüft ({CountLabel(uncheckedIds.Length, "Element", "Elemente")})")) yield return line;
            yield return uncheckedIds.Length == 0 ? "Keine Elemente." : "ElementIDs: " + string.Join(", ", uncheckedIds);
        }
        else
        {
            foreach (var line in Section("In der Mengenermittlung enthalten und geprüft")) yield return line;
            yield return "Prüfstatus nicht verfügbar.";
            foreach (var line in Section("In der Mengenermittlung enthalten, aber nicht geprüft")) yield return line;
            yield return "Prüfstatus nicht verfügbar.";
        }

        foreach (var kind in new[] { TakeoffSkipKind.Unmarked, TakeoffSkipKind.Unmapped, TakeoffSkipKind.UnmetCondition })
        {
            var details = skips.Where(skip => skip.Kind == kind).ToArray();
            var label = kind switch
            {
                TakeoffSkipKind.Unmarked => "Fehlende BGK-/Typkennzeichnung",
                TakeoffSkipKind.Unmapped => "Keine passende BGK-/Typzuordnung",
                _ => "Nicht erfüllte Bedingungen"
            };
            foreach (var line in Section($"{label} ({details.Length}, kein Fehler)")) yield return line;
            if (kind == TakeoffSkipKind.Unmarked)
                yield return details.Length == 0 ? "Keine Elemente." : "ElementIDs: " + string.Join(", ", CompactIds(details.Select(skip => skip.ElementId)));
            else if (details.Length == 0) yield return "Keine Elemente.";
            else foreach (var skip in details) yield return skip.Message;
        }

        foreach (var line in Section($"Fehler ({issues.Count + (failure == null ? 0 : 1)})")) yield return line;
        if (failure != null)
        {
            yield return "Abbruchursache / Ablauf:";
            yield return failure;
        }
        foreach (var kind in new[] { TakeoffIssueKind.Input, TakeoffIssueKind.Condition, TakeoffIssueKind.Quantity })
        {
            var details = issues.Where(issue => issue.Kind == kind).ToArray();
            if (details.Length == 0) continue;
            var label = kind switch
            {
                TakeoffIssueKind.Input => "Eingabefehler",
                TakeoffIssueKind.Condition => "Bedingungsfehler",
                _ => "Mengenfehler"
            };
            yield return $"{label} ({details.Length}):";
            foreach (var issue in details) yield return issue.Message;
        }

        foreach (var line in Section("Nächste Schritte")) yield return line;
        if (skips.Count > 0) yield return "Bei erwarteten, aber fehlenden Positionen: BGK-/Typkennzeichnung, exakte Zuordnung und Bedingungen prüfen.";
        if (issues.Count > 0 || failure != null) yield return "Genannte Eingaben, Vorlage oder Revit-Status prüfen; danach erneut berechnen.";
        yield return "X31/X82/Excel verwenden weiterhin den im Mengenfenster angezeigten Lauf, nicht diesen Bericht.";
    }

    internal void Save(string path)
    {
        if (!Save(path, _ => false))
            throw new IOException("Die vorhandene Berichtsdatei wurde nicht überschrieben, weil keine Überschreibungsbestätigung vorliegt.");
    }

    internal bool Save(string path, Func<string, bool> confirmOverwrite)
    {
        ArgumentNullException.ThrowIfNull(confirmOverwrite);
        if (!string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Für Ergebnisberichte einen neuen Dateinamen mit der Erweiterung .txt wählen.");

        // Existing files need exact, one-shot consent; source and settings files remain protected.
        IEnumerable<string?> ProtectedPaths() => AvaExportDestination.UserSettingsPaths()
            .Append(projectPath).Append(templatePath).Append(new AvaWorkspace().LastTemplatePath)
            .Concat(new[] { template?.LvCatalog.Source.FileName, template?.BgkCatalog.Source.FileName }
                .Where(file => file != null && Path.IsPathFullyQualified(file)));
        var paths = ProtectedPaths().ToArray();
        var sources = new[] { template?.LvCatalog.Source, template?.BgkCatalog.Source }.OfType<SourceStamp>().ToArray();
        var destination = AvaExportDestination.Choose(path, paths, confirmOverwrite, ProtectedPaths, sources);
        if (destination == null) return false;
        destination.SavePrepared(path, output =>
        {
            using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
            foreach (var line in Lines()) writer.WriteLine(line);
        }, ProtectedPaths());
        return true;
    }

    private IReadOnlyList<string> MeasuredElementIds() => CompactIds(rows.Select(row => row.ElementId));

    private static IReadOnlyList<string> CompactIds(IEnumerable<string> ids) => ids
        .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal)
        .OrderBy(id => long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var numericId) ? numericId : long.MaxValue)
        .ThenBy(id => id, StringComparer.Ordinal).ToArray();

    private static string CountLabel(int count, string singular, string plural) =>
        count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? singular : plural);

    private static IEnumerable<string> Section(string title)
    {
        yield return "";
        yield return SectionRule;
        yield return title;
        yield return SectionRule;
    }

    private static string SourceDescription(string label, SourceStamp stamp) =>
        $"{label}: {stamp.FileName} ({stamp.Format}; SHA-256: {stamp.Sha256})";
}
