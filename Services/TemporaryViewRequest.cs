using BIMassist.Core;
namespace BIMassist.Services;

public enum TemporaryViewAction { Refresh, Save, Replace, Restore, Rename, Delete }
/// <summary>Detached immutable request; it cannot carry a Document, View, ElementId or DataStorage.</summary>
public sealed record TemporaryViewRequest(TemporaryViewAction Action, TemporaryViewSnapshot? Snapshot = null, string Name = "");
