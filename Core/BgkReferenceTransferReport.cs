using System.Globalization;
using System.IO;
using System.Text;
using BIMassist.Ava.Core;

namespace BIMassist.Core;

/// <summary>File-only outcome snapshot. No Revit object is needed to view or save it.</summary>
internal sealed class BgkReferenceTransferReport
{
    internal string Summary { get; }
    internal string Text { get; }
    private readonly string? targetPath, referencePath;

    internal BgkReferenceTransferReport(string summary, DateTimeOffset attemptedAt, string? target, string? targetPath,
        string? reference, string? referencePath, IReadOnlyList<(long TypeId, BgkTransferDecision Decision)> rows,
        bool verified, string? reason = null)
    {
        Summary = summary;
        this.targetPath = targetPath;
        this.referencePath = referencePath;
        var text = new StringBuilder().AppendLine("BGK – Ergebnisbericht der Referenzübernahme")
            .AppendLine("Versuch gestartet: " + attemptedAt.ToString("O", CultureInfo.InvariantCulture))
            .AppendLine(summary)
            .AppendLine("Referenz: " + (reference ?? "nicht ausgewählt"))
            .AppendLine("Aktives Projekt: " + (target ?? "nicht verfügbar"))
            .AppendLine("Umfang: Typen platzierter geometrischer Elemente in beiden Hauptmodellen (keine Dokumentressourcen).")
            .AppendLine("Abgleich: exakter, eindeutiger Familienname und Typname. Geänderte Typparameter gelten für alle Instanzen des Typs.")
            .AppendLine("Leere optionale Referenzwerte werden nicht übertragen und zählen nicht als Abweichung.")
            .AppendLine("Das Referenzprojekt und der AVA-Katalog werden nicht verändert.")
            .AppendLine($"Geprüfte Zieltypen: {rows.Count}");
        var changes = rows.Where(x => x.Decision.Status == BgkTransferStatus.Copy).ToArray();
        var identical = rows.Where(x => x.Decision.Status == BgkTransferStatus.AlreadyIdentical).ToArray();
        var skipped = rows.Where(x => x.Decision.Status is not (BgkTransferStatus.Copy or BgkTransferStatus.AlreadyIdentical)).ToArray();
        void Section(string title, int count) => text.AppendLine().AppendLine($"{title} ({count})");
        Section("Übernommen und rückgelesen", verified ? changes.Length : 0);
        if (verified)
            foreach (var row in changes)
            {
                text.AppendLine(TypeLabel(row));
                foreach (var update in row.Decision.Updates)
                    text.AppendLine($"  {BgkReferenceImportWriter.FieldName(update.Field)}: {Value(Current(row.Decision.Target, update.Field))} → {Value(update.Value)}");
            }
        Section("Bereits identisch", identical.Length);
        foreach (var row in identical) text.AppendLine(TypeLabel(row));
        Section("Nicht übernommen", skipped.Length);
        foreach (var row in skipped) text.AppendLine($"{TypeLabel(row)} — {SkipReason(row.Decision)}");
        if (!verified && changes.Length != 0)
        {
            Section("Geplant, aber nicht als übernommen bestätigt", changes.Length);
            foreach (var row in changes) text.AppendLine(TypeLabel(row));
        }
        if (reason != null) text.AppendLine().AppendLine(reason);
        Text = text.ToString();
    }

    internal bool Save(string path, Func<string, bool> confirmOverwrite, Func<bool>? isCurrent = null)
    {
        if (!string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Für den BGK-Bericht bitte eine TXT-Datei auswählen.");
        if (isCurrent?.Invoke() == false) return false;
        IEnumerable<string?> ProtectedPaths() => AvaExportDestination.UserSettingsPaths().Concat([targetPath, referencePath]);
        var destination = AvaExportDestination.Choose(path, ProtectedPaths(),
            target => confirmOverwrite(target) && isCurrent?.Invoke() != false, currentProtectedPaths: ProtectedPaths);
        if (destination == null || isCurrent?.Invoke() == false) return false;
        destination.SavePrepared(path, output =>
        {
            using var writer = new StreamWriter(output, new UTF8Encoding(true), leaveOpen: true);
            writer.Write(Text);
        }, ProtectedPaths());
        return true;
    }

    private static string TypeLabel((long TypeId, BgkTransferDecision Decision) row) =>
        $"{Cell(row.Decision.Target.FamilyName)} / {Cell(row.Decision.Target.TypeName)} [Typ-ID {row.TypeId.ToString(CultureInfo.InvariantCulture)}]";

    private static string Cell(string value) => value.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
    private static string Value(string? value) => value == null ? "(nicht gesetzt)" : "\"" + Cell(value).Replace("\"", "\\\"") + "\"";
    private static string? Current(BgkTargetType target, BgkTypeField field) => field switch
    {
        BgkTypeField.Code => target.CurrentCode,
        BgkTypeField.TypeNumber => target.TypeNumber.Value,
        BgkTypeField.TypeDescription => target.TypeDescription.Value,
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    private static string SkipReason(BgkTransferDecision entry) => entry.Status switch
    {
        BgkTransferStatus.NoExactMatch => "Kein exakter Familien-/Typ-Treffer",
        BgkTransferStatus.AmbiguousReference => "Familien-/Typ-Schlüssel in Referenz mehrdeutig",
        BgkTransferStatus.AmbiguousTarget => "Familien-/Typ-Schlüssel im aktiven Projekt mehrdeutig",
        BgkTransferStatus.EmptyReferenceValue => "BGK im Referenztyp leer",
        BgkTransferStatus.TargetUnavailable => (entry.BlockedField is { } field ? BgkReferenceImportWriter.FieldName(field) : "BGK-Typparameter")
            + " fehlt, ist schreibgeschützt oder kein Text",
        _ => throw new ArgumentOutOfRangeException(nameof(entry))
    };
}
