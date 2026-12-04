namespace BIMassist.Core;

internal static class CompoundLayerSlabProfile
{
    internal readonly record struct Point(double X, double Y);
    internal readonly record struct Edge(Point Start, Point End);
    internal enum Location { SketchVertex, Boundary, Interior, Outside }

    internal static Point[] PrepareInteriorVertices(IEnumerable<Point> vertices, IReadOnlyList<Edge> edges, double tolerance)
    {
        var interior = new List<Point>();
        foreach (var vertex in vertices)
        {
            switch (Locate(vertex, edges, tolerance))
            {
                case Location.SketchVertex:
                    // The new sketch supplies its own corner vertices; AddPoints is interior-only.
                    break;
                case Location.Interior:
                    interior.Add(vertex);
                    break;
                case Location.Boundary:
                    throw new LayerSeparationException("Zusätzliche Formpunkte auf Außenkanten oder Öffnungskanten der Deckenskizze (z. B. Endpunkte von Knicklinien) werden nicht unterstützt.");
                default:
                    throw new LayerSeparationException("Formpunkte außerhalb der Deckenfläche oder innerhalb einer Öffnung werden nicht unterstützt.");
            }
        }
        return interior.ToArray();
    }

    // The caller supplies straight, closed, nonintersecting horizontal sketch loops.
    internal static Location Locate(Point point, IReadOnlyList<Edge> edges, double tolerance)
    {
        bool onBoundary = false;
        bool inside = false;
        foreach (var (a, b) in edges)
        {
            double x = point.X - a.X, y = point.Y - a.Y;
            // Same XY tolerance as replay's vertex lookup. Sketch endpoints take priority over edges.
            if ((Math.Abs(x) <= tolerance && Math.Abs(y) <= tolerance) ||
                (Math.Abs(point.X - b.X) <= tolerance && Math.Abs(point.Y - b.Y) <= tolerance))
                return Location.SketchVertex;

            double dx = b.X - a.X, dy = b.Y - a.Y;
            double lengthSquared = dx * dx + dy * dy;
            if (lengthSquared > 0)
            {
                double t = Math.Clamp((x * dx + y * dy) / lengthSquared, 0, 1);
                double offsetX = x - t * dx, offsetY = y - t * dy;
                onBoundary |= offsetX * offsetX + offsetY * offsetY <= tolerance * tolerance;
            }

            // Even/odd ray crossing over all loops treats holes the same regardless of winding.
            if ((a.Y > point.Y) != (b.Y > point.Y) && x < (y / dy) * dx)
                inside = !inside;
        }
        return onBoundary ? Location.Boundary : inside ? Location.Interior : Location.Outside;
    }
}