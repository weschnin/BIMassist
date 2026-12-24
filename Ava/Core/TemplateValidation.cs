namespace BIMassist.Ava.Core;

public enum DiagnosticSeverity { Warning, Error }
public sealed record Diagnostic(DiagnosticSeverity Severity, string Code, string Path, string Message)
{
    public string SeverityLabel => Severity == DiagnosticSeverity.Error ? "Fehler" : "Warnung";
    public string Summary { get; init; } = Message;
    internal Guid? FirstRuleId { get; init; }
    internal Guid? SecondRuleId { get; init; }
    public override string ToString() => $"{(Severity == DiagnosticSeverity.Error ? "Fehler" : "Hinweis")} [{Code}] {Path}: {Message}";
}

public static class TemplateValidator
{
    public static IReadOnlyList<Diagnostic> Validate(AvaTemplate template) => Validate(template, null);

    internal static IReadOnlyList<Diagnostic> Validate(AvaTemplate template, Type? builtInEnumType)
    {
        var result = new List<Diagnostic>();
        void Error(string code, string path, string message) => result.Add(new(DiagnosticSeverity.Error, code, path, message));
        void Warn(string code, string path, string message) => result.Add(new(DiagnosticSeverity.Warning, code, path, message));
        void Unique(IEnumerable<string> values, string path)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in values) if (string.IsNullOrWhiteSpace(value) || !seen.Add(value)) Error("DUPLICATE_KEY", path, "Leerer oder doppelter Schlüssel: " + value);
        }
        void Source(ParameterSource source, string path)
        {
            if (!Enum.IsDefined(source.Kind) || !Enum.IsDefined(source.Scope)) Error("PARAMETER_SOURCE", path, "Unbekannte Quelle oder Geltung.");
            if (string.IsNullOrWhiteSpace(source.Name) || string.IsNullOrWhiteSpace(source.Spec)) Error("PARAMETER_SOURCE", path, "Name und Spezifikation sind erforderlich.");
            if (source.Kind == ParameterKind.CumulativeLvQuantity)
            {
                var lv = template.EffectiveLvEntries.FirstOrDefault(entry => entry.Id == source.LvItemId);
                if (string.IsNullOrWhiteSpace(source.LvItemId) || lv == null)
                    Error("LV_QUANTITY_SOURCE", path, "Die referenzierte LV-Position für die kumulierte Menge fehlt.");
                else if (UnitCatalog.SpecForUnit(lv.Unit) != source.Spec || lv.Unit != source.LvUnit)
                    Error("LV_QUANTITY_SOURCE", path, "Die Spezifikation der kumulierten LV-Position passt nicht zur gespeicherten Einheit.");
                if (source.SharedGuid != Guid.Empty || source.BuiltInId.Length > 0)
                    Error("LV_QUANTITY_SOURCE", path, "Eine kumulierte LV-Menge darf keine GUID- oder BuiltIn-Quelle enthalten.");
                return;
            }
            if (source.Kind == ParameterKind.SharedGuid)
            {
                var definition = template.ParameterCatalog.Entries.FirstOrDefault(p => p.Guid == source.SharedGuid);
                if (source.SharedGuid == Guid.Empty || definition == null) Error("PARAMETER_REFERENCE", path, "GUID nicht im Parameterkatalog: " + source.SharedGuid);
                else
                {
                    if (definition.Spec != source.Spec) Error("PARAMETER_SPEC", path, "Spezifikation weicht von der GUID-Definition ab.");
                    if (definition.Name != source.Name) Error("PARAMETER_NAME", path, "Name weicht von der GUID-Definition ab; kein Namens-Fallback.");
                }
                if (source.BuiltInId.Length > 0) Error("PARAMETER_SOURCE", path, "Gemeinsame Quelle darf keine BuiltIn-ID enthalten.");
            }
            else
            {
                if (source.SharedGuid != Guid.Empty) Error("PARAMETER_SOURCE", path, "Namens- / BuiltIn-Quelle darf keine gemeinsame GUID enthalten.");
                if (source.Kind == ParameterKind.BuiltIn)
                {
                    if (!BuiltInParameterCatalog.IsValid(source.BuiltInId, builtInEnumType))
                        Error("BUILTIN_SOURCE", path, "Unbekannte BuiltIn-Kennung: " + source.BuiltInId);
                    if (!BuiltInParameterCatalog.Specifications.Contains(source.Spec, StringComparer.Ordinal))
                        Error("BUILTIN_SOURCE", path, "Nicht unterstützte Spezifikation für BuiltIn-Kennung: " + source.Spec);
                    if (BuiltInParameterCatalog.TryGetKnownPolicy(source.BuiltInId, out var expectedSpec, out var expectedScope))
                    {
                        if (source.Scope != expectedScope || source.Spec != expectedSpec)
                            Error("BUILTIN_SOURCE", path, $"{source.BuiltInId} erfordert {expectedSpec} an {expectedScope}.");
                    }
                    else if (BuiltInParameterCatalog.IsValid(source.BuiltInId, builtInEnumType))
                        Warn("BUILTIN_POLICY_UNVERIFIED", path, "Für diese BuiltIn-Kennung sind Spezifikation und Geltung nicht vorab hinterlegt. Die Mengenermittlung prüft die tatsächliche Spezifikation und Verfügbarkeit im gewählten Instanz-/Typbereich; ob dieser Bereich der fachlich beabsichtigten Revit-Geltung entspricht, ist damit nicht bestätigt.");
                }
                else if (source.BuiltInId.Length > 0) Error("PARAMETER_SOURCE", path, "Namensquelle darf keine BuiltIn-ID enthalten.");
            }
        }
        if (template.SchemaVersion != 3 || template.ProfileId == Guid.Empty) Error("IDENTITY", "Profil", "Schema oder Profil-ID ungültig.");
        if (string.IsNullOrWhiteSpace(template.Name) || string.IsNullOrWhiteSpace(template.Version)) Error("PROFILE_NAME", "Profil", "Name und Version sind erforderlich.");
        if (string.IsNullOrWhiteSpace(template.ReviewScope)) Warn("REVIEW_SCOPE", "Profil", "Unabhängigen Prüfumfang / Kategorien festlegen. BGK-Filter allein finden keine unmarkierten Elemente.");
        Source(template.BgkIdentification, "BGK-Identifikation"); Source(template.TypeIdentification, "Typ-Identifikation");
        if (template.BgkIdentification.Spec != "TEXT" || template.TypeIdentification.Spec != "TEXT") Error("IDENTIFICATION_SPEC", "Identifikation", "BGK und Typnummer benötigen TEXT, damit führende Nullen erhalten bleiben.");
        Unique(template.BgkCatalog.Entries.Select(b => b.Key), "BGK-Katalog");
        foreach (var b in template.BgkCatalog.Entries) Unique(b.Types.Select(t => t.Number), b.Key);
        Unique(template.LvCatalog.Entries.Select(l => l.Id), "LV-Katalog");
        Unique(template.LvCatalog.Entries.Select(l => l.BoqId + "\0" + l.Ordinal), "LV-OZ");
        foreach (var lv in template.LvCatalog.Entries)
            if (lv.NumberParts.Count == 0 || lv.NumberParts.Any(string.IsNullOrWhiteSpace) || string.Join(".", lv.NumberParts) != lv.Ordinal || string.IsNullOrWhiteSpace(lv.BoqId)) Error("LV_SNAPSHOT", lv.Id, "OZ-Teile oder BoQ-ID sind ungültig.");
        if (template.LvPriceOverrides is { Count: > 0 } prices)
        {
            var activeSource = AvaPricing.CanonicalPriceSource(template.LvCatalog.Source.Sha256);
            var masterKeys = template.LvCatalog.Entries.Select(lv => (lv.BoqId, lv.Id)).ToHashSet();
            var priceKeys = new HashSet<(string Source, string BoqId, string ItemId)>();
            foreach (var price in prices)
            {
                if (price == null || AvaPricing.CanonicalPriceSource(price.SourceSha256) is not { } source
                    || string.IsNullOrWhiteSpace(price.BoqId) || string.IsNullOrWhiteSpace(price.LvItemId))
                { Error("LV_PRICE_OVERRIDE", "LV-Preise", "Gültiger SHA-256 der Quelle und Positionskennung sind erforderlich."); continue; }
                if (!priceKeys.Add((source, price.BoqId, price.LvItemId)))
                    Error("LV_PRICE_OVERRIDE", price.LvItemId, "Mehr als ein Einheitspreis für dieselbe Quelle und LV-Position.");
                if (!AvaPricing.IsEditableUnitPrice(price.UnitPrice))
                    Error("LV_PRICE_OVERRIDE", price.LvItemId, AvaPricing.UnitPriceInputError);
                if (source == activeSource && !masterKeys.Contains((price.BoqId, price.LvItemId)))
                    Error("LV_PRICE_OVERRIDE", price.LvItemId, "Die Position ist in dieser Stamm-LV-Quelle nicht vorhanden.");
            }
        }
        var supplements = template.LvSupplements ?? [];
        var projectTitles = template.LvProjectTitles ?? [];
        var layout = supplements.Count == 0 && projectTitles.Count == 0 ? null : LvSourceLayout.From(template.LvCatalog, projectTitles);
        Unique(projectTitles.Select(t => t.Id).Concat(supplements.Select(s => s.Id)), "LV-Projektschlüssel");
        foreach (var title in projectTitles)
        {
            var path = "LV-Projekttitel " + title.Number;
            if (LvSourceLayout.ProjectTitleInputError(title) is { } problem) Error("LV_PROJECT_TITLE", path, problem);
            else if (title.IsUnresolved) Warn("LV_PROJECT_TITLE_UNRESOLVED", path, "Nicht eingeordnet. Titel-ID, Elternanker und Teil-OZ bleiben erhalten.");
            else if (layout!.ProjectTitleErrors.TryGetValue(title.Id, out var error)) Error("LV_PROJECT_TITLE", path, error);
        }
        var masterIds = template.LvCatalog.Entries.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        var placed = new HashSet<(string Title, string Number)>();
        var unresolvedIds = new HashSet<string>(StringComparer.Ordinal);
        Unique(template.LvCatalog.Entries.Select(l => l.Id).Concat(supplements.Select(s => s.Id)), "LV-Positionsschlüssel");
        foreach (var supplement in supplements)
        {
            var lv = supplement.ToEntry();
            var path = "LV-Ergänzung " + lv.Ordinal;
            var problem = SupplementInputError(supplement);
            if (problem != null) Error("LV_SUPPLEMENT", path, problem);
            if (supplement.IsUnresolved)
            {
                unresolvedIds.Add(supplement.Id);
                Warn("LV_SUPPLEMENT_UNRESOLVED", path, "Nicht eingeordnet. Daten und Zuordnungen bleiben erhalten; diese Ergänzung wird nicht gemessen oder exportiert.");
            }
            else if (!masterIds.Contains(supplement.Id) && layout!.XmlIds.Contains(supplement.Id))
                Error("LV_SUPPLEMENT", path, "Projekt-ID kollidiert mit einer ID in der LV-Quelle.");
            else if (problem == null && layout!.CheckPlacement(supplement, placed) is { } placementError)
                Error(placementError.Code, path, placementError.Message);
        }
        var lvById = LvSourceLayout.EffectiveEntries(template, layout)
            .ToLookup(l => l.Id, StringComparer.Ordinal);
        Unique(template.ParameterCatalog.Entries.Select(p => p.Guid.ToString()), "Parameterkatalog");
        foreach (var p in template.ParameterCatalog.Entries) if (p.Guid == Guid.Empty || string.IsNullOrWhiteSpace(p.Name) || string.IsNullOrWhiteSpace(p.Spec)) Error("PARAMETER_DEFINITION", "Parameterkatalog", "Unvollständige Definition.");
        Unique(template.Mappings.Select(m => m.Id.ToString()), "Regeln");
        Unique(template.Mappings.SelectMany(m => m.Conditions).Where(c => c.Id != Guid.Empty).Select(c => c.Id.ToString()), "Bedingungen");
        Unique(template.Mappings.SelectMany(m => m.Positions).Select(p => p.Id.ToString()), "Positionen");
        var proofInputs = new HashSet<RuleCondition>();
        foreach (var rule in template.Mappings)
        {
            string groupPath = rule.BgkKey + " / " + rule.TypeNumber + " [" + rule.Id + "]";
            string path = groupPath;
            if (rule.Positions.Count == 0) Error("POSITIONS_EMPTY", path, "Mindestens eine LV-Position ist erforderlich.");
            if (rule.Id == Guid.Empty) Error("RULE_ID", path, "Regel-ID fehlt.");
            var bgk = template.BgkCatalog.Entries.FirstOrDefault(b => b.Key == rule.BgkKey);
            if (bgk == null) Error("BGK_REFERENCE", path, "BGK nicht im Katalog.");
            else if (!bgk.Types.Any(t => t.Number == rule.TypeNumber)) Error("TYPE_REFERENCE", path, "Typnummer nicht in dieser BGK.");
            for (int conditionIndex = 0; conditionIndex < rule.Conditions.Count; conditionIndex++)
            {
                var condition = rule.Conditions[conditionIndex];
                int diagnosticStart = result.Count;
                Source(condition.Source, path + " / Bedingung");
                if (!Enum.IsDefined(condition.Operator) || !Enum.IsDefined(condition.Operand)) Error("CONDITION_OPERATOR", path, "Unbekannter Bedingungsoperator / Operand.");
                if (!Enum.IsDefined(condition.JoinWithPrevious) || conditionIndex == 0 && condition.JoinWithPrevious != ConditionJoin.And)
                    Error("CONDITION_JOIN", path, "Unbekannte Verknüpfung oder erste Bedingung mit einer vorherigen Bedingung verknüpft.");
                bool numeric = UnitCatalog.ForSpec(condition.Source.Spec).Count > 0;
                if (numeric && condition.Operand == OperandKind.Numeric)
                {
                    if (condition.AllowCustomUnit
                        ? !UnitCatalog.AllowsQuantityUnit(condition.Source.Spec, condition.Unit, true)
                        : !UnitCatalog.Allows(condition.Source.Spec, condition.Unit))
                        Error("CONDITION_UNIT", path, "Explizite passende oder manuell deklarierte Einheit fehlt: " + condition.Source.Spec);
                    if (condition.AllowCustomUnit && !UnitCatalog.Allows(condition.Source.Spec, condition.Unit))
                        Warn("CONDITION_UNIT_UNVERIFIABLE", path, "NUMBER/INTEGER hat in Revit keine physikalische Einheit. Diese freie Einheit kann nicht verifiziert werden; eine passende Bedingung blockiert die Mengenermittlung bis zur Klärung der Quelle.");
                    if (condition.Source.Spec == "INTEGER" && decimal.Truncate(condition.Number) != condition.Number) Error("CONDITION_TYPE", path, "INTEGER erwartet eine Ganzzahl.");
                    if (UnitCatalog.Allows(condition.Source.Spec, condition.Unit)
                        && !result.Skip(diagnosticStart).Any(d => d.Severity == DiagnosticSeverity.Error))
                        proofInputs.Add(condition);
                }
                else if ((condition.Source.Spec == "TEXT" && condition.Operand == OperandKind.Text) || (condition.Source.Spec == "YESNO" && condition.Operand == OperandKind.Boolean))
                {
                    if (condition.Operator is not (ConditionOperator.Equal or ConditionOperator.NotEqual)) Error("CONDITION_OPERATOR", path, "Text/Ja-Nein unterstützt nur gleich / ungleich.");
                    if (condition.Unit.Length > 0 || condition.AllowCustomUnit) Error("CONDITION_UNIT", path, "Text/Ja-Nein darf keine Einheit haben.");
                    if (!result.Skip(diagnosticStart).Any(d => d.Severity == DiagnosticSeverity.Error))
                        proofInputs.Add(condition);
                }
                else Error("CONDITION_TYPE", path, "Bedingungstyp / Spezifikation nicht unterstützt oder widersprüchlich: " + condition.Source.Spec);
            }
            foreach (var position in rule.Positions)
            {
                path = groupPath + " / Position " + position.Id;
                if (position.Id == Guid.Empty) Error("POSITION_ID", path, "Positions-ID fehlt.");
                var lv = lvById[position.LvItemId].FirstOrDefault();
                if (lv == null && unresolvedIds.Contains(position.LvItemId))
                    Warn("LV_SUPPLEMENT_MAPPING_UNRESOLVED", path, "Zuordnung verweist auf eine nicht eingeordnete LV-Ergänzung; vor der Mengenermittlung einordnen oder Zuordnung ändern.");
                else if (lv == null) Error("LV_REFERENCE", path, "LV-ID nicht im Katalog: " + position.LvItemId);
                else path += " / OZ " + lv.Ordinal + " — " + lv.Text;
                if (position.Quantity is { } quantity)
                {
                    if (quantity.Kind != QuantityKind.Formula && (quantity.Expression.Length > 0 || quantity.Variables.Count > 0))
                        Error("QUANTITY_MODE", path, "Nur Formelmengen dürfen Ausdruck und Variablen enthalten.");
                    if (quantity.Kind == QuantityKind.Parameter)
                    {
                        if (quantity.Source is not { } source || quantity.ConstantValue != null)
                            Error("QUANTITY_MODE", path, "Parametermenge benötigt eine Quelle und darf keinen konstanten Wert enthalten.");
                        else
                        {
                            Source(source, path + " / Menge");
                            if (!UnitCatalog.AllowsQuantityUnit(source.Spec, quantity.Unit, quantity.AllowCustomUnit))
                                Error("QUANTITY_UNIT", path, quantity.AllowCustomUnit
                                    ? "Freie Einheit nur für NUMBER/INTEGER; Wert wird dabei ohne Umrechnung übernommen."
                                    : $"Mengeneinheit '{quantity.Unit}' passt nicht zur Parameterspezifikation {source.Spec}. Zulässig: {string.Join(", ", UnitCatalog.ForSpec(source.Spec))}. Für eine Formel mit Umrechnung bitte die Quelleneinheit und Ergebniseinheit getrennt festlegen.");

                        }
                    }
                    else if (quantity.Kind == QuantityKind.Constant)
                    {
                        if (quantity.AllowCustomUnit) Error("QUANTITY_MODE", path, "Freie Parameter-Einheit gilt nur für direkte NUMBER/INTEGER-Quellen.");
                        if (quantity.Source != null) Error("QUANTITY_MODE", path, "Konstante Menge darf keine Parameterquelle enthalten.");
                        if (quantity.ConstantValue is not { } value || value <= 0 || (quantity.Unit == "St" && decimal.Truncate(value) != value))
                            Error("QUANTITY_VALUE", path, "Konstante Menge muss positiv und für St ganzzahlig sein.");
                        if (string.IsNullOrWhiteSpace(quantity.Unit)) Error("QUANTITY_UNIT", path, "Konstante Menge benötigt eine nichtleere deklarierte Mengeneinheit.");
                    }
                    else if (quantity.Kind == QuantityKind.Formula)
                    {
                        if (quantity.AllowCustomUnit) Error("QUANTITY_MODE", path, "Freie Parameter-Einheit gilt nicht für Formeln; die Ergebniseinheit wird separat deklariert.");
                        if (quantity.Source != null || quantity.ConstantValue != null)
                            Error("QUANTITY_MODE", path, "Formelmenge darf keine direkte Quelle oder Konstante enthalten.");
                        try { QuantityFormula.Validate(quantity.Expression, quantity.Variables.Select(v => v.Name)); }
                        catch (System.IO.InvalidDataException ex) { Error("FORMULA", path, ex.Message); }
                        foreach (var variable in quantity.Variables)
                        {
                            var variablePath = path + " / Formelvariable " + variable.Name;
                            Source(variable.Source, variablePath);
                            bool validInputUnit = variable.Source.Kind == ParameterKind.CumulativeLvQuantity
                                ? UnitCatalog.Allows(variable.Source.Spec, variable.Unit)
                                : UnitCatalog.AllowsFormulaInput(variable.Source.Spec, variable.Unit);
                            if (!validInputUnit)
                                Error("FORMULA", variablePath, "Numerische Parameterspezifikation und explizite passende Eingabeeinheit erforderlich. NUMBER/INTEGER-Formelparameter sind einheitenlos und dürfen nicht als St oder psch deklariert werden.");
                        }
                        if (quantity.Variables.All(v => v.Source.Kind == ParameterKind.CumulativeLvQuantity
                                ? UnitCatalog.Allows(v.Source.Spec, v.Unit) : UnitCatalog.AllowsFormulaInput(v.Source.Spec, v.Unit))
                            && quantity.Variables.Select(v => v.Name).Distinct(StringComparer.Ordinal).Count() == quantity.Variables.Count
                            && UnitCatalog.BaseUnit(quantity.Unit) != null)
                        {
                            try
                            {
                                QuantityFormula.EvaluateWithUnits(quantity.Expression,
                                    quantity.Variables.ToDictionary(v => v.Name,
                                        v => (Value: 1m, v.Unit, v.Source.Spec), StringComparer.Ordinal), quantity.Unit,
                                    quantity.Variables.Where(variable => variable.Source.Kind == ParameterKind.CumulativeLvQuantity)
                                        .Select(variable => variable.Name).ToHashSet(StringComparer.Ordinal));
                            }
                            catch (System.IO.InvalidDataException ex)
                            {
                                Error("FORMULA_DIMENSION", path, ex.Message);
                            }
                        }
                        if (string.IsNullOrWhiteSpace(quantity.Unit)) Error("QUANTITY_UNIT", path, "Formel benötigt eine nichtleere deklarierte Ergebniseinheit.");
                    }
                    else Error("QUANTITY_MODE", path, "Unbekannte Mengenart.");
                    if (lv != null && !string.Equals(quantity.Unit, lv.Unit, StringComparison.Ordinal))
                        Warn(quantity.AllowCustomUnit ? "LV_UNIT_MANUAL" : "LV_UNIT", path,
                            quantity.AllowCustomUnit
                                ? "Manuell deklarierte Einheit " + quantity.Unit + " weicht von der LV-Einheit " + lv.Unit + " ab. NUMBER/INTEGER-Rohwerte werden nicht umgerechnet; diese Mengenzeile kann so nicht exportiert werden."
                                : "Mengeneinheit " + quantity.Unit + " und LV-Einheit " + lv.Unit + " weichen ab. Kompatible Einheiten werden bei der Mengenermittlung umgerechnet; nicht umrechenbare Einheiten blockieren den Export.");
                }
                else Warn("QUANTITY_MISSING", path, "Für diese LV-Position ist noch keine Mengenart (Parameter, feste Zahl oder Formel) festgelegt; Zuordnung ist ein Entwurf.");
            }
        }
        foreach (var group in template.Mappings.GroupBy(m => (m.BgkKey, m.TypeNumber)).Where(g => g.Count() > 1))
        {
            var rules = group.ToArray();
            var branches = rules.Select(rule => ViableBranches(rule.Conditions, proofInputs)).ToArray();
            for (int first = 0; first < rules.Length; first++)
                for (int second = first + 1; second < rules.Length; second++)
                    if (branches[first].Any(left => branches[second].Any(right => !HasContradiction(left, right))))
                    {
                        var leftRule = rules[first]; var rightRule = rules[second];
                        bool sameConditions = leftRule.Conditions.Concat(rightRule.Conditions).All(proofInputs.Contains)
                            && ConditionSignature(leftRule.Conditions) == ConditionSignature(rightRule.Conditions);
                        string relationship = !sameConditions ? "Mögliche Überlappung (nicht als identisch nachgewiesen)"
                            : PositionSignature(leftRule) == PositionSignature(rightRule)
                                ? "Exaktes Duplikat: Identische Bedingungen und Positionen (einschließlich Mengenvorschriften)"
                                : "Identische Bedingungen; unterschiedliche Positionen oder Mengenvorschriften";
                        string DescribeRule(MappingRule rule)
                        {
                            var positions = rule.Positions.Count == 0 ? "keine" : string.Join("; ", rule.Positions.Select(p =>
                            {
                                string lvLabel = lvById[p.LvItemId].FirstOrDefault() is { } lv
                                    ? $"OZ {lv.Ordinal} – {lv.Text} ({lv.Unit}) [LV-ID {p.LvItemId}]"
                                    : $"LV-ID {p.LvItemId} (nicht im Katalog)";
                                return $"{lvLabel}: {DescribeQuantity(p.Quantity)}";
                            }));
                            return $"Regel: {rule.Id}\nBedingungen: {DescribeConditions(rule.Conditions)}\nLV-Positionen und Mengenvorschriften: {positions}";
                        }
                        result.Add(new(DiagnosticSeverity.Warning, "MULTIPLE_RULES", group.Key.ToString(),
                            $"{relationship}.\n" +
                            "Wenn beide Regeln für dasselbe Element passen, werden die erfolgreich ermittelten Mengen je LV-Position addiert. " +
                            "Es gibt keine Priorität oder Else-Regel. Gewünschte Mehrfachleistungen sind zulässig.\n\n" +
                            $"{DescribeRule(leftRule)}\n\n{DescribeRule(rightRule)}")
                            { Summary = relationship, FirstRuleId = leftRule.Id, SecondRuleId = rightRule.Id });
                    }
        }
        if (template.Mappings.Count == 0) Warn("NO_MAPPINGS", "Profil", "Noch keine Zuordnungen.");
        return result;
    }

    internal static string DescribeConditions(IReadOnlyList<RuleCondition> conditions)
    {
        if (conditions.Count == 0) return "keine Bedingungen (Regel gilt immer)";
        string Operator(ConditionOperator op) => op switch
        {
            ConditionOperator.Equal => "=", ConditionOperator.NotEqual => "≠",
            ConditionOperator.Greater => ">", ConditionOperator.GreaterOrEqual => "≥",
            ConditionOperator.Less => "<", ConditionOperator.LessOrEqual => "≤",
            _ => op.ToString()
        };
        string Identity(ParameterSource source) => source.Kind switch
        {
            ParameterKind.SharedGuid => $"gemeinsam genutzt, GUID {source.SharedGuid:D}",
            ParameterKind.LocalFamily => "Familie/Systemfamilie",
            ParameterKind.BuiltIn => $"BuiltIn {source.BuiltInId}",
            ParameterKind.ByName => "Parametername",
            _ => source.Kind.ToString()
        };
        string Value(RuleCondition condition) => condition.Operand switch
        {
            OperandKind.Boolean => condition.Boolean ? "Ja" : "Nein",
            OperandKind.Numeric => condition.Number.ToString("0.############################", System.Globalization.CultureInfo.GetCultureInfo("de-DE")) +
                (string.IsNullOrWhiteSpace(condition.Unit) ? "" : " " + condition.Unit) +
                (condition.AllowCustomUnit ? " (manuelle Einheit)" : ""),
            OperandKind.Text => $"‚{condition.Text}‘",
            _ => condition.Operand.ToString()
        };
        return string.Join(" ", conditions.Select((condition, index) =>
            $"{(index == 0 ? "" : condition.JoinWithPrevious == ConditionJoin.Or ? "ODER " : "UND ")}" +
            $"{condition.Source.ScopedName} " +
            $"{Operator(condition.Operator)} {Value(condition)} [{condition.Source.Spec}; {Identity(condition.Source)}]"));
    }

    // Compare authored conditions without editor row IDs. Only reorder within AND branches
    // and between OR alternatives; never flatten mixed AND/OR expressions.
    private static string ConditionSignature(IReadOnlyList<RuleCondition> conditions)
    {
        var branches = new List<string>();
        var branch = new List<string>();
        void Finish() { branches.Add(System.Text.Json.JsonSerializer.Serialize(branch.OrderBy(s => s, StringComparer.Ordinal))); branch.Clear(); }
        foreach (var condition in conditions)
        {
            if (condition.JoinWithPrevious == ConditionJoin.Or) Finish();
            branch.Add(System.Text.Json.JsonSerializer.Serialize(new
            {
                condition.Source, condition.Operator, condition.Operand, condition.Unit, condition.AllowCustomUnit,
                Value = condition.Operand == OperandKind.Numeric ? condition.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : condition.Operand == OperandKind.Boolean ? condition.Boolean.ToString() : condition.Text
            }));
        }
        Finish();
        return System.Text.Json.JsonSerializer.Serialize(branches.OrderBy(s => s, StringComparer.Ordinal));
    }

    private static string DescribeQuantity(QuantitySource? quantity)
    {
        if (quantity == null) return "Menge nicht definiert";
        string number(decimal? value) => value?.ToString("0.############################", System.Globalization.CultureInfo.GetCultureInfo("de-DE")) ?? "nicht definiert";
        string Source(ParameterSource source) => $"{source.ScopedName} [{source.Spec}; {source.Kind}" +
            (source.Kind == ParameterKind.SharedGuid ? ", GUID " + source.SharedGuid.ToString("D")
                : source.Kind == ParameterKind.BuiltIn ? ", BuiltIn " + source.BuiltInId : "") + "]";
        return quantity.Kind switch
        {
            QuantityKind.Constant => $"Festwert {number(quantity.ConstantValue)} {quantity.Unit}",
            QuantityKind.Parameter when quantity.Source is { } source =>
                $"Direktquelle {Source(source)} → {quantity.Unit}{(quantity.AllowCustomUnit ? " (manuelle Einheit, Rohwert ohne Umrechnung)" : "")}",
            QuantityKind.Formula => $"Formel {quantity.Expression} → {quantity.Unit}; Eingänge: " +
                (quantity.Variables.Count == 0 ? "keine" : string.Join(", ", quantity.Variables.Select(v =>
                    $"{v.Name} = {Source(v.Source)} in {v.Unit}"))),
            _ => $"Unbekannte Mengenart {quantity.Kind}"
        };
    }

    private static string PositionSignature(MappingRule rule) => System.Text.Json.JsonSerializer.Serialize(rule.Positions
        .Select(p => System.Text.Json.JsonSerializer.Serialize(new { p.LvItemId, p.Quantity }))
        .OrderBy(s => s, StringComparer.Ordinal));


    private static List<ProvenCondition[]> ViableBranches(IReadOnlyList<RuleCondition> conditions,
        HashSet<RuleCondition> proofInputs)
    {
        // The evaluator groups adjacent AND conditions and starts a new branch at each OR.
        // An invalid join supplies no proof, just like an unconditional (empty) branch.
        if (conditions.Count > 0 && conditions[0].JoinWithPrevious != ConditionJoin.And
            || conditions.Any(c => !Enum.IsDefined(c.JoinWithPrevious))) return [[]];

        var viable = new List<ProvenCondition[]>();
        var current = new List<ProvenCondition>();
        void FinishBranch()
        {
            var branch = current.ToArray();
            if (!HasContradiction(branch, branch)) viable.Add(branch);
            current.Clear();
        }
        foreach (var condition in conditions)
        {
            if (condition.JoinWithPrevious == ConditionJoin.Or) FinishBranch();
            if (proofInputs.Contains(condition)) current.Add(ProvenCondition.From(condition));
        }
        FinishBranch();
        return viable;
    }

    private static bool HasContradiction(ProvenCondition[] first, ProvenCondition[] second) => first.Any(a =>
        second.Any(b => a.Read == b.Read && (Before(a.Upper, b.Lower) || Before(b.Upper, a.Lower)
            || a.EqualValue != null && b.EqualValue != null && a.EqualValue != b.EqualValue
            || a.EqualValue != null && a.EqualValue == b.ExcludedValue
            || b.EqualValue != null && b.EqualValue == a.ExcludedValue)));

    private static bool Before(NumericBound? upper, NumericBound? lower)
    {
        if (upper is not { } u || lower is not { } l || u.Value > l.Value) return false;
        bool touchingIsDisjoint = !(u.Inclusive && l.Inclusive);
        decimal tolerance = u.Tolerance + l.Tolerance;
        if (tolerance == 0) return u.Value < l.Value || touchingIsDisjoint;
        // Compare the gap to the combined outward extensions rather than shifting large
        // decimal thresholds by a tiny tolerance (which could round away the extension).
        try
        {
            decimal gap = l.Value - u.Value;
            return gap > tolerance || gap == tolerance && touchingIsDisjoint;
        }
        catch (OverflowException) { return true; } // The positive gap far exceeds the tolerance.
    }

    private readonly record struct NumericBound(decimal Value, bool Inclusive, decimal Tolerance = 0);

    // Same identity, scope, spec, and effective unit means one cached takeoff read.
    // Do not infer an exact relationship between distinct reads via UnitCatalog.Convert:
    // Revit reads each physical unit through floating-point conversions and then casts to decimal.
    private readonly record struct ConditionReadKey(ParameterKind Kind, ParameterScope Scope, Guid SharedGuid,
        string Name, string Spec, string BuiltInId, string Unit);

    private readonly record struct ProvenCondition(ConditionReadKey Read, NumericBound? Lower, NumericBound? Upper,
        string? EqualValue = null, string? ExcludedValue = null)
    {
        internal static ProvenCondition From(RuleCondition condition)
        {
            var source = condition.Source;
            var read = new ConditionReadKey(source.Kind, source.Scope, source.SharedGuid, source.Name, source.Spec,
                source.BuiltInId, condition.AllowCustomUnit ? "1" : condition.Unit);
            // Text uses the evaluator's ordinal comparison. A Boolean exclusion fixes the
            // other of its two values; text exclusions alone cannot exhaust the text domain.
            if (condition.Operand == OperandKind.Boolean)
                return new(read, null, null,
                    (condition.Operator == ConditionOperator.Equal ? condition.Boolean : !condition.Boolean).ToString());
            if (condition.Operand == OperandKind.Text)
                return condition.Operator == ConditionOperator.Equal
                    ? new(read, null, null, condition.Text) : new(read, null, null, null, condition.Text);
            var open = new NumericBound(condition.Number, false);
            var closed = new NumericBound(condition.Number, true);
            // Takeoff applies conversion tolerance to equality, not to the ordered operators.
            var tolerance = ConditionNumberComparison.EqualityTolerance(source.Spec);
            var equality = new NumericBound(condition.Number, true, tolerance);
            return condition.Operator switch
            {
                ConditionOperator.Less => new(read, null, open),
                ConditionOperator.LessOrEqual => new(read, null, closed),
                ConditionOperator.Greater => new(read, open, null),
                ConditionOperator.GreaterOrEqual => new(read, closed, null),
                ConditionOperator.Equal => new(read, equality, equality),
                _ => new(read, null, null) // NotEqual is not a single interval; it cannot prove separation here.
            };
        }
    }

    internal static string? SupplementInputError(LvSupplement supplement)
    {
        static bool ValidPart(string value, int maxLength) => value.Length > 0 && value.Length <= maxLength
            && value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_');
        var parts = supplement.Number.Split('.');
        if (parts.Length is < 1 or > 2 || !ValidPart(parts[0], 14) || parts.Length == 2 && !ValidPart(parts[1], 1))
            return "Für die Teil-OZ sind 1–14 Buchstaben, Ziffern oder Unterstriche zulässig; optional folgt ein Punkt mit einem einstelligen Index.";
        if (string.IsNullOrWhiteSpace(supplement.Title.BoqId) || supplement.Title.NumberParts.Any(p => !ValidPart(p, 14)))
            return "Die LV-Titelkennung oder der Titel-OZ-Pfad ist ungültig.";
        if (string.IsNullOrWhiteSpace(supplement.Text) || supplement.Text.Any(char.IsControl))
            return "Ein einzeiliger Kurztext ist erforderlich.";
        if (string.IsNullOrWhiteSpace(supplement.Unit) || supplement.Unit.Length > 4 || supplement.Unit.Any(char.IsWhiteSpace))
            return "Eine Einheit mit höchstens vier Zeichen ohne Leerzeichen ist erforderlich.";
        if (supplement.UnitPrice is { } unitPrice && !AvaPricing.IsEditableUnitPrice(unitPrice))
            return AvaPricing.UnitPriceInputError;
        try
        {
            System.Xml.XmlConvert.VerifyNCName(supplement.Id);
            foreach (var value in new[] { supplement.Title.BoqId, supplement.Title.CategoryId, supplement.AfterSourceItemId,
                supplement.Text, supplement.Unit, supplement.Description }) System.Xml.XmlConvert.VerifyXmlChars(value);
        }
        catch (System.Xml.XmlException) { return "Die Ergänzung enthält eine ungültige ID oder für GAEB-XML unzulässige Zeichen."; }
        return null;
    }
}

public sealed record ChecklistEntry(string Kind, string AppliesTo, string Requirement);
public static class ChecklistBuilder
{
    public static IReadOnlyList<ChecklistEntry> Build(AvaTemplate template)
    {
        var checks = new List<ChecklistEntry>
        {
            new("Prüfumfang", "Unabhängig von vorhandenen BGK-Werten", "Prüfumfang / Kategorien: " + (string.IsNullOrWhiteSpace(template.ReviewScope) ? "NOCH FESTZULEGEN" : template.ReviewScope) + ". Auch Elemente ohne Kennzeichnung einbeziehen; Beschreibung ist noch kein ausführbarer Modellfilter."),
            new("Identifikation", "Alle Elemente im unabhängigen Prüfumfang", "BGK vorhanden, nicht leer und im Katalog: " + template.BgkIdentification),
            new("Identifikation", "Alle Elemente im unabhängigen Prüfumfang", "Typnummer vorhanden, nicht leer und zur BGK passend: " + template.TypeIdentification),
            new("Lesbarkeit", "Alle erforderlichen Parameter", "GUID bzw. eindeutigen Namen, Spezifikation und Instanz-/Typ-Geltung prüfen. Formelgesteuert / schreibgeschützt ist zum Lesen zulässig; Definition im TXT beweist keine Modellbindung."),
            new("Abdeckung", "Alle identifizierten Elemente im Prüfumfang", "Fehlende Zuordnung und mehrere passende Regeln getrennt prüfen. Keine automatische Zuordnung aus ähnlichen Nummern; keine Priorität oder implizite Else-Regel.")
        };
        var lvById = template.EffectiveLvEntries.ToLookup(l => l.Id, StringComparer.Ordinal);
        foreach (var rule in template.Mappings)
        {
            var groupContext = $"{rule.BgkKey} / {rule.TypeNumber} (Gruppe {rule.Id})";
            var conditionSemantics = rule.Conditions.Any(condition => condition.JoinWithPrevious == ConditionJoin.Or)
                ? "UND/ODER" : "UND";
            foreach (var condition in rule.Conditions)
                checks.Add(new("Bedingung", groupContext, condition + ". Quelle: " + condition.Source
                    + ". UND bindet stärker als ODER. Fehlender / ungültiger Eingang = Fehler (nicht auswertbar), auch wenn ein anderer Zweig zutrifft."));
            foreach (var position in rule.Positions)
            {
                var lv = lvById[position.LvItemId].FirstOrDefault();
                var context = $"{groupContext} → {lv?.Ordinal ?? position.LvItemId} (Position {position.Id})";
                checks.Add(new("Zuordnung", context, "LV-ID, OZ und Einheit gegen Snapshot prüfen: " + position.LvItemId + " | " + lv?.Unit));
                var requirement = position.Quantity switch
                {
                    { Kind: QuantityKind.Constant } quantity => quantity + "; fester Wert, kein Mengenparameter erforderlich. Eigene Mengeneinheit " + quantity.Unit + "; LV-Katalogeinheit " + lv?.Unit + ". Kompatible Mengen werden zur LV-Einheit umgerechnet, andere blockiert. Bedingungen benötigen weiterhin ihre Parameterquellen.",
                    { Kind: QuantityKind.Formula } quantity => "Formel: " + quantity.Expression + "; deklarierte Ergebniseinheit " + quantity.Unit + "; LV-Katalogeinheit " + lv?.Unit + ". Eingänge: " +
                        string.Join("; ", quantity.Variables.Select(v => v.Name + " = Lesen: " + v.Source + "; Eingabeeinheit " + v.Unit)) +
                        ". Revit-Eingänge werden in ihren deklarierten Einheiten gelesen; parametrisierte Formeln rechnen physikalische Eingänge auf Basiseinheiten um und prüfen die Ergebnisdimension. Zahlenkonstanten in einer Addition gelten in der Ergebniseinheit; parameterfreie Formeln deklarieren ihre Einheit ausdrücklich. Kompatible Ergebnisse werden in die LV-Einheit umgerechnet, sonst blockiert. Fehlende / ungültige Eingänge sind Fehler, kein Fallback.",
                    { AllowCustomUnit: true } quantity => "Lesen: " + quantity.Source + "; manuell interpretierter Rohwert als " + quantity.Unit + "; nur bei exakt gleicher LV-Katalogeinheit " + lv?.Unit + " und ohne Umrechnung exportierbar. Die Einheit stammt aus der Vorlage, nicht aus Revit. Fehlende / ungültige Werte melden; Null/Negativwerte fachlich prüfen.",
                    { } quantity => "Lesen: " + quantity.Source + "; deklarierte Leseeinheit " + quantity.Unit + "; LV-Katalogeinheit " + lv?.Unit + ". Revit-Spezifikation wird geprüft, interne Revit-Einheit in die Leseeinheit und kompatible Mengeneinheit in die LV-Einheit umgerechnet; sonst blockiert der Export. Null/Negativwerte fachlich prüfen.",
                    null => "Menge nicht definiert; Zuordnung ist ein Entwurf."
                };
                checks.Add(new("Menge", context + " — nur bei erfüllten " + conditionSemantics + "-Bedingungen", requirement));
            }
        }
        return checks;
    }
}
