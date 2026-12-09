namespace BIMassist.Ava.Core;

// The command-window harness tests presentation and callback wiring, not price math.
internal sealed class LvEntry
{
    internal string Id { get; init; } = "";
    internal string Unit { get; init; } = "";
    internal decimal? UnitPrice { get; init; }
}

internal sealed class AvaTemplate
{
    internal IReadOnlyList<LvEntry> EffectiveLvEntries { get; init; } = [];
}

internal sealed record AvaPriceSummary(decimal Net, decimal? Gross, int MissingPriceRows, int UnknownVatRows);

internal static class TemplateJson
{
    internal static AvaTemplate Deserialize(string _) => new();
}

internal static class AvaPricing
{
    internal static AvaPriceSummary Calculate(AvaTemplate _, IEnumerable<(string ItemId, string Unit, decimal Quantity)> __)
        => new(0m, 0m, 0, 0);
    internal static AvaPriceSummary CalculateAtVatRate(AvaTemplate _, IEnumerable<(string ItemId, string Unit, decimal Quantity)> __, decimal vatPercent)
        => new(0m, 0m, 0, 0);
}
