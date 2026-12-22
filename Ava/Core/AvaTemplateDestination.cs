using System.IO;
using System.Security.AccessControl;
using Microsoft.Win32.SafeHandles;
using static BIMassist.Ava.Core.AvaExportWindows;

namespace BIMassist.Ava.Core;

/// <summary>Single-use authorization for publishing AVA template JSON, not other export formats.</summary>
internal sealed class AvaTemplateDestination
{
    private const string Stale = "Die Zieldatei oder ihr Ordner wurde seit der Auswahl geändert. Wählen und bestätigen Sie die Datei erneut.";
    private const string WorkingConflict = "Die geöffnete Vorlagendatei wurde außerhalb des Editors geändert oder ist nicht mehr vorhanden. Wählen Sie „Speichern unter“ mit einem anderen Dateinamen, um Ihre Änderungen zu behalten. Über „Öffnen“ können Sie die gespeicherte Vorlage neu öffnen.";
    private const string Protected = "Dieser Pfad gehört zu einem Projekt, einer anderen AVA-Vorlage, AVA-Einstellungen oder einem Quellkatalog.";
    private readonly string path;
    private readonly FileId directoryId;
    private readonly FileState? approved;
    private readonly string[] protectedPaths;
    private readonly Func<IEnumerable<string?>>? currentPaths;
    private readonly string staleMessage;
    private int consumed;

    private AvaTemplateDestination(string path, FileId directoryId, FileState? approved, string[] protectedPaths,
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
        FileId directoryId;
        FileState? approved = null;
        using (var directory = AvaTemplateWindows.OpenDirectory(path))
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
        using var directory = AvaTemplateWindows.OpenDirectory(this.path);
        if (directory.DirectoryId != directoryId) throw new IOException(staleMessage);
        var temporary = UniqueName("template", ".tmp");
        using var handle = directory.CreateStaging(temporary);
        using var output = new FileStream(handle, FileAccess.ReadWrite);
        bool published = false;
        try
        {
            prepare(output);
            output.Flush(flushToDisk: true);
            if (currentPaths != null) paths = ProtectionPaths(template, paths.Concat(currentPaths()));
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
            using var finalDirectory = AvaTemplateWindows.OpenDirectory(this.path);
            if (finalDirectory.DirectoryId != directoryId) throw new IOException(staleMessage);
            if (original == null)
            {
                try
                {
                    directory.RenameSibling(handle, name);
                    if (!directory.IsSameFileAt(handle, name))
                        throw new IOException("Die veröffentlichte Vorlagendatei konnte am Ziel nicht durch Dateiidentität bestätigt werden.");
                    published = true;
                    return;
                }
                catch (IOException ex) when (directory.IsSameFileAt(handle, name))
                {
                    published = true;
                    throw new IOException("Die Umbenennung meldete einen Fehler, aber die Dateiidentität liegt bereits am Ziel. Die Vorlage kann veröffentlicht sein; prüfen Sie „"
                        + this.path + "“ und öffnen Sie sie erneut, bevor Sie einen weiteren Speicherversuch starten.", ex);
                }
            }

            var recovery = UniqueName("template-recovery", ".bak");
            var recoveryPath = Path.Combine(directory.DisplayPath, recovery);
            void Recover()
            {
                try { directory.RenameSibling(original, recovery); }
                catch (IOException ex)
                {
                    // A server can complete a rename before losing the response. Do not retry with
                    // a pathname-based write; give the user both paths to check if disconnected.
                    throw new IOException("Die bisherige Vorlage konnte nicht sicher verschoben werden. Prüfen Sie Zieldatei und Sicherung „"
                        + recoveryPath + "“. " + ex.Message, ex);
                }
            }
            // Not a transaction: an interruption can leave the recovery sibling. Publication and
            // restoration both refuse to overwrite a name taken since the original was moved.
            AvaExportDestination.PublishReplacement(Recover, () =>
                {
                    try { directory.RenameSibling(handle, name); }
                    catch (IOException ex) when (directory.IsSameFileAt(handle, name))
                    {
                        throw new IOException("Die Umbenennung meldete einen Fehler, aber die Dateiidentität liegt bereits am Ziel. Die neue Vorlage kann veröffentlicht sein; prüfen Sie „"
                            + this.path + "“ und die Sicherung „" + recoveryPath + "“.", ex);
                    }
                },
                () => directory.RenameSibling(original, name), recoveryPath);
            published = true;
            if (!MarkForDeletion(original))
                throw new IOException("Vorlage gespeichert; die bisherige Datei verbleibt unter „" + recoveryPath + "“.");
        }
        finally
        {
            if (!published && !directory.TryDeleteStagingIfStillNamed(handle, temporary, name))
                throw new IOException("Der Speicherversuch konnte die temporäre Vorlage nicht sicher entfernen. Die Bytes wurden erhalten; prüfen Sie „"
                    + Path.Combine(directory.DisplayPath, temporary) + "“ und „" + this.path + "“.");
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

    private sealed record FileState(FileId Id, long Length, DateTime Creation, DateTime Write, FileAttributes Attributes, string Hash);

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
        return new(AvaTemplateWindows.ReadIdentity(handle), bytes.LongLength, File.GetCreationTimeUtc(handle), File.GetLastWriteTimeUtc(handle),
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

    private static void CheckProtected(string path, FileId directoryId, SafeFileHandle? target, string[] paths)
    {
        var id = target == null ? (FileId?)null : AvaTemplateWindows.ReadIdentity(target);
        foreach (var protectedPath in paths)
        {
            // A new differently named file cannot alias a protected name. Avoid probing unrelated
            // protected locations (which may be inaccessible network shares) in that case.
            if (!id.HasValue && !SamePath(Path.GetFileName(path), Path.GetFileName(protectedPath))) continue;
            using var protectedFile = OpenProtected(protectedPath);
            if (id.HasValue && protectedFile != null && AvaTemplateWindows.ReadIdentity(protectedFile) == id.Value)
                throw new InvalidDataException(Protected);
            // Protect an absent name in a directory also reached through UNC, a drive mapping or a junction.
            if (!SamePath(Path.GetFileName(path), Path.GetFileName(protectedPath))) continue;
            using var protectedParent = OpenProtected(Path.GetDirectoryName(protectedPath)!);
            if (protectedParent != null && AvaTemplateWindows.ReadIdentity(protectedParent) == directoryId)
                throw new InvalidDataException(Protected);
        }
    }

    // Do not lead with a dot: SMB/Samba shares commonly map dotfiles to the Hidden attribute,
    // which disappears when the stage is renamed to a normal AVA filename and breaks replacement.
    private static string UniqueName(string purpose, string extension) => "ava-" + purpose + "-" + Guid.NewGuid().ToString("N") + extension;

    private static string Normalize(string path)
    {
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full)!;
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal)
            || !string.Equals(Path.GetExtension(full), ".json", StringComparison.OrdinalIgnoreCase)
            || full[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries).Any(InvalidComponent))
            throw new InvalidDataException("Wählen Sie einen eindeutigen Windows-Dateinamen mit der Erweiterung .json (kein Datenstrom oder Gerätename).");
        return full;
    }

    private static bool InvalidComponent(string component)
    {
        if (component.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || component.EndsWith('.') || component.EndsWith(' ')) return true;
        string device = component.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        return device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (device.Length == 4 && (device.StartsWith("COM", StringComparison.Ordinal) || device.StartsWith("LPT", StringComparison.Ordinal))
                && "123456789¹²³".Contains(device[3]));
    }
}
