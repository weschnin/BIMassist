namespace BIMassist.Ava.Core;

// Minimal source stamp shape needed by the linked checked-export implementation.
public sealed record SourceStamp(string FileName, string Format, string Sha256, string? X82SnapshotBase64 = null);
