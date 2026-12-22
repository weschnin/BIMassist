using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BIMassist.Ava.Core;

/// <summary>Local Windows filesystem primitives for AVA's checked publication.</summary>
internal sealed class AvaExportWindows : IDisposable
{
    internal const string AliasMessage = "Der Exportpfad ist nicht eindeutig prüfbar. Wählen Sie eine normale Datei in einem lokalen Ordner ohne Verknüpfungen.";
    private const uint Read = 0x80000000, Write = 0x40000000, Delete = 0x10000,
        Attributes = 0x80, ListDirectory = 1, OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000,
        OpenExisting = 3, CreateNew = 1, VolumeGuid = 1;
    private const int FileRenameInfo = 3, FileDispositionInfo = 4, FileStreamInfo = 7, FileIdInfo = 18;
    private readonly List<SafeFileHandle> directories = [];
    private string physicalPath = "";
    internal FileId DirectoryId => Identity(directories[^1]);
    internal string DisplayPath { get; }
    private AvaExportWindows(string displayPath) => DisplayPath = displayPath;

    internal static AvaExportWindows OpenDirectory(string filePath)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Der geprüfte AVA-Export erfordert Windows.");
        var parent = Path.GetDirectoryName(filePath)!;
        var root = Path.GetPathRoot(parent)!;
        if (root.Length != 3 || root[1] != ':') throw new InvalidDataException(AliasMessage);
        var result = new AvaExportWindows(parent);
        try
        {
            var prefix = root;
            result.Pin(prefix, SamePath(prefix, parent));
            foreach (var part in parent[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                prefix = Path.Combine(prefix, part);
                result.Pin(prefix, SamePath(prefix, parent));
            }
            result.physicalPath = FinalPath(result.directories[^1], VolumeGuid);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    private void Pin(string prefix, bool destinationParent)
    {
        // FILE_LIST_DIRECTORY participates in share checking; querying only attributes doesn't pin a name.
        var expected = @"\\?\" + prefix;
        // The rename itself needs write sharing on the immediate parent. No ancestor shares DELETE.
        var sharing = destinationParent ? FileShare.ReadWrite : FileShare.Read;
        var handle = Open(expected, ListDirectory, sharing, OpenReparsePoint | BackupSemantics)!;
        directories.Add(handle);
        if ((GetAttributes(handle) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory
            || !SamePath(FinalPath(handle, 0).TrimEnd('\\'), expected.TrimEnd('\\')))
            throw new InvalidDataException(AliasMessage);
    }

    internal SafeFileHandle? OpenTarget(string name, bool forRename, bool metadataOnly = false)
    {
        var expected = Path.Combine(physicalPath, name);
        var handle = Open(expected, (metadataOnly ? Attributes : Read) | (forRename ? Delete : 0), FileShare.Read,
            OpenReparsePoint | BackupSemantics, missing: true);
        if (handle == null) return null;
        try { CheckRegularFile(handle, expected); return handle; }
        catch { handle.Dispose(); throw; }
    }

    internal SafeFileHandle CreateStaging(string name)
    {
        var expected = Path.Combine(physicalPath, name);
        var handle = Open(expected, Read | Write | Delete, FileShare.None, OpenReparsePoint, CreateNew)!;
        try { CheckRegularFile(handle, expected); return handle; }
        catch { _ = MarkForDeletion(handle); handle.Dispose(); throw; }
    }

    private static void CheckRegularFile(SafeFileHandle handle, string expected)
    {
        var info = Information(handle);
        if (((FileAttributes)info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0
            || info.Links != 1 || !SamePath(FinalPath(handle, VolumeGuid), expected))
            throw new InvalidDataException(AliasMessage);
    }

    // Follow final and ancestor links on the trusted protected side; only query metadata.
    internal static SafeFileHandle? OpenProtected(string path) => Open(path, Attributes,
        FileShare.ReadWrite | FileShare.Delete, BackupSemantics, missing: true, missingParent: true);

    internal static bool SamePath(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
    internal static FileAttributes GetAttributes(SafeFileHandle handle) => (FileAttributes)Information(handle).Attributes;
    internal static uint GetLinkCount(SafeFileHandle handle) => Information(handle).Links;
    // Stream disposal must not close the handle used for subsequent rename or recovery.
    internal static FileStream BorrowReadStream(SafeFileHandle handle) =>
        new(new SafeFileHandle(handle.DangerousGetHandle(), ownsHandle: false), FileAccess.Read);

    internal void RenameSibling(SafeFileHandle file, string name)
    {
        if (name is "" or "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException(AliasMessage);
        // The Win32 wrapper rejects a directory handle here on the tested Windows build;
        // use the documented fully-qualified form, anchored to the pinned volume and ancestors.
        var target = Path.Combine(physicalPath, name);
        foreach (var directory in directories)
            if ((GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(AliasMessage);
        // Layout: DWORD/BOOLEAN union, native-aligned NULL HANDLE, then UTF-16 byte count and name.
        int lengthOffset = IntPtr.Size * 2, nameOffset = lengthOffset + sizeof(int);
        int length = target.Length * sizeof(char);
        var buffer = new byte[Math.Max(3 * IntPtr.Size, nameOffset + length + sizeof(char))];
        // ReplaceIfExists=FALSE.
        MemoryMarshal.Write(buffer.AsSpan(lengthOffset), in length);
        Encoding.Unicode.GetBytes(target, buffer.AsSpan(nameOffset));
        if (!SetFileInformationByHandle(file, FileRenameInfo, buffer, (uint)buffer.Length))
            throw IoError("Die Exportdatei konnte nicht ohne Überschreiben des Ziels umbenannt werden: " + name, Marshal.GetLastWin32Error());
    }

    internal void VerifyPublishedPath(SafeFileHandle file, string name)
    {
        if (!SamePath(FinalPath(file, VolumeGuid), Path.Combine(physicalPath, name)))
            throw new IOException("Die veröffentlichte Datei konnte nicht am bestätigten Exportpfad verifiziert werden.");
    }

    internal static bool MarkForDeletion(SafeFileHandle handle) => SetFileInformationByHandle(handle, FileDispositionInfo, [1], 1);

    internal static bool HasNamedStream(SafeFileHandle handle)
    {
        var info = new byte[512];
        if (!GetStreams(handle, FileStreamInfo, info, (uint)info.Length))
        {
            int error = Marshal.GetLastWin32Error();
            if (error is 38 or 122 or 234) return true; // no verified sole default stream, or list too large
            throw IoError(AliasMessage, error);
        }
        uint next = MemoryMarshal.Read<uint>(info), nameLength = MemoryMarshal.Read<uint>(info.AsSpan(sizeof(uint)));
        const int streamNameOffset = 2 * sizeof(uint) + 2 * sizeof(long);
        return next != 0 || nameLength != "::$DATA".Length * sizeof(char)
            || Encoding.Unicode.GetString(info, streamNameOffset, (int)nameLength) != "::$DATA";
    }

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

    public void Dispose()
    {
        for (var index = directories.Count - 1; index >= 0; index--) directories[index].Dispose();
    }

    private static SafeFileHandle? Open(string path, uint access, FileShare share, uint flags, uint disposition = OpenExisting,
        bool missing = false, bool missingParent = false)
    {
        var handle = CreateFile(path, access, share, IntPtr.Zero, disposition, flags, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        if (missing && (error == 2 || (missingParent && error == 3))) return null;
        throw IoError("Datei oder Ordner kann nicht sicher geöffnet werden: " + path, error);
    }

    internal static string FinalPath(SafeFileHandle handle, uint flags)
    {
        var buffer = new StringBuilder(512);
        while (true)
        {
            var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, flags);
            if (length == 0) throw IoError(AliasMessage, Marshal.GetLastWin32Error());
            if (length < buffer.Capacity) return buffer.ToString();
            buffer.EnsureCapacity(checked((int)length + 1));
        }
    }

    private static HandleInfo Information(SafeFileHandle handle) => GetFileInformationByHandle(handle, out var info)
        ? info : throw IoError(AliasMessage, Marshal.GetLastWin32Error());

    internal static FileId Identity(SafeFileHandle handle)
    {
        if (!GetFileId(handle, FileIdInfo, out var id, (uint)Marshal.SizeOf<FileId>()))
            throw IoError(AliasMessage, Marshal.GetLastWin32Error());
        if (id.Low == 0 && id.High == 0) throw new IOException(AliasMessage);
        return id;
    }

    // FILE_ID_INFO is not implemented consistently by redirectors used for mapped SMB drives.
    // The older handle query is already required for attributes/link counts and exposes the same
    // volume + file-index identity contract on those filesystems.
    internal static FileId LegacyIdentity(SafeFileHandle handle)
    {
        var info = Information(handle);
        ulong index = ((ulong)info.IndexHigh << 32) | info.IndexLow;
        if (index == 0) throw new IOException(AliasMessage);
        return new FileId(info.VolumeSerial, index, 0);
    }

    private static IOException IoError(string message, int error) =>
        new(message + " (" + new Win32Exception(error).Message + ")", unchecked((int)0x80070000) | error);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct FileId(ulong VolumeSerial, ulong Low, ulong High);

    [StructLayout(LayoutKind.Sequential)]
    private struct HandleInfo
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint capacity, uint flags);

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
}
