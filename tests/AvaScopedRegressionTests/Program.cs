using BIMassist.Ava.Core;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        try { OverlapDiagnosticsTests.Run(); MappingTreeStateTests.Run(); TemplateReadOnlyProbe.RunIfRequested(); Console.WriteLine("PASS scoped regressions"); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}

internal static class OverlapDiagnosticsTests
{
    internal static void Run()
    {
        var template = Fixture();
        var a = Rule("one"); var b = Rule("two");
        template.Mappings = [a, b];
        var diagnostic = Overlaps(template).Single();
        Check(diagnostic.Severity == DiagnosticSeverity.Warning, "Legitimate multi-service overlaps must remain warnings");
        Check(diagnostic.Message.Contains(a.Id.ToString()) && diagnostic.Message.Contains(b.Id.ToString()),
            "Overlap diagnostic must identify both exact rule IDs");
        Console.WriteLine("PASS overlap identifies both rules without blocking multiple services");
        TestDiscreteContradictions();
        TestDuplicateClassification();
        TestDuplicateDiagnosticExplainsConditions();
    }

    private static void TestDuplicateClassification()
    {
        var t = Fixture();
        var a = Rule("one", Discrete("YESNO", ConditionOperator.Equal, "true"), Discrete("TEXT", ConditionOperator.NotEqual, "other"));
        var b = TemplateJson.Copy(a); b.Id = Guid.NewGuid(); b.Positions[0].Id = Guid.NewGuid();
        foreach (var condition in b.Conditions) condition.Id = Guid.NewGuid();
        b.Conditions.Reverse(); // Both are AND, so ordering and row IDs are immaterial.
        t.Mappings = [a, b];
        var before = TemplateJson.Serialize(t);
        var diagnostic = Overlaps(t).Single();
        Check(diagnostic.Message.Contains("Identische Bedingungen und Positionen", StringComparison.Ordinal),
            "Exact duplicate conditions/positions must be distinguished from possible overlaps");
        Check(diagnostic.Message.Contains("OZ 01", StringComparison.Ordinal), "Duplicate diagnostic must show the exact LV OZ");
        Check(before == TemplateJson.Serialize(t), "Validation must never rewrite or delete duplicated user rules");
        b.Positions[0].Quantity!.ConstantValue = 2;
        Check(Overlaps(t).Single().Message.Contains("Identische Bedingungen; unterschiedliche Positionen oder Mengenvorschriften", StringComparison.Ordinal),
            "Different quantity instructions are not duplicate position payloads");
        b.Positions[0].LvItemId = "two";
        Check(Overlaps(t).Single().Severity == DiagnosticSeverity.Warning, "Same conditions with different services remain allowed");
        b.Conditions.RemoveAt(0);
        Check(Overlaps(t).Single().Message.Contains("Mögliche Überlappung", StringComparison.Ordinal),
            "Only potentially overlapping conditions must not be called identical");
        Console.WriteLine("PASS duplicate classification ignores row IDs/order, preserves data and quantities, reports OZ");
    }

    private static void TestDuplicateDiagnosticExplainsConditions()
    {
        var t = Fixture();
        var a = Rule("one",
            new RuleCondition { Source = new() { Kind = ParameterKind.ByName, Name = "AVA_EinhaeuptigeSchalung", Spec = "YESNO", Scope = ParameterScope.Instance },
                Operator = ConditionOperator.Equal, Operand = OperandKind.Boolean, Boolean = true },
            new RuleCondition { Source = new() { Kind = ParameterKind.ByName, Name = "Breite", Spec = "LENGTH", Scope = ParameterScope.Type },
                Operator = ConditionOperator.Greater, Operand = OperandKind.Numeric, Number = 0.4m, Unit = "m" },
            new RuleCondition { Source = new() { Kind = ParameterKind.ByName, Name = "Breite", Spec = "LENGTH", Scope = ParameterScope.Type },
                Operator = ConditionOperator.LessOrEqual, Operand = OperandKind.Numeric, Number = 0.6m, Unit = "m" },
            new RuleCondition { Source = new() { Kind = ParameterKind.ByName, Name = "AVA_Bauteilhoehe", Spec = "LENGTH", Scope = ParameterScope.Instance },
                Operator = ConditionOperator.LessOrEqual, Operand = OperandKind.Numeric, Number = 3m, Unit = "m" });
        var b = TemplateJson.Copy(a); b.Id = Guid.NewGuid(); b.Positions[0].Id = Guid.NewGuid();
        foreach (var condition in b.Conditions) condition.Id = Guid.NewGuid();
        t.Mappings = [a, b];

        string message = Overlaps(t).Single().Message;
        int first = message.IndexOf(a.Id.ToString(), StringComparison.Ordinal);
        int second = message.IndexOf(b.Id.ToString(), StringComparison.Ordinal);
        Check(first >= 0 && second > first, "Duplicate diagnostics must identify both rule sections");
        var firstRule = message[first..second];
        var secondRule = message[second..];
        foreach (var condition in new[]
        {
            "AVA_EinhaeuptigeSchalung (Instanz) = Ja",
            "Breite (Typ) > 0,4 m",
            "Breite (Typ) ≤ 0,6 m",
            "AVA_Bauteilhoehe (Instanz) ≤ 3 m"
        })
            Check(firstRule.Contains(condition, StringComparison.Ordinal) && secondRule.Contains(condition, StringComparison.Ordinal),
                "Missing condition explanation in a rule section: " + condition);
        Console.WriteLine("PASS duplicate-rule warnings explain the exact human-readable condition set");
    }

    private static RuleCondition Discrete(string spec, ConditionOperator op, string value,
        ParameterScope scope = ParameterScope.Instance) => new()
    {
        Source = new() { Kind = ParameterKind.ByName, Name = "switch", Spec = spec, Scope = scope },
        Operand = spec == "YESNO" ? OperandKind.Boolean : OperandKind.Text,
        Operator = op, Boolean = value == "true", Text = spec == "TEXT" ? value : ""
    };

    private static void TestDiscreteContradictions()
    {
        foreach (var spec in new[] { "YESNO", "TEXT" })
        foreach (var aOp in new[] { ConditionOperator.Equal, ConditionOperator.NotEqual })
        foreach (var bOp in new[] { ConditionOperator.Equal, ConditionOperator.NotEqual })
        foreach (var aValue in new[] { "true", "false" })
        foreach (var bValue in new[] { "true", "false" })
        {
            var t = Fixture();
            t.Mappings = [Rule("one", Discrete(spec, aOp, aValue)), Rule("two", Discrete(spec, bOp, bValue))];
            var domain = spec == "YESNO" ? new[] { "true", "false" } : new[] { "true", "false", "other" };
            bool Matches(string actual, ConditionOperator op, string value) => (actual == value) == (op == ConditionOperator.Equal);
            bool canOverlap = domain.Any(value => Matches(value, aOp, aValue) && Matches(value, bOp, bValue));
            Check((Overlaps(t).Count > 0) == canOverlap, $"{spec} {aOp} {aValue} / {bOp} {bValue}: wrong overlap proof");
        }
        var scoped = Fixture();
        scoped.Mappings = [Rule("one", Discrete("YESNO", ConditionOperator.Equal, "true")),
            Rule("two", Discrete("YESNO", ConditionOperator.Equal, "false", ParameterScope.Type))];
        Check(Overlaps(scoped).Count == 1, "Distinct scopes cannot prove disjointness");
        scoped.Mappings[1].Conditions[0].Source.Name = "other";
        Check(Overlaps(scoped).Count == 1, "Distinct parameter identities cannot prove disjointness");
        var orBranch = Discrete("YESNO", ConditionOperator.Equal, "false"); orBranch.JoinWithPrevious = ConditionJoin.Or;
        scoped.Mappings = [Rule("one", Discrete("YESNO", ConditionOperator.Equal, "true"), orBranch),
            Rule("two", Discrete("YESNO", ConditionOperator.Equal, "false"))];
        Check(Overlaps(scoped).Count == 1, "OR alternatives must remain viable");
        scoped.Mappings[0].Conditions[1].JoinWithPrevious = ConditionJoin.And;
        Check(Overlaps(scoped).Count == 0, "Self-contradictory AND branch cannot overlap");
        scoped.Mappings[0].Conditions = [Discrete("YESNO", ConditionOperator.Greater, "true")];
        Check(Overlaps(scoped).Count == 1, "Invalid operators must not supply a disjointness proof");
        scoped.Mappings = [Rule("one", Discrete("TEXT", ConditionOperator.Equal, "true")),
            Rule("two", Discrete("TEXT", ConditionOperator.Equal, "TRUE"))];
        Check(Overlaps(scoped).Count == 0, "Text comparison must be ordinal, case-sensitive");
        Console.WriteLine("PASS Boolean/Text Equal/NotEqual proofs, scope/identity, OR, invalid input conservatism");
    }

    internal static AvaTemplate Fixture()
    {
        var t = new AvaTemplate { ReviewScope = "test" };
        t.BgkCatalog.Entries.Add(new("13-05", "Test", "", [new("110", "Test")]));
        t.LvCatalog.Entries.Add(new("one", "boq", ["01"], "01", "Service 1", "", "St"));
        t.LvCatalog.Entries.Add(new("two", "boq", ["02"], "02", "Service 2", "", "St"));
        return t;
    }
    internal static MappingRule Rule(string lv, params RuleCondition[] conditions) => new()
    {
        BgkKey = "13-05", TypeNumber = "110", Conditions = [.. conditions],
        Positions = [new() { LvItemId = lv, Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 1, Unit = "St" } }]
    };
    internal static List<Diagnostic> Overlaps(AvaTemplate t) => TemplateValidator.Validate(t).Where(d => d.Code == "MULTIPLE_RULES").ToList();
    internal static void Check(bool success, string message) { if (!success) throw new Exception(message); }
}
