using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using static BIMassist.Ava.Core.AvaExportWindows;

namespace BIMassist.Ava.Core;

/// <summary>Single-use consent to export to an exact local directory and, for replacement, an exact file.</summary>
public sealed class AvaExportDestination
{
    private const string ProtectedMessage = "Die Exportdatei darf das Revit-Projekt, eine AVA-Vorlage, Arbeitsbereich-Einstellungen oder ein Quell-LV nicht überschreiben.";
    private const string StaleMessage = "Die Zieldatei oder ihr Ordner wurde seit der Auswahl geändert. Wählen und bestätigen Sie die Datei erneut.";
    private readonly string path;
    private readonly FileId directoryId;
    private readonly string[] protectedPaths;
    private readonly Func<IEnumerable<string?>>? currentProtectedPaths;
    private readonly SourceStamp[] sources;
    private readonly FileState? approved;
    private int consumed;

    private AvaExportDestination(string path, FileId directoryId, string[] protectedPaths, SourceStamp[] sources, FileState? approved,
        Func<IEnumerable<string?>>? currentProtectedPaths)
    {
        this.path = path;
        this.directoryId = directoryId;
        this.protectedPaths = protectedPaths;
        this.currentProtectedPaths = currentProtectedPaths;
        this.sources = sources;
        this.approved = approved;
    }

    /// <summary>Returns null on cancellation; a file picker confirmation is not overwrite consent.</summary>
    public static AvaExportDestination? Choose(string path, IEnumerable<string?> protectedPaths, Func<string, bool> confirmOverwrite,
        SourceStamp? source = null, Func<IEnumerable<string?>>? currentProtectedPaths = null) =>
        Choose(path, protectedPaths, confirmOverwrite, currentProtectedPaths, source == null ? [] : [source]);

    internal static AvaExportDestination? Choose(string path, IEnumerable<string?> protectedPaths, Func<string, bool> confirmOverwrite,
        Func<IEnumerable<string?>>? currentProtectedPaths, SourceStamp[] sources)
    {
        ArgumentNullException.ThrowIfNull(confirmOverwrite);
        var choice = Inspect(path, protectedPaths, sources.ToArray(), allowExisting: true, currentProtectedPaths: currentProtectedPaths);
        // Take the snapshot before the prompt, but do not hold handles through the prompt.
        return choice.approved != null && !confirmOverwrite(choice.path) ? null : choice;
    }

    public static AvaExportDestination NewFile(string path) => NewFile(path, []);
    public static AvaExportDestination NewFile(string path, IEnumerable<string?> protectedPaths) =>
        Inspect(path, protectedPaths, [], allowExisting: false);

    internal static string[] UserSettingsPaths()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string Resolve(string variable, string fileName) => Path.GetFullPath(
            Environment.GetEnvironmentVariable(variable) is { Length: > 0 } configured
                ? configured : Path.Combine(local, "BIMassist", fileName));
        return [Resolve("BIMASSIST_AVA_WORKSPACE_SETTINGS", "ava-workspace.json"),
            Resolve("BIMASSIST_AVA_PARAMETER_CHOICES", "ava-parameter-choices.json")];
    }

    public static void EnsureNotProtected(string path, IEnumerable<string?> protectedPaths) =>
        Inspect(path, protectedPaths, [], allowExisting: true, snapshot: false);

    private static AvaExportDestination Inspect(string path, IEnumerable<string?> protectedPaths, SourceStamp[] sources,
        bool allowExisting, bool snapshot = true, Func<IEnumerable<string?>>? currentProtectedPaths = null)
    {
        var fullPath = Normalize(path);
        var paths = ProtectedPaths(protectedPaths, sources);
        RejectDirectPath(fullPath, paths);
        using var directory = OpenDirectory(fullPath);
        using var target = directory.OpenTarget(Path.GetFileName(fullPath), forRename: false, metadataOnly: !snapshot);
        CheckProtected(fullPath, directory, target, paths);
        if (target != null && !allowExisting)
            throw new IOException("Der Name ist bereits belegt. Wählen Sie einen neuen Dateinamen; vorhandene Dateien werden nicht ersetzt.");
        var state = target == null || !snapshot ? null : Capture(target);
        foreach (var source in sources) CheckSource(fullPath, source, state);
        return new AvaExportDestination(fullPath, directory.DirectoryId, paths, sources, state, currentProtectedPaths);
    }

    private static string[] ProtectedPaths(IEnumerable<string?> paths, IEnumerable<SourceStamp> sources) => paths
        .Concat(sources.Select(source => source.FileName).Where(Path.IsPathFullyQualified))
        .Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => Normalize(value!))
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static void RejectDirectPath(string path, string[] paths)
    {
        if (paths.Contains(path, StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException(ProtectedMessage);
    }

    private static void CheckProtected(string path, AvaExportWindows directory, SafeFileHandle? target, string[] paths)
    {
        var id = target == null ? (FileId?)null : Identity(target);
        foreach (var protectedPath in paths)
        {
            using var protectedFile = OpenProtected(protectedPath);
            if (protectedFile != null && id.HasValue && Identity(protectedFile) == id.Value)
                throw new InvalidDataException(ProtectedMessage);
            // A protected pathname can be temporarily absent, including via an aliased parent.
            if (!SamePath(Path.GetFileName(path), Path.GetFileName(protectedPath))) continue;
            using var protectedParent = OpenProtected(Path.GetDirectoryName(protectedPath)!);
            if (protectedParent != null && Identity(protectedParent) == directory.DirectoryId)
                throw new InvalidDataException(ProtectedMessage);
        }
    }

    private static void CheckSource(string path, SourceStamp? source, FileState? state)
    {
        // Portable stamps store only a basename; don't resolve it relative to Revit's working directory.
        if (state != null && source != null && (SamePath(state.Sha256, source.Sha256)
            || (!Path.IsPathFullyQualified(source.FileName) && SamePath(Path.GetFileName(path), Path.GetFileName(source.FileName)))))
            throw new InvalidDataException("Die vorhandene Datei ist ein Quell-LV oder kann wegen des portablen Quelldateinamens nicht sicher davon unterschieden werden. Wählen Sie einen neuen, anderen Dateinamen für den Export; das Quell-LV bleibt unverändert.");
    }

    /// <summary>Adapter for legacy producers which write a private temporary path.</summary>
    public void Save(string path, Action<string> prepare)
    {
        ArgumentNullException.ThrowIfNull(prepare);
        SaveCore(path, (directory, output) =>
        {
            var name = UniqueName("producer", ".tmp");
            var temporary = Path.Combine(directory.DisplayPath, name);
            try
            {
                prepare(temporary);
                using var inputHandle = directory.OpenTarget(name, forRename: false)
                    ?? throw new IOException("Die vorbereitete Exportdatei fehlt.");
                using var input = BorrowReadStream(inputHandle);
                input.CopyTo(output);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }, [], null);
    }

    /// <summary>Write and verify staging bytes on the same exclusive handle used for publication.</summary>
    internal void SavePrepared(string path, Action<FileStream> prepare, IEnumerable<string?>? additionalProtectedPaths = null,
        SourceStamp? additionalSource = null)
    {
        ArgumentNullException.ThrowIfNull(prepare);
        SaveCore(path, (_, stream) => prepare(stream), additionalProtectedPaths ?? [], additionalSource);
    }

    private void SaveCore(string path, Action<AvaExportWindows, FileStream> prepare, IEnumerable<string?> additionalPaths, SourceStamp? additionalSource)
    {
        if (!SamePath(this.path, Normalize(path)))
            throw new InvalidDataException("Die Überschreibbestätigung gilt nicht für diesen Dateipfad.");
        var checks = additionalSource == null ? sources : [.. sources, additionalSource];
        var paths = ProtectedPaths(protectedPaths.Concat(additionalPaths), checks);
        RejectDirectPath(this.path, paths);
        if (Interlocked.Exchange(ref consumed, 1) != 0)
            throw new IOException("Die Exportbestätigung wurde bereits verwendet. Wählen und bestätigen Sie die Datei erneut.");
        using var directory = OpenDirectory(this.path);
        if (directory.DirectoryId != directoryId) throw new IOException(StaleMessage);
        using var handle = directory.CreateStaging(UniqueName("export", ".tmp"));
        using var output = new FileStream(handle, FileAccess.ReadWrite);
        var published = false;
        try
        {
            prepare(directory, output);
            output.Flush(flushToDisk: true);
            if (currentProtectedPaths != null)
                paths = ProtectedPaths(paths.Concat(currentProtectedPaths()), checks);
            RejectDirectPath(this.path, paths);
            var name = Path.GetFileName(this.path);
            using var original = directory.OpenTarget(name, forRename: approved != null);
            CheckProtected(this.path, directory, original, paths);
            var current = original == null ? null : Capture(original);
            foreach (var source in checks) CheckSource(this.path, source, current);
            if (current != approved) throw new IOException(StaleMessage);
            void Publish()
            {
                directory.RenameSibling(handle, name);
                directory.VerifyPublishedPath(handle, name);
            }
            if (original == null) Publish();
            else
            {
                CheckReplacementMetadata(original, current!, output);
                // Not a transaction or CAS. Move only the verified original, then publish with no
                // replacement. If another file takes the name, don't touch it, even on rollback.
                var recovery = UniqueName("recovery", ".bak");
                var recoveryPath = Path.Combine(directory.DisplayPath, recovery);
                PublishReplacement(() => directory.RenameSibling(original, recovery), Publish,
                    () => directory.RenameSibling(original, name), recoveryPath);
                published = true;
                if (!MarkForDeletion(original))
                    throw new IOException("Export veröffentlicht; die ursprüngliche Datei verbleibt unter „" + recoveryPath + "“.");
            }
            published = true;
        }
        finally { if (!published) _ = MarkForDeletion(handle); }
    }

    private static void CheckReplacementMetadata(SafeFileHandle original, FileState state, FileStream output)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        // Preserve the original's owner/group/DACL and reject special attributes or named streams.
        // NTFS compression is safe only when the held sibling already has the same attribute.
        using var existing = BorrowReadStream(original);
        const AccessControlSections security = AccessControlSections.Access | AccessControlSections.Owner | AccessControlSections.Group;
        const FileAttributes ordinary = FileAttributes.Archive | FileAttributes.Normal;
        var attributes = state.Attributes & ~ordinary;
        if ((attributes & ~FileAttributes.Compressed) != 0
            || attributes != (GetAttributes(output.SafeFileHandle) & ~ordinary)
            || existing.GetAccessControl().GetSecurityDescriptorSddlForm(security) != output.GetAccessControl().GetSecurityDescriptorSddlForm(security)
            || HasNamedStream(original))
            throw new IOException("Die vorhandene Datei hat besondere Attribute, Zugriffsrechte oder Datenströme. Wählen Sie einen neuen Exportdateinamen.");
    }

    internal static void PublishReplacement(Action recover, Action publish, Action restore, string recoveryPath)
    {
        recover();
        try { publish(); }
        catch (IOException publicationError)
        {
            try { restore(); }
            catch (IOException restoreError)
            {
                throw new IOException("Export nicht veröffentlicht. Die ursprüngliche Datei bleibt zur Wiederherstellung unter „"
                    + recoveryPath + "“ erhalten.", new AggregateException(publicationError, restoreError));
            }
            throw;
        }
    }

    private static string UniqueName(string purpose, string extension) => ".ava-" + purpose + "-" + Guid.NewGuid().ToString("N") + extension;

    private static string Normalize(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var relative = fullPath[(Path.GetPathRoot(fullPath)?.Length ?? 0)..];
        if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) || fullPath.StartsWith(@"\\.\", StringComparison.Ordinal)
            || string.IsNullOrEmpty(Path.GetFileName(fullPath)) || relative.Contains(':')
            || relative.Split(['\\', '/']).Any(part => part.EndsWith('.') || part.EndsWith(' ')))
            throw new InvalidDataException("Der Exportpfad enthält einen mehrdeutigen Windows-Dateinamen oder Datenstrom. Wählen Sie einen normalen Dateipfad.");
        return fullPath;
    }

    private sealed record FileState(FileId Id, long Length, DateTime CreationUtc, DateTime WriteUtc, FileAttributes Attributes, string Sha256);
    private static FileState Capture(SafeFileHandle handle)
    {
        using var stream = BorrowReadStream(handle);
        return new FileState(Identity(handle), stream.Length, File.GetCreationTimeUtc(handle), File.GetLastWriteTimeUtc(handle),
            GetAttributes(handle), Convert.ToHexString(SHA256.HashData(stream)));
    }
}
