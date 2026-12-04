using Autodesk.Revit.DB;

namespace BIMassist.Core;

internal static partial class CompoundLayerSeparation
{
    private sealed record ShapeVertex(XYZ Position, SlabShapeVertexType Type);
    private sealed record ShapeCrease(XYZ Start, XYZ End, XYZ CurveStart, XYZ CurveEnd, SlabShapeCreaseType Type);
    private sealed record Shape(ShapeVertex[] Vertices, ShapeCrease[] Creases);
    private sealed record ShapeReplay(Shape Source, CompoundLayerSlabProfile.Point[] InteriorVertices);

    private static ShapeReplay PrepareShape(SlabShapeEditor editor, IList<CurveLoop> profile)
    {
        static CompoundLayerSlabProfile.Point XY(XYZ xyz) => new(xyz.X, xyz.Y);

        var edges = profile.SelectMany(loop => loop.Select(segment => new CompoundLayerSlabProfile.Edge(
            XY(segment.GetEndPoint(0)), XY(segment.GetEndPoint(1))))).ToArray();
        var source = ReadShape(editor);
        return new ShapeReplay(source, CompoundLayerSlabProfile.PrepareInteriorVertices(
            source.Vertices.Select(vertex => XY(vertex.Position)), edges, LengthTolerance));
    }

    private static Shape ReadShape(SlabShapeEditor editor)
    {
        var vertices = editor.SlabShapeVertices.Cast<SlabShapeVertex>().Select(x => new ShapeVertex(x.Position, x.VertexType)).ToArray();
        Require(vertices.Length >= 3, "Die Formbearbeitung enthält keine eindeutigen Formpunkte.");
        for (int i = 0; i < vertices.Length; i++)
            for (int j = 0; j < i; j++)
                Require(!SameXY(vertices[i].Position, vertices[j].Position), "Mehrdeutige XY-Positionen in der Formbearbeitung.");
        var creases = editor.SlabShapeCreases.Cast<SlabShapeCrease>().Select(x =>
        {
            var endpoints = x.EndPoints.Cast<SlabShapeVertex>().ToArray();
            var curve = x.Curve as Line;
            Require(endpoints.Length == 2 && curve is { IsBound: true } && x.CreaseType != SlabShapeCreaseType.Invalid,
                "Nicht lineare oder mehrdeutige Knicklinien werden nicht unterstützt.");
            return new ShapeCrease(endpoints[0].Position, endpoints[1].Position, curve!.GetEndPoint(0), curve.GetEndPoint(1), x.CreaseType);
        }).ToArray();
        return new Shape(vertices, creases);
    }

    private static void ReplayShape(Floor result, ShapeReplay replay, double shift, double nominalTop)
    {
        var doc = result.Document;
        var editor = result.GetSlabShapeEditor() ?? throw new LayerSeparationException("Die Deckenschicht lässt keine Formbearbeitung zu.");
        editor.Enable();
        doc.Regenerate();
        var initial = editor.SlabShapeVertices.Cast<SlabShapeVertex>().Select(x => x.Position).ToArray();
        var points = replay.InteriorVertices.Select(x => new XYZ(x.X, x.Y, nominalTop))
            .Where(x => !initial.Any(y => SameXY(x, y))).ToList();
        if (points.Count > 0) editor.AddPoints(points);
        doc.Regenerate();

        foreach (var crease in replay.Source.Creases.Where(x => x.Type == SlabShapeCreaseType.UserDrawn))
        {
            var alreadyDrawn = editor.SlabShapeCreases.Cast<SlabShapeCrease>().Any(existing =>
            {
                if (existing.CreaseType != SlabShapeCreaseType.UserDrawn) return false;
                var ends = existing.EndPoints.Cast<SlabShapeVertex>().Select(x => x.Position).ToArray();
                return ends.Length == 2 && ((SameXY(ends[0], crease.Start) && SameXY(ends[1], crease.End)) ||
                    (SameXY(ends[0], crease.End) && SameXY(ends[1], crease.Start)));
            });
            if (!alreadyDrawn)
            {
                editor.AddSplitLine(FindVertex(editor, crease.Start), FindVertex(editor, crease.End));
                doc.Regenerate();
            }
        }
        foreach (var vertex in replay.Source.Vertices)
        {
            var newVertex = FindVertex(editor, vertex.Position);
            double target = vertex.Position.Z + shift;
            if (!Nearly(newVertex.Position.Z, target)) editor.ModifySubElement(newVertex, target - nominalTop);
        }
        doc.Regenerate();
    }

    private static SlabShapeVertex FindVertex(SlabShapeEditor editor, XYZ position)
    {
        var matches = editor.SlabShapeVertices.Cast<SlabShapeVertex>().Where(x => SameXY(x.Position, position)).ToArray();
        Require(matches.Length == 1, "Ein Formpunkt konnte der Einzelschicht nicht eindeutig zugeordnet werden.");
        return matches[0];
    }

    private static bool SameShape(Shape first, Shape second, double shift)
    {
        var delta = XYZ.BasisZ.Multiply(shift);
        return MatchUnordered(first.Vertices, second.Vertices,
                (a, b) => a.Type == b.Type && SamePoint(a.Position + delta, b.Position)) &&
            MatchUnordered(first.Creases, second.Creases,
                (a, b) => a.Type == b.Type && SameSegment(a.Start + delta, a.End + delta, b.Start, b.End) &&
                    SameSegment(a.CurveStart + delta, a.CurveEnd + delta, b.CurveStart, b.CurveEnd));
    }
}
