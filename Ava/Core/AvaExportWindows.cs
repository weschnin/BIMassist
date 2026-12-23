using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BIMassist.Ava.Core;

/// <summary>Handle-pinned sibling publication for local Windows volumes and SMB redirects.</summary>
internal sealed class AvaExportWindows : IDisposable
{
    internal const string AliasMessage = "Der Dateipfad ist nicht eindeutig prüfbar. Wählen Sie einen normalen Pfad ohne Verknüpfungen oder Kurznamen.";
    private const uint Read = 0x80000000, Write = 0x40000000, Delete = 0x10000, Synchronize = 0x100000,
        ListDirectory = 1, Attributes = 0x80, OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000,
        OpenExistingWin32 = 3, OpenExistingNt = 1, CreateNewNt = 2, SynchronousIo = 0x20, CaseInsensitive = 0x40;
    private const int FileRenameInformation = 10, FileIdBothDirectoryInformation = 37,
        FileDispositionInfo = 4, FileStreamInfo = 7, FileIdInfo = 18;
    private readonly List<SafeFileHandle> directories = [];
    private SafeFileHandle Parent => directories[^1];
    internal FileIdentity DirectoryId => Identity(Parent);
    internal string DisplayPath { get; }
    private AvaExportWindows(string displayPath) => DisplayPath = displayPath;

    internal static AvaExportWindows OpenDirectory(string filePath)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Das geprüfte Speichern von AVA-Dateien erfordert Windows.");
        string root = Path.GetPathRoot(filePath)!;
        string parent = Path.GetDirectoryName(filePath)!;
        var result = new AvaExportWindows(parent);
        try
        {
            // Win32 resolves the drive mapping or share once. A remote handle has no local volume GUID.
            string rootPath = (root.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + root[2..] : @"\\?\" + root).TrimEnd('\\') + "\\";
            result.Pin(Open(rootPath, ListDirectory | Attributes, FileShare.ReadWrite, OpenReparsePoint | BackupSemantics)!);
            // A file directly under a UNC share can have a parent without the root separator.
            foreach (var name in parent[Math.Min(root.Length, parent.Length)..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                var previous = result.Parent;
                var directory = OpenRelative(previous, name, ListDirectory | Attributes, FileShare.ReadWrite)!;
                result.Pin(directory);
                if (!NamesHandle(previous, directory, name)) throw new InvalidDataException(AliasMessage);
            }
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    private void Pin(SafeFileHandle directory)
    {
        // Sharing omits DELETE throughout the chain; no path lookup can swap a held ancestor.
        directories.Add(directory);
        CheckDirectory(directory);
    }

    private static void CheckDirectory(SafeFileHandle directory)
    {
        if ((GetAttributes(directory) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new InvalidDataException(AliasMessage);
    }

    internal SafeFileHandle? OpenTarget(string name, bool forRename, bool metadataOnly = false)
    {
        var handle = OpenRelative(Parent, name, (metadataOnly ? Attributes : Read) | (forRename ? Delete : 0), FileShare.Read, missing: true);
        if (handle == null) return null;
        try { CheckFile(handle, name); return handle; }
        catch { handle.Dispose(); throw; }
    }

    internal SafeFileHandle CreateStaging(string name)
    {
        var handle = OpenRelative(Parent, name, Read | Write | Delete, FileShare.None, create: true)!;
        try { CheckFile(handle, name); return handle; }
        catch { _ = MarkForDeletion(handle); handle.Dispose(); throw; }
    }

    private void CheckFile(SafeFileHandle handle, string name)
    {
        var info = Information(handle);
        if (((FileAttributes)info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0
            || info.Links != 1 || !NamesHandle(Parent, handle, name))
            throw new InvalidDataException(AliasMessage);
    }

    private static bool NamesHandle(SafeFileHandle parent, SafeFileHandle file, string name)
    {
        RequireSingleComponent(name);
        // Open the held parent itself with a new enumeration cursor. Query only the exact component.
        // An SMB server can report the long name and file index even when GetFinalPathNameByHandle
        // cannot normalize the network path. Comparing both rejects short-name/ambiguous matches.
        using var query = OpenRelative(parent, "", ListDirectory | Attributes, FileShare.ReadWrite, reopenParent: true)!;
        var chars = Marshal.StringToHGlobalUni(name);
        try
        {
            ushort size = checked((ushort)(name.Length * sizeof(char)));
            var filter = new UnicodeString(size, checked((ushort)(size + sizeof(char))), chars);
            var data = new byte[1024];
            int status = NtQueryDirectoryFile(query, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var io, data,
                (uint)data.Length, FileIdBothDirectoryInformation, 0, in filter, 1);
            if (status != 0)
            {
                if (status is unchecked((int)0xC000000F) or unchecked((int)0x80000006)) return false; // no matching entry
                throw NtError("Der Name im Zielordner konnte nicht geprüft werden: " + name, status);
            }
            const int nameLengthOffset = 60, idOffset = 96, nameOffset = 104;
            ulong count = io.Information.ToUInt64();
            if (count < nameOffset || count > (ulong)data.Length) throw new IOException(AliasMessage);
            uint nameLength = MemoryMarshal.Read<uint>(data.AsSpan(nameLengthOffset));
            ulong index = MemoryMarshal.Read<ulong>(data.AsSpan(idOffset));
            return MemoryMarshal.Read<uint>(data) == 0 && nameLength != 0 && nameLength % sizeof(char) == 0
                && nameLength <= count - nameOffset && index != 0 && index == LegacyIdentity(file).Low
                && SamePath(Encoding.Unicode.GetString(data, nameOffset, (int)nameLength), name);
        }
        finally { Marshal.FreeHGlobal(chars); }
    }

    internal bool IsSameFileAt(SafeFileHandle file, string name) => NamesHandle(Parent, file, name);

    // Follow final and ancestor links on the trusted protected side; only query metadata.
    internal static SafeFileHandle? OpenProtected(string path) => Open(path, Attributes,
        FileShare.ReadWrite | FileShare.Delete, BackupSemantics, missing: true);

    internal static bool SamePath(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
    internal static FileAttributes GetAttributes(SafeFileHandle handle) => (FileAttributes)Information(handle).Attributes;

    // Stream disposal must not close the handle used for subsequent rename or recovery.
    internal static FileStream BorrowReadStream(SafeFileHandle handle) =>
        new(new SafeFileHandle(handle.DangerousGetHandle(), ownsHandle: false), FileAccess.Read);

    internal void RenameSibling(SafeFileHandle file, string name)
    {
        RequireSingleComponent(name);
        foreach (var directory in directories)
            if ((GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(AliasMessage);
        // Native FILE_RENAME_INFORMATION: a simple name with NULL RootDirectory means a rename
        // within the source handle's existing directory. Unlike the Win32 wrapper, this form
        // does not resolve relative to the process CWD. ReplaceIfExists is always FALSE.
        int lengthOffset = IntPtr.Size * 2, nameOffset = lengthOffset + sizeof(int);
        int length = Encoding.Unicode.GetByteCount(name);
        var buffer = new byte[Math.Max(3 * IntPtr.Size, nameOffset + length + sizeof(char))];
        MemoryMarshal.Write(buffer.AsSpan(lengthOffset), in length);
        Encoding.Unicode.GetBytes(name, buffer.AsSpan(nameOffset));
        int status = NtSetInformationFile(file, out _, buffer, (uint)buffer.Length, FileRenameInformation);
        if (status != 0) throw NtError("Die Datei konnte nicht ohne Überschreiben des Ziels umbenannt werden: " + name, status);
    }

    internal void MoveAndVerify(SafeFileHandle file, string name)
    {
        RenameSibling(file, name);
        if (!IsSameFileAt(file, name))
            throw new IOException("Die umbenannte Datei konnte nicht am Ziel verifiziert werden: " + name);
    }

    internal bool TryDeleteStagingIfStillNamed(SafeFileHandle file, string stagingName, string targetName) =>
        !IsSameFileAt(file, targetName) && IsSameFileAt(file, stagingName) && MarkForDeletion(file);

    internal void CleanupFailedStaging(SafeFileHandle file, string staged, string name, Exception failure)
    {
        // An SMB server can perform a rename and lose the reply. Never delete unless the held
        // stage is positively identified at its private name. Don't hide the prior recovery path.
        Exception? cleanupError = null;
        try { if (TryDeleteStagingIfStillNamed(file, staged, name)) return; }
        catch (IOException ex) { cleanupError = ex; }
        throw new IOException(failure.Message + " Der Speicherstatus ist nicht vollständig prüfbar. Prüfen Sie „"
            + Path.Combine(DisplayPath, name) + "“ und die temporäre Datei „" + Path.Combine(DisplayPath, staged) + "“.",
            cleanupError == null ? failure : new AggregateException(failure, cleanupError));
    }

    internal static bool MarkForDeletion(SafeFileHandle handle) => SetFileInformationByHandle(handle, FileDispositionInfo, [1], 1);

    internal static bool HasNamedStream(SafeFileHandle handle) => !TryGetTemplateDownloadZone(handle, out bool downloadZone) || downloadZone;

    // AVA JSON may carry the Windows download-zone stream; other exporters keep their own policy.
    internal static bool TryGetTemplateDownloadZone(SafeFileHandle handle, out bool downloadZone)
    {
        downloadZone = false;
        byte[] buffer = new byte[512];
        if (!GetStreams(handle, FileStreamInfo, buffer, (uint)buffer.Length)) return false;
        bool defaultStream = false;
        const int headerSize = 2 * sizeof(uint) + 2 * sizeof(long);
        for (int offset = 0; offset <= buffer.Length - headerSize;)
        {
            ReadOnlySpan<byte> info = buffer.AsSpan(offset);
            uint next = MemoryMarshal.Read<uint>(info), nameLength = MemoryMarshal.Read<uint>(info[sizeof(uint)..]);
            if (nameLength == 0 || nameLength % sizeof(char) != 0 || nameLength > info.Length - headerSize) return false;
            string stream = Encoding.Unicode.GetString(info.Slice(headerSize, (int)nameLength));
            if (stream == "::$DATA" && !defaultStream) defaultStream = true;
            else if (string.Equals(stream, ":Zone.Identifier:$DATA", StringComparison.OrdinalIgnoreCase) && !downloadZone) downloadZone = true;
            else return false;
            if (next == 0) return defaultStream;
            if (next < headerSize + nameLength || next > info.Length - headerSize) return false;
            offset += (int)next;
        }
        return false;
    }

    internal void CopyDownloadZone(string originalName, SafeFileHandle original, string stageName, SafeFileHandle stage)
    {
        using var source = OpenRelative(Parent, originalName, Read, FileShare.Read | FileShare.Delete, zoneStream: true)!;
        if (Identity(source) != Identity(original)) throw new IOException("Die Download-Kennzeichnung gehört nicht zur bestätigten Vorlagendatei.");
        using var sourceStream = new FileStream(source, FileAccess.Read);
        long length = sourceStream.Length;
        if (length > 64 * 1024) throw new IOException("Die Download-Kennzeichnung der vorhandenen Vorlage ist unerwartet groß.");
        byte[] zone = new byte[checked((int)length)];
        sourceStream.ReadExactly(zone);
        using var target = OpenRelative(Parent, stageName, Read | Write, FileShare.ReadWrite | FileShare.Delete, create: true, zoneStream: true)!;
        if (Identity(target) != Identity(stage)) throw new IOException("Die Download-Kennzeichnung konnte nicht der temporären Vorlage zugeordnet werden.");
        using var targetStream = new FileStream(target, FileAccess.ReadWrite);
        targetStream.Write(zone);
        targetStream.Flush(flushToDisk: true);
        targetStream.Position = 0;
        byte[] verification = new byte[zone.Length];
        targetStream.ReadExactly(verification);
        if (!zone.AsSpan().SequenceEqual(verification) || targetStream.ReadByte() != -1)
            throw new IOException("Die Download-Kennzeichnung der Vorlage konnte nicht unverändert übernommen werden.");
    }

    internal static bool IsInvalidComponent(string name)
    {
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') || name.EndsWith(' ')) return true;
        string device = name.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        return device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (device.Length == 4 && (device.StartsWith("COM", StringComparison.Ordinal) || device.StartsWith("LPT", StringComparison.Ordinal))
                && "123456789¹²³".Contains(device[3]));
    }

    private static void RequireSingleComponent(string name)
    {
        if (IsInvalidComponent(name)) throw new InvalidDataException(AliasMessage);
    }

    private static SafeFileHandle? OpenRelative(SafeFileHandle parent, string name, uint access, FileShare share,
        bool missing = false, bool create = false, bool zoneStream = false, bool reopenParent = false)
    {
        if (!reopenParent) RequireSingleComponent(name);
        if (zoneStream) name += ":Zone.Identifier:$DATA";
        var chars = Marshal.StringToHGlobalUni(name);
        var nativeName = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
        try
        {
            ushort size = checked((ushort)(name.Length * sizeof(char)));
            Marshal.StructureToPtr(new UnicodeString(size, checked((ushort)(size + sizeof(char))), chars), nativeName, false);
            var attributes = new ObjectAttributes(Marshal.SizeOf<ObjectAttributes>(), parent.DangerousGetHandle(), nativeName,
                CaseInsensitive, IntPtr.Zero, IntPtr.Zero);
            int status = NtCreateFile(out var handle, access | Synchronize, in attributes, out _, IntPtr.Zero, 0,
                share, create ? CreateNewNt : OpenExistingNt, OpenReparsePoint | SynchronousIo, IntPtr.Zero, 0);
            GC.KeepAlive(parent);
            if (status == 0) return handle;
            handle?.Dispose();
            int error = (int)RtlNtStatusToDosError(status);
            if (missing && error == 2) return null;
            throw IoError("Datei oder Ordner kann nicht sicher geöffnet werden: " + name, error);
        }
        finally { Marshal.FreeHGlobal(nativeName); Marshal.FreeHGlobal(chars); }
    }

    private static SafeFileHandle? Open(string path, uint access, FileShare share, uint flags, bool missing = false)
    {
        var handle = CreateFile(path, access, share, IntPtr.Zero, OpenExistingWin32, flags, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        if (missing && error is 2 or 3) return null;
        throw IoError("Datei oder Ordner kann nicht sicher geöffnet werden: " + path, error);
    }

    public void Dispose()
    {
        for (int i = directories.Count - 1; i >= 0; i--) directories[i].Dispose();
    }

    private static HandleInfo Information(SafeFileHandle handle) => GetFileInformationByHandle(handle, out var info)
        ? info : throw IoError(AliasMessage, Marshal.GetLastWin32Error());

    internal static FileIdentity Identity(SafeFileHandle handle)
    {
        var legacy = LegacyIdentity(handle);
        // Preserve the full ID when the filesystem supplies it; some SMB redirectors support
        // only the server's 64-bit index, which is also the ID returned by directory queries.
        FileId? full = GetFileId(handle, FileIdInfo, out var id, (uint)Marshal.SizeOf<FileId>()) && (id.Low != 0 || id.High != 0) ? id : null;
        return new(legacy, full);
    }

    private static FileId LegacyIdentity(SafeFileHandle handle)
    {
        var info = Information(handle);
        ulong index = ((ulong)info.IndexHigh << 32) | info.IndexLow;
        if (index == 0) throw new IOException(AliasMessage);
        return new FileId(info.VolumeSerial, index, 0);
    }

    internal readonly record struct FileIdentity(FileId Legacy, FileId? Full)
    {
        // Aliases can present different metadata capabilities (local, UNC or mapped). A match in
        // either shared identity scheme is sufficient to block a potentially protected target.
        internal bool CouldBeSame(FileIdentity other) => Legacy == other.Legacy || (Full.HasValue && Full == other.Full);
    }

    private static IOException NtError(string message, int status) => IoError(message, (int)RtlNtStatusToDosError(status));
    private static IOException IoError(string message, int error) =>
        new(message + " (" + new Win32Exception(error).Message + "; Win32 " + error + ")", unchecked((int)0x80070000) | error);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct FileId(ulong VolumeSerial, ulong Low, ulong High);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct UnicodeString(ushort Length, ushort MaximumLength, IntPtr Buffer);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ObjectAttributes(int Length, IntPtr RootDirectory, IntPtr ObjectName, uint Attributes,
        IntPtr SecurityDescriptor, IntPtr SecurityQualityOfService);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct IoStatusBlock(IntPtr Status, UIntPtr Information);
    [StructLayout(LayoutKind.Sequential)]
    private struct HandleInfo
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out HandleInfo info);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileId(SafeFileHandle handle, int kind, out FileId info, uint size);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetStreams(SafeFileHandle handle, int kind, [Out] byte[] info, uint size);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, byte[] info, uint size);
    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtCreateFile(out SafeFileHandle handle, uint access, in ObjectAttributes attributes,
        out IoStatusBlock status, IntPtr allocationSize, uint fileAttributes, FileShare share, uint disposition,
        uint options, IntPtr extraAttributes, uint extraAttributesLength);
    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtQueryDirectoryFile(SafeFileHandle handle, IntPtr @event, IntPtr callback, IntPtr callbackState,
        out IoStatusBlock status, [Out] byte[] information, uint length, int informationClass, byte singleEntry, in UnicodeString filter, byte restart);
    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtSetInformationFile(SafeFileHandle handle, out IoStatusBlock status, byte[] information, uint length, int informationClass);
    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern uint RtlNtStatusToDosError(int status);
}
