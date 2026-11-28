namespace BIMassist.Ava.Core;

public sealed record BgkReferenceType(string FamilyName, string TypeName, string? BgkValue,
    string? TypeNumber = null, string? TypeDescription = null);
public readonly record struct BgkTargetField(string? Value, bool CanWrite);
public sealed record BgkTargetType(string FamilyName, string TypeName, bool CanWrite,
    string? CurrentCode = null, BgkTargetField TypeNumber = default, BgkTargetField TypeDescription = default);
public enum BgkTransferStatus { Copy, NoExactMatch, AmbiguousReference, AmbiguousTarget, EmptyReferenceValue, TargetUnavailable, AlreadyIdentical }
public enum BgkTypeField { Code, TypeNumber, TypeDescription }
public sealed record BgkFieldUpdate(BgkTypeField Field, string Value);
public sealed record BgkTransferDecision(BgkTargetType Target, BgkTransferStatus Status)
{
    public IReadOnlyList<BgkFieldUpdate> Updates { get; init; } = [];
    public BgkTypeField? BlockedField { get; init; }
}

/// <summary>Creates a strict, auditable BGK copy plan; family and type comparisons are ordinal and exact.</summary>
public static class BgkReferenceTransfer
{
    public static IReadOnlyList<BgkTransferDecision> CreatePlan(IEnumerable<BgkTargetType> targets,
        IEnumerable<BgkReferenceType> references)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(references);
        var referenceGroups = references.GroupBy(x => (x.FamilyName, x.TypeName))
            .ToDictionary(group => group.Key, group => group.ToArray());
        var targetArray = targets.ToArray();
        var targetCounts = targetArray.GroupBy(x => (x.FamilyName, x.TypeName)).ToDictionary(group => group.Key, group => group.Count());
        return targetArray.Select(target =>
        {
            if (targetCounts[(target.FamilyName, target.TypeName)] != 1)
                return new BgkTransferDecision(target, BgkTransferStatus.AmbiguousTarget);
            if (!referenceGroups.TryGetValue((target.FamilyName, target.TypeName), out var matches))
                return new BgkTransferDecision(target, BgkTransferStatus.NoExactMatch);
            if (matches.Length != 1)
                return new BgkTransferDecision(target, BgkTransferStatus.AmbiguousReference);
            var source = matches[0];
            if (string.IsNullOrWhiteSpace(source.BgkValue))
                return new BgkTransferDecision(target, BgkTransferStatus.EmptyReferenceValue);

            var updates = new List<BgkFieldUpdate>(3);
            foreach (var (field, value, current) in new[]
            {
                (BgkTypeField.Code, source.BgkValue, new BgkTargetField(target.CurrentCode, target.CanWrite)),
                (BgkTypeField.TypeNumber, source.TypeNumber, target.TypeNumber),
                (BgkTypeField.TypeDescription, source.TypeDescription, target.TypeDescription)
            })
            {
                if (string.IsNullOrWhiteSpace(value) || string.Equals(value, current.Value, StringComparison.Ordinal)) continue;
                // A protected field must not leave a partially updated BGK assignment on this type.
                if (!current.CanWrite)
                    return new BgkTransferDecision(target, BgkTransferStatus.TargetUnavailable) { BlockedField = field };
                updates.Add(new(field, value));
            }
            return updates.Count == 0 ? new(target, BgkTransferStatus.AlreadyIdentical)
                : new BgkTransferDecision(target, BgkTransferStatus.Copy) { Updates = updates.AsReadOnly() };
        }).ToArray();
    }
}
