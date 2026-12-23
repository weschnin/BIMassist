namespace Autodesk.Revit.DB;

public static class ApiContext { public static bool Allowed = true; public static void Require() { if (!Allowed) throw new Exception("Revit model access outside Execute/Idling"); } }

public enum TransactionStatus { Uninitialized, Started, Committed, RolledBack, Pending, Error }
public enum BuiltInParameter { ASSEMBLY_CODE, ALL_MODEL_TYPE_COMMENTS, ALL_MODEL_DESCRIPTION }
public enum CategoryType { Model, Annotation }
public sealed class Category { public CategoryType CategoryType = CategoryType.Model; public bool CanAddSubcategory, HasMaterialQuantities; }
public enum StorageType { String, Integer }
public sealed record ForgeTypeId(string Name);
public static class SpecTypeId { public static class String { public static ForgeTypeId Text = new("text"); } }
public sealed class Definition { public ForgeTypeId DataType = SpecTypeId.String.Text; public ForgeTypeId GetDataType() => DataType; }
public sealed record ElementId(long Value) { public static ElementId InvalidElementId { get; } = new(-1); }
public sealed class Parameter
{
    public bool IsReadOnly, HasValue = true, IgnoreSet, ReturnFalse, StoreEmptyAsNull;
    public StorageType StorageType = StorageType.String;
    public Definition Definition = new();
    public string? Value = "old";
    public int SetCount;
    public string? AsString() => Value;
    public bool Set(string value) { SetCount++; if (!IgnoreSet) Value = StoreEmptyAsNull && value.Length == 0 ? null : value; return !ReturnFalse; }
}
public sealed class Family { public string Name = "Family"; }
public sealed class FamilyParameter
{
    public bool IsReadOnly, IsDeterminedByFormula, IsInstance, IgnoreSet;
    public StorageType StorageType = StorageType.String;
}
public sealed class FamilyType
{
    public string Name = "Type";
    public Dictionary<FamilyParameter, string?> Values = [];
    public string? AsString(FamilyParameter parameter) => Values.GetValueOrDefault(parameter);
}
public sealed class FamilyManager
{
    public readonly List<FamilyType> Types = [new() { Name = "First type" }];
    public FamilyType? CurrentType;
    public FamilyManager() => CurrentType = Types[0];
    public readonly Dictionary<BuiltInParameter, FamilyParameter> Parameters = new()
    {
        [BuiltInParameter.ASSEMBLY_CODE] = new(),
        [BuiltInParameter.ALL_MODEL_TYPE_COMMENTS] = new(),
        [BuiltInParameter.ALL_MODEL_DESCRIPTION] = new()
    };
    public FamilyParameter? get_Parameter(BuiltInParameter id) => Parameters.GetValueOrDefault(id);
    public void Set(FamilyParameter parameter, string value)
    {
        if (CurrentType == null || parameter.IsReadOnly || parameter.IsDeterminedByFormula || parameter.IsInstance)
            throw new InvalidOperationException("Family parameter is not writable.");
        if (!parameter.IgnoreSet) CurrentType.Values[parameter] = value;
    }
}
public class Element
{
    public ElementId Id = new(1), TypeId = ElementId.InvalidElementId;
    public bool IsValidObject = true;
    public bool ViewSpecific;
    public string UniqueId = Guid.NewGuid().ToString();
    public Category? Category = new();
    public ElementId GetTypeId() { ApiContext.Require(); return TypeId; }
}
public class RevitLinkInstance : Element { }
public class ImportInstance : Element { public bool IsLinked; }
public class DirectShape : Element { }
public class FamilyInstance : Element { }
public class CurveElement : Element { }
public class ElementType : Element
{
    public string FamilyName = "Systemfamilie";
    public string Name = "Type";

    public Parameter? Bgk = new();
    public Parameter Other = new() { Value = null };
    public Parameter Description = new() { Value = null };
    public string Unrelated = "untouched";
    public Parameter? get_Parameter(BuiltInParameter id)
    {
        ApiContext.Require();
        return id switch { BuiltInParameter.ASSEMBLY_CODE => Bgk,
            BuiltInParameter.ALL_MODEL_TYPE_COMMENTS => Other, BuiltInParameter.ALL_MODEL_DESCRIPTION => Description, _ => null };
    }
}
public sealed class FamilySymbol : ElementType { public Family? Family = new(); }
public sealed class Document
{
    public string Title = "Project", PathName = "";
    public object Identity = new();
    private bool valid = true;
    public bool IsValidObject { get { ApiContext.Require(); return valid; } set { valid = value; } }
    public bool IsFamilyDocument, IsReadOnly, IsModifiable, IsLinked;
    public readonly FamilyManager FamilyManager = new();
    public readonly List<FamilySymbol> Symbols = [];
    public readonly List<ElementType> SystemTypes = [];
    public readonly List<Element> Instances = [];
    public IEnumerable<ElementType> Types => Symbols.Cast<ElementType>().Concat(SystemTypes);
    public void PlaceTypes()
    {
        foreach (var type in Types)
            Instances.Add(type is FamilySymbol
                ? new FamilyInstance { Id = new(1000 + type.Id.Value), TypeId = type.Id }
                : new Element { Id = new(1000 + type.Id.Value), TypeId = type.Id, Category = new() { HasMaterialQuantities = true } });
    }
    public TransactionStatus CommitResult = TransactionStatus.Committed, StartResult = TransactionStatus.Started;
    public bool CorruptAfterCommit, CorruptFamilyAfterCommit, ThrowRollback, ThrowDispose, ForcedModal;
    public Transaction? LastTransaction;
    public Action? DuringCommit;
    public override bool Equals(object? obj) => obj is Document other && ReferenceEquals(Identity, other.Identity);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Identity);
    public Element? GetElement(ElementId id) { ApiContext.Require(); return Types.Cast<Element>().Concat(Instances).SingleOrDefault(s => s.Id == id); }
}
public sealed class ElementSet { }
public sealed class FilteredElementCollector : IEnumerable<Element>, IDisposable
{
    private IEnumerable<Element> elements;
    public FilteredElementCollector(Document document) { ApiContext.Require(); elements = document.Types.Cast<Element>().Concat(document.Instances); }
    public FilteredElementCollector OfClass(Type type) { elements = elements.Where(t => type.IsInstanceOfType(t)); return this; }
    public FilteredElementCollector WhereElementIsElementType() => OfClass(typeof(ElementType));
    public FilteredElementCollector WhereElementIsNotElementType() { elements = elements.Where(e => e is not ElementType); return this; }
    public IEnumerator<Element> GetEnumerator() => elements.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    public void Dispose() { }
}
public static class ModelPathUtils { public static string ConvertModelPathToUserVisiblePath(object path) => path.ToString()!; }
public sealed class FailureHandlingOptions
{
    public bool Forced;
    public FailureHandlingOptions SetForcedModalHandling(bool value) { Forced = value; return this; }
}
public sealed class Transaction : IDisposable
{
    private readonly Document document;
    private Dictionary<Parameter, string?> snapshot = [];
    private Dictionary<FamilyType, Dictionary<FamilyParameter, string?>> familySnapshot = [];
    public TransactionStatus Status;
    public bool Disposed;
    public (int Status, int RollBack, int Dispose) Calls;
    public Transaction(Document document, string name) { this.document = document; document.LastTransaction = this; }
    public TransactionStatus Start()
    {
        snapshot = document.Types.SelectMany(t => new[] { t.Bgk, t.Other, t.Description }).OfType<Parameter>()
            .ToDictionary(p => p, p => p.Value);
        familySnapshot = document.FamilyManager.Types.ToDictionary(t => t, t => new Dictionary<FamilyParameter, string?>(t.Values));
        Status = document.StartResult; document.IsModifiable = Status == TransactionStatus.Started; return Status;
    }
    public FailureHandlingOptions GetFailureHandlingOptions() => new();
    public Transaction SetFailureHandlingOptions(FailureHandlingOptions options) { document.ForcedModal = options.Forced; return this; }
    public TransactionStatus Commit()
    {
        Status = document.CommitResult;
        document.DuringCommit?.Invoke();
        if (Status == TransactionStatus.Committed && document.CorruptAfterCommit) foreach (var p in snapshot.Keys) p.Value = "corrupt";
        if (Status == TransactionStatus.Committed && document.CorruptFamilyAfterCommit)
            foreach (var type in familySnapshot.Keys)
                foreach (var parameter in familySnapshot[type].Keys) type.Values[parameter] = "corrupt";
        if (Status == TransactionStatus.RolledBack) foreach (var pair in snapshot) pair.Key.Value = pair.Value;
        if (Status == TransactionStatus.RolledBack) foreach (var (type, values) in familySnapshot) type.Values = new(values);
        document.IsModifiable = Status is TransactionStatus.Started or TransactionStatus.Pending; return Status;
    }
    public TransactionStatus GetStatus() { Calls.Status++; ApiContext.Require(); return Status; }
    public TransactionStatus RollBack()
    {
        Calls.RollBack++;
        if (document.ThrowRollback) throw new InvalidOperationException("rollback failed");
        foreach (var pair in snapshot) pair.Key.Value = pair.Value;
        foreach (var (type, values) in familySnapshot) type.Values = new(values);
        document.IsModifiable = false; return Status = TransactionStatus.RolledBack;
    }
    public void Dispose()
    {
        Calls.Dispose++;
        if (document.ThrowDispose) throw new InvalidOperationException("dispose failed");
        if (Status == TransactionStatus.Started) RollBack();
        Disposed = true;
    }
}