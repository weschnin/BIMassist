namespace BIMassist.Ava.Core;

// The BGK report uses the real destination writer but has no source catalog.
public sealed record SourceStamp(string FileName, string Format, string Sha256, string? X82SnapshotBase64 = null);