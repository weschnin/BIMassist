using System.IO;
using System.Text;

namespace BIMassist.Ava.Core;

/// <summary>Serializes only the measured records from the persisted last run.</summary>
public static class AvaQuantityRunExport
{
    public static string SerializeX31(AvaQuantityRun run)
    {
        var template = Prepare(run);
        return X31Writer.SerializeMeasured(template, run.Records);
    }

    public static void SaveX31(string path, AvaQuantityRun run) => SaveX31(path, run, null);

    public static void SaveX31(string path, AvaQuantityRun run, AvaExportDestination? destination)
    {
        var template = Prepare(run);
        Save(path, run, template.LvCatalog.Source, destination, () => X31Writer.SerializeMeasured(template, run.Records));
    }

    public static string SerializeX82(AvaQuantityRun run) => SerializeX82(run, includeQuantities: true, out _);

    public static string SerializeX82(AvaQuantityRun run, bool includeQuantities, out string? vatNotice)
    {
        var template = Prepare(run);
        return X82QuantityWriter.Serialize(template, ToTakeoffRows(run), includeRebDetails: false, out vatNotice, includeQuantities);
    }

    public static void SaveX82(string path, AvaQuantityRun run) => SaveX82(path, run, null);

    public static void SaveX82(string path, AvaQuantityRun run, AvaExportDestination? destination)
        => SaveX82(path, run, destination, out _);

    internal static void SaveX82(string path, AvaQuantityRun run, AvaExportDestination? destination, out string? vatNotice)
        => SaveX82(path, run, destination, includeQuantities: true, out vatNotice);

    public static void SaveX82(string path, AvaQuantityRun run, AvaExportDestination? destination, bool includeQuantities,
        out string? vatNotice)
    {
        var template = Prepare(run);
        string? notice = null;
        Save(path, run, template.LvCatalog.Source, destination,
            () => X82QuantityWriter.Serialize(template, ToTakeoffRows(run), includeRebDetails: false, out notice, includeQuantities));
        vatNotice = notice;
    }

    private static void Save(string path, AvaQuantityRun run, SourceStamp source,
        AvaExportDestination? destination, Func<string> serialize)
    {
        var protectedPaths = AvaExportDestination.UserSettingsPaths()
            .Concat(new[] { run.ProjectPath, source.FileName })
            .Where(candidate => !string.IsNullOrEmpty(candidate) && Path.IsPathFullyQualified(candidate))
            .ToArray();
        (destination ?? AvaExportDestination.NewFile(path, protectedPaths)).SavePrepared(path, output =>
        {
            var bytes = new UTF8Encoding(false, true).GetBytes(serialize());
            output.Write(bytes);
            output.Flush();
            output.Position = 0;
            var check = new byte[bytes.Length];
            output.ReadExactly(check);
            if (!bytes.AsSpan().SequenceEqual(check)) throw new IOException("Die gespeicherte GAEB-Datei stimmt nicht mit der geprüften Ausgabe überein.");
        }, protectedPaths, source);
    }

    private static IReadOnlyList<QuantityTakeoffRow> ToTakeoffRows(AvaQuantityRun run) => run.Records
        .Select(record => new QuantityTakeoffRow(record.LvItemId, record.Result, record.Unit, "",
            record.RevitElementId))
        .ToArray();

    private static AvaTemplate Prepare(AvaQuantityRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        _ = AvaQuantityRunCodec.Serialize(run);
        if (run.Records.Count == 0)
            throw new InvalidDataException("Der gespeicherte Lauf enthält keine berechneten Mengen für einen Export.");
        var template = TemplateJson.Deserialize(run.TemplateJson);
        TemplateEditor.EnsureValid(template);
        return template;
    }
}
