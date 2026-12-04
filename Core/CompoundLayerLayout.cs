namespace BIMassist.Core;

internal enum LayerShape { FollowsTop, Variable, FlatBelowVariable }

internal readonly record struct LayerBand(double Depth, double Width, LayerShape Shape)
{
    public double CenterDepth => Depth + Width / 2;

    // For a variable layer this is its unedited top datum, not its final upper surface.
    public double FloorTop(double nominalTop, double actualBottom, double totalWidth) =>
        Shape == LayerShape.FollowsTop ? nominalTop - Depth : actualBottom + (totalWidth - Depth);
}

internal sealed class CompoundLayerLayout
{
    private readonly LayerBand[] bands;
    public double TotalWidth { get; }
    public int Count => bands.Length;
    public LayerBand this[int index] => bands[index];

    private CompoundLayerLayout(LayerBand[] bands, double width) => (this.bands, TotalWidth) = (bands, width);

    public static CompoundLayerLayout Create(IReadOnlyList<double> widths, int variableIndex)
    {
        if (widths.Count < 2 || variableIndex < -1 || variableIndex >= widths.Count)
            throw new ArgumentException("Ungültiger mehrschichtiger Aufbau.");

        var bands = new LayerBand[widths.Count];
        double depth = 0;
        for (int i = 0; i < widths.Count; ++i)
        {
            double width = widths[i];
            if (!double.IsFinite(width) || width <= 0 || !double.IsFinite(depth + width) || depth + width <= depth)
                throw new ArgumentException("Jede Schicht muss eine endliche, positive Dicke haben.");
            var shape = i == variableIndex ? LayerShape.Variable :
                variableIndex >= 0 && i > variableIndex ? LayerShape.FlatBelowVariable : LayerShape.FollowsTop;
            bands[i] = new LayerBand(depth, width, shape);
            depth += width;
        }

        return new CompoundLayerLayout(bands, depth);
    }
}

internal static class LayerCommitPolicy
{
    public static bool IsCreationOnly(IReadOnlySet<long> added, IEnumerable<long> expected,
        IEnumerable<long> modified, IEnumerable<long> deleted) =>
        expected.All(added.Contains) && modified.All(added.Contains) && !deleted.Any();
}