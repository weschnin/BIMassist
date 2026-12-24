using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace BIMassist.Ava.Core;

public sealed record TakeoffValue(decimal? Number = null, string? Text = null, bool? Boolean = null)
{
    // Read-time evidence for optional identification text; never a replacement source/value.
    public string TextState { get; init; } = "";
}
public sealed record TakeoffElement(string Id, Func<ParameterSource, string, TakeoffValue> Read, string SourceIdentity = "")
{
    public string ElementUniqueId { get; init; } = "";
    public string FamilyName { get; init; } = "";
    public string TypeName { get; init; } = "";
    public string ElementClass { get; init; } = "";
    public string CategoryName { get; init; } = "";
}
internal enum TakeoffIssueKind { Input, Condition, Quantity }
internal enum TakeoffSkipKind { Unmarked, Unmapped, UnmetCondition }
public sealed record TakeoffIssue(string ElementId, string Message)
{
    internal TakeoffIssueKind Kind { get; init; }
}
public sealed record TakeoffSkip(string ElementId, string Message)
{
    internal TakeoffSkipKind Kind { get; init; }
}
public sealed record TakeoffLine(string LvItemId, decimal Value, string Unit, string Explanation, string ElementId = "",
    string? FormulaExpression = null, string? CalculationApproach = null,
    string FormulaWithParameters = "", string FormulaWithValues = "", string ElementUniqueId = "",
    string FamilyName = "", string TypeName = "")
{
    public Guid? MatchedRuleId { get; init; }
    public Guid? MatchedPositionId { get; init; }
}
/// <summary>Only successfully calculated rows are returned, ordered by input element, mapping, then position.
/// Unmarked and Unmapped count incomplete and unmatched BGK/type identifications, not read errors.</summary>
public sealed record TakeoffResult(IReadOnlyList<TakeoffLine> Rows, IReadOnlyList<TakeoffIssue> Errors,
    int Examined, int Unmarked, int Unmapped, IReadOnlyList<TakeoffSkip> Skipped)
{
    public int MatchedElements { get; init; }
    public int ConditionExcludedElements { get; init; }
    public int SkippedTotal { get; init; }
    public int MeasuredElements => Rows.Select(row => row.ElementId).Distinct(StringComparer.Ordinal).Count();
}

/// <summary>Read-only, decimal takeoff. Row-level errors do not invalidate independently measured rows.</summary>
public static class QuantityTakeoff
{
    private const int MaxSkipDetailLength = 600;
    private const int MaxSkipDetails = 100;
    public static TakeoffResult Calculate(AvaTemplate template, IEnumerable<TakeoffElement> elements,
        Action<TakeoffSkip>? observeFullSkip = null, Action<TakeoffIssue>? observeIssue = null) =>
        Calculate(template, elements, observeFullSkip, observeIssue, null, null, null);

    internal static TakeoffResult Calculate(AvaTemplate template, IEnumerable<TakeoffElement> elements,
        Action<TakeoffSkip>? observeFullSkip, Action<TakeoffIssue>? observeIssue,
        Action<TakeoffSkip>? observeUnmetRule, Action<TakeoffLine>? observeRow,
        Func<ParameterSource, string, TakeoffValue>? readCumulativeLvQuantity)
    {
        TemplateEditor.EnsureValid(template);
        if (template.Mappings.Count == 0) throw new InvalidDataException("At least one mapping is required for takeoff.");
        var lvById = template.EffectiveLvEntries.ToDictionary(lv => lv.Id, StringComparer.Ordinal);
        var rows = new List<TakeoffLine>();
        var errors = new List<TakeoffIssue>();
        var skipped = new List<TakeoffSkip>();
        int skippedTotal = 0, matchedElements = 0, conditionExcludedElements = 0;
        void Skip(TakeoffElement element, TakeoffSkipKind kind, string reason)
        {
            skippedTotal++;
            if (observeFullSkip == null && skipped.Count >= MaxSkipDetails) return;
            var message = $"Element {element.Id}: {reason}";
            observeFullSkip?.Invoke(new(element.Id, message) { Kind = kind });
            if (skipped.Count < MaxSkipDetails)
            {
                if (message.Length > MaxSkipDetailLength) message = message[..(MaxSkipDetailLength - 1)] + "…";
                skipped.Add(new(element.Id, message) { Kind = kind });
            }
        }
        void Issue(TakeoffIssue issue)
        {
            errors.Add(issue);
            observeIssue?.Invoke(issue);
        }
        var elementIds = new HashSet<string>(StringComparer.Ordinal);
        int examined = 0, unmarked = 0, unmapped = 0;
        foreach (var element in elements)
        {
            if (string.IsNullOrWhiteSpace(element.Id) || !elementIds.Add(element.Id))
                throw new InvalidDataException("Empty or duplicate element identifier: " + element.Id);
            examined++;
            var snapshot = new Dictionary<ReadKey, TakeoffValue>();
            var failedReads = new Dictionary<ReadKey, InvalidDataException>();
            TakeoffValue Read(ParameterSource source, string unit)
            {
                var key = new ReadKey(source.Kind, source.Scope, source.SharedGuid, source.Name, source.Spec, source.BuiltInId, source.LvItemId, unit);
                if (failedReads.TryGetValue(key, out var failure)) throw failure;
                if (!snapshot.TryGetValue(key, out var value))
                {
                    try
                    {
                        value = source.Kind == ParameterKind.CumulativeLvQuantity
                            ? readCumulativeLvQuantity?.Invoke(source, unit)
                                ?? throw new InvalidDataException("Kumulierte LV-Mengenquelle ist in diesem Lauf nicht verfügbar.")
                            : element.Read(source, unit);
                    }
                    catch (Exception ex) when (ex is InvalidDataException or OverflowException)
                    {
                        string input = source.Kind == ParameterKind.CumulativeLvQuantity
                            ? $"LV-Quelle [{source.Name}] (Leseneinheit: {unit})"
                            : $"Parameter {source}; requested unit '{unit}'";
                        failure = new InvalidDataException($"{input}: {ex.Message}", ex);
                        failedReads.Add(key, failure);
                        throw failure;
                    }
                    snapshot.Add(key, value);
                }
                return value;
            }
            string? bgk, type;
            TakeoffValue bgkValue, typeValue;
            try
            {
                bgkValue = Read(template.BgkIdentification, "");
                bgk = Identification(bgkValue, template.BgkIdentification);
                typeValue = Read(template.TypeIdentification, "");
                type = Identification(typeValue, template.TypeIdentification);
            }
            catch (Exception ex) when (ex is InvalidDataException or OverflowException)
            {
                Issue(new(element.Id, $"Element {element.Id}; Identification: {ex.Message}"));
                continue;
            }
            if (string.IsNullOrWhiteSpace(bgk) || string.IsNullOrWhiteSpace(type))
            {
                unmarked++; Skip(element, TakeoffSkipKind.Unmarked, $"BGK '{bgk}' / Typ '{type}' unvollständig. "
                    + $"BGK: {IdentificationState(bgkValue)}; Typ: {IdentificationState(typeValue)}; "
                    + $"Klasse: {element.ElementClass}; Kategorie: {element.CategoryName}; "
                    + $"Familie: {element.FamilyName}; Revit-Typ: {element.TypeName}; Quelle: {element.SourceIdentity}."); continue;
            }
            var rules = template.Mappings.Where(r => string.Equals(r.BgkKey, bgk, StringComparison.Ordinal)
                && string.Equals(r.TypeNumber, type, StringComparison.Ordinal)).ToList();
            if (rules.Count == 0)
            {
                // BIMassist's BGK assignment stores "<key> <description>" in Revit's
                // Assembly Code field. Resolve only an exact, unique catalog label;
                // do not accept arbitrary prefixes or trim/normalize model values.
                var catalogMatches = template.BgkCatalog.Entries
                    .Where(entry => string.Equals(bgk, entry.Key + " " + entry.Description, StringComparison.Ordinal))
                    .Select(entry => entry.Key).Distinct(StringComparer.Ordinal).Take(2).ToList();
                if (catalogMatches.Count == 1)
                    rules = template.Mappings.Where(r => string.Equals(r.BgkKey, catalogMatches[0], StringComparison.Ordinal)
                        && string.Equals(r.TypeNumber, type, StringComparison.Ordinal)).ToList();
            }
            if (rules.Count == 0) { unmapped++; Skip(element, TakeoffSkipKind.Unmapped, $"BGK '{bgk}' / Typ '{type}': keine exakte Zuordnung."); continue; }
            matchedElements++;
            var conditionReasons = new List<string>();
            int rowsBefore = rows.Count, errorsBefore = errors.Count;
            foreach (var rule in rules)
            {
                bool conditionFailed = false;
                var matches = new List<bool>(rule.Conditions.Count);
                var failedConditions = new List<string>();
                foreach (var condition in rule.Conditions)
                {
                    // Read every input, even after a match or read failure: missing OR/AND inputs are errors, not false.
                    try
                    {
                        if (condition.AllowCustomUnit && !UnitCatalog.Allows(condition.Source.Spec, condition.Unit))
                            throw new InvalidDataException($"Einheit '{condition.Unit}' für {condition.Source.Spec} in Revit nicht verifizierbar; einen Parameter mit physikalischer Spezifikation verwenden.");
                        var actual = Read(condition.Source, condition.AllowCustomUnit ? "1" : condition.Unit);
                        var matched = Matches(condition, actual);
                        matches.Add(matched);
                        if (!matched) failedConditions.Add($"{condition.Source.Name} {condition.Operator} "
                            + (condition.Operand == OperandKind.Numeric ? condition.Number.ToString(CultureInfo.InvariantCulture) + " " + condition.Unit
                                : condition.Operand == OperandKind.Text ? condition.Text : condition.Boolean.ToString())
                            + "; Modellwert " + (actual.Number is { } number
                                ? number.ToString(CultureInfo.InvariantCulture) + " " + condition.Unit
                                : actual.Text ?? actual.Boolean?.ToString() ?? "leer"));
                    }
                    catch (Exception ex) when (ex is InvalidDataException or OverflowException)
                    {
                        Issue(new(element.Id, $"Element {element.Id}; {RuleContext(lvById, rule, maxPositions: observeUnmetRule == null ? 6 : int.MaxValue)}; Condition {condition}:\n{ex.Message}") { Kind = TakeoffIssueKind.Condition });
                        matches.Add(false);
                        conditionFailed = true;
                    }
                }
                bool applies = !conditionFailed && MatchesConditionExpression(rule.Conditions, matches);
                if (!applies)
                {
                    if (!conditionFailed)
                    {
                        conditionReasons.Add($"{RuleContext(lvById, rule)}: " + string.Join("; ", failedConditions.Take(4)));
                        observeUnmetRule?.Invoke(new(element.Id, $"Element {element.Id}; {RuleContext(lvById, rule, maxPositions: int.MaxValue)}: "
                            + string.Join("; ", failedConditions)) { Kind = TakeoffSkipKind.UnmetCondition });
                    }
                    continue;
                }
                // Matching rules and sibling positions are intentionally independent and additive.
                foreach (var position in rule.Positions)
                {
                    try
                    {
                        if (!lvById.TryGetValue(position.LvItemId, out var lv))
                            throw new InvalidDataException("Die zugeordnete LV-Ergänzung ist nicht eingeordnet.");
                        var line = CalculateLine(element.Id, element.SourceIdentity, rule.Id, position, lv.Unit, Read,
                            element.ElementUniqueId, element.FamilyName, element.TypeName) with
                        { MatchedRuleId = rule.Id, MatchedPositionId = position.Id };
                        rows.Add(line);
                        observeRow?.Invoke(line);
                    }
                    catch (Exception ex) when (ex is InvalidDataException or OverflowException)
                    {
                        Issue(new(element.Id, $"Element {element.Id}; {RuleContext(lvById, rule, position)}; Position {position.Id}:\n{ex.Message}") { Kind = TakeoffIssueKind.Quantity });
                    }
                }
            }
            if (rows.Count == rowsBefore && errors.Count == errorsBefore && conditionReasons.Count > 0)
            {
                conditionExcludedElements++;
                Skip(element, TakeoffSkipKind.UnmetCondition, $"BGK '{bgk}' / Typ '{type}' zugeordnet, aber keine Bedingung erfüllt. "
                    + string.Join(" | ", conditionReasons.Take(3)));
            }
        }
        return new(rows.AsReadOnly(), errors.AsReadOnly(), examined, unmarked, unmapped, skipped.AsReadOnly())
            { MatchedElements = matchedElements, SkippedTotal = skippedTotal, ConditionExcludedElements = conditionExcludedElements };
    }

    internal static bool MatchesConditionExpression(IReadOnlyList<RuleCondition> conditions, IReadOnlyList<bool> matches)
    {
        if (conditions.Count != matches.Count) throw new ArgumentException("Every condition needs exactly one evaluated result.");
        if (conditions.Count == 0) return true;
        bool anyGroup = false;
        bool currentAndGroup = matches[0];
        for (int index = 1; index < conditions.Count; index++)
        {
            if (conditions[index].JoinWithPrevious == ConditionJoin.Or)
            {
                anyGroup |= currentAndGroup;
                currentAndGroup = matches[index];
            }
            else currentAndGroup &= matches[index];
        }
        return anyGroup | currentAndGroup;
    }

    private static string RuleContext(IReadOnlyDictionary<string, LvEntry> lvById, MappingRule rule, MappingPosition? position = null, int maxPositions = 6)
    {
        var ids = (position == null ? rule.Positions : new[] { position }.AsEnumerable())
            .Select(p => p.LvItemId).Distinct(StringComparer.Ordinal).ToList();
        var ordinals = ids.Take(maxPositions).Select(id => lvById.TryGetValue(id, out var lv) ? lv.Ordinal : "nicht eingeordnet (" + id + ")");
        return $"BGK {rule.BgkKey} / Typ {rule.TypeNumber}; LV {string.Join(", ", ordinals)}"
            + (ids.Count > maxPositions ? $" (+{ids.Count - maxPositions} weitere)" : "") + $"; Rule {rule.Id}";
    }

    private static TakeoffLine CalculateLine(string elementId, string sourceIdentity, Guid ruleId, MappingPosition position, string lvUnit,
        Func<ParameterSource, string, TakeoffValue> read, string elementUniqueId, string familyName, string typeName)
    {
        var quantity = position.Quantity ?? throw new InvalidDataException("Quantity is not defined.");
        decimal value;
        string expression;
        string? formulaExpression = null, calculationApproach = null;
        string formulaWithParameters, formulaWithValues;
        if (quantity.Kind == QuantityKind.Formula)
        {
            var values = new Dictionary<string, (decimal Value, string Unit, string Spec)>(StringComparer.Ordinal);
            var inputs = new List<string>();
            foreach (var variable in quantity.Variables)
            {
                var input = decimal.Round(Numeric(read(variable.Source, variable.Unit), variable.Source),
                    3, MidpointRounding.AwayFromZero);
                values.Add(variable.Name, (input, variable.Unit, variable.Source.Spec));
                inputs.Add($"{variable.Name}={input.ToString(CultureInfo.InvariantCulture)} {variable.Unit} [Quelle: {variable.Source}]");
            }
            var cumulativeInputs = quantity.Variables.Where(variable => variable.Source.Kind == ParameterKind.CumulativeLvQuantity)
                .Select(variable => variable.Name).ToHashSet(StringComparer.Ordinal);
            value = QuantityFormula.EvaluateWithUnits(quantity.Expression, values, quantity.Unit, cumulativeInputs);
            expression = quantity.Expression + " (" + string.Join("; ", inputs) + ")";
            formulaExpression = quantity.Expression;
            calculationApproach = QuantityFormula.CreateReb91Approach(quantity.Expression, values, quantity.Unit, lvUnit, cumulativeInputs);
            formulaWithParameters = quantity.Expression;
            formulaWithValues = quantity.Expression + " ⇒ " + calculationApproach
                + (values.Count == 0 ? "" : " [" + string.Join("; ", values.Select(pair =>
                    pair.Key + "=" + pair.Value.Value.ToString(CultureInfo.GetCultureInfo("de-DE")) + "[" + pair.Value.Unit + "]")) + "]");
        }
        else
        {
            if (quantity.Kind == QuantityKind.Parameter && quantity.AllowCustomUnit
                && quantity.Source!.Spec is not ("NUMBER" or "INTEGER"))
                throw new InvalidDataException("Eine manuell interpretierte Einheit ist nur für direkte NUMBER/INTEGER-Parameter zulässig.");
            value = quantity.Kind == QuantityKind.Constant ? quantity.ConstantValue!.Value
                : Numeric(read(quantity.Source!, quantity.AllowCustomUnit ? "1" : quantity.Unit), quantity.Source!);
            expression = quantity.Kind == QuantityKind.Constant ? "constant" : quantity.Source!.ToString()
                + (quantity.AllowCustomUnit ? "; explizit manuelle Einheit, Rohwert ohne Umrechnung" : "");
            formulaWithParameters = quantity.Kind == QuantityKind.Constant
                ? quantity.ConstantValue!.Value.ToString(CultureInfo.InvariantCulture)
                : quantity.Source!.Name;
            formulaWithValues = value.ToString(CultureInfo.InvariantCulture) + " " + quantity.Unit;
        }
        var sourceValue = value;
        if (quantity.AllowCustomUnit)
        {
            if (!string.Equals(quantity.Unit, lvUnit, StringComparison.Ordinal))
                throw new InvalidDataException($"Manuell deklarierte Einheit '{quantity.Unit}' kann nicht in die LV-Einheit '{lvUnit}' umgerechnet werden. Die Zahl bleibt unverändert; Quell- und LV-Einheit müssen exakt übereinstimmen.");
        }
        else value = UnitCatalog.Convert(value, quantity.Unit, lvUnit);
        if (quantity.Kind != QuantityKind.Formula && !string.Equals(quantity.Unit, lvUnit, StringComparison.Ordinal))
            formulaWithValues += " → " + value.ToString(CultureInfo.InvariantCulture) + " " + lvUnit;
        return new(position.LvItemId, value, lvUnit,
            $"Element {elementId}; " + (string.IsNullOrEmpty(sourceIdentity) ? "" : sourceIdentity + "; ") +
            $"Rule {ruleId}; Position {position.Id}; {expression} = {sourceValue.ToString(CultureInfo.InvariantCulture)} {quantity.Unit}"
            + (quantity.AllowCustomUnit ? " (Rohwert ohne Umrechnung; Einheit manuell deklariert)" : "")
            + (quantity.Unit == lvUnit ? "" : $" → {value.ToString(CultureInfo.InvariantCulture)} {lvUnit} (LV-Einheit)"), elementId,
            formulaExpression, calculationApproach, formulaWithParameters, formulaWithValues, elementUniqueId, familyName, typeName);
    }

    private readonly record struct ReadKey(ParameterKind Kind, ParameterScope Scope, Guid SharedGuid,
        string Name, string Spec, string BuiltInId, string LvItemId, string Unit);

    private static string IdentificationState(TakeoffValue value) => value.TextState.Length > 0 ? value.TextState
        : value.Text == null ? "Wert nicht geliefert (Parameterzustand unbekannt)"
        : string.IsNullOrWhiteSpace(value.Text) ? "vorhanden, aber leer" : "Wert vorhanden";

    private static string? Identification(TakeoffValue value, ParameterSource source)
    {
        if (value.Number != null || value.Boolean != null)
            throw new InvalidDataException($"Identification {source}: expected text.");
        return value.Text;
    }

    private static decimal Numeric(TakeoffValue value, ParameterSource source)
    {
        if (value.Number is not { } number || value.Text != null || value.Boolean != null)
            throw new InvalidDataException($"Parameter {source}: expected a numeric value; missing or mismatched input.");
        if (source.Spec == "INTEGER" && decimal.Truncate(number) != number)
            throw new InvalidDataException($"Parameter {source}: INTEGER requires an integral value.");
        return number;
    }

    private static string Text(TakeoffValue value, ParameterSource source)
    {
        if (value.Text is not { } text || value.Number != null || value.Boolean != null)
            throw new InvalidDataException($"Parameter {source}: expected a text value; missing or mismatched input.");
        return text;
    }

    private static bool Boolean(TakeoffValue value, ParameterSource source)
    {
        if (value.Boolean is not { } boolean || value.Number != null || value.Text != null)
            throw new InvalidDataException($"Parameter {source}: expected a boolean value; missing or mismatched input.");
        return boolean;
    }

    private static bool Matches(RuleCondition condition, TakeoffValue actual)
    {
        int comparison = condition.Operand switch
        {
            OperandKind.Numeric => condition.Operator is ConditionOperator.Equal or ConditionOperator.NotEqual
                ? ConditionNumberComparison.Compare(Numeric(actual, condition.Source), condition.Number, condition.Source.Spec)
                : Numeric(actual, condition.Source).CompareTo(condition.Number),
            OperandKind.Text => string.Compare(Text(actual, condition.Source), condition.Text, StringComparison.Ordinal),
            OperandKind.Boolean => Boolean(actual, condition.Source).CompareTo(condition.Boolean),
            _ => throw new InvalidDataException("Unsupported condition operand.")
        };
        return condition.Operator switch
        {
            ConditionOperator.Equal => comparison == 0,
            ConditionOperator.NotEqual => comparison != 0,
            ConditionOperator.Greater => comparison > 0,
            ConditionOperator.GreaterOrEqual => comparison >= 0,
            ConditionOperator.Less => comparison < 0,
            ConditionOperator.LessOrEqual => comparison <= 0,
            _ => throw new InvalidDataException("Unsupported condition operator.")
        };
    }
}
