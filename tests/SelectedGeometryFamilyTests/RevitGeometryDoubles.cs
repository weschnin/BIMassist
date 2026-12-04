using System.Collections;

namespace Autodesk.Revit.DB;

internal sealed record ElementId(int Value)
{
    public ElementId(BuiltInCategory category) : this((int)category) { }
    public static ElementId InvalidElementId { get; } = new(-1);
    public override string ToString() => Value.ToString();
}

internal abstract class GeometryObject;
internal sealed record Face(ElementId MaterialElementId)
{
    public Mesh? Triangulate(double detail) => null;
}
internal sealed class FaceArray(params ElementId[] materials) : List<Face>(materials.Select(id => new Face(id)))
{
    public int Size => Count;
}

internal sealed class Solid(double volume, double x, params ElementId[] materials) : GeometryObject
{
    public double Volume { get; } = volume;
    public double X { get; } = x;
    public FaceArray Faces { get; } = new(materials);
    public IList<Solid>? SplitResult { get; init; }
}

internal static class SolidUtils
{
    public static IList<Solid> SplitVolumes(Solid solid) => solid.SplitResult ?? [solid];
    public static Solid CreateTransformed(Solid solid, Transform transform) =>
        new(solid.Volume * Math.Pow(transform.Scale, 3), solid.X * transform.Scale + transform.X, solid.Faces.Select(f => f.MaterialElementId).ToArray());
}

internal sealed record XYZ(double X = 0, double Y = 0, double Z = 0)
{
    public static XYZ Zero => new();
    public static XYZ operator +(XYZ a, XYZ b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static XYZ operator -(XYZ a, XYZ b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static XYZ operator *(XYZ a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static XYZ operator /(XYZ a, double s) => a * (1 / s);
    public XYZ Subtract(XYZ b) => this - b;
    public XYZ CrossProduct(XYZ b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    public double DotProduct(XYZ b) => X * b.X + Y * b.Y + Z * b.Z;
    public double GetLength() => Math.Sqrt(DotProduct(this));
    public double DistanceTo(XYZ b) => (this - b).GetLength();
}
internal sealed record Transform(double Scale, double X)
{
    public static Transform Identity => new(1, 0);
    public Transform ScaleBasis(double scale) => new(scale, X);
    public static Transform CreateTranslation(XYZ point) => new(1, point.X);
}
internal sealed class Mesh(ElementId material, IList<XYZ> vertices, params int[][] triangles) : GeometryObject
{
    public ElementId MaterialElementId => material;
    public IList<XYZ> Vertices => vertices;
    public int NumTriangles => triangles.Length;
    public MeshTriangle get_Triangle(int i) => new(vertices, triangles[i]);
}
internal sealed class MeshTriangle(IList<XYZ> vertices, int[] indices)
{
    public uint get_Index(int i) => (uint)indices[i];
    public XYZ get_Vertex(int i) => vertices[indices[i]];
}
internal enum TessellatedShapeBuilderTarget { Solid, Mesh }
internal enum TessellatedShapeBuilderFallback { Abort, Salvage }
internal sealed record TessellatedFace(IList<XYZ> Vertices, ElementId Material);
internal sealed class TessellatedShapeBuilder
{
    internal static Func<Solid, IList<GeometryObject>>? BuildResult { get; set; }
    internal static int? MeshTriangleCountOverride { get; set; }
    private readonly List<TessellatedFace> faces = [];
    public TessellatedShapeBuilderTarget Target { get; init; }
    public TessellatedShapeBuilderFallback Fallback { get; init; }
    public ElementId? GraphicsStyleId { get; init; }
    public void OpenConnectedFaceSet(bool solid) { }
    public bool DoesFaceHaveEnoughLoopsAndVertices(TessellatedFace face) => true;
    public void AddFace(TessellatedFace face) => faces.Add(face);
    public void CloseConnectedFaceSet() { }
    public void Build() { }
    public TessellatedShapeBuilderResult GetBuildResult() => new(faces, Target);
}
internal sealed class TessellatedShapeBuilderResult(List<TessellatedFace> faces, TessellatedShapeBuilderTarget target) : IDisposable
{
    public bool HasInvalidData => false;
    public void Dispose() { }
    public IList<GeometryObject> GetGeometricalObjects()
    {
        if (target == TessellatedShapeBuilderTarget.Mesh)
        {
            var vertices = new List<XYZ>();
            var triangles = new List<int[]>();
            foreach (var face in faces)
            {
                int start = vertices.Count;
                vertices.AddRange(face.Vertices);
                triangles.Add([start, start + 1, start + 2]);
            }
            int count = Math.Min(triangles.Count, TessellatedShapeBuilder.MeshTriangleCountOverride ?? triangles.Count);
            return count == 0 ? [] : [new Mesh(faces[0].Material, vertices, triangles.Take(count).ToArray())];
        }
        double volume = faces.Sum(f => f.Vertices[0].DotProduct(f.Vertices[1].CrossProduct(f.Vertices[2])) / 6);
        var solid = new Solid(Math.Abs(volume), 0, faces.Select(f => f.Material).ToArray());
        return TessellatedShapeBuilder.BuildResult?.Invoke(solid) ?? [solid];
    }
}
internal enum BRepType { Solid }
internal enum BRepBuilderOutcome { Success }
internal readonly record struct BRepBuilderGeometryId;
internal sealed class BRepBuilder
{
    public BRepBuilder(BRepType type) { }
    public BRepBuilderGeometryId AddEdge(BRepBuilderEdgeGeometry geometry) => throw new NotSupportedException();
    public BRepBuilderGeometryId AddFace(BRepBuilderSurfaceGeometry geometry, bool reversed) => throw new NotSupportedException();
    public BRepBuilderGeometryId AddLoop(BRepBuilderGeometryId id) => throw new NotSupportedException();
    public void AddCoEdge(BRepBuilderGeometryId loop, BRepBuilderGeometryId edge, bool reversed) => throw new NotSupportedException();
    public void FinishLoop(BRepBuilderGeometryId id) => throw new NotSupportedException();
    public void FinishFace(BRepBuilderGeometryId id) => throw new NotSupportedException();
    public BRepBuilderOutcome Finish() => throw new NotSupportedException();
    public Solid GetResult() => throw new NotSupportedException();
}
internal sealed class BRepBuilderEdgeGeometry
{
    public static BRepBuilderEdgeGeometry Create(Line line) => throw new NotSupportedException();
}
internal sealed class BRepBuilderSurfaceGeometry
{
    public static BRepBuilderSurfaceGeometry Create(Plane plane, BoundingBoxUV bounds) => throw new NotSupportedException();
}
internal sealed class Line
{
    public static Line CreateBound(XYZ start, XYZ end) => throw new NotSupportedException();
}
internal sealed class Plane
{
    public static Plane CreateByThreePoints(XYZ a, XYZ b, XYZ c) => throw new NotSupportedException();
    public static Plane CreateByNormalAndOrigin(XYZ normal, XYZ origin) => throw new NotSupportedException();
}
internal sealed record BoundingBoxUV(double UMin, double VMin, double UMax, double VMax);
internal enum BooleanOperationsType { Union }
internal static class BooleanOperationsUtils
{
    public static Solid ExecuteBooleanOperation(Solid left, Solid right, BooleanOperationsType operation) => throw new NotSupportedException();
}
internal enum BuiltInCategory { OST_GenericModel }
internal enum BuiltInParameter { ELEMENT_IS_CUTTING, FAMILY_ALLOW_CUT_WITH_VOIDS, MATERIAL_ID_PARAM }
internal enum StorageType { ElementId }
internal enum ViewDetailLevel { Fine }
internal sealed class Options : IDisposable
{
    public object? View { get; init; }
    public bool ComputeReferences { get; init; }
    public ViewDetailLevel DetailLevel { get; init; }
    public void Dispose() { }
}
internal sealed class GeometryElement : List<GeometryObject>;
internal sealed class GeometryInstance : GeometryObject
{
    public GeometryElement GetInstanceGeometry() => throw new NotSupportedException();
}
internal sealed record Reference(ElementId ElementId);
internal class Element
{
    public ElementId Id { get; init; } = ElementId.InvalidElementId;
    public Document Document { get; init; } = null!;
    public GeometryElement? Geometry { get; init; }
    public GeometryElement? get_Geometry(Options options) => Geometry;
    public object? GetGeometryObjectFromReference(Reference reference) => null;
    public Parameter? get_Parameter(BuiltInParameter parameter) => null;
}
internal sealed class Parameter
{
    public bool IsReadOnly => false;
    public StorageType StorageType => StorageType.ElementId;
    public ElementId AsElementId() => throw new NotSupportedException();
    public bool Set(ElementId value) => throw new NotSupportedException();
    public bool Set(int value) => throw new NotSupportedException();
}
internal sealed class Family : Element
{
    public string Name { get; set; } = "";
    public IList<ElementId> GetFamilySymbolIds() => Document.Elements.OfType<FamilySymbol>().Select(s => s.Id).ToList();
}
internal sealed class FamilySymbol : Element
{
    public Family Family { get; init; } = null!;
    public string Name { get; init; } = "Geometrie";
    public bool IsActive { get; private set; }
    public void Activate() => IsActive = true;
}
internal sealed class FamilyInstance : Element
{
    public FamilySymbol Symbol { get; init; } = null!;
    public IList<ElementId> GetSubComponentIds() => [];
}
internal sealed record FamilySymbolFilter(ElementId FamilyId);
internal sealed class FilteredElementCollector(Document document) : IEnumerable<Element>
{
    private IEnumerable<Element> elements = document.Elements;
    public FilteredElementCollector OfClass(Type type) { elements = elements.Where(type.IsInstanceOfType); return this; }
    public FilteredElementCollector WherePasses(FamilySymbolFilter filter) => throw new NotSupportedException();
    public IList<ElementId> ToElementIds() => elements.Select(e => e.Id).ToList();
    public IEnumerator<Element> GetEnumerator() => elements.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
internal sealed record FamilyType(string Name);
internal sealed class FamilyTypeSet : List<FamilyType> { public int Size => Count; }
internal sealed class FamilyManager
{
    public FamilyTypeSet Types { get; } = [];
    public FamilyType? CurrentType { get; set; }
    public FamilyType NewType(string name) { var type = new FamilyType(name); Types.Add(type); return type; }
}
internal enum FamilySource { Project }
internal interface IFamilyLoadOptions
{
    bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues);
    bool OnSharedFamilyFound(Family sharedFamily, bool familyInUse, out FamilySource source, out bool overwriteParameterValues);
}
internal sealed class JtFamilyLoadOptions : IFamilyLoadOptions
{
    public bool OnFamilyFound(bool inUse, out bool overwrite) => throw new NotSupportedException();
    public bool OnSharedFamilyFound(Family shared, bool inUse, out FamilySource source, out bool overwrite) => throw new NotSupportedException();
}
internal sealed class FreeFormElement : Element
{
    public bool IsSolid => true;
    public static FreeFormElement Create(Document document, Solid solid) => document.Add(new FreeFormElement { Id = document.NewId() });
}
internal sealed class Material : Element
{
    public string Name { get; init; } = "";
    public object? Color { get; set; }
    public int Transparency { get; set; }
    public int Shininess { get; set; }
    public int Smoothness { get; set; }
    public bool UseRenderAppearanceForShading { get; set; }
    public static ElementId Create(Document document, string name)
    {
        var material = document.Add(new Material { Id = document.NewId(), Name = name });
        return material.Id;
    }
}
internal sealed class DirectShape : Element
{
    internal static int? StoredTriangleCountOverride { get; set; }
    public string Name { get; set; } = "";
    public string ApplicationId { get; set; } = "";
    public string ApplicationDataId { get; set; } = "";
    public IList<GeometryObject> Shape { get; private set; } = [];
    public static DirectShape CreateElement(Document document, ElementId category) => document.Add(new DirectShape { Id = document.NewId() });
    public void SetShape(IList<GeometryObject> objects) => Shape = objects;
    public new GeometryElement? get_Geometry(Options options)
    {
        var geometry = new GeometryElement();
        foreach (GeometryObject item in Shape)
        {
            if (item is Mesh mesh && StoredTriangleCountOverride is int count && count < mesh.NumTriangles)
            {
                var triangles = Enumerable.Range(0, count).Select(mesh.get_Triangle).ToArray();
                var vertices = triangles.SelectMany(t => Enumerable.Range(0, 3).Select(t.get_Vertex)).ToArray();
                geometry.Add(new Mesh(mesh.MaterialElementId, vertices,
                    Enumerable.Range(0, triangles.Length).Select(i => new[] { i * 3, i * 3 + 1, i * 3 + 2 }).ToArray()));
            }
            else geometry.Add(item);
        }
        return geometry;
    }
}
internal sealed class Application
{
    public double ShortCurveTolerance => 0.004;
    public string FamilyTemplatePath => "unused";
    public Document? TemporaryFamily { get; init; }
    public Document NewFamilyDocument(string template) => TemporaryFamily ?? throw new NotSupportedException();
}
internal sealed class Document
{
    public Application Application { get; init; } = new();
    public FamilyManager FamilyManager { get; } = new();
    public Family? OwnerFamily => null;
    public bool IsFamilyDocument { get; init; }
    public bool IsValidObject { get; private set; } = true;
    public Func<bool>? CloseResult { get; init; }
    public List<string> Events { get; init; } = [];
    public List<Element> Elements { get; } = [];
    public string? SavedPath { get; private set; }
    public object ActiveView => new();
    public Document Create => this;
    public T Add<T>(T element) where T : Element { Elements.Add(element); return element; }
    public ElementId NewId() => new(Elements.Count + 1);
    public Element GetElement(ElementId id) => Elements.Find(e => e.Id == id)!;
    public Element GetElement(Reference reference) => GetElement(reference.ElementId);
    public Document EditFamily(Family family) => throw new NotSupportedException();
    public void SaveAs(string path) { SavedPath = path; File.WriteAllText(path, "temporary family double"); }
    public Family LoadFamily(Document target, IFamilyLoadOptions options)
    {
        Events.Add("load");
        var family = target.Add(new Family { Id = target.NewId(), Document = target, Name = Path.GetFileNameWithoutExtension(SavedPath)! });
        target.Add(new FamilySymbol { Id = target.NewId(), Family = family });
        return family;
    }
    public FamilyInstance NewFamilyInstance(XYZ point, FamilySymbol symbol, Structure.StructuralType type)
    {
        Events.Add("place");
        return Add(new FamilyInstance { Id = NewId(), Symbol = symbol });
    }
    public bool Close(bool save)
    {
        if (save) throw new NotSupportedException();
        Events.Add("close");
        bool closed = CloseResult?.Invoke() ?? true;
        if (closed) IsValidObject = false;
        return closed;
    }
}
internal enum TransactionStatus { Uninitialized, Started, Committed, RolledBack }
internal sealed class Transaction : IDisposable
{
    public Transaction(Document document, string name) { }
    public TransactionStatus Start() => TransactionStatus.Started;
    public TransactionStatus Commit() => TransactionStatus.Committed;
    public void Dispose() { }
}
internal sealed class TransactionGroup : IDisposable
{
    private readonly Document document;
    private int initialCount;
    private TransactionStatus status;
    public TransactionGroup(Document document, string name) => this.document = document;
    public TransactionStatus Start() { initialCount = document.Elements.Count; return status = TransactionStatus.Started; }
    public TransactionStatus GetStatus() => status;
    public TransactionStatus Assimilate() { document.Events.Add("assimilate"); return status = TransactionStatus.Committed; }
    public TransactionStatus RollBack()
    {
        document.Events.Add("rollback");
        document.Elements.RemoveRange(initialCount, document.Elements.Count - initialCount);
        return status = TransactionStatus.RolledBack;
    }
    public void Dispose() { if (status == TransactionStatus.Started) RollBack(); }
}
