using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static BIMassist.Ava.Core.AvaExportWindows;

namespace BIMassist.Ava.Core;

/// <summary>Template-only Windows file operations. A drive or UNC share is opened once as a root;
/// each subsequent open/create/rename is relative to an already held directory handle.</summary>
internal sealed class AvaTemplateWindows : IDisposable
{
    private const uint Read = 0x80000000, Write = 0x40000000, Delete = 0x10000, Synchronize = 0x100000,
        ListDirectory = 1, ReadAttributes = 0x80, OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000,
        OpenExistingWin32 = 3, OpenExistingNt = 1, CreateNewNt = 2, SynchronousIo = 0x20, CaseInsensitive = 0x40;
    private const uint VolumeNameNone = 4;
    private const int FileRenameInformation = 10;
    private const string UnsafeName = "Der Vorlagenpfad ist nicht eindeutig: Verknüpfungen, Kurznamen und mehrfach verknüpfte Dateien werden nicht unterstützt.";
    private readonly List<SafeFileHandle> directories = [];
    private SafeFileHandle Parent => directories[^1];
    internal string DisplayPath { get; }
    internal FileId DirectoryId => ReadIdentity(Parent);
    private AvaTemplateWindows(string displayPath) => DisplayPath = displayPath;

    internal static AvaTemplateWindows OpenDirectory(string filePath)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Das geprüfte Speichern von AVA-Vorlagen erfordert Windows.");
        string root = Path.GetPathRoot(filePath)!;
        string parent = Path.GetDirectoryName(filePath)!;
        var result = new AvaTemplateWindows(parent);
        try
        {
            // Win32 resolves the drive mapping or share; do not ask for a local volume GUID.
            string rootPath = (root.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + root[2..] : @"\\?\" + root).TrimEnd('\\') + "\\";
            var handle = CreateFile(rootPath, ListDirectory | ReadAttributes, FileShare.ReadWrite, IntPtr.Zero,
                OpenExistingWin32, OpenReparsePoint | BackupSemantics, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw FileError("Vorlagenordner öffnen: " + root, error);
            }
            result.Pin(handle, null);
            // On a file directly under a UNC share, Path.GetDirectoryName can omit the root separator.
            foreach (var part in parent[Math.Min(root.Length, parent.Length)..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
                result.Pin(OpenRelative(result.Parent, part, ListDirectory | ReadAttributes, FileShare.ReadWrite)!, part);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    private void Pin(SafeFileHandle handle, string? name)
    {
        // Sharing omits DELETE for all ancestors. Traversal by single component never follows a junction.
        directories.Add(handle);
        if ((GetAttributes(handle) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new InvalidDataException(UnsafeName);
        if (name != null) CheckName(handle, name);
    }

    internal SafeFileHandle? OpenTarget(string name, bool forRename)
    {
        var handle = OpenRelative(Parent, name, Read | (forRename ? Delete : 0), FileShare.Read, missing: true);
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

    internal void CopyDownloadZone(string originalName, SafeFileHandle original, string stageName, SafeFileHandle stage)
    {
        using var source = OpenRelative(Parent, originalName, Read, FileShare.Read | FileShare.Delete, zoneStream: true)!;
        if (ReadIdentity(source) != ReadIdentity(original)) throw new IOException("Die Download-Kennzeichnung gehört nicht zur bestätigten Vorlagendatei.");
        using var sourceStream = new FileStream(source, FileAccess.Read);
        long length = sourceStream.Length;
        if (length > 64 * 1024) throw new IOException("Die Download-Kennzeichnung der vorhandenen Vorlage ist unerwartet groß.");
        byte[] zone = new byte[checked((int)length)];
        sourceStream.ReadExactly(zone);

        using var target = OpenRelative(Parent, stageName, Read | Write, FileShare.ReadWrite | FileShare.Delete, create: true, zoneStream: true)!;
        if (ReadIdentity(target) != ReadIdentity(stage)) throw new IOException("Die Download-Kennzeichnung konnte nicht der temporären Vorlage zugeordnet werden.");
        using var targetStream = new FileStream(target, FileAccess.ReadWrite);
        targetStream.Write(zone);
        targetStream.Flush(flushToDisk: true);
        targetStream.Position = 0;
        byte[] verification = new byte[zone.Length];
        targetStream.ReadExactly(verification);
        if (!zone.AsSpan().SequenceEqual(verification) || targetStream.ReadByte() != -1)
            throw new IOException("Die Download-Kennzeichnung der Vorlage konnte nicht unverändert übernommen werden.");
    }

    internal bool IsSameFileAt(SafeFileHandle file, string name)
    {
        // The held handle itself is the identity. Its expanded final component tells whether a
        // rename completed even when the server lost the response; no second open is required.
        string actual = FinalPath(file, VolumeNameNone).TrimEnd('\\');
        string parent = FinalPath(Parent, VolumeNameNone).TrimEnd('\\');
        return SamePath(actual, parent + "\\" + name);
    }

    internal bool TryDeleteStagingIfStillNamed(SafeFileHandle file, string stagingName, string targetName)
    {
        // Never dispose by handle unless the handle's identity still occupies the private staging name.
        // A remote server may complete the rename and lose the success response.
        if (IsSameFileAt(file, targetName)) return false;
        if (!IsSameFileAt(file, stagingName)) return false;
        return MarkForDeletion(file);
    }

    private static void CheckFile(SafeFileHandle handle, string name)
    {
        if ((GetAttributes(handle) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0
            || GetLinkCount(handle) != 1)
            throw new InvalidDataException(UnsafeName);
        CheckName(handle, name);
    }

    private static void CheckName(SafeFileHandle handle, string name)
    {
        // Compare the expanded last component to reject DOS short names, without requiring a volume GUID.
        string finalName;
        try { finalName = Path.GetFileName(FinalPath(handle, VolumeNameNone).TrimEnd('\\')); }
        catch (IOException ex) { throw new IOException("Das Dateisystem konnte den eindeutigen Namen der AVA-Vorlage nicht bestätigen.", ex); }
        if (!SamePath(finalName, name)) throw new InvalidDataException(UnsafeName);
    }

    internal static FileId ReadIdentity(SafeFileHandle handle)
    {
        try { return LegacyIdentity(handle); }
        catch (IOException ex) { throw new IOException("Das Dateisystem konnte die Datei- oder Ordneridentität für die AVA-Vorlage nicht bestätigen.", ex); }
    }

    internal void RenameSibling(SafeFileHandle file, string name)
    {
        RequireSingleComponent(name);
        // Native FILE_RENAME_INFORMATION: ReplaceIfExists=FALSE; RootDirectory is the held
        // destination directory. The kernel/filesystem performs a single no-replace rename.
        int lengthOffset = IntPtr.Size * 2, nameOffset = lengthOffset + sizeof(int);
        int length = Encoding.Unicode.GetByteCount(name);
        var buffer = new byte[Math.Max(3 * IntPtr.Size, nameOffset + length + sizeof(char))];
        var root = Parent.DangerousGetHandle();
        MemoryMarshal.Write(buffer.AsSpan(IntPtr.Size), in root);
        MemoryMarshal.Write(buffer.AsSpan(lengthOffset), in length);
        Encoding.Unicode.GetBytes(name, buffer.AsSpan(nameOffset));
        int status = NtSetInformationFile(file, out _, buffer, (uint)buffer.Length, FileRenameInformation);
        GC.KeepAlive(Parent);
        if (status != 0) throw FileError("Vorlagendatei ohne Überschreiben umbenennen: " + name, (int)RtlNtStatusToDosError(status));
    }

    private static SafeFileHandle? OpenRelative(SafeFileHandle parent, string name, uint access, FileShare share,
        bool missing = false, bool create = false, bool zoneStream = false)
    {
        RequireSingleComponent(name);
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
            throw FileError("Datei oder Ordner für AVA-Vorlage öffnen: " + name, error);
        }
        finally { Marshal.FreeHGlobal(nativeName); Marshal.FreeHGlobal(chars); }
    }

    private static void RequireSingleComponent(string name)
    {
        if (name is "" or "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException(UnsafeName);
    }

    private static IOException FileError(string message, int error) => new(message + " (" + new Win32Exception(error).Message
        + "). Das Dateisystem muss geprüfte Datei- und Ordnerzugriffe sowie Umbenennen ohne Überschreiben unterstützen.", unchecked((int)0x80070000) | error);

    public void Dispose()
    {
        for (int i = directories.Count - 1; i >= 0; i--) directories[i].Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct UnicodeString(ushort Length, ushort MaximumLength, IntPtr Buffer);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ObjectAttributes(int Length, IntPtr RootDirectory, IntPtr ObjectName, uint Attributes,
        IntPtr SecurityDescriptor, IntPtr SecurityQualityOfService);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct IoStatusBlock(IntPtr Status, UIntPtr Information);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtCreateFile(out SafeFileHandle handle, uint access, in ObjectAttributes attributes,
        out IoStatusBlock status, IntPtr allocationSize, uint fileAttributes, FileShare share, uint disposition,
        uint options, IntPtr extraAttributes, uint extraAttributesLength);
    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtSetInformationFile(SafeFileHandle handle, out IoStatusBlock status, byte[] information, uint length, int informationClass);
    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern uint RtlNtStatusToDosError(int status);
}
