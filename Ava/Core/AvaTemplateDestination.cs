using System.IO;
using System.Security.AccessControl;
using Microsoft.Win32.SafeHandles;
using static BIMassist.Ava.Core.AvaExportDestination;
using static BIMassist.Ava.Core.AvaExportWindows;

namespace BIMassist.Ava.Core;

/// <summary>Single-use authorization for publishing AVA template JSON, not other export formats.</summary>
internal sealed class AvaTemplateDestination
{
    private const string Stale = "Die Zieldatei oder ihr Ordner wurde seit der Auswahl geändert. Wählen und bestätigen Sie die Datei erneut.";
    private const string WorkingConflict = "Die geöffnete Vorlagendatei wurde außerhalb des Editors geändert oder ist nicht mehr vorhanden. Wählen Sie „Speichern unter“ mit einem anderen Dateinamen, um Ihre Änderungen zu behalten. Über „Öffnen“ können Sie die gespeicherte Vorlage neu öffnen.";
    private const string Protected = "Dieser Pfad gehört zu einem Projekt, einer anderen AVA-Vorlage, AVA-Einstellungen oder einem Quellkatalog.";
    private readonly string path;
    private readonly FileIdentity directoryId;
    private readonly FileState? approved;
    private readonly string[] protectedPaths;
    private readonly Func<IEnumerable<string?>>? currentPaths;
    private readonly string staleMessage;
    private int consumed;

    private AvaTemplateDestination(string path, FileIdentity directoryId, FileState? approved, string[] protectedPaths,
        Func<IEnumerable<string?>>? currentPaths, string staleMessage) =>
        (this.path, this.directoryId, this.approved, this.protectedPaths, this.currentPaths, this.staleMessage) =
        (path, directoryId, approved, protectedPaths, currentPaths, staleMessage);

    internal static AvaTemplateDestination? Choose(string path, AvaTemplate template, IEnumerable<string?> protectedPaths,
        Func<string, bool>? approveReplacement = null, Func<IEnumerable<string?>>? currentPaths = null) =>
        ChooseCore(path, template, protectedPaths, approveReplacement, currentPaths, null);

    internal static AvaTemplateDestination ChooseWorking(string path, AvaTemplate template, IEnumerable<string?> protectedPaths,
        string? workingHash, Func<IEnumerable<string?>> currentPaths) =>
        ChooseCore(path, template, protectedPaths, null, currentPaths, workingHash ?? throw new IOException(WorkingConflict))!;

    private static AvaTemplateDestination? ChooseCore(string path, AvaTemplate template, IEnumerable<string?> protectedPaths,
        Func<string, bool>? approveReplacement, Func<IEnumerable<string?>>? currentPaths, string? workingHash)
    {
        path = Normalize(path);
        var paths = ProtectionPaths(template, protectedPaths);
        var name = Path.GetFileName(path);
        RejectDirectPath(path, paths);
        FileIdentity directoryId;
        FileState? approved = null;
        using (var directory = OpenDirectory(path))
        using (var target = directory.OpenTarget(name, forRename: false))
        {
            directoryId = directory.DirectoryId;
            CheckProtected(path, directoryId, target, paths);
            if (workingHash != null)
            {
                if (target == null) throw new IOException(WorkingConflict);
                approved = Capture(target, template, path, checkTemplate: false);
                if (approved.Hash != workingHash) throw new IOException(WorkingConflict);
            }
            else if (target != null)
            {
                if (approveReplacement == null)
                    throw new IOException("Der Name ist bereits belegt. Wählen Sie einen neuen Dateinamen oder bestätigen Sie das Ersetzen im Vorlageneditor.");
                approved = Capture(target, template, path, checkTemplate: true);
            }
        }
        // Never hold handles through a modal prompt. Consent refers to the snapshot before the prompt.
        if (workingHash == null && approved != null && !approveReplacement!(path)) return null;
        return new(path, directoryId, approved, paths, currentPaths, workingHash == null ? Stale : WorkingConflict);
    }

    internal void SavePrepared(string path, AvaTemplate template, IEnumerable<string?> additionalPaths, Action<FileStream> prepare)
    {
        if (!SamePath(this.path, Normalize(path)))
            throw new InvalidDataException("Die Bestätigung gilt nicht für diesen Vorlagenpfad.");
        if (Interlocked.Exchange(ref consumed, 1) != 0) throw new IOException(staleMessage);
        var name = Path.GetFileName(this.path);
        var paths = ProtectionPaths(template, protectedPaths.Concat(additionalPaths));
        RejectDirectPath(this.path, paths);
        using var directory = OpenDirectory(this.path);
        if (directory.DirectoryId != directoryId) throw new IOException(staleMessage);
        var temporary = UniqueName("template", ".tmp");
        using var handle = directory.CreateStaging(temporary);
        using var output = new FileStream(handle, FileAccess.ReadWrite);
        try
        {
            prepare(output);
            output.Flush(flushToDisk: true);
            paths = ProtectionPaths(template, paths.Concat(currentPaths?.Invoke() ?? []));
            RejectDirectPath(this.path, paths);
            using var original = directory.OpenTarget(name, forRename: approved != null);
            CheckProtected(this.path, directoryId, original, paths);
            if ((original == null) != (approved == null)) throw new IOException(staleMessage);
            if (original != null)
            {
                var current = Capture(original, template, this.path, checkTemplate: false);
                if (current != approved) throw new IOException(staleMessage);
                if (CheckReplacementMetadata(original, current.Attributes, output))
                    directory.CopyDownloadZone(name, original, temporary, handle);
            }
            // Detect a changed drive/share binding before publishing; all writes remain confined
            // to the already pinned parent irrespective of a later binding change.
            using var finalDirectory = OpenDirectory(this.path);
            if (finalDirectory.DirectoryId != directoryId) throw new IOException(staleMessage);
            Publish(directory, handle, original, name, "template-recovery");
        }
        catch (Exception ex)
        {
            directory.CleanupFailedStaging(handle, temporary, name, ex);
            throw;
        }
    }

    private static bool CheckReplacementMetadata(SafeFileHandle original, FileAttributes attributes, FileStream output)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var existing = BorrowReadStream(original);
        const FileAttributes ordinary = FileAttributes.Archive | FileAttributes.Normal;
        // SMB redirectors may report a mapped owner/group for a new staging handle even though
        // the inherited DACL is identical. Preserve the effective access policy; ownership alone
        // is not a reason to block an explicitly confirmed template replacement.
        const AccessControlSections security = AccessControlSections.Access;
        var special = attributes & ~ordinary;
        bool attributesMatch = (special & ~FileAttributes.Compressed) == 0
            && special == (GetAttributes(output.SafeFileHandle) & ~ordinary);
        bool accessMatches = existing.GetAccessControl().GetSecurityDescriptorSddlForm(security)
            == output.GetAccessControl().GetSecurityDescriptorSddlForm(security);
        bool streamsSafe = TryGetTemplateDownloadZone(original, out bool downloadZone);
        if (!attributesMatch || !accessMatches || !streamsSafe)
            throw new IOException("Die vorhandene Vorlage hat abweichende Dateiattribute, Zugriffsrechte oder Datenströme. "
                + $"Prüfung: Attribute={(attributesMatch ? "OK" : "abweichend")}, Zugriffsrechte={(accessMatches ? "OK" : "abweichend")}, "
                + $"zusätzliche Datenströme={(streamsSafe ? "OK" : "nicht unterstützt oder nicht prüfbar")}. Speichern Sie unter einem neuen Namen.");
        return downloadZone;
    }

    private sealed record FileState(FileIdentity Id, long Length, DateTime Creation, DateTime Write, FileAttributes Attributes, string Hash);

    private static FileState Capture(SafeFileHandle handle, AvaTemplate template, string path, bool checkTemplate)
    {
        using var stream = BorrowReadStream(handle);
        var bytes = CatalogReaders.ReadBytes(stream);
        string hash = TemplateJson.Hash(bytes);
        if (Sources(template).Any(source => SamePath(hash, source.Sha256) ||
            (!Path.IsPathFullyQualified(source.FileName) && SamePath(Path.GetFileName(path), Path.GetFileName(source.FileName)))))
            throw new InvalidDataException(Protected);
        if (checkTemplate)
        {
            try { _ = TemplateJson.Read(bytes); }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException("Die vorhandene Datei ist keine lesbare AVA-Vorlage und wird nicht ersetzt. Wählen Sie einen neuen Namen.", ex);
            }
        }
        return new(Identity(handle), bytes.LongLength, File.GetCreationTimeUtc(handle), File.GetLastWriteTimeUtc(handle),
            GetAttributes(handle), hash);
    }

    private static SourceStamp[] Sources(AvaTemplate template) => [template.LvCatalog.Source, template.BgkCatalog.Source, template.ParameterCatalog.Source];

    private static string[] ProtectionPaths(AvaTemplate template, IEnumerable<string?> paths) =>
        paths.Concat(AvaExportDestination.UserSettingsPaths()).Concat(Sources(template).Select(source => source.FileName).Where(Path.IsPathFullyQualified))
            .Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => Path.GetFullPath(value!))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static void RejectDirectPath(string path, string[] paths)
    {
        if (paths.Contains(path, StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException(Protected);
    }

    private static void CheckProtected(string path, FileIdentity directoryId, SafeFileHandle? target, string[] paths)
    {
        var id = target == null ? (FileIdentity?)null : Identity(target);
        foreach (var protectedPath in paths)
        {
            // A new differently named file cannot alias a protected name. Avoid probing unrelated
            // protected locations (which may be inaccessible network shares) in that case.
            if (!id.HasValue && !SamePath(Path.GetFileName(path), Path.GetFileName(protectedPath))) continue;
            using var protectedFile = OpenProtected(protectedPath);
            if (id.HasValue && protectedFile != null && Identity(protectedFile).CouldBeSame(id.Value))
                throw new InvalidDataException(Protected);
            // Protect an absent name in a directory also reached through UNC, a drive mapping or a junction.
            if (!SamePath(Path.GetFileName(path), Path.GetFileName(protectedPath))) continue;
            using var protectedParent = OpenProtected(Path.GetDirectoryName(protectedPath)!);
            if (protectedParent != null && Identity(protectedParent).CouldBeSame(directoryId))
                throw new InvalidDataException(Protected);
        }
    }

    private static string Normalize(string path)
    {
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full)!;
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal)
            || !string.Equals(Path.GetExtension(full), ".json", StringComparison.OrdinalIgnoreCase)
            || full[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries).Any(IsInvalidComponent))
            throw new InvalidDataException("Wählen Sie einen eindeutigen Windows-Dateinamen mit der Erweiterung .json (kein Datenstrom oder Gerätename).");
        return full;
    }
}
