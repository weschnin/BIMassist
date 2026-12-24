namespace BIMassist.Ava.Core;

/// <summary>Explicit template units; Revit internal-unit conversion happens in the Revit reader.</summary>
public static class UnitCatalog
{
    private static readonly Dictionary<string, string[]> Units = new(StringComparer.Ordinal)
    {
        ["LENGTH"] = ["mm", "cm", "m", "km"], ["AREA"] = ["mm2", "cm2", "m2", "m²"],
        ["VOLUME"] = ["cm3", "m3", "m³"], ["ANGLE"] = ["deg", "rad"],
        ["NUMBER"] = ["1", "St", "psch"], ["INTEGER"] = ["1", "St", "psch"],
        ["MASS_DENSITY"] = ["kg/m3", "kg/m³", "t/m3", "t/m³"]
    };
    // Mass units are available to formula results/literals, not a new readable Revit parameter spec.
    public static IReadOnlyList<string> AllUnits => Units.Values.SelectMany(units => units).Append("kg").Append("t").Distinct(StringComparer.Ordinal).ToArray();
    public static IReadOnlyList<string> ForSpec(string spec) => Units.TryGetValue(spec, out var units) ? units : [];
    public static IReadOnlyList<string> ForQuantitySpec(string spec) => ForSpec(spec);
    public static IReadOnlyList<string> ForFormulaInputSpec(string spec) => spec is "NUMBER" or "INTEGER" ? ["1"] : ForSpec(spec);
    public static string? SpecForUnit(string unit) => Units.FirstOrDefault(pair => pair.Value.Contains(unit, StringComparer.Ordinal)).Key;
    public static bool AllowsFormulaInput(string spec, string unit) => ForFormulaInputSpec(spec).Contains(unit, StringComparer.Ordinal);
    public static bool Allows(string spec, string unit) => ForSpec(spec).Contains(unit, StringComparer.Ordinal);
    public static bool AllowsQuantityUnit(string spec, string unit, bool allowCustomUnit) => allowCustomUnit
        ? (spec is "INTEGER" or "NUMBER") && !string.IsNullOrWhiteSpace(unit)
        : Allows(spec, unit);
    // Only explicit, published spellings are accepted; source text itself is never rewritten.
    internal static string? BaseUnit(string unit) => unit switch
    {
        "mm" or "cm" or "m" or "km" => "m",
        "mm2" or "cm2" or "m2" or "m²" => "m2",
        "cm3" or "m3" or "m³" => "m3",
        "deg" or "rad" => "rad",
        "kg" or "t" => "kg",
        "kg/m3" or "kg/m³" or "t/m3" or "t/m³" => "kg/m3",
        "St" or "psch" or "1" => unit,
        _ => null
    };
    public static bool Compatible(string sourceUnit, string targetUnit) =>
        BaseUnit(sourceUnit) is { } sourceBase && sourceBase == BaseUnit(targetUnit);
    public static decimal Convert(decimal value, string sourceUnit, string targetUnit)
    {
        if (sourceUnit == targetUnit) return value;
        if (!Compatible(sourceUnit, targetUnit))
            throw new System.IO.InvalidDataException($"Einheit '{sourceUnit}' ist nach '{targetUnit}' nicht umrechenbar; keine Zahl unter falscher LV-Einheit ausgeben.");
        static decimal ToBase(string unit) => unit switch
        {
            "mm" => 0.001m, "cm" => 0.01m, "m" => 1m, "km" => 1000m,
            "mm2" => 0.000001m, "cm2" => 0.0001m, "m2" or "m²" => 1m,
            "cm3" => 0.000001m, "m3" or "m³" => 1m,
            "deg" => 0.0174532925199432957692369077m, "rad" => 1m,
            "kg" or "kg/m3" or "kg/m³" or "St" or "psch" or "1" => 1m,
            "t" or "t/m3" or "t/m³" => 1000m,
            _ => throw new System.IO.InvalidDataException("Unbekannte Einheit: " + unit)
        };
        try { return checked(value * ToBase(sourceUnit) / ToBase(targetUnit)); }
        catch (OverflowException ex) { throw new System.IO.InvalidDataException("Einheitenumrechnung überschreitet den Zahlenbereich.", ex); }
    }
}
