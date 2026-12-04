using Autodesk.Revit.DB;

namespace BIMassist.Core;

internal static partial class CompoundLayerSeparation
{
    private static Func<Layer, HostObjAttributes, Candidate> PrepareFloor(Floor source, CompoundLayerLayout layout, Solid original)
    {
        var doc = source.Document;
        Require(!source.FloorType.IsFoundationSlab, "Fundamentplatten werden nicht unterstützt.");
        var profile = ReadProfile(doc, source.SketchId);
        Require(BoundaryValidation.IsValidHorizontalBoundary(profile), "Das Deckenprofil ist keine gültige horizontale Kontur.");
        var shape = source.GetSlabShapeEditor() is { IsEnabled: true } editor ? PrepareShape(editor, profile) : null;
        var baseId = ReadId(source, BuiltInParameter.LEVEL_PARAM);
        var level = doc.GetElement(baseId) as Level ?? throw new LayerSeparationException("Die Bezugsebene der Decke fehlt.");
        double sourceOffset = ReadDouble(source, BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM);
        double nominalTop = level.ProjectElevation + sourceOffset;
        bool structural = ReadInt(source, BuiltInParameter.FLOOR_PARAM_IS_STRUCTURAL) != 0;
        var spanDirection = structural ? source.SpanDirectionAngle : 0;
        var top = ReadFloorFaces(source, true);
        var bottom = ReadFloorFaces(source, false);
        var variable = Enumerable.Range(0, layout.Count).Any(i => layout[i].Shape == LayerShape.Variable);
        double flatBottom = nominalTop - layout.TotalWidth;
        if (shape == null)
        {
            Require(Nearly(FlatElevation(top), nominalTop) && Nearly(FlatElevation(bottom), flatBottom),
                "Geneigte oder geometrisch veränderte, nicht formbearbeitete Decken werden nicht unterstützt.");
            MatchSolid(Extrude(ProfileAt(profile, nominalTop), XYZ.BasisZ.Negate(), layout.TotalWidth), original,
                "Das Deckenvolumen entspricht nicht der extrudierten Profilskizze.");
        }
        else if (variable)
        {
            flatBottom = FlatElevation(bottom);
        }

        return (layer, type) =>
        {
            var band = layer.Band;
            double targetTop = band.FloorTop(nominalTop, flatBottom, layout.TotalWidth);
            var result = Floor.Create(doc, profile, type.Id, baseId, structural, null, 0);
            SetDouble(result, BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM, targetTop - level.ProjectElevation);
            if (structural && !Nearly(result.SpanDirectionAngle, spanDirection)) result.SpanDirectionAngle = spanDirection;
            bool reproduceShape = shape != null && band.Shape != LayerShape.FlatBelowVariable;
            if (reproduceShape)
            {
                doc.Regenerate();
                Require(Nearly(FlatElevation(ReadFloorFaces(result, true)), targetTop),
                    "Die Ausgangshöhe der neuen Deckenschicht stimmt nicht.");
                ReplayShape(result, shape!, -band.Depth, targetTop);
            }

            return new Candidate(result, () =>
            {
                VerifyType((HostObjAttributes)doc.GetElement(result.GetTypeId()), layer);
                Require(ReadId(result, BuiltInParameter.LEVEL_PARAM) == baseId &&
                    Nearly(ReadDouble(result, BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM), targetTop - level.ProjectElevation) &&
                    (ReadInt(result, BuiltInParameter.FLOOR_PARAM_IS_STRUCTURAL) != 0) == structural &&
                    (!structural || Nearly(result.SpanDirectionAngle, spanDirection)) &&
                    MatchLineLoops(ProfileAt(ReadProfile(doc, result.SketchId), nominalTop), ProfileAt(profile, nominalTop)),
                    $"Schicht {layer.Number}: Bezugsebene, Versatz, Tragwerk oder Profilskizze stimmt nicht.");
                if (reproduceShape)
                {
                    var resultEditor = result.GetSlabShapeEditor();
                    Require(resultEditor is { IsEnabled: true } && SameShape(shape!.Source, ReadShape(resultEditor), -band.Depth),
                        $"Schicht {layer.Number}: Formpunkte oder Knicklinien wurden nicht identisch übernommen.");
                    Require(MatchFaces(top, ReadFloorFaces(result, true), XYZ.BasisZ.Multiply(-band.Depth), false),
                        $"Schicht {layer.Number}: Die Oberflächen der Formbearbeitung stimmen nicht.");
                }
                else
                {
                    Require(result.GetSlabShapeEditor() is not { IsEnabled: true },
                        $"Schicht {layer.Number}: Die Deckenschicht muss eben bleiben.");
                    MatchSolid(Extrude(ProfileAt(profile, targetTop), XYZ.BasisZ.Negate(), band.Width), ReadSolid(result),
                        $"Schicht {layer.Number}: Das erzeugte Deckenvolumen stimmt nicht.");
                }
            });
        };
    }

    private static void VerifyFloorInterfaces(Floor source, Floor[] layers)
    {
        // Bounded planar patches, not just point samples or aggregate volumes. Require the exact
        // face decomposition and linear boundaries; ambiguous Revit triangulations fail closed.
        Require(MatchFaces(ReadFloorFaces(source, true), ReadFloorFaces(layers[0], true), XYZ.Zero, false) &&
            MatchFaces(ReadFloorFaces(source, false), ReadFloorFaces(layers[^1], false), XYZ.Zero, false),
            "Die äußeren Deckenflächen sind nicht identisch mit dem Original.");
        for (int i = 1; i < layers.Length; i++)
            Require(MatchFaces(ReadFloorFaces(layers[i - 1], false), ReadFloorFaces(layers[i], true), XYZ.Zero, true),
                $"Die Trennfläche zwischen Schicht {i} und {i + 1} stimmt nicht überein.");
    }

    private static IList<CurveLoop> ReadProfile(Document doc, ElementId sketchId)
    {
        var sketch = doc.GetElement(sketchId) as Sketch;
        Require(sketch != null, "Es wurde keine prüfbare Profilskizze gefunden.");
        Require(sketch!.GetAllElements().Select(doc.GetElement).All(e => e != null && e is not Dimension &&
                e.get_Parameter(BuiltInParameter.SLOPE_ARROW_LEVEL_END) == null &&
                e.get_Parameter(BuiltInParameter.CURVE_IS_SLOPE_DEFINING)?.AsInteger() != 1),
            "Profilskizzen mit Bemaßungen, Zwangsbedingungen oder Neigungsdefinition werden nicht unterstützt.");
        var loops = sketch!.Profile.Cast<CurveArray>().Select(x => CurveLoop.Create(x.Cast<Curve>().ToList())).ToList();
        Require(loops.Count > 0 && loops.All(loop => !loop.IsOpen() && loop.All(c => c is Line { IsBound: true })),
            "Nur geschlossene Profilskizzen aus geraden Linien werden unterstützt.");
        return loops;
    }

    private static IList<CurveLoop> ProfileAt(IList<CurveLoop> loops, double z) =>
        Translate(loops, XYZ.BasisZ.Multiply(z - loops[0].First().GetEndPoint(0).Z));

    private static IList<CurveLoop> Translate(IList<CurveLoop> loops, XYZ shift) =>
        loops.Select(x => CurveLoop.CreateViaTransform(x, Transform.CreateTranslation(shift))).ToList();

    private static Solid Extrude(IList<CurveLoop> loops, XYZ direction, double width) =>
        GeometryCreationUtilities.CreateExtrusionGeometry(loops, direction, width);

    private sealed record PlanePatch(XYZ Origin, XYZ Normal, IList<CurveLoop> Loops);

    private static PlanePatch[] ReadFloorFaces(Floor floor, bool top)
    {
        var refs = top ? HostObjectUtils.GetTopFaces(floor) : HostObjectUtils.GetBottomFaces(floor);
        Require(refs.Count > 0, "Die obere oder untere Deckenfläche fehlt.");
        return refs.Select(reference =>
        {
            var face = floor.GetGeometryObjectFromReference(reference) as PlanarFace;
            Require(face != null && (top ? face.FaceNormal.Z > LengthTolerance : face.FaceNormal.Z < -LengthTolerance),
                "Nicht planare oder nicht eindeutig orientierte Deckenflächen werden nicht unterstützt.");
            return new PlanePatch(face!.Origin, face.FaceNormal, face.GetEdgesAsCurveLoops());
        }).ToArray();
    }

    private static double FlatElevation(PlanePatch[] faces)
    {
        var z = faces[0].Origin.Z;
        Require(faces.All(f => Math.Abs(Math.Abs(f.Normal.Z) - 1) <= 1e-10 && Nearly(f.Origin.Z, z)),
            "Eine erforderliche horizontale Deckenfläche ist nicht plan oder nicht höhengleich.");
        return z;
    }

    private static bool MatchFaces(PlanePatch[] first, PlanePatch[] second, XYZ shift, bool oppositeNormals) =>
        MatchUnordered(first, second, (a, b) =>
            (oppositeNormals ? a.Normal.Negate() : a.Normal).DistanceTo(b.Normal) <= LengthTolerance &&
            Math.Abs((a.Origin + shift - b.Origin).DotProduct(b.Normal)) <= LengthTolerance &&
            MatchLineLoops(Translate(a.Loops, shift), b.Loops));

    private static bool MatchLineLoops(IList<CurveLoop> a, IList<CurveLoop> b) => MatchUnordered(a, b, (x, y) =>
        MatchUnordered(x.ToArray(), y.ToArray(), (p, q) => p is Line { IsBound: true } && q is Line { IsBound: true } &&
            SameSegment(p.GetEndPoint(0), p.GetEndPoint(1), q.GetEndPoint(0), q.GetEndPoint(1))));

    private static bool MatchUnordered<T>(IList<T> a, IList<T> b, Func<T, T, bool> match)
    {
        if (a.Count != b.Count) return false;
        var unmatched = new List<T>(b);
        foreach (var item in a)
        {
            int index = unmatched.FindIndex(other => match(item, other));
            if (index < 0) return false;
            unmatched.RemoveAt(index);
        }
        return true;
    }

    private static bool SamePoint(XYZ a, XYZ b) => a.DistanceTo(b) <= LengthTolerance;
    private static bool SameXY(XYZ a, XYZ b) => Nearly(a.X, b.X) && Nearly(a.Y, b.Y);
    private static bool SameSegment(XYZ a, XYZ b, XYZ c, XYZ d) =>
        (SamePoint(a, c) && SamePoint(b, d)) || (SamePoint(a, d) && SamePoint(b, c));
}
