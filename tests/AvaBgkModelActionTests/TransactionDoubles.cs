using Autodesk.Revit.UI;

namespace Autodesk.Revit.DB;

public enum TransactionStatus { Uninitialized, Started, Pending, Committed, RolledBack, Error }
public sealed class FailureHandlingOptions { public FailureHandlingOptions SetForcedModalHandling(bool modal) => this; }
public sealed class Transaction : IDisposable
{
    public static TransactionStatus NextStart = TransactionStatus.Started, NextCommit = TransactionStatus.Committed;
    public static bool ThrowCommit, ThrowRollback, ThrowDispose;
    public static Transaction? Last;
    public static int Created;
    private readonly Document document;
    private readonly List<Action> undo = [];
    public TransactionStatus Status { get; set; } = TransactionStatus.Uninitialized;
    public int DisposeCalls, RollbackCalls, CommitCalls;
    public Transaction(Document document, string name) { this.document = document; Last = this; Created++; }
    public TransactionStatus Start()
    {
        Program.Check(document.Application!.Subscriptions > 0, "Recovery subscription must exist before starting transaction");
        Status = NextStart;
        document.IsModifiable = Status == TransactionStatus.Started;
        document.RegisterRollback = action => undo.Add(action);
        return Status;
    }
    public TransactionStatus Commit()
    {
        CommitCalls++;
        if (ThrowCommit) throw new InvalidOperationException("commit failed");
        Status = NextCommit;
        if (Status == TransactionStatus.RolledBack) foreach (var action in undo) action();
        document.IsModifiable = Status is TransactionStatus.Started or TransactionStatus.Pending;
        return Status;
    }
    public TransactionStatus RollBack()
    {
        RollbackCalls++;
        if (ThrowRollback) throw new InvalidOperationException("rollback failed");
        foreach (var action in undo) action();
        document.IsModifiable = false;
        return Status = TransactionStatus.RolledBack;
    }
    public TransactionStatus GetStatus() => Status;
    public FailureHandlingOptions GetFailureHandlingOptions() => new();
    public void SetFailureHandlingOptions(FailureHandlingOptions options) { }
    public void Dispose()
    {
        Program.Check(Status is not (TransactionStatus.Started or TransactionStatus.Pending), "Unfinished transaction must not be disposed");
        if (ThrowDispose) throw new InvalidOperationException("dispose failed");
        DisposeCalls++;
    }
    public static void Reset()
    {
        NextStart = TransactionStatus.Started; NextCommit = TransactionStatus.Committed;
        ThrowCommit = ThrowRollback = ThrowDispose = false; Last = null; Created = 0;
    }
}
public sealed partial class Document
{
    public UIApplication? Application { get; set; }
}
public sealed partial class View
{
    public int IsolateCalls;
    public bool CanUseTemporaryVisibilityModes() => true;
    public void DisableTemporaryViewMode(TemporaryViewMode mode)
    {
        EnsureTransaction(); Snapshot(); TemporaryHideIsolateActive = false; TemporaryVisibleElementIds.Clear();
    }
    public void IsolateElementsTemporary(ICollection<ElementId> ids)
    {
        EnsureTransaction(); Snapshot(); IsolateCalls++;
        TemporaryHideIsolateActive = true; TemporaryVisibleElementIds.Clear();
        TemporaryVisibleElementIds.UnionWith(ids.Select(id => id.Value));
    }
    private void EnsureTransaction() => Program.Check(Document.IsModifiable, "Isolation must run within checked transaction");
    private void Snapshot()
    {
        var mode = TemporaryHideIsolateActive; var ids = TemporaryVisibleElementIds.ToArray();
        Document.RegisterRollback?.Invoke(() => { TemporaryHideIsolateActive = mode; TemporaryVisibleElementIds.Clear(); TemporaryVisibleElementIds.UnionWith(ids); });
    }
}
