using System.Collections;
namespace Autodesk.Revit.Attributes { public enum TransactionMode { Manual } [AttributeUsage(AttributeTargets.Class)] public sealed class TransactionAttribute(TransactionMode mode) : Attribute { public TransactionMode Mode { get; } = mode; } }
namespace Autodesk.Revit.DB
{
    public record ElementId(long Value);
    public enum CategoryType { Model, Annotation }
    public sealed class Category { public ElementId Id { get; set; } = new(50); public CategoryType CategoryType { get; set; } = CategoryType.Model; public bool CanAddSubcategory { get; set; } = true; public bool HasMaterialQuantities { get; set; } }
    public class Element { public ElementId Id { get; set; } = new(0); public Category? Category { get; set; } = new(); public bool ViewSpecific { get; set; } public HashSet<long> VisibleInViews { get; } = []; public HashSet<long> HiddenInViews { get; } = []; public bool IsHidden(View view) => HiddenInViews.Contains(view.Id.Value); }
    public class ElementType : Element; public class RevitLinkInstance : Element; public class ImportInstance : Element { public bool IsLinked { get; set; } } public class CurveElement : Element; public class FamilyInstance : Element; public class DirectShape : Element;
    namespace Mechanical { public class Zone : Element; }
    public enum TemporaryViewMode { TemporaryHideIsolate }
    public class View : Element
    {
        public View() { Id = new(100); }
        public bool IsTemplate { get; set; }
        public bool Supported { get; set; } = true;
        public bool Iteration { get; set; } = true;
        public bool TemporaryHideIsolateActive { get; set; }
        public HashSet<long> TemporaryVisibleElementIds { get; } = [];
        public HashSet<long> HiddenCategoryIds { get; } = [];
        public int ResetCount { get; private set; }
        public bool CanUseTemporaryVisibilityModes() => Supported;
        public bool IsInTemporaryViewMode(TemporaryViewMode mode) => mode == TemporaryViewMode.TemporaryHideIsolate && TemporaryHideIsolateActive;
        public bool IsElementVisibleInTemporaryViewMode(TemporaryViewMode mode, ElementId id) => IsInTemporaryViewMode(mode) && TemporaryVisibleElementIds.Contains(id.Value);
        public bool GetCategoryHidden(ElementId id) => HiddenCategoryIds.Contains(id.Value);
        public void DisableTemporaryViewMode(TemporaryViewMode mode) { if (!Document?.IsModifiable ?? true) throw new Exception("No transaction"); ResetCount++; TemporaryHideIsolateActive = false; TemporaryVisibleElementIds.Clear(); }
        public void IsolateElementsTemporary(ICollection<ElementId> ids) { if (!Document?.IsModifiable ?? true) throw new Exception("No transaction"); if (ids.Count == 0) throw new Exception("Empty isolation"); TemporaryHideIsolateActive = true; TemporaryVisibleElementIds.Clear(); TemporaryVisibleElementIds.UnionWith(ids.Select(x => x.Value)); }
        public Document? Document { get; set; }
        internal void Restore(HashSet<long> ids, bool active) { TemporaryVisibleElementIds.Clear(); TemporaryVisibleElementIds.UnionWith(ids); TemporaryHideIsolateActive = active; }
    }
    public class Document
    {
        public bool IsValidObject { get; set; } = true; public bool IsFamilyDocument { get; set; } public bool IsReadOnly { get; set; } public bool IsModifiable { get; set; }
        public View ActiveView { get; } = new(); public List<Element> Elements { get; } = [];
        public int TransactionStarts { get; set; } public Transaction? LastTransaction { get; set; }
        public TransactionStatus CommitResult { get; set; } = TransactionStatus.Committed; public bool ThrowCommit { get; set; } public bool ThrowRollback { get; set; }
        public Document() { ActiveView.Document = this; }
        public void Regenerate() { if (!IsModifiable) throw new Exception("Regenerate outside transaction"); }
        public override bool Equals(object? other) => other is Document d && Identity == d.Identity;
        public override int GetHashCode() => Identity.GetHashCode();
        public Guid Identity { get; set; } = Guid.NewGuid();
    }
    public class ElementSet;
    public sealed class FilteredElementCollector : IEnumerable<Element>, IDisposable
    {
        readonly Document doc; readonly ElementId view;
        public FilteredElementCollector(Document doc, ElementId view) { this.doc = doc; this.view = view; }
        public static bool IsViewValidForElementIteration(Document doc, ElementId _) => doc.ActiveView.Iteration;
        public FilteredElementCollector WhereElementIsNotElementType() => this;
        public IEnumerator<Element> GetEnumerator() => doc.Elements.Where(e => e is not ElementType && e.VisibleInViews.Contains(view.Value)).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator(); public void Dispose() { }
    }
    public enum TransactionStatus { Uninitialized, Started, Pending, Committed, RolledBack, Error }
    public sealed class FailureHandlingOptions { public FailureHandlingOptions SetForcedModalHandling(bool _) => this; }
    public sealed class Transaction : IDisposable
    {
        readonly Document doc; HashSet<long> oldIds = []; bool oldActive;
        public TransactionStatus Status { get; private set; } = TransactionStatus.Uninitialized;
        public bool Disposed { get; private set; }
        public Transaction(Document doc, string _) { this.doc = doc; doc.LastTransaction = this; }
        public TransactionStatus Start() { oldIds = doc.ActiveView.TemporaryVisibleElementIds.ToHashSet(); oldActive = doc.ActiveView.TemporaryHideIsolateActive; doc.IsModifiable = true; doc.TransactionStarts++; return Status = TransactionStatus.Started; }
        public FailureHandlingOptions GetFailureHandlingOptions() => new();
        public Transaction SetFailureHandlingOptions(FailureHandlingOptions _) => this;
        public TransactionStatus Commit() { if (doc.ThrowCommit) throw new Exception("Commit failed"); Status = doc.CommitResult; if (Status == TransactionStatus.Committed) doc.IsModifiable = false; if (Status == TransactionStatus.RolledBack) Restore(); return Status; }
        public TransactionStatus GetStatus() => Status;
        public TransactionStatus RollBack() { if (doc.ThrowRollback) throw new Exception("Rollback failed"); Restore(); return Status = TransactionStatus.RolledBack; }
        void Restore() { doc.ActiveView.Restore(oldIds, oldActive); doc.IsModifiable = false; }
        public void CompletePending(TransactionStatus status) { Status = status; if (status == TransactionStatus.RolledBack) Restore(); else if (status == TransactionStatus.Committed) doc.IsModifiable = false; }
        public void Dispose() { if (Status is TransactionStatus.Started or TransactionStatus.Pending) throw new Exception("Unresolved transaction disposed"); Disposed = true; }
    }
}
namespace Autodesk.Revit.UI.Events { public sealed class IdlingEventArgs : EventArgs; }
namespace Autodesk.Revit.UI
{
    using Autodesk.Revit.DB;
    public enum Result { Succeeded, Cancelled, Failed }
    public interface IExternalCommand { Result Execute(ExternalCommandData data, ref string message, ElementSet elements); }
    public class ExternalCommandData { public UIApplication Application { get; set; } = null!; }
    public class UIDocument(Document doc) { public Document Document => doc; public View ActiveView => doc.ActiveView; }
    public class UIApplication
    {
        public UIDocument? ActiveUIDocument { get; set; }
        private EventHandler<Events.IdlingEventArgs>? idling;
        public bool ThrowUnsubscribe { get; set; }
        public event EventHandler<Events.IdlingEventArgs>? Idling
        {
            add => idling += value;
            remove { if (ThrowUnsubscribe) throw new InvalidOperationException("Unsubscribe failed"); idling -= value; }
        }
        public void Idle() => idling?.Invoke(this, new());
    }
    public static class TaskDialog { public static readonly List<string> Messages = []; public static void Show(string _, string text) => Messages.Add(text); }
}
