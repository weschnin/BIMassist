using System;
using System.Collections.Generic;
using System.Linq;

namespace BIMassist.Core;

/// <summary>Detached immutable UI data. Element IDs are local to the session's RVT.</summary>
public sealed class TemporaryViewSnapshot
{
    public long StorageId { get; }
    public string StorageUniqueId { get; }
    public string Revision { get; }
    public string Name { get; }
    public IReadOnlyList<long> ElementIds { get; }
    public int ElementCount => ElementIds.Count;

    public TemporaryViewSnapshot(long storageId, string storageUniqueId, string revision, string name, IEnumerable<long> elementIds)
    {
        StorageId = storageId;
        StorageUniqueId = storageUniqueId ?? throw new ArgumentNullException(nameof(storageUniqueId));
        Revision = revision ?? throw new ArgumentNullException(nameof(revision));
        Name = name?.Trim() ?? throw new ArgumentNullException(nameof(name));
        ElementIds = Array.AsReadOnly(elementIds.Distinct().OrderBy(id => id).ToArray());
    }
}
