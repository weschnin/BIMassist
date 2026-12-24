using System.Text.Json.Serialization;

namespace BIMassist.Ava.Core;

public enum ParameterKind { SharedGuid, LocalFamily, BuiltIn, ByName, CumulativeLvQuantity }
public enum ParameterScope { Instance, Type }
public enum ConditionOperator { Equal, NotEqual, Greater, GreaterOrEqual, Less, LessOrEqual }
public enum ConditionJoin { And, Or }
public enum OperandKind { Numeric, Boolean, Text }
public enum QuantityKind { Parameter, Constant, Formula }
public sealed record AvaParameterCandidate(string Identity, string Description, TakeoffValue Value);

public sealed class ParameterSource
{
    [JsonRequired] public ParameterKind Kind { get; set; } = ParameterKind.SharedGuid;
    [JsonRequired] public Guid SharedGuid { get; set; }
    [JsonRequired] public string Name { get; set; } = "";
    [JsonRequired] public string Spec { get; set; } = "TEXT";
    [JsonRequired] public ParameterScope Scope { get; set; } = ParameterScope.Type;
    [JsonRequired] public string BuiltInId { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string LvItemId { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string LvUnit { get; set; } = "";
    internal string ScopedName => $"{Name} ({Scope switch
    {
        ParameterScope.Instance => "Instanz",
        ParameterScope.Type => "Typ",
        _ => "unbekannte Geltung"
    }})";
    public override string ToString() => $"{Name} | {Spec} | {Scope} | " + (Kind switch
    {
        ParameterKind.SharedGuid => SharedGuid.ToString(), ParameterKind.BuiltIn => BuiltInId,
        ParameterKind.LocalFamily => "Parametername (Familie/Systemfamilie/gemeinsam)",
        ParameterKind.ByName => "Parametername (Familie/Systemfamilie/gemeinsam)",
        ParameterKind.CumulativeLvQuantity => "kumulierte LV-Menge [" + LvItemId + "]",
        _ => "unbekannte Quelle"
    });
}
public sealed class RuleCondition
{
    // Older templates did not assign condition identities. Preserve their wire shape until edited.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid Id { get; set; }
    [JsonRequired] public ParameterSource Source { get; set; } = new();
    [JsonRequired] public ConditionOperator Operator { get; set; }
    [JsonRequired] public OperandKind Operand { get; set; }
    [JsonRequired] public decimal Number { get; set; }
    [JsonRequired] public bool Boolean { get; set; }
    [JsonRequired] public string Text { get; set; } = "";
    [JsonRequired] public string Unit { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowCustomUnit { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ConditionJoin JoinWithPrevious { get; set; }
    public override string ToString() => ToScopedString();
    internal string ToScopedString() => Describe(Source.ScopedName);
    private string Describe(string sourceLabel) => (JoinWithPrevious == ConditionJoin.Or ? "ODER: " : "UND: ") +
        $"{sourceLabel} {Operator} " + (Operand == OperandKind.Numeric ? Number.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + Unit
            + (AllowCustomUnit ? " (manuell, Rohwert ohne Umrechnung)" : "") : Operand == OperandKind.Boolean ? Boolean.ToString() : Text);
}
internal static class ConditionNumberComparison
{
    // Only absorb floating-point conversion noise in the explicitly declared unit.
    private const decimal ConversionNoise = 0.000000001m;

    internal static decimal EqualityTolerance(string spec) => spec is "LENGTH" or "ANGLE" ? ConversionNoise : 0m;

    internal static int Compare(decimal actual, decimal expected, string spec)
    {
        int comparison = actual.CompareTo(expected);
        var tolerance = EqualityTolerance(spec);
        if (comparison == 0 || tolerance == 0) return comparison;
        try { return Math.Abs(actual - expected) <= tolerance ? 0 : comparison; }
        catch (OverflowException) { return comparison; }
    }
}
public sealed class FormulaVariable
{
    [JsonRequired] public string Name { get; set; } = "";
    [JsonRequired] public ParameterSource Source { get; set; } = new();
    [JsonRequired] public string Unit { get; set; } = "";
}
public sealed class QuantitySource
{
    [JsonRequired] public QuantityKind Kind { get; set; } = QuantityKind.Parameter;
    [JsonRequired] public ParameterSource? Source { get; set; } = new();
    [JsonRequired] public decimal? ConstantValue { get; set; } = null;
    [JsonRequired] public string Unit { get; set; } = "";
    [JsonRequired] public string Expression { get; set; } = "";
    [JsonRequired] public List<FormulaVariable> Variables { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowCustomUnit { get; set; }
    public override string ToString() => Kind == QuantityKind.Constant
        ? $"Konstante {ConstantValue?.ToString(System.Globalization.CultureInfo.GetCultureInfo("de-DE")) ?? "nicht definiert"} {Unit} je passendem Element"
        : Kind == QuantityKind.Formula ? $"Formel {Expression} → {Unit}"
        : Source is { } source ? $"{source} | {Unit}" + (AllowCustomUnit ? " | manuelle Einheit, ohne Umrechnung" : "") : "nicht definiert";
}
public sealed class MappingPosition
{
    [JsonRequired] public Guid Id { get; set; } = Guid.NewGuid();
    [JsonRequired] public string LvItemId { get; set; } = "";
    [JsonRequired] public QuantitySource? Quantity { get; set; }
    public override string ToString() => $"{LvItemId} | Menge: {Quantity?.ToString() ?? "nicht definiert"}";
}
public sealed class MappingRule
{
    [JsonRequired] public Guid Id { get; set; } = Guid.NewGuid();
    [JsonRequired] public string BgkKey { get; set; } = "";
    [JsonRequired] public string TypeNumber { get; set; } = "";
    [JsonRequired] public List<RuleCondition> Conditions { get; set; } = [];
    [JsonRequired] public List<MappingPosition> Positions { get; set; } = [];
    public override string ToString() => $"{BgkKey} / {TypeNumber} | Bedingungen: {Conditions?.Count ?? 0} | Positionen: {string.Join("; ", Positions ?? [])}";
}
public sealed record LvTitleAnchor(string BoqId, string CategoryId, List<string> NumberParts)
{
    [JsonIgnore] internal string Key => BoqId + "\0" + CategoryId + "\0" + string.Join(".", NumberParts);
}

/// <summary>Project LV category with its own stable ID and exact parent anchor.</summary>
public sealed record LvProjectTitle(string Id, LvTitleAnchor Parent, string Number, string Text)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsUnresolved { get; init; }
    [JsonIgnore] public LvTitleAnchor Anchor => new(Parent.BoqId, Id, [.. Parent.NumberParts, Number]);
}

/// <summary>Project-local metadata; never part of the imported source stamp or entries.</summary>
public sealed record LvSupplement(string Id, LvTitleAnchor Title, string AfterSourceItemId,
    string Number, string Text, string Unit, string Description)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? UnitPrice { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsUnresolved { get; init; }
    public LvEntry ToEntry()
    {
        List<string> parts = [.. Title.NumberParts, .. Number.Split('.')];
        return new(Id, Title.BoqId, parts, string.Join(".", parts), Text, Description, Unit) { UnitPrice = UnitPrice };
    }
}

/// <summary>Portable source-bound price only. Never replaces master metadata or units.</summary>
public sealed record LvPriceOverride(string SourceSha256, string BoqId, string LvItemId, decimal UnitPrice);

public sealed class AvaTemplate
{
    [JsonRequired] public int SchemaVersion { get; set; } = 3;
    [JsonRequired] public Guid ProfileId { get; set; } = Guid.NewGuid();
    [JsonRequired] public string Name { get; set; } = "Neue AVA-Vorlage";
    [JsonRequired] public string Version { get; set; } = "1.0";
    // Independent scope is deliberately NOT inferred from existing identification values.
    [JsonRequired] public string ReviewScope { get; set; } = "";
    [JsonRequired] public ParameterSource BgkIdentification { get; set; } = new() { Kind = ParameterKind.BuiltIn, Name = "Baugruppenkennzeichen", BuiltInId = "ASSEMBLY_CODE", Spec = "TEXT", Scope = ParameterScope.Type };
    [JsonRequired] public ParameterSource TypeIdentification { get; set; } = new() { Kind = ParameterKind.BuiltIn, Name = "Typnummer", BuiltInId = "ALL_MODEL_TYPE_COMMENTS", Spec = "TEXT", Scope = ParameterScope.Type };
    [JsonRequired] public Catalog<BgkEntry> BgkCatalog { get; set; } = new(new("", "", ""), []);
    [JsonRequired] public Catalog<LvEntry> LvCatalog { get; set; } = new(new("", "", ""), []);
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<LvSupplement>? LvSupplements { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<LvProjectTitle>? LvProjectTitles { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<LvPriceOverride>? LvPriceOverrides { get; set; }
    [JsonIgnore] public IReadOnlyList<LvEntry> EffectiveLvEntries => AvaPricing.WithEffectivePrices(this, LvSourceLayout.EffectiveEntries(this));
    [JsonRequired] public Catalog<SharedParameter> ParameterCatalog { get; set; } = new(new("", "", ""), []);
    [JsonRequired] public List<MappingRule> Mappings { get; set; } = [];
    // View metadata only: hiding unused mapping branches must never modify the catalog or takeoff rules.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? HiddenMappingGroups { get; set; }
}
