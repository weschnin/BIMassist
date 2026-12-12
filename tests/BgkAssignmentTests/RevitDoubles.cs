namespace Autodesk.Revit.DB
{
    public enum BuiltInParameter { ASSEMBLY_CODE, ALL_MODEL_TYPE_COMMENTS, ALL_MODEL_DESCRIPTION }
    public enum StorageType { String, Integer }
    public enum TransactionStatus { Uninitialized, Started, Pending, Committed, RolledBack }
    public sealed record ElementId(int Value);
    public class Element
    {
        public ElementId Id { get; set; } = new(0);
        public ElementId TypeId { get; set; } = new(0);
        public ElementId GetTypeId() => TypeId;
    }
    public class FamilyInstance : Element { public FamilySymbol Symbol { get; set; } = null!; }
    public sealed class Family { public bool IsEditable { get; set; } = true; public bool IsInPlace { get; set; } }
    public class ElementType : Element
    {
        public string Name { get; set; } = "Type A";
        public Dictionary<BuiltInParameter, Parameter> Parameters { get; } = new()
        {
            [BuiltInParameter.ASSEMBLY_CODE] = new(), [BuiltInParameter.ALL_MODEL_TYPE_COMMENTS] = new(),
            [BuiltInParameter.ALL_MODEL_DESCRIPTION] = new()
        };
        public Parameter? get_Parameter(BuiltInParameter id) => Parameters.GetValueOrDefault(id);
    }
    public sealed class FamilySymbol : ElementType { public Family Family { get; set; } = new(); }
    public sealed class Parameter
    {
        public bool IsReadOnly { get; set; }
        public bool RejectSet { get; set; }
        public bool IgnoreSet { get; set; }
        public StorageType StorageType { get; set; } = StorageType.String;
        public string? Value { get; set; }
        public string? AsString() => Value;
        public bool Set(string value) { if (!IgnoreSet) Value = value; return !RejectSet; }
    }
    public sealed class Document
    {
        public object Identity { get; set; } = new();
        public bool IsValidObject { get; set; } = true;
        public bool IsFamilyDocument { get; set; }
        public string PathName { get; set; } = "";
        public int EditFamilyCalls { get; private set; }
        public Dictionary<ElementId, Element> Elements { get; set; } = new();
        public TransactionStatus CommitResult { get; set; } = TransactionStatus.Committed;
        public Transaction? LastTransaction { get; set; }
        public int TransactionStarts { get; set; }
        public Action<Document>? AfterCommit { get; set; }
        public FamilyManager FamilyManager { get; } = new();
        public Element? GetElement(ElementId id) => Elements.GetValueOrDefault(id);
        public Document EditFamily(Family family) { EditFamilyCalls++; return new Document { IsFamilyDocument = true }; }
        public void Save() { }
        public bool Close(bool save) => true;
        public Family? LoadFamily(Document document, BIMassist.Core.JtFamilyLoadOptions options) => new();
        public override bool Equals(object? other) => other is Document document && ReferenceEquals(Identity, document.Identity);
        public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Identity);
    }
    public sealed class Transaction : IDisposable
    {
        private readonly Document document;
        private TransactionStatus status;
        private Dictionary<Parameter, string?> original = new();
        public bool Disposed { get; private set; }
        public Transaction(Document doc, string title) { document = doc; doc.LastTransaction = this; }
        public TransactionStatus Start()
        {
            document.TransactionStarts++;
            original = document.Elements.Values.OfType<ElementType>().SelectMany(t => t.Parameters.Values)
                .ToDictionary(p => p, p => p.Value);
            return status = TransactionStatus.Started;
        }
        public TransactionStatus GetStatus() => status;
        public TransactionStatus RollBack()
        {
            foreach (var (p, value) in original) p.Value = value;
            return status = TransactionStatus.RolledBack;
        }
        public TransactionStatus Commit() => Complete(document.CommitResult);
        public TransactionStatus Complete(TransactionStatus result)
        {
            if (result == TransactionStatus.RolledBack) return RollBack();
            if (result == TransactionStatus.Committed) document.AfterCommit?.Invoke(document);
            return status = result;
        }
        public FailureHandlingOptions GetFailureHandlingOptions() => new();
        public void SetFailureHandlingOptions(FailureHandlingOptions options) { }
        public void Dispose() { Disposed = true; if (status == TransactionStatus.Started) RollBack(); }
    }
    public sealed class FailureHandlingOptions { public FailureHandlingOptions SetForcedModalHandling(bool modal) => this; }
    public sealed class FamilyManager
    {
        public List<FamilyType> Types { get; } = [new FamilyType()];
        public FamilyType? CurrentType { get; set; }
        public FamilyParameter get_Parameter(BuiltInParameter parameter) => new();
        public void Set(FamilyParameter parameter, string value) { }
    }
    public sealed class FamilyType { public string Name { get; set; } = "Type A"; }
    public sealed class FamilyParameter { public bool IsReadOnly { get; set; } public StorageType StorageType { get; set; } = StorageType.String; }
}
namespace BIMassist.Core { public sealed class JtFamilyLoadOptions { } }
namespace Autodesk.Revit.UI
{
    public interface IExternalEventHandler { void Execute(UIApplication application); string GetName(); }
    public sealed class UIApplication
    {
        public UIDocument? ActiveUIDocument { get; set; }
        public event EventHandler<Events.IdlingEventArgs>? Idling;
        public int IdlingSubscriptions => Idling?.GetInvocationList().Length ?? 0;
        public void Idle() => Idling?.Invoke(this, new());
    }
    public sealed class UIDocument(Autodesk.Revit.DB.Document document)
    {
        public Autodesk.Revit.DB.Document Document { get; set; } = document;
        public SelectionData Selection { get; } = new();
    }
    public sealed class SelectionData
    {
        public List<Autodesk.Revit.DB.ElementId> Ids { get; } = [];
        public ICollection<Autodesk.Revit.DB.ElementId> GetElementIds() => Ids;
        public List<Reference> PickObjects(Selection.ObjectType type, string prompt) => Ids.Select(id => new Reference { ElementId = id }).ToList();
    }
    public sealed class Reference { public Autodesk.Revit.DB.ElementId ElementId { get; set; } = new(0); }
    public static class Selection { public enum ObjectType { Element } }
    public static class TaskDialog { public static void Show(string title, string message) { } }
}
namespace Autodesk.Revit.Exceptions { public sealed class OperationCanceledException : Exception { } }
namespace Autodesk.Revit.UI.Events { public sealed class IdlingEventArgs : EventArgs { } }
