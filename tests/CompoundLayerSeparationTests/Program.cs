using BIMassist.Core;
using static BIMassist.Core.CompoundLayerSlabProfile;

var stack = CompoundLayerLayout.Create([0.125, 0.5, 0.25], -1);
Equal(new LayerBand(0, 0.125, LayerShape.FollowsTop), stack[0]);
Equal(new LayerBand(0.125, 0.5, LayerShape.FollowsTop), stack[1]);
Equal(new LayerBand(0.625, 0.25, LayerShape.FollowsTop), stack[2]);
Equal(0.875, stack.TotalWidth);
Equal(0.375, stack[1].CenterDepth);

var variable = CompoundLayerLayout.Create([0.125, 0.5, 0.25], 1);
Equal(LayerShape.FollowsTop, variable[0].Shape);
Equal(LayerShape.Variable, variable[1].Shape);
Equal(LayerShape.FlatBelowVariable, variable[2].Shape);
Equal(100.25, variable[2].FloorTop(101, 100, variable.TotalWidth));
Equal(100.75, variable[1].FloorTop(101, 100, variable.TotalWidth));
Equal(101.0, variable[0].FloorTop(101, 100, variable.TotalWidth));

Reject([0.125]);
Reject([0.125, 0.0]);
Reject([0.125, -0.5]);
Reject([double.NaN, 0.5]);
Reject([double.MaxValue, double.MaxValue]);
Equal(true, LayerCommitPolicy.IsCreationOnly(new HashSet<long> { 2, 3, 4 }, [2, 3], [3], []));
Equal(false, LayerCommitPolicy.IsCreationOnly(new HashSet<long> { 2, 3 }, [2, 3], [1], []));
Equal(false, LayerCommitPolicy.IsCreationOnly(new HashSet<long> { 2, 3 }, [2, 3], [], [1]));
Equal(false, LayerCommitPolicy.IsCreationOnly(new HashSet<long> { 2 }, [2, 3], [], []));
Console.WriteLine("PASS: layer order, center offsets, variable datum, invalid layers and creation-only change policy");

// Wiring check: the source classifier must run while preparing the plan, not while creating layers.
DirectoryInfo? root = new DirectoryInfo(AppContext.BaseDirectory);
while (root != null && !File.Exists(Path.Combine(root.FullName, "BIMassist.csproj"))) root = root.Parent;
var floorSource = File.ReadAllText(Path.Combine((root ?? throw new Exception("Repository root not found.")).FullName,
    "Core", "CompoundLayerSeparation.Floors.cs"));
int preflight = floorSource.IndexOf("PrepareShape(", StringComparison.Ordinal);
int deferred = floorSource.IndexOf("return (", StringComparison.Ordinal);
if (preflight < 0 || deferred < 0 || preflight >= deferred)
    throw new Exception("Slab shape boundary preflight must run before the deferred floor creation callback.");
Console.WriteLine("PASS: slab shape preflight is wired before the floor creation callback");

var separationSource = File.ReadAllText(Path.Combine(root.FullName, "Core", "CompoundLayerSeparation.cs"));
int floorEndCap = separationSource.IndexOf("if (sourceType is FloorType)", StringComparison.Ordinal);
int noEndCap = separationSource.IndexOf("single.EndCap = EndCapCondition.NoEndCap", StringComparison.Ordinal);
int setStructure = separationSource.IndexOf("type.SetCompoundStructure(single)", StringComparison.Ordinal);
if (floorEndCap < 0 || noEndCap < floorEndCap || setStructure < noEndCap)
    throw new Exception("Single-layer floor types must set the required NoEndCap condition before SetCompoundStructure.");
Console.WriteLine("PASS: single-layer floor types use the required NoEndCap condition");

// Outer loop and hole deliberately have the same winding. Classification uses only XY.
const double tolerance = 1e-6;
Edge[] profile = [.. Loop(new(0, 0), new(12, 0), new(12, 12), new(0, 12)),
    .. Loop(new(4, 4), new(8, 4), new(8, 8), new(4, 8))];
Equal(Location.Boundary, Locate(new(6, 0), profile, tolerance));
Equal(Location.Boundary, Locate(new(4, 6), profile, tolerance));
Equal(Location.Boundary, Locate(new(6, tolerance / 2), profile, tolerance));
Equal(Location.SketchVertex, Locate(new(0, 0), profile, tolerance));
Equal(Location.SketchVertex, Locate(new(4 + tolerance / 2, 4 - tolerance / 2), profile, tolerance));
Equal(Location.Interior, Locate(new(6, 2 * tolerance), profile, tolerance));
Equal(Location.Interior, Locate(new(2, 4), profile, tolerance)); // extension of a hole edge, not its segment
Equal(Location.Outside, Locate(new(6, 6), profile, tolerance));
Equal(Location.Outside, Locate(new(-1, 6), profile, tolerance));

var concave = Loop(new(0, 0), new(10, 0), new(10, 10), new(5, 5), new(0, 10));
Equal(Location.Boundary, Locate(new(7, 7), concave, tolerance));
Equal(Location.Interior, Locate(new(7, 6), concave, tolerance));
Equal(Location.Outside, Locate(new(7, 8), concave, tolerance));
Console.WriteLine("PASS: slab shape XY classification for outer/hole edges, sketch corners, tolerance, interior, void and concavity");

Point[] supported = [new(0, 0), new(4, 4), new(2, 4), new(11, 6)];
var additions = PrepareInteriorVertices(supported, profile, tolerance);
if (!additions.SequenceEqual(supported[2..]))
    throw new Exception("Only supported interior vertices may be passed to AddPoints; sketch corners must be reused.");
foreach (var boundary in new Point[] { new(6, 0), new(4, 6) })
    RejectShapePoint([.. supported, boundary], profile, "Zusätzliche Formpunkte auf Außenkanten oder Öffnungskanten");
foreach (var outside in new Point[] { new(6, 6), new(-1, 6) })
    RejectShapePoint([.. supported, outside], profile, "Formpunkte außerhalb der Deckenfläche oder innerhalb einer Öffnung");
Console.WriteLine("PASS: slab shape preflight retains interior additions, reuses corners, and rejects edge/void points with the specific diagnostic");

void RejectShapePoint(Point[] vertices, Edge[] edges, string diagnostic)
{
    try { PrepareInteriorVertices(vertices, edges, tolerance); }
    catch (LayerSeparationException ex) when (ex.Message.StartsWith(diagnostic, StringComparison.Ordinal)) { return; }
    throw new Exception($"Expected slab shape preflight to reject the point with: {diagnostic}");
}

static Edge[] Loop(params Point[] points) =>
    points.Select((point, index) => new Edge(point, points[(index + 1) % points.Length])).ToArray();

static void Reject(double[] widths)
{
    try { CompoundLayerLayout.Create(widths, -1); }
    catch (ArgumentException) { return; }
    throw new Exception("Invalid layer stack accepted.");
}

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"Expected {expected}; received {actual}.");
}