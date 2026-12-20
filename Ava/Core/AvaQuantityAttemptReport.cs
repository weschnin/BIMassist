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
    IReadOnlyList<TakeoffSkip> skips, IReadOnlyList<TakeoffIssue> issues, string? failure)
{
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
            yield return "Mengenzeilen und Bedingungsdetails sind keine Elementanzahlen; mehrere Zeilen/Regeln pro Element sind möglich.";
        }
        else yield return "Keine vollständige Berechnungsstatistik verfügbar.";

        yield return "";
        yield return $"Erfolgreich berechnete LV-Positionen ({rows.Count} Mengenzeile(n) in diesem Versuch)";
        if (rows.Count > 0)
        {
            var lv = template?.EffectiveLvEntries.ToLookup(entry => entry.Id, StringComparer.Ordinal);
            var culture = CultureInfo.GetCultureInfo("de-DE");
            foreach (var row in rows)
            {
                var entry = lv?[row.LvItemId].FirstOrDefault();
                yield return $"LV {entry?.Ordinal ?? row.LvItemId} {entry?.Text}: {row.Value.ToString(culture)} {row.Unit} | {row.Explanation}";
            }
        }

        foreach (var kind in new[] { TakeoffSkipKind.Unmarked, TakeoffSkipKind.Unmapped, TakeoffSkipKind.UnmetCondition })
        {
            var details = skips.Where(skip => skip.Kind == kind).ToArray();
            yield return "";
            var label = kind switch
            {
                TakeoffSkipKind.Unmarked => "Fehlende BGK-/Typkennzeichnung",
                TakeoffSkipKind.Unmapped => "Keine passende BGK-/Typzuordnung",
                _ => "Nicht erfüllte Bedingungen (je Regel)"
            };
            yield return $"{label} ({details.Length}, kein Fehler)";
            foreach (var skip in details) yield return skip.Message;
        }

        yield return "";
        yield return $"Fehler ({issues.Count + (failure == null ? 0 : 1)})";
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

        yield return "";
        yield return "Nächste Schritte";
        if (skips.Count > 0) yield return "Bei erwarteten, aber fehlenden Positionen: BGK-/Typkennzeichnung, exakte Zuordnung und Bedingungen prüfen.";
        if (issues.Count > 0 || failure != null) yield return "Genannte Eingaben, Vorlage oder Revit-Status prüfen; danach erneut berechnen.";
        yield return "X31/X82/Excel verwenden weiterhin den im Mengenfenster angezeigten Lauf, nicht diesen Bericht.";
    }

    internal void Save(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Für Ergebnisberichte einen neuen Dateinamen mit der Erweiterung .txt wählen.");

        // New-file only: even a source not known to this attempt (e.g. after changing templates) cannot be overwritten.
        IEnumerable<string?> ProtectedPaths() => AvaExportDestination.UserSettingsPaths()
            .Append(projectPath).Append(templatePath).Append(new AvaWorkspace().LastTemplatePath)
            .Concat(new[] { template?.LvCatalog.Source.FileName, template?.BgkCatalog.Source.FileName }
                .Where(file => file != null && Path.IsPathFullyQualified(file)));
        var paths = ProtectedPaths().ToArray();
        var destination = AvaExportDestination.NewFile(path, paths);
        destination.SavePrepared(path, output =>
        {
            using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
            foreach (var line in Lines()) writer.WriteLine(line);
        }, ProtectedPaths());
    }

    private static string SourceDescription(string label, SourceStamp stamp) =>
        $"{label}: {stamp.FileName} ({stamp.Format}; SHA-256: {stamp.Sha256})";
}
