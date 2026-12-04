using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using BIMassist.Core;

string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
string Read(string path) => File.ReadAllText(Path.Combine(root, path));
void Require(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

string ribbon = Read("App.cs");
Require(Regex.IsMatch(ribbon,
    "new PushButtonData\\(\\s*\"Neue Familie aus gewählten Geometrien erstellen\"[^;]*\"BIMassist\\.Commands\\.SolidsToNewFamilyCommand\""),
    "Test the positive selected-geometry ribbon command, not intersection, add-to-family or void.");
string target = Read("Commands/SolidsToNewFamilyCommand.cs");
Require(target.Contains("ReadSeparateGeometryForNewFamily(") && target.Contains("CreateNewFamilyFromSelectedGeometry("),
    "The ribbon command must use the separate-body reader and writer, not the legacy composite-mesh union path.");
Require(Read("Commands/SolidsToFamilyCommand.cs").Contains("ReadGeometryFromFamily(") &&
    Read("Commands/SolidsIntersectionToNewFamilyCommand.cs").Contains("ReadGeometryFromFamily(") &&
    Read("Commands/ShellOffsetCommand.cs").Contains("CreateNewFamily("),
    "The add-to-family, intersection and shell commands must still use their original shared routes.");
string shared = Read("Core/FamilyGeometryTools.cs");
int readerStart = shared.IndexOf(" ReadSeparateGeometryForNewFamily(", StringComparison.Ordinal);
Require(readerStart >= 0, "The selected-geometry reader must emit each disconnected volume as its own part.");
string reader = shared[readerStart..shared.IndexOf("private const double MinMeshVertexTolerance", readerStart)];
Require(reader.Contains("GetAllGeometryObjects(") && reader.Contains("FromSolidVolumes(") &&
    reader.Contains("TryConvertMeshToSeparateSolids(") && !reader.Contains("BooleanOperations"),
    "Expand solid volumes and mesh parts without unioning them or recreating their transforms.");
int meshStart = shared.IndexOf("private static bool TryConvertMeshToSeparateSolids(", StringComparison.Ordinal);
string meshReader = shared[meshStart..shared.IndexOf("internal static bool TryConvertMeshesToSolid(", meshStart)];
Require(meshReader.Contains("FindConnectedTriangleComponents(") && meshReader.Contains("TryBuildSolidFromComponent(") &&
    !meshReader.Contains("BooleanOperations") && !meshReader.Contains("FirstOrDefault("),
    "The scoped mesh converter must build each connected component without union or first-solid truncation.");
string writer = Read("Core/SelectedFamilyGeometry.cs");
Require(Regex.IsMatch(writer, @"foreach\s*\([^)]*\bin\s+parts\s*\)[\s\S]*?FreeFormElement\.Create\(familyDoc,\s*solid\)"),
    "The family writer must create one independently editable FreeFormElement per solid part.");
Require(writer.Contains("MATERIAL_ID_PARAM") && writer.Contains("AsElementId()"),
    "Material IDs must be mapped and verified on each individual family form.");
Require(writer.Contains("NewFamilyInstance(XYZ.Zero"), "The placed instance must not offset model-coordinate solids.");
Console.WriteLine("Selected geometry family: source wiring checks passed.");

var sourceId = new ElementId(101);
var blue = new ElementId(201);
var red = new ElementId(202);
var left = new Solid(2, 19, blue, blue);
var right = new Solid(3, 21, red, red);
var composite = new Solid(5, 20, blue, red) { SplitResult = [left, right] };
var output = SelectedGeometryPart.FromSolidVolumes(composite, sourceId);
Require(output.Count == 2 && ReferenceEquals(output[0].Geometry, left) && ReferenceEquals(output[1].Geometry, right),
    "Split body geometry (including original coordinates) must be passed onward unchanged and separately.");
Require(output[0].SourceMaterialId == blue && output[1].SourceMaterialId == red,
    "Different body materials must survive a disconnected compound solid.");

var alreadySeparate = new Solid(1, -12, blue) { SplitResult = [new Solid(1, -12, ElementId.InvalidElementId)] };
var single = SelectedGeometryPart.FromSolidVolumes(alreadySeparate, sourceId).Single();
Require(ReferenceEquals(single.Geometry, alreadySeparate) && single.SourceMaterialId == blue,
    "A single body must keep its original geometry and material instead of a split copy.");
var mixed = SelectedGeometryPart.FromSolidVolumes(new Solid(1, -5, red, blue), sourceId).Single();
Require(mixed.HasMixedMaterials && mixed.SourceMaterialId == ElementId.InvalidElementId,
    "Mixed face materials must not become an arbitrary body material.");

var uniformCompound = new Solid(2, 5, blue, blue)
{
    SplitResult = [new Solid(1, 4, ElementId.InvalidElementId), new Solid(1, 6, ElementId.InvalidElementId)]
};
Require(SelectedGeometryPart.FromSolidVolumes(uniformCompound, sourceId).All(part => part.SourceMaterialId == blue),
    "If split copies omit material data, retain a known uniform source material.");

var incomplete = new Solid(2, 2, blue) { SplitResult = [new Solid(1, 0, blue), new Solid(0, 4, blue)] };
try
{
    SelectedGeometryPart.FromSolidVolumes(incomplete, sourceId);
    throw new Exception("A split with a missing volume must not become successful partial output.");
}
catch (InvalidOperationException exception) when (exception.Message.Contains("101")) { }
Console.WriteLine("Selected geometry family: solid separation/material logic passed against API doubles (not a Revit kernel test).");

var regressions = new (string Name, Action Run)[]
{
    ("A positive-volume shell that collapses under welding must not disappear", () =>
    {
        var mesh = TwoTetrahedra(0.0002);
        Require(mesh.NumTriangles == 8 && Math.Abs(SixTimesVolume(mesh, 4)) > 0,
            "The small shell is a tetrahedron with nonzero source volume, not degenerate input.");
        var parts = ReadMesh(mesh);
        Require(parts.Count == 1 && ReferenceEquals(parts[0].Geometry, mesh),
            $"Expected the original eight-triangle Mesh; got {string.Join(", ", parts.Select(p => p.Geometry.GetType().Name))}.");
        RunFamilyWorkflow(() => true, parts, (ok, project, family) =>
        {
            var stored = family.Elements.OfType<DirectShape>().Single().Shape.OfType<Mesh>().Single();
            Require(ok && stored.NumTriangles == mesh.NumTriangles,
                "The visual fallback must preserve every triangle from the original mesh.");
            Require(stored.MaterialElementId != mesh.MaterialElementId &&
                family.GetElement(stored.MaterialElementId) is Material,
                "The family mesh must reference a material element in its own document, never the source material ID.");
        });
    }),
    ("A salvaged mesh missing source triangles is rejected", () =>
    {
        var mesh = TwoTetrahedra(0.0002);
        var project = new Document();
        project.Add(new Material { Id = blue, Name = "Source material" });
        var family = new Document { IsFamilyDocument = true, Events = project.Events };
        TessellatedShapeBuilder.MeshTriangleCountOverride = mesh.NumTriangles - 1;
        try
        {
            bool rejected = false;
            try { FamilyGeometryTools.CreateNewFamilyFromSelectedGeometry(new(new() { TemporaryFamily = family }), project, ReadMesh(mesh), "PartialMeshRegression"); }
            catch (InvalidOperationException) { rejected = true; }
            Require(rejected, "A builder result that dropped a source triangle must not be accepted.");
            Require(!family.Elements.OfType<DirectShape>().Any(), "A partial salvaged mesh must not be published to the family.");
        }
        finally
        {
            TessellatedShapeBuilder.MeshTriangleCountOverride = null;
            if (Path.GetDirectoryName(family.SavedPath ?? "") is { } path && Directory.Exists(path)) Directory.Delete(path, true);
        }
    }),
    ("A stored mesh missing source triangles is rejected", () =>
    {
        var mesh = TwoTetrahedra(0.0002);
        var project = new Document();
        project.Add(new Material { Id = blue, Name = "Source material" });
        var family = new Document { IsFamilyDocument = true, Events = project.Events };
        DirectShape.StoredTriangleCountOverride = mesh.NumTriangles - 1;
        try
        {
            bool rejected = false;
            try { FamilyGeometryTools.CreateNewFamilyFromSelectedGeometry(new(new() { TemporaryFamily = family }), project, ReadMesh(mesh), "StoredPartialMeshRegression"); }
            catch (InvalidOperationException) { rejected = true; }
            Require(rejected, "Post-commit readback that lost a source triangle must not proceed to family publication.");
            Require(!project.Elements.OfType<Family>().Any() && !project.Elements.OfType<FamilyInstance>().Any(),
                "A failed stored-geometry check must not publish the family or a placed instance to the project.");
        }
        finally
        {
            DirectShape.StoredTriangleCountOverride = null;
            if (Path.GetDirectoryName(family.SavedPath ?? "") is { } path && Directory.Exists(path)) Directory.Delete(path, true);
        }
    }),
    ("Two well-separated closed shells become two solids", () =>
    {
        var parts = ReadMesh(TwoTetrahedra(1));
        Require(parts.Count == 2 && parts.All(p => p.Geometry is Solid solid && Math.Abs(solid.Volume - 1.0 / 6) < 1e-10 && p.SourceMaterialId == blue),
            "The two lossless shell conversions must stay separate and preserve mesh material.");
    }),
    ("A partial kernel result must not replace the mesh", () =>
    {
        var mesh = TwoTetrahedra(1);
        int calls = 0;
        TessellatedShapeBuilder.BuildResult = solid => ++calls == 1
            ? [solid] // First shell succeeds; no solid may be published if the second fails.
            : [new Solid(solid.Volume / 2, solid.X, solid.Faces.Select(f => f.MaterialElementId).ToArray())];
        try
        {
            var parts = ReadMesh(mesh);
            Require(calls > 1 && parts.Count == 1 && ReferenceEquals(parts[0].Geometry, mesh),
                "A positive but reduced kernel volume is not a valid conversion.");
        }
        finally { TessellatedShapeBuilder.BuildResult = null; }
    }),
    ("A refused close rolls back load and placement and retains scratch", () =>
        RunFamilyWorkflow(() => false, [new(left, ElementId.InvalidElementId)], (ok, project, family) =>
        {
            Require(!ok, $"Close(false) returned false but command reported success: {string.Join(", ", project.Events)}.");
            Require(project.Events.SequenceEqual(["load", "place", "close", "rollback"]) && !project.Elements.OfType<FamilyInstance>().Any(),
                "No load or placement may survive a refused close.");
            Require(family.IsValidObject && File.Exists(family.SavedPath), "Retain the scratch RFA while its document is open.");
        })),
    ("A throwing close rolls back load and placement and retains scratch", () =>
        RunFamilyWorkflow(() => throw new InvalidOperationException("close double failed"), [new(left, ElementId.InvalidElementId)], (ok, project, family) =>
        {
            Require(!ok && project.Events.SequenceEqual(["load", "place", "close", "rollback"]) && !project.Elements.OfType<FamilyInstance>().Any(),
                "No load or placement may survive a throwing close.");
            Require(family.IsValidObject && File.Exists(family.SavedPath), "Do not remove the scratch RFA after a throwing close.");
        })),
    ("A successful close precedes assimilation and removes scratch", () =>
        RunFamilyWorkflow(() => true, [new(left, ElementId.InvalidElementId)], (ok, project, family) =>
        {
            Require(ok && project.Events.SequenceEqual(["load", "place", "close", "assimilate"]),
                $"Expected confirmed close before assimilation: {string.Join(", ", project.Events)}.");
            Require(!family.IsValidObject && !Directory.Exists(Path.GetDirectoryName(family.SavedPath)), "Remove scratch after confirmed close.");
        }))
};
int failures = 0;
foreach (var (name, run) in regressions)
{
    try { run(); Console.WriteLine($"PASS {name}"); }
    catch (Exception ex) { failures++; Console.Error.WriteLine($"FAIL {name}: {ex.Message}"); }
}
if (failures != 0) System.Environment.ExitCode = 1;

Mesh TwoTetrahedra(double secondSize) => new(blue,
    [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(0, 0, 1),
     new(3, 0, 0), new(3 + secondSize, 0, 0), new(3, secondSize, 0), new(3, 0, secondSize)],
    [0, 2, 1], [0, 1, 3], [0, 3, 2], [1, 2, 3],
    [4, 6, 5], [4, 5, 7], [4, 7, 6], [5, 6, 7]);

static double SixTimesVolume(Mesh mesh, int firstFace)
{
    XYZ origin = mesh.get_Triangle(firstFace).get_Vertex(0);
    return Enumerable.Range(firstFace, 4).Select(mesh.get_Triangle).Sum(t =>
        (t.get_Vertex(0) - origin).DotProduct((t.get_Vertex(1) - origin).CrossProduct(t.get_Vertex(2) - origin)));
}

List<SelectedGeometryPart> ReadMesh(Mesh mesh)
{
    var doc = new Document();
    doc.Add(new Element { Document = doc, Id = sourceId, Geometry = [mesh] });
    return FamilyGeometryTools.ReadSeparateGeometryForNewFamily(doc, [sourceId]);
}

void RunFamilyWorkflow(Func<bool> closeResult, IReadOnlyList<SelectedGeometryPart> parts,
    Action<bool, Document, Document> assert)
{
    var project = new Document();
    project.Add(new Material { Id = blue, Name = "Source material" });
    var family = new Document { IsFamilyDocument = true, CloseResult = closeResult, Events = project.Events };
    try
    {
        bool ok;
        try { ok = FamilyGeometryTools.CreateNewFamilyFromSelectedGeometry(new(new() { TemporaryFamily = family }), project, parts, "SelectedGeometryRegression"); }
        catch (InvalidOperationException) when (project.Events.Contains("close")) { ok = false; }
        assert(ok, project, family);
    }
    finally
    {
        // The doubles leave no real Revit document or file handle open.
        if (Path.GetDirectoryName(family.SavedPath) is { } path && Directory.Exists(path))
            Directory.Delete(path, true);
    }
}
