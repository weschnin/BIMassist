using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Serialization;
using BIMassist;
using BIMassist.Ava.Core;
using BIMassist.Ava.Views;

internal static class Program
{
    private enum TestBuiltInParameter
    {
        INVALID = -1, ASSEMBLY_CODE = 1, ALL_MODEL_TYPE_COMMENTS, ALL_MODEL_DESCRIPTION, HOST_VOLUME_COMPUTED,
        UNVERIFIED_LENGTH, NUM_BUILTIN_PARAMETERS, CURVE_ELEM_LENGTH, RBS_PIPE_DIAMETER_PARAM, RBS_PIPE_OUTER_DIAMETER,
        RBS_PIPE_INNER_DIAM_PARAM, ALL_MODEL_FAMILY_NAME, ALL_MODEL_TYPE_NAME
    }
    private static int passed;
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Test("Reader API exists", () => Check(typeof(Program).Assembly.GetType("BIMassist.Ava.Core.CatalogReaders") != null, "CatalogReaders missing"));
            Test("Portable template API exists", () => Check(typeof(Program).Assembly.GetType("BIMassist.Ava.Core.TemplateJson") != null, "TemplateJson missing"));
            Test("Project LV supplement Item width is validated before either export and add is atomic", () => {
                var p = ValidTemplate();
                p.LvCatalog = SupplementCatalog();
                var supplement = new LvSupplement("ProjectWidth", new("b", "titleA", ["01"]), "id", "00015", "Zusatz", "St", "");
                var editor = new TemplateEditor();
                editor.ImportJson(TemplateJson.Serialize(p));
                var before = TemplateJson.Serialize(editor.Document);
                p.LvSupplements = [supplement];
                var rows = new[] { new QuantityTakeoffRow(supplement.Id, 1, "St", "") };
                Reject(() => X31Writer.Serialize(p, rows));
                Reject(() => X82QuantityWriter.Serialize(p, rows, includeRebDetails: false));
                Check(TemplateValidator.Validate(p).Any(d => d.Code == "LV_SUPPLEMENT_OZ" && d.Severity == DiagnosticSeverity.Error),
                    "Validator accepted 00015 for a four-character numeric Item field rejected by both writers");
                Reject(() => editor.AddLvSupplement(supplement));
                Check(TemplateJson.Serialize(editor.Document) == before, "Rejected add changed the template");
            });
            Test("Project LV supplement OZ collisions use numeric semantics within each exact title", () => {
                var p = ValidTemplate();
                p.LvCatalog = SupplementCatalog();
                var a = new LvSupplement("ProjectA", new("b", "titleA", ["01"]), "id", "010", "Zusatz A", "St", "");
                var b = a with { Id = "ProjectB", Title = new("b", "titleB", ["02"]), AfterSourceItemId = "idB" };
                p.LvSupplements = [a];
                Check(TemplateValidator.Validate(p).Any(d => d.Code == "LV_SUPPLEMENT_OZ"), "Validator missed the collision between 010 and source Item 0010 in the same title");
                p.LvSupplements = [a with { Number = "020", IsUnresolved = true }, b];
                var editor = new TemplateEditor();
                editor.ImportJson(TemplateJson.Serialize(p));
                var before = TemplateJson.Serialize(editor.Document);
                Check(editor.Document.EffectiveLvEntries.Any(e => e.Id == b.Id && e.Ordinal == "02.010")
                    && editor.Document.EffectiveLvEntries.All(e => e.Id != a.Id), "Other title was blocked or unresolved addition became effective");
                Reject(() => editor.AddLvSupplement(b with { Id = "ProjectC", Number = "0010", AfterSourceItemId = "" }));
                Reject(() => editor.EditLvSupplement(b with { Number = "01" }));
                Check(TemplateJson.Serialize(editor.Document) == before, "Rejected semantic collision changed the template");
                editor.AddLvSupplement(a with { Id = "ProjectC", Number = "0020" });
                editor.AddLvSupplement(b with { Id = "ProjectD", Number = "020" });
                editor.EditLvSupplement(b with { Number = "0010" }); // Padding can change without colliding with itself.
                Check(editor.Document.EffectiveLvEntries.Single(e => e.Id == b.Id).Ordinal == "02.0010", "Canonical key rewrote the entered OZ");
            });
            Test("Project LV supplement respects the original Item and optional Index types", () => {
                var p = ValidTemplate();
                p.LvCatalog = SupplementCatalog();
                var addition = new LvSupplement("ProjectIndex", new("b", "titleA", ["01"]), "id", "0020.A", "Zusatz", "St", "");
                p.LvSupplements = [addition];
                Check(TemplateValidator.Validate(p).Any(d => d.Code == "LV_SUPPLEMENT_OZ"), "Index accepted without the original Index field");
                p.LvSupplements = [addition with { Number = "A020" }];
                Check(TemplateValidator.Validate(p).Any(d => d.Code == "LV_SUPPLEMENT_OZ"), "Letters accepted in numeric Item field");
                p.LvCatalog = SupplementCatalog(SupplementBreakdown + "<BoQBkdn><Type>Index</Type><Length>1</Length><Num>Yes</Num></BoQBkdn>");
                p.LvSupplements = [addition];
                Check(TemplateValidator.Validate(p).Any(d => d.Code == "LV_SUPPLEMENT_OZ"), "Letters accepted in numeric Index field");
                p.LvSupplements = [addition with { Number = "0010.0" }]; // Different from unindexed 0010.
                TemplateEditor.EnsureValid(p);
                var rows = new[] { new QuantityTakeoffRow(addition.Id, 1, "St", "") };
                Check(X31Writer.Serialize(p, rows).Contains("RNoIndex=\"0\"", StringComparison.Ordinal)
                    && X82QuantityWriter.Serialize(p, rows, includeRebDetails: false).Contains("RNoIndex=\"0\"", StringComparison.Ordinal), "Valid numeric index did not reach both exports");
                p.LvCatalog = SupplementCatalog(SupplementBreakdown.Replace("<Length>4</Length><Num>Yes", "<Length>4</Length><Num>No", StringComparison.Ordinal)
                    + "<BoQBkdn><Type>Index</Type><Length>1</Length><Num>No</Num></BoQBkdn>");
                p.LvSupplements = [addition with { Number = "A_20.A" }, addition with { Id = "ProjectText", Number = "010" }];
                TemplateEditor.EnsureValid(p); // Num=No treats source 0010 and addition 010 as distinct.
                Check(X31Writer.Serialize(p, rows).Contains("RNoPart=\"A_20\" RNoIndex=\"A\"", StringComparison.Ordinal)
                    && X82QuantityWriter.Serialize(p, rows, includeRebDetails: false).Contains("RNoPart=\"A_20\" RNoIndex=\"A\"", StringComparison.Ordinal), "Valid alphanumeric Item and Index did not reach both exports");
            });
            Test("New project titles, subtitles and positions are inserted in numeric LV order", () => {
                var editor = new TemplateEditor();
                var template = ValidTemplate();
                template.LvCatalog = MultiLevelSupplementCatalog();
                editor.ImportJson(TemplateJson.Serialize(template));
                var root = new LvTitleAnchor("b", "", []);
                editor.AddLvProjectTitle(new("Project10", root, "10", "Titel 10"));
                editor.AddLvProjectTitle(new("Project04", root, "04", "Titel 04"));
                editor.AddLvProjectTitle(new("Project2", root, "2", "Titel 2"));
                editor.AddLvProjectTitle(new("Project03", root, "03", "Titel 03"));
                var childParent = new LvTitleAnchor("b", "Project03", ["03"]);
                editor.AddLvProjectTitle(new("Subtitle10", childParent, "10", "Untertitel 10"));
                editor.AddLvProjectTitle(new("Subtitle04", childParent, "04", "Untertitel 04"));
                editor.AddLvProjectTitle(new("Subtitle2", childParent, "2", "Untertitel 2"));
                var layout = LvSourceLayout.From(editor.Document.LvCatalog, editor.Document.LvProjectTitles);
                Check(layout.PlacedProjectTitles.Select(title => title.Id).SequenceEqual(["Project2", "Project03", "Project04", "Project10", "Subtitle2", "Subtitle04", "Subtitle10"]),
                    "New project titles and subtitles remain in append order instead of numeric sibling order.");
                var title = new LvTitleAnchor("b", "Subtitle2", ["03", "2"]);
                editor.AddLvSupplement(new("Position10", title, "", "10", "Position 10", "St", ""));
                editor.AddLvSupplement(new("Position2", title, "", "2", "Position 2", "St", ""));
                var entries = editor.Document.EffectiveLvEntries.Where(entry => entry.Id.StartsWith("Position", StringComparison.Ordinal)).ToArray();
                Check(entries.Select(entry => entry.Id).SequenceEqual(["Position2", "Position10"]),
                    "New positions attached to the same LV item remain in append order instead of OZ order.");
            });
            Test("Missing or invalid BoQ breakdown blocks placed supplements, not master-only templates", () => {
                var p = ValidTemplate();
                foreach (var catalog in new[] { SupplementCatalog(""), SupplementCatalog(SupplementBreakdown.Replace("<Length>4", "<Length>0", StringComparison.Ordinal)) })
                {
                    p.LvSupplements = null;
                    p.LvCatalog = catalog;
                    TemplateEditor.EnsureValid(p);
                    p.LvSupplements = [new("ProjectBroken", new("b", "titleA", ["01"]), "id", "0020", "Zusatz", "St", "")];
                    Check(TemplateValidator.Validate(p).Any(d => d.Code == "LV_SUPPLEMENT_BREAKDOWN"), "Unusable source breakdown must be diagnosed explicitly");
                }
                var legacy = ValidTemplate();
                TemplateEditor.EnsureValid(legacy);
                legacy.LvSupplements = [new("ProjectLegacy", new("b", "", ["09", "25"]), "id", "0020", "Zusatz", "St", "")];
                Check(TemplateValidator.Validate(legacy).Any(d => d.Code == "LV_SUPPLEMENT_BREAKDOWN"), "No snapshot means no original Item/Index fields");
            });
            Test("Same-anchor LV replacement retains an incompatible supplement as unresolved and allows atomic reassignment", () => {
                var p = ValidTemplate();
                p.LvCatalog = SupplementCatalog(sourceNumber: "010");
                var addition = new LvSupplement("ProjectRetained", new("b", "titleA", ["01"]), "id", "0020", "Zusatz", "St", "Langtext");
                p.LvSupplements = [addition];
                p.Mappings[0].Positions[0].LvItemId = addition.Id;
                var mappings = JsonSerializer.Serialize(p.Mappings);
                var editor = new TemplateEditor();
                editor.ImportJson(TemplateJson.Serialize(p));
                var replacement = SupplementCatalog(SupplementBreakdown.Replace("<Length>4", "<Length>3", StringComparison.Ordinal), "010");
                Check(editor.ReplaceLv(replacement, LvSupplementReplacement.Keep) == 1, "A same-anchor supplement that no longer fits must be retained unresolved");
                var retained = editor.Document.LvSupplements!.Single();
                Check(retained.IsUnresolved && retained.Id == addition.Id && retained.Title.Key == addition.Title.Key
                    && retained.AfterSourceItemId == "id" && retained.Number == addition.Number && retained.Unit == addition.Unit
                    && retained.Text == addition.Text && retained.Description == addition.Description
                    && JsonSerializer.Serialize(editor.Document.Mappings) == mappings, "Replacement changed retained supplement data, anchor or mapping");
                Check(editor.Document.LvCatalog.Source == replacement.Source && editor.Document.EffectiveLvEntries.All(e => e.Id != addition.Id),
                    "Replacement did not accept the new source or still exposes the incompatible supplement");
                Check(TemplateValidator.Validate(editor.Document).Any(d => d.Code == "LV_SUPPLEMENT_MAPPING_UNRESOLVED"), "No unresolved mapping diagnostic");
                var before = TemplateJson.Serialize(editor.Document);
                var reassign = retained with { IsUnresolved = false, Title = new("b", "titleB", ["02"]), AfterSourceItemId = "" };
                Reject(() => editor.EditLvSupplement(reassign)); // Still too wide.
                Reject(() => editor.EditLvSupplement(reassign with { Number = "01" })); // Semantic collision with source 001.
                Check(TemplateJson.Serialize(editor.Document) == before, "Rejected reassign changed the template");
                editor.EditLvSupplement(reassign with { Number = "020" });
                Check(editor.Document.EffectiveLvEntries.Single(e => e.Id == addition.Id) is { Ordinal: "02.020", Unit: "St" }
                    && JsonSerializer.Serialize(editor.Document.Mappings) == mappings, "Successful explicit reassignment changed the mapping or unit");
            });
            Test("Replacement keeps semantic collisions unresolved without displacing an already placed supplement", () => {
                var p = ValidTemplate();
                p.LvCatalog = SupplementCatalog(SupplementBreakdown.Replace("<Length>4</Length><Num>Yes", "<Length>4</Length><Num>No", StringComparison.Ordinal));
                var a = new LvSupplement("ProjectPending", new("b", "titleA", ["01"]), "id", "020", "Zusatz A", "St", "") { IsUnresolved = true };
                var b = a with { Id = "ProjectPlaced", Number = "0020", IsUnresolved = false };
                p.LvSupplements = [a, b];
                var editor = new TemplateEditor();
                editor.ImportJson(TemplateJson.Serialize(p));
                Check(editor.ReplaceLv(SupplementCatalog(), LvSupplementReplacement.Keep) == 1
                    && editor.Document.LvSupplements is [{ Id: "ProjectPending", IsUnresolved: true }, { Id: "ProjectPlaced", IsUnresolved: false }],
                    "Replacement changing Item to numeric must not silently place a formerly unresolved duplicate ahead of a placed position");
            });
            Test("JSON roundtrip preserves identity sources and keys", () => {
                var p = new AvaTemplate { Name = "Prüfung", ReviewScope = "Alle Rohre, auch ohne BGK" };
                p.Mappings.Add(new MappingRule { BgkKey = "09-25", TypeNumber = "0100", Positions = [new() { LvItemId = "id", Quantity = new() { Source = new() { Kind = ParameterKind.LocalFamily, Name = "AVA_Anzahl", Spec = "NUMBER", Scope = ParameterScope.Instance }, Unit = "St" } }] });
                var q = TemplateJson.Deserialize(TemplateJson.Serialize(p));
                Check(q.ProfileId == p.ProfileId && q.Mappings[0].TypeNumber == "0100", "Identity changed");
                Check(q.Mappings[0].Positions[0].Quantity!.Source!.Kind == ParameterKind.LocalFamily && q.Mappings[0].Positions[0].Quantity!.Source!.Spec == "NUMBER", "local source lost");
                Check(q.BgkIdentification.BuiltInId == "ASSEMBLY_CODE" && q.TypeIdentification.BuiltInId == "ALL_MODEL_TYPE_COMMENTS", "transfer defaults wrong");
            });
            Test("JSON preserves opt-in manual condition units and defaults legacy conditions safely", () => {
                var p = ValidTemplate();
                p.Mappings[0].Conditions.Add(new RuleCondition
                {
                    Source = new() { Kind = ParameterKind.ByName, Name = "LängeAlsZahl", Spec = "NUMBER", Scope = ParameterScope.Instance },
                    Operand = OperandKind.Numeric, Operator = ConditionOperator.Equal, Number = 2, Unit = "m", AllowCustomUnit = true
                });
                var json = TemplateJson.Serialize(p);
                var copy = TemplateJson.Deserialize(json);
                Check(copy.Mappings[0].Conditions.Last() is { AllowCustomUnit: true, Unit: "m" }, "manual condition unit was not preserved");
                var node = JsonNode.Parse(json)!.AsObject();
                node["Mappings"]![0]!["Conditions"]![0]!.AsObject().Remove("AllowCustomUnit");
                Check(!TemplateJson.Deserialize(node.ToJsonString()).Mappings[0].Conditions[0].AllowCustomUnit,
                    "schema-3 condition without the optional flag did not retain the safe false default");
            });
            Test("JSON rejects null unsupported schema and unknown properties", () => {
                Reject(() => TemplateJson.Deserialize("null")); Reject(() => TemplateJson.Deserialize("{}"));
                var json = TemplateJson.Serialize(new AvaTemplate());
                Reject(() => TemplateJson.Deserialize(json.Replace("\"SchemaVersion\": 3", "\"SchemaVersion\": 4")));
                var node = JsonNode.Parse(json)!; node["Mappings"] = null; Reject(() => TemplateJson.Deserialize(node.ToJsonString()));
                node = JsonNode.Parse(json)!; node["Mystery"] = 1; Reject(() => TemplateJson.Deserialize(node.ToJsonString()));
                node = JsonNode.Parse(json)!; node["BgkIdentification"]!["Name"] = null; Reject(() => TemplateJson.Deserialize(node.ToJsonString()));
            });
            Test("JSON never substitutes missing rule fields with implicit defaults", () => {
                var p = ValidTemplate();
                p.Mappings[0].Conditions.Add(new() { Source = new() { Kind = ParameterKind.LocalFamily, Name = "Dicke", Spec = "LENGTH", Scope = ParameterScope.Instance }, Operand = OperandKind.Numeric, Number = 40, Unit = "cm" });
                foreach (string field in new[] { "Number", "Operator", "Source", "Operand", "Unit" }) {
                    var node = JsonNode.Parse(TemplateJson.Serialize(p))!;
                    node["Mappings"]![0]!["Conditions"]![0]!.AsObject().Remove(field);
                    Reject(() => TemplateJson.Deserialize(node.ToJsonString()));
                }
                foreach (string field in new[] { "Id", "Conditions", "Positions" }) {
                    var node = JsonNode.Parse(TemplateJson.Serialize(p))!;
                    node["Mappings"]![0]!.AsObject().Remove(field);
                    Reject(() => TemplateJson.Deserialize(node.ToJsonString()));
                }
                var sourceNode = JsonNode.Parse(TemplateJson.Serialize(p))!;
                sourceNode["Mappings"]![0]!["Conditions"]![0]!["Source"]!.AsObject().Remove("Scope");
                Reject(() => TemplateJson.Deserialize(sourceNode.ToJsonString()));
            });
            Test("JSON requires exact single tokens for all four enums and preserves rejected import state", () => {
                var p = ValidTemplate();
                p.Mappings[0].Conditions.Add(new() { Source = new() { Kind = ParameterKind.LocalFamily, Name = "Dicke", Spec = "LENGTH", Scope = ParameterScope.Instance }, Operand = OperandKind.Numeric, Operator = ConditionOperator.Greater, Number = 40, Unit = "cm" });
                var json = TemplateJson.Serialize(p);
                var cases = new (string Field, string[] Names, string Compound, Func<JsonNode, JsonObject> Target)[] {
                    ("Kind", Enum.GetNames<ParameterKind>(), "SharedGuid, LocalFamily", n => n["Mappings"]![0]!["Positions"]![0]!["Quantity"]!["Source"]!.AsObject()),
                    ("Scope", Enum.GetNames<ParameterScope>(), "Instance, Type", n => n["Mappings"]![0]!["Positions"]![0]!["Quantity"]!["Source"]!.AsObject()),
                    ("Operator", Enum.GetNames<ConditionOperator>(), "Greater, NotEqual", n => n["Mappings"]![0]!["Conditions"]![0]!.AsObject()),
                    ("Operand", Enum.GetNames<OperandKind>(), "Numeric, Numeric", n => n["Mappings"]![0]!["Conditions"]![0]!.AsObject())
                };
                var editor = new TemplateEditor(); editor.ImportJson(json);
                string directory = Path.Combine(Environment.GetEnvironmentVariable("TMPDIR") ?? throw new Exception("TMPDIR is required"), "ava-enums-" + Guid.NewGuid());
                Directory.CreateDirectory(directory);
                try {
                    editor.SaveAs(Path.Combine(directory, "active.json"));
                    editor.Document.Name = "Unsaved changes";
                    var document = editor.Document; var before = TemplateJson.Serialize(document);
                    var path = editor.FilePath; var dirty = editor.IsDirty;
                    var failures = new List<string>();
                    foreach (var item in cases) {
                        foreach (var name in item.Names) {
                            var node = JsonNode.Parse(json)!; item.Target(node)[item.Field] = name;
                            var roundtrip = JsonNode.Parse(TemplateJson.Serialize(TemplateJson.Deserialize(node.ToJsonString())))!;
                            Check(item.Target(roundtrip)[item.Field]!.GetValue<string>() == name, item.Field + " exact token changed: " + name);
                        }
                        foreach (var token in new[] { item.Compound, item.Names[0] + ", " + item.Names[0], " " + item.Names[0], item.Names[0] + " ", "\t" + item.Names[0], item.Names[0].ToLowerInvariant(), "0", "1", "", "Unknown" }) {
                            var node = JsonNode.Parse(json)!; item.Target(node)[item.Field] = token;
                            AssertRejected(node.ToJsonString(), item.Field + "=" + JsonSerializer.Serialize(token));
                        }
                        var numeric = JsonNode.Parse(json)!; item.Target(numeric)[item.Field] = 0;
                        AssertRejected(numeric.ToJsonString(), item.Field + "=numeric 0");
                    }
                    Check(failures.Count == 0, string.Join(Environment.NewLine, failures));
                    void AssertRejected(string candidate, string label) {
                        try { Reject(() => TemplateJson.Deserialize(candidate)); } catch (Exception ex) { failures.Add(label + ": " + ex.Message); }
                        try { Reject(() => editor.ImportJson(candidate)); } catch (Exception ex) { failures.Add(label + " import: " + ex.Message); }
                        if (!ReferenceEquals(editor.Document, document) || TemplateJson.Serialize(editor.Document) != before || editor.FilePath != path || editor.IsDirty != dirty)
                            failures.Add(label + ": failed import changed active document/path/dirty state");
                    }
                } finally { Directory.Delete(directory, true); }
            });
            Test("Validation rejects unknown BGK type LV and shared GUID", () => {
                var p = ValidTemplate(); Check(!TemplateValidator.Validate(p).Any(d => d.Severity == DiagnosticSeverity.Error), "valid template rejected");
                p.Mappings[0].BgkKey = "unknown"; p.Mappings[0].Positions[0].LvItemId = "unknown";
                p.Mappings[0].Positions[0].Quantity!.Source!.Kind = ParameterKind.SharedGuid;
                var codes = TemplateValidator.Validate(p).Select(d => d.Code).ToArray();
                Check(codes.Contains("BGK_REFERENCE") && codes.Contains("LV_REFERENCE") && codes.Contains("PARAMETER_REFERENCE"), "unknown references accepted");
                p = ValidTemplate(); p.Mappings[0].TypeNumber = "missing"; Check(TemplateValidator.Validate(p).Any(d => d.Code == "TYPE_REFERENCE"), "unknown type accepted");
            });
            Test("Unknown BuiltIn scope and specification remain explicitly unverified", () => {
                var p = ValidTemplate();
                var quantity = p.Mappings[0].Positions[0].Quantity!;
                quantity.Source = new() { Kind = ParameterKind.BuiltIn, BuiltInId = "UNVERIFIED_LENGTH", Name = "Length", Spec = "LENGTH", Scope = ParameterScope.Type };
                quantity.Unit = "m";
                var diagnostic = TemplateValidator.Validate(p, typeof(TestBuiltInParameter)).Single(item => item.Code == "BUILTIN_POLICY_UNVERIFIED");
                Check(diagnostic.Severity == DiagnosticSeverity.Warning
                    && diagnostic.Message.Contains("Spezifikation", StringComparison.Ordinal)
                    && diagnostic.Message.Contains("Geltung", StringComparison.Ordinal)
                    && diagnostic.Message.Contains("nicht bestätigt", StringComparison.Ordinal),
                    "an unmapped BuiltIn was presented as fully validated instead of requiring a model read check");
            });
            Test("Native pipe measures require instance length and do not emit policy warnings", () => {
                foreach (string id in new[] { "CURVE_ELEM_LENGTH", "RBS_PIPE_DIAMETER_PARAM", "RBS_PIPE_OUTER_DIAMETER", "RBS_PIPE_INNER_DIAM_PARAM" }) {
                    var p = ValidTemplate();
                    var quantity = p.Mappings[0].Positions[0].Quantity!;
                    quantity.Unit = "m";
                    quantity.Source = new() { Kind = ParameterKind.BuiltIn, BuiltInId = id, Name = "Rohrmaß", Spec = "LENGTH", Scope = ParameterScope.Instance };
                    IReadOnlyList<Diagnostic> Validate() => TemplateValidator.Validate(p, typeof(TestBuiltInParameter));
                    Check(!Validate().Any(item => item.Code.StartsWith("BUILTIN_", StringComparison.Ordinal)), id + ": instance length was not accepted as a known policy");
                    quantity.Source.Scope = ParameterScope.Type;
                    Check(Validate().Any(item => item.Code == "BUILTIN_SOURCE" && item.Severity == DiagnosticSeverity.Error), id + ": type scope accepted");
                    quantity.Source.Scope = ParameterScope.Instance;
                    quantity.Source.Spec = "NUMBER";
                    Check(Validate().Any(item => item.Code == "BUILTIN_SOURCE" && item.Severity == DiagnosticSeverity.Error), id + ": wrong spec accepted");
                }
            });
            Test("Native model family and type names are verified type text", () => {
                foreach (string id in new[] { "ALL_MODEL_FAMILY_NAME", "ALL_MODEL_TYPE_NAME" }) {
                    var p = ValidTemplate();
                    var source = new ParameterSource { Kind = ParameterKind.BuiltIn, BuiltInId = id, Name = "Name", Spec = "TEXT", Scope = ParameterScope.Type };
                    p.Mappings[0].Conditions.Add(new() { Source = source, Operand = OperandKind.Text, Operator = ConditionOperator.Equal, Text = "Revit" });
                    IReadOnlyList<Diagnostic> Validate() => TemplateValidator.Validate(p, typeof(TestBuiltInParameter));
                    Check(!Validate().Any(item => item.Code.StartsWith("BUILTIN_", StringComparison.Ordinal)), id + ": type text was not accepted as a known policy");
                    source.Scope = ParameterScope.Instance;
                    Check(Validate().Any(item => item.Code == "BUILTIN_SOURCE" && item.Severity == DiagnosticSeverity.Error), id + ": instance scope accepted");
                }
            });
            Test("Local NUMBER is not silently replaced by shared INTEGER", () => {
                var p = ValidTemplate();
                p.ParameterCatalog.Entries.Add(new(Guid.NewGuid(), "AVA_Anzahl", "INTEGER", "1"));
                Check(!TemplateValidator.Validate(p).Any(d => d.Severity == DiagnosticSeverity.Error), "explicit local Number rejected");
                p.Mappings[0].Positions[0].Quantity!.Source!.Kind = ParameterKind.SharedGuid;
                p.Mappings[0].Positions[0].Quantity!.Source!.SharedGuid = p.ParameterCatalog.Entries[0].Guid;
                Check(TemplateValidator.Validate(p).Any(d => d.Code == "PARAMETER_SPEC"), "shared spec mismatch accepted");
            });
            Test("Conditions enforce typed operators and explicit units", () => {
                var p = ValidTemplate(); var c = new RuleCondition { Source = new() { Kind = ParameterKind.LocalFamily, Name = "D", Spec = "LENGTH" }, Operand = OperandKind.Numeric, Operator = ConditionOperator.Greater, Number = 5, Unit = "mm" };
                p.Mappings[0].Conditions.Add(c); Check(!TemplateValidator.Validate(p).Any(d => d.Severity == DiagnosticSeverity.Error), "valid numeric condition rejected");
                c.Unit = ""; Check(TemplateValidator.Validate(p).Any(d => d.Code == "CONDITION_UNIT"), "missing unit accepted");
                c.Source.Spec = "NUMBER"; c.Unit = "m"; c.AllowCustomUnit = true;
                Check(!TemplateValidator.Validate(p).Any(d => d.Severity == DiagnosticSeverity.Error), "explicit manually declared unit for NUMBER condition rejected");
                c.AllowCustomUnit = false;
                Check(TemplateValidator.Validate(p).Any(d => d.Code == "CONDITION_UNIT"), "incompatible NUMBER condition unit accepted without explicit manual declaration");
                c.AllowCustomUnit = true; c.Source.Spec = "LENGTH";
                Check(TemplateValidator.Validate(p).Any(d => d.Code == "CONDITION_UNIT"), "manual unit accepted for a dimensioned Revit parameter");
                c.AllowCustomUnit = false; c.Unit = "";
                c.Source.Spec = "YESNO"; c.Operand = OperandKind.Boolean; Check(TemplateValidator.Validate(p).Any(d => d.Code == "CONDITION_OPERATOR"), "ordered Boolean accepted");
                c.Operator = ConditionOperator.Equal; Check(!TemplateValidator.Validate(p).Any(d => d.Severity == DiagnosticSeverity.Error), "valid Boolean rejected");
                c.Source.Spec = "TEXT"; c.Operand = OperandKind.Text; c.Text = "001"; Check(!TemplateValidator.Validate(p).Any(d => d.Severity == DiagnosticSeverity.Error), "valid text rejected");
                c.Source.Spec = "MATERIAL"; Check(TemplateValidator.Validate(p).Any(d => d.Code == "CONDITION_TYPE"), "unsupported material accepted");
            });
            Test("Quantity validates source read units independently of LV metadata", () => {
                var p = ValidTemplate(); p.Mappings[0].Positions[0].Quantity!.Unit = "m";
                var mismatch = TemplateValidator.Validate(p).Single(d => d.Code == "QUANTITY_UNIT" && d.Severity == DiagnosticSeverity.Error);
                Check(mismatch.Message.Contains("NUMBER", StringComparison.Ordinal) && mismatch.Message.Contains("St", StringComparison.Ordinal) && mismatch.Message.Contains("m", StringComparison.Ordinal), "unit error does not state source spec, entered unit, and allowed units");
                p.Mappings[0].Positions[0].Quantity!.Source!.Spec = "LENGTH";
                var diagnostics = TemplateValidator.Validate(p);
                Check(diagnostics.Any(d => d.Code == "LV_UNIT" && d.Severity == DiagnosticSeverity.Warning), "independent length/piece unit hint missing");
                Check(!diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error), "LV metadata blocked a valid typed read");
                TemplateEditor.EnsureValid(p);
                var wrongVolumeUnit = ValidTemplate();
                wrongVolumeUnit.Mappings[0].Positions[0].Quantity!.Source!.Spec = "VOLUME";
                wrongVolumeUnit.Mappings[0].Positions[0].Quantity!.Unit = "kg";
                var volumeError = TemplateValidator.Validate(wrongVolumeUnit).Single(d => d.Code == "QUANTITY_UNIT");
                Check(volumeError.Message.Contains("VOLUME", StringComparison.Ordinal) && volumeError.Message.Contains("kg", StringComparison.Ordinal)
                    && volumeError.Message.Contains("m3", StringComparison.Ordinal), "volume/kg validation error does not explain exact mismatch and allowed units");
            });
            Test("BGK catalog add, edit, export roundtrip and safe remove", () => {
                var stamp = new SourceStamp("bgk.xml", "Baugruppe XML", new string('a', 64));
                var source = new Catalog<BgkEntry>(stamp, [new("01-10", "Bestand", "Los", [new("100", "Vorhanden"), new("200", "Unbenutzt")])]);
                var added = BgkCatalogEditor.Add(source, new("02-10", "Neu", "", [new("010", "Neuer Typ")]));
                Check(added.Entries.Count == 2 && added.Source.Format == "BIMassist manuell bearbeitet" && added.Source.Sha256.Length == 0, "added BGK not marked as manually edited or entries missing");
                var edited = BgkCatalogEditor.Update(added, "01-10", new("01-10", "Geändert", "Kategorie", [new("100", "Umbenannt"), new("200", "Unbenutzt")]), []);
                var roundtrip = TemplateJson.Deserialize(TemplateJson.Serialize(new AvaTemplate { BgkCatalog = edited }));
                Check(roundtrip.BgkCatalog.Entries.Single(entry => entry.Key == "01-10").Types[0].Description == "Umbenannt", "edited BGK details missing from portable template export");
                var used = new MappingRule { BgkKey = "01-10", TypeNumber = "100" };
                Reject(() => BgkCatalogEditor.Remove(edited, "01-10", "100", [used]));
                Reject(() => BgkCatalogEditor.Update(edited, "01-10", new("01-10", "Geändert", "Kategorie", [new("200", "Unbenutzt")]), [used]));
                var removedType = BgkCatalogEditor.Remove(edited, "01-10", "200", [used]);
                Check(removedType.Entries.Single(entry => entry.Key == "01-10").Types.Count == 1, "unreferenced type was not removed");
                var removedBranch = BgkCatalogEditor.Remove(added, "02-10", null, []);
                Check(removedBranch.Entries.Count == 1, "unreferenced BGK branch was not removed");
                var branch = new Catalog<BgkEntry>(stamp, [new("01", "Root", "", [new("100", "Roottyp")]), new("01-10", "Kind", "", [new("200", "Typ")])]);
                var reference = new MappingRule { BgkKey = "01-10", TypeNumber = "200" };
                var remapped = BgkCatalogEditor.UpdateAndRemap(branch, "01", new("02", "Root neu", "", [new("101", "Roottyp")]),
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["100"] = "101" }, [reference]);
                Check(remapped.Catalog.Entries.Select(entry => entry.Key).SequenceEqual(["02", "02-10"])
                    && remapped.Mappings.Single().BgkKey == "02-10" && remapped.Mappings.Single().TypeNumber == "200",
                    "Renaming a BGK key must move its complete descendant branch and preserve exact mapped types.");
                var renameType = BgkCatalogEditor.UpdateAndRemap(branch, "01-10", new("01-10", "Kind", "", [new("201", "Typ neu")]),
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["200"] = "201" }, [reference]);
                Check(renameType.Mappings.Single().TypeNumber == "201" && renameType.Catalog.Entries.Single(entry => entry.Key == "01-10").Types.Single().Number == "201",
                    "Renaming a referenced BGK type number must update the mapping key atomically.");
                var twoTypes = new Catalog<BgkEntry>(stamp, [new("03", "Two", "", [new("A", "Old A"), new("B", "Old B")])]);
                var mappedB = new MappingRule { BgkKey = "03", TypeNumber = "B" };
                Reject(() => BgkCatalogEditor.UpdateAndRemap(twoTypes, "03",
                    new("03", "Two", "", [new("B", "Former A")]),
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["A"] = "B" }, [mappedB]));
                Check(mappedB.TypeNumber == "B" && twoTypes.Entries.Single().Types.Count == 2,
                    "Rejecting a reused mapped type number must leave input mappings and catalog untouched.");
                Reject(() => BgkCatalogEditor.Update(added, "02-10", new("///", "Unsichtbar", "", []), []));
                var nested = new Catalog<BgkEntry>(stamp, [new("01", "Root", "", []), new("01-10", "Branch", "", []), new("01-10-20", "Leaf", "", [new("30", "Nested type")])]);
                Check(BgkCatalogEditor.Remove(nested, "01", null, []).Entries.Count == 0, "removing a parent did not remove its complete nested BGK branch");
                Reject(() => BgkCatalogEditor.Remove(nested, "01", null, [new MappingRule { BgkKey = "01-10-20", TypeNumber = "30" }]));
                Reject(() => BgkCatalogEditor.Add(added, new("02-10", "Duplikat", "", [])));
            });
            Test("Explicit built-in volume is allowed only as instance VOLUME", () => {
                var p = ValidTemplate(); var src = p.Mappings[0].Positions[0].Quantity!.Source!;
                src.Kind = ParameterKind.BuiltIn; src.BuiltInId = "HOST_VOLUME_COMPUTED"; src.Name = "Volumen"; src.Spec = "VOLUME"; src.Scope = ParameterScope.Instance;
                p.Mappings[0].Positions[0].Quantity!.Unit = "m3";
                Check(!TemplateValidator.Validate(p).Any(d => d.Severity == DiagnosticSeverity.Error), "Explicit built-in instance volume rejected");
                src.Scope = ParameterScope.Type;
                Check(TemplateValidator.Validate(p).Any(d => d.Code == "BUILTIN_SOURCE"), "Built-in volume at type scope accepted");
                src.Scope = ParameterScope.Instance; src.Spec = "TEXT";
                Check(TemplateValidator.Validate(p).Any(d => d.Code == "BUILTIN_SOURCE"), "Built-in volume as TEXT accepted");
                var editor = new BIMassist.Ava.Views.ParameterSourceEditor([], new() { Kind = ParameterKind.BuiltIn, BuiltInId = "HOST_VOLUME_COMPUTED", Name = "Volumen", Spec = "VOLUME", Scope = ParameterScope.Instance });
                var selected = editor.ReadSource();
                Check(selected.Kind == ParameterKind.ByName && selected.Name == "Volumen" && selected.BuiltInId.Length == 0
                    && selected.Spec == "VOLUME" && selected.Scope == ParameterScope.Instance,
                    "legacy BuiltIn source was not simplified to a parameter-name source in the editor");
                var kinds = ((System.Windows.Controls.ComboBox)typeof(BIMassist.Ava.Views.ParameterSourceEditor)
                    .GetField("kind", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(editor)!).Items
                    .Cast<System.Windows.Controls.ComboBoxItem>().Select(item => (ParameterKind)item.Tag).ToArray();
                Check(kinds.SequenceEqual([ParameterKind.ByName, ParameterKind.SharedGuid]),
                    "Parameter source menu must list exact name first, then explicit shared GUID only");
            });
            Test("BuiltIn sources do not advertise unsupported MATERIAL reads", () =>
                Check(!BuiltInParameterCatalog.Specifications.Contains("MATERIAL", StringComparer.Ordinal),
                    "MATERIAL is offered for BuiltIn quantity sources although the Revit reader cannot read it"));
            Test("Missing quantity warning identifies the exact LV position", () => {
                var p = ValidTemplate(); p.Mappings[0].Positions[0].Quantity = null;
                p.LvCatalog.Entries.Add(new("id2", "b", ["09", "25", "0110"], "09.25.0110", "Rohrbogen", "", "St"));
                p.Mappings[0].Positions.Add(new() { LvItemId = "id2", Quantity = null });
                var warnings = TemplateValidator.Validate(p).Where(d => d.Code == "QUANTITY_MISSING").ToArray();
                Check(warnings.Length == 2
                    && warnings.Any(d => d.Path.Contains("09.25.0100 — Rohr", StringComparison.Ordinal))
                    && warnings.Any(d => d.Path.Contains("09.25.0110 — Rohrbogen", StringComparison.Ordinal))
                    && warnings.All(d => d.Message.Contains("diese LV-Position", StringComparison.Ordinal)),
                    "Missing quantity warnings do not identify each position independently");
            });
            Test("Checklist uses independent scope and branch-specific reading requirements", () => {
                var p = ValidTemplate(); p.Mappings[0].Conditions.Add(new() { Source = new() { Kind = ParameterKind.LocalFamily, Name = "Flag", Spec = "YESNO" }, Operand = OperandKind.Boolean, Boolean = true });
                var checks = ChecklistBuilder.Build(p);
                Check(checks.Any(c => c.Kind == "Prüfumfang" && c.Requirement.Contains(p.ReviewScope)), "independent scope missing");
                Check(checks.Count(c => c.Kind == "Identifikation") == 2, "identification bindings missing");
                Check(checks.Any(c => c.Kind == "Bedingung" && c.Requirement.Contains("nicht auswertbar")), "missing condition interpreted as false");
                Check(checks.Any(c => c.Kind == "Menge" && c.AppliesTo.Contains("nur bei erfüllten")), "quantity not branch specific");
                Check(checks.Any(c => c.Requirement.Contains("schreibgeschützt")), "read-only/formula semantics missing");
                p.Mappings.Clear(); Check(ChecklistBuilder.Build(p).Count(c => c.Kind == "Menge") == 0, "stale checklist");
            });
            Test("Editor safely imports validates and tracks saved state", () => {
                var editor = new TemplateEditor(); var p = ValidTemplate();
                editor.ImportJson(TemplateJson.Serialize(p)); Check(editor.IsDirty && editor.Document.ProfileId == p.ProfileId, "import identity/dirty");
                var before = TemplateJson.Serialize(editor.Document);
                Reject(() => editor.ImportJson("null")); Check(TemplateJson.Serialize(editor.Document) == before, "failed import replaced state");
                Reject(() => editor.ReplaceLv(new(new("", "", ""), []))); Check(TemplateJson.Serialize(editor.Document) == before, "catalog replacement lost references");
                p.Mappings[0].Positions[0].LvItemId = "invalid"; Reject(() => editor.ImportJson(TemplateJson.Serialize(p)));
                Check(TemplateJson.Serialize(editor.Document) == before, "semantic failure replaced state");
                string path = Path.Combine(Environment.GetEnvironmentVariable("TMPDIR")!, "ava-test-" + Guid.NewGuid() + ".json");
                try {
                    editor.SaveAs(path); Check(!editor.IsDirty && File.Exists(path), "save state");
                    editor.Document.Name = "Changed"; Check(editor.IsDirty, "metadata not tracked");
                    editor.Open(path); Check(!editor.IsDirty && editor.Document.Name == "Neue AVA-Vorlage", "open state");
                    var rule = TemplateJson.Copy(editor.Document.Mappings[0]); rule.Conditions.Add(new() { Source = new() { Kind = ParameterKind.LocalFamily, Name = "Flag", Spec = "YESNO" }, Operand = OperandKind.Boolean });
                    editor.UpsertMapping(rule); Check(editor.Document.Mappings.Count == 1 && editor.Document.Mappings[0].Conditions.Count == 1, "update duplicated rule");
                    editor.RemoveMapping(rule.Id); Check(editor.Document.Mappings.Count == 0 && editor.IsDirty, "remove failed");
                } finally { if (File.Exists(path)) File.Delete(path); }
                var id = editor.Document.ProfileId; editor.New(); Check(editor.Document.ProfileId != id && !editor.IsDirty, "new identity");
            });
            Test("Malformed UTF8 is rejected and failed Open preserves document path and dirty state", () => {
                string directory = Path.Combine(Environment.GetEnvironmentVariable("TMPDIR") ?? throw new Exception("TMPDIR is required"), "ava-utf8-" + Guid.NewGuid());
                Directory.CreateDirectory(directory);
                try {
                    var editor = new TemplateEditor(); editor.ImportJson(TemplateJson.Serialize(ValidTemplate()));
                    string active = Path.Combine(directory, "active.json"), malformed = Path.Combine(directory, "malformed.json");
                    var json = TemplateJson.Serialize(ValidTemplate());
                    var bytes = Encoding.UTF8.GetBytes(json);
                    int nameStart = json.IndexOf("AVA_Anzahl", StringComparison.Ordinal);
                    Check(nameStart >= 0, "local source name missing from test fixture");
                    bytes[Encoding.UTF8.GetByteCount(json.AsSpan(0, nameStart))] = 0xFF;
                    File.WriteAllBytes(malformed, bytes);
                    foreach (bool dirty in new[] { false, true }) {
                        editor.SaveAs(active, AvaTemplateDestination.Choose(active, editor.Document, [], _ => true)
                            ?? throw new Exception("Test overwrite consent was unexpectedly cancelled."), []);
                        if (dirty) editor.Document.Name = "Unsaved metadata";
                        var document = editor.Document; var before = TemplateJson.Serialize(document);
                        var path = editor.FilePath;
                        Check(editor.IsDirty == dirty, "incorrect initial dirty state");
                        Reject(() => editor.Open(malformed));
                        Check(ReferenceEquals(editor.Document, document) && TemplateJson.Serialize(editor.Document) == before, "failed Open replaced or changed active document");
                        Check(editor.FilePath == path && editor.IsDirty == dirty, "failed Open changed path or dirty state");
                    }
                    try { TemplateJson.Load(malformed); throw new Exception("malformed UTF8 accepted"); }
                    catch (InvalidDataException ex) { Check(ex.InnerException is DecoderFallbackException, "UTF8 decoding failure was not wrapped as InvalidDataException"); }
                    File.WriteAllBytes(malformed, new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(json)).ToArray());
                    Check(TemplateJson.Serialize(TemplateJson.Load(malformed)) == json, "valid UTF8 BOM no longer loads unchanged");
                } finally { Directory.Delete(directory, true); }
            });
            Test("UI handles invalid input as recoverable rather than an unhandled dispatcher error", () => {
                var classifier = typeof(BIMassist.Ava.Views.EditorUi).GetMethod("IsInputError", BindingFlags.Static | BindingFlags.NonPublic);
                Check(classifier != null, "shared UI input-error classifier missing");
                bool Handles(Exception error) => (bool)classifier!.Invoke(null, [error])!;
                Check(Handles(new InvalidDataException("invalid JSON or mapping")), "InvalidDataException is not IOException and must be handled explicitly");
                Check(Handles(new IOException()) && Handles(new UnauthorizedAccessException()), "file errors not handled");
                Check(!Handles(new NullReferenceException()), "programming errors must not be disguised as invalid input");
            });
            Test("Queued BGK snapshot identity reflects the live editor draft", () => {
                var window = new AvaTemplateWindow { PendingPrompt = () => System.Windows.MessageBoxResult.No };
                try {
                    var documentEditor = (TemplateEditor)typeof(AvaTemplateWindow)
                        .GetField("editor", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                    string original = window.BgkRevitCatalogIdentity;
                    documentEditor.Document.TypeIdentification.Scope = ParameterScope.Instance;
                    Check(window.BgkRevitCatalogIdentity != original,
                        "Changing identification sources after queue must invalidate a captured BGK catalog snapshot");
                } finally { window.Close(); }
            });
            Test("WPF editor is public parameterless resizable and has all work areas", () => {
                var w = new BIMassist.Ava.Views.AvaTemplateWindow();
                Check(w.ResizeMode == System.Windows.ResizeMode.CanResize && w.MinWidth >= 800, "window layout");
                w.Measure(new System.Windows.Size(1180, 800)); w.Arrange(new System.Windows.Rect(0, 0, 1180, 800)); w.UpdateLayout();
                var tabs = (System.Windows.Controls.TabControl)w.FindName("EditorTabs");
                Check(tabs.Items.Count == 8, "profile, three catalog, mapping, checklist, diagnostic and quantity tabs");
                var headers = tabs.Items.Cast<System.Windows.Controls.TabItem>().Select(item => item.Header?.ToString()).ToArray();
                Check(headers[^1] == "8 Mengenermittlung", "quantity takeoff must be the final editor tab");
                Check(headers.Any(header => header!.Contains("BGK-Katalog", StringComparison.Ordinal))
                    && headers.Any(header => header!.Contains("LV-Katalog", StringComparison.Ordinal))
                    && headers.Any(header => header!.Contains("Parameter-Katalog", StringComparison.Ordinal)),
                    "catalog types must be separate top-level tabs");
                Check(w.FindName("ProfileName") is System.Windows.Controls.TextBox, "name editor missing");
                w.Close();
            });
            Test("Entering local parameter name last refreshes available units", () => {
                var source = new BIMassist.Ava.Views.ParameterSourceEditor([], new() { Kind = ParameterKind.LocalFamily, Spec = "LENGTH" });
                bool validSourceNotified = false;
                source.SourceChanged += () => validSourceNotified = source.ReadSource().Spec == "LENGTH";
                var name = (System.Windows.Controls.TextBox)typeof(BIMassist.Ava.Views.ParameterSourceEditor).GetField("name", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(source)!;
                name.Text = "Wanddicke";
                Check(validSourceNotified, "typing the final required name leaves unit choices empty");
            });
            Test("Parameter editor exposes universal name lookup and retains source identity", () => {
                var p = ValidTemplate();
                var source = new BIMassist.Ava.Views.ParameterSourceEditor(p.ParameterCatalog.Entries, p.Mappings[0].Positions[0].Quantity!.Source!);
                var value = source.ReadSource(); Check(value.Kind == ParameterKind.ByName && value.Spec == "NUMBER" && value.Scope == ParameterScope.Instance, "legacy name source was not simplified in UI");
                var sourceLabel = source.Children.OfType<System.Windows.Controls.TextBlock>().Select(x => x.Text).FirstOrDefault();
                Check(sourceLabel != null && sourceLabel.Contains("Parameterquelle", StringComparison.Ordinal), "Parameter source label missing");
                var kinds = (System.Windows.Controls.ComboBox)typeof(BIMassist.Ava.Views.ParameterSourceEditor).GetField("kind", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(source)!;
                Check(kinds.Items.OfType<System.Windows.Controls.ComboBoxItem>().Select(x => (ParameterKind)x.Tag)
                    .SequenceEqual([ParameterKind.ByName, ParameterKind.SharedGuid]), "Expected exact name first, with shared GUID as the only alternative");
                Check(kinds.Items.OfType<System.Windows.Controls.ComboBoxItem>().Single(x => x.Tag is ParameterKind.ByName)
                    .Content.ToString()!.Contains("Systemfamilie", StringComparison.Ordinal), "universal name source scope is not explained");
                var namedTemplate = ValidTemplate();
                namedTemplate.Mappings[0].Positions[0].Quantity!.Source!.Kind = ParameterKind.ByName;
                Check(TemplateJson.Deserialize(TemplateJson.Serialize(namedTemplate)).Mappings[0].Positions[0].Quantity!.Source!.Kind == ParameterKind.ByName,
                    "Name source not preserved in template JSON");
                var mapping = new BIMassist.Ava.Views.MappingEditorWindow(p, p.Mappings[0]);
                var rule = mapping.BuildRule(); Check(rule.Id == p.Mappings[0].Id && rule.BgkKey == "09-25" && rule.TypeNumber == "100" && rule.Positions[0].LvItemId == "id", "mapping edits lose identity");
                Check(rule.Positions[0].Quantity!.Source!.Kind == ParameterKind.LocalFamily, "metadata-only mapping edit rewrote the stored source"); mapping.Close();
                var position = new BIMassist.Ava.Views.PositionEditorWindow(p, p.Mappings[0].Positions[0]);
                var edited = position.BuildPosition();
                Check(edited.Id == p.Mappings[0].Positions[0].Id && edited.LvItemId == "id", "position edits lose identity");
                Check(edited.Quantity!.Source!.Kind == ParameterKind.ByName && edited.Quantity.Source.Spec == "NUMBER" && edited.Quantity.Source.Scope == ParameterScope.Instance && edited.Quantity.Unit == "St", "position editor did not preserve exact name, scope, specification, or unit");
                position.Close();
            });
            Test("X82 preserves hierarchical text keys", () => {
                var c = Read("ReadX82", Encoding.UTF8.GetBytes("<GAEB xmlns='http://www.gaeb.de/GAEB_DA_XML/DA82/3.3'><Award><BoQ ID='b'><BoQBody><BoQCtgy RNoPart='01'><BoQBody><BoQCtgy RNoPart='09'><BoQBody><Itemlist><Item ID='i' RNoPart='0010'><QU>m</QU><Description><CompleteText><OutlineText><p>A <span>B</span></p></OutlineText></CompleteText></Description></Item></Itemlist></BoQBody></BoQCtgy></BoQBody></BoQCtgy></BoQBody></BoQ></Award></GAEB>"));
                Check(c["Entries"]![0]!["Ordinal"]!.GetValue<string>() == "01.09.0010", "OZ hierarchy lost");
                Check(c["Entries"]![0]!["Text"]!.GetValue<string>() == "A B", "nested text lost");
                Check(c["Source"]!["Sha256"]!.GetValue<string>().Length == 64, "source hash missing");
            });
            Test("BGK preserves leading zero and type text", () => {
                var c = Read("ReadBgk", Encoding.UTF8.GetBytes("<Baugruppe><Key>01-02</Key><Description>Root</Description><Typmarkierungen><Typmarkierung><Typnummer>001</Typnummer><Typbezeichnung>Type</Typbezeichnung></Typmarkierung></Typmarkierungen><Baugruppen><Baugruppe><Key>01-02-03</Key><Typmarkierungen/></Baugruppe></Baugruppen></Baugruppe>"));
                Check(c["Entries"]!.AsArray().Count == 2 && c["Entries"]![0]!["Types"]![0]!["Number"]!.GetValue<string>() == "001", "BGK/type keys changed");
            });
            Test("Legacy BGK XML imports a wrapped hierarchy, categories and exact type identifiers", () => {
                const string xml = """
                    <Baugruppe><Key>///</Key><RootNode>true</RootNode><Baugruppen>
                      <Baugruppe><Key>01</Key><Description>Hauptgruppe &amp; Rohr</Description><Category>Los A</Category><Baugruppen>
                        <Baugruppe><Key>01-10</Key><Description>Teilgruppe</Description><Category>Rohrbau</Category><Typmarkierungen>
                          <Typmarkierung><Typnummer>001</Typnummer><Typbezeichnung>Typ &lt;A&gt;</Typbezeichnung></Typmarkierung>
                          <Typmarkierung><Typnummer>1</Typnummer><Typbezeichnung>Separater Typ</Typbezeichnung></Typmarkierung>
                        </Typmarkierungen></Baugruppe>
                      </Baugruppen></Baugruppe>
                      <Baugruppe><Key>02</Key><Description>Zweite Hauptgruppe</Description></Baugruppe>
                    </Baugruppen></Baugruppe>
                    """;
                using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
                var imported = CatalogReaders.ReadBgk(input, "legacy.xml");
                Check(imported.Entries.Count == 4 && imported.Entries.Single(entry => entry.Key == "01").Category == "Los A"
                    && imported.Entries.Single(entry => entry.Key == "01-10").Types.SequenceEqual([new("001", "Typ <A>"), new("1", "Separater Typ")]),
                    "Legacy XML hierarchy, categories or exact type values changed on import");
            });
            Test("BGK collapse leaves the first level visible without children", TestBgkCatalogCollapse);
            Test("Existing BGK can start a new type while retaining old category metadata", TestBgkNewType);
            Test("BGK toolbar posts only the exact current catalog type and exposes no BGK XML import", TestBgkCatalogActions);
            Test("X31 selection plan unions quantity and group IDs and preserves incomplete-group warning", () =>
            {
                var group = new X31ReviewRow(1, "44.20.0200", "item-1", X31ReviewRowKind.GroupComment,
                    "Baubereich: M-Technik1", "", null, "Baubereich", "M-Technik1", ["101", "102"], true);
                var quantity = new X31ReviewRow(2, "44.31.0200", "item-2", X31ReviewRowKind.Quantity,
                    "Revit-ElementID: 103", "1,235=", "103", "Baubereich", "M-Technik1", ["103"], false);
                var plan = X31ElementSelectionPlanner.FromRows([group, quantity]);
                Check(new HashSet<string>(plan.ElementIds, StringComparer.Ordinal).SetEquals(["101", "102", "103"]),
                    "Selected rows did not produce the union of their full ElementIDs.");
                Check(plan.SelectionIncomplete, "Incomplete group mapping was lost from the selection plan.");
            });
            Test("X31 group expansion recursively includes nested Revit-group members without cycles", () =>
            {
                var groups = new Dictionary<long, long[]> { [100] = [200, 300], [200] = [400], [400] = [100] };
                var expanded = X31ElementSelectionPlanner.ExpandGroupMembers([100, 500],
                    id => groups.TryGetValue(id, out var members) ? members : Array.Empty<long>());
                Check(new HashSet<long>(expanded).SetEquals([100, 200, 300, 400, 500]),
                    "Nested group members were omitted or duplicated indefinitely.");
            });
            Test("X31 review table sends selected rows to its injected action without Revit API calls", () =>
            {
                var group = new X31ReviewRow(1, "44.20.0200", "item-1", X31ReviewRowKind.GroupComment,
                    "Baubereich: M-Technik1", "", null, "Baubereich", "M-Technik1", ["101", "102"], false);
                var quantity = new X31ReviewRow(2, "44.31.0200", "item-2", X31ReviewRowKind.Quantity,
                    "Revit-ElementID: 103", "1=", "103", "Baubereich", "M-Technik1", ["103"], false);
                X31SelectionPlan? request = null; bool isolate = false;
                var window = new X31ReviewWindow(new X31ReviewDocument("sample.x31", [group, quantity], []),
                    (plan, isolateRequested) => { request = plan; isolate = isolateRequested; });
                try
                {
                    Check(window.Title == "Prüfung der Mengenermittlung", "The X31 review window title is not the requested name.");
                    var headers = window.ReviewGrid.Columns.Select(column => column.Header?.ToString()).ToArray();
                    Check(!headers.Contains("Revit-ElementID", StringComparer.Ordinal)
                        && !headers.Contains("Bereich / Gewerk", StringComparer.Ordinal),
                        "The review table must not show the Revit ElementID or group-label columns.");
                    window.ReviewGrid.SelectedItems.Add(group);
                    window.ReviewGrid.SelectedItems.Add(quantity);
                    Check(request is null, "Changing the list selection executed a Revit action before a button click.");
                    window.IsolateButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Check(request is not null && new HashSet<string>(request.ElementIds, StringComparer.Ordinal).SetEquals(["101", "102", "103"]),
                        "Selected X31 rows were not forwarded as the combined ID request.");
                    Check(isolate, "The temporary-isolate mode was not forwarded to the external-event boundary.");
                }
                finally { window.Close(); }
            });
            Test("X82 LV viewer displays OZ, short text, quantity, unit and EP and updates the selected long text", () =>
            {
                var path = Path.Combine(AppContext.BaseDirectory, "bimassist-viewer-" + Guid.NewGuid().ToString("N") + ".x82");
                File.WriteAllText(path, "<GAEB xmlns=\"http://www.gaeb.de/GAEB_DA_XML/DA82/3.3\"><Award><BoQ ID=\"B\"><BoQInfo><Name>Test-LV</Name></BoQInfo><BoQBody><Itemlist><Remark ID=\"R1\"><Description><OutlineText><p><span>Relevanter Hinweistext</span></p></OutlineText></Description></Remark><Item ID=\"I\" RNoPart=\"0010\"><OutlineText><p><span>Kurztext</span></p></OutlineText><Qty>2.5</Qty><QtyDeterm><Qty>9.75</Qty></QtyDeterm><QU>m2</QU><UP>12.50</UP><DetailTxt><p><span>Langtext-Inhalt</span></p></DetailTxt></Item></Itemlist></BoQBody></BoQ></Award></GAEB>");
                var window = LvX82ViewerWindow.Create(path);
                try
                {
                    var boq = (System.Windows.Controls.TreeViewItem)window.PositionTree.Items[0];
                    var position = boq.Items.Cast<System.Windows.Controls.TreeViewItem>().Single(item => item.Header is System.Windows.Controls.Grid);
                    var cells = ((System.Windows.Controls.Grid)position.Header).Children.OfType<System.Windows.Controls.TextBlock>().Select(cell => cell.Text).ToArray();
                    Check(cells.Length == 5 && cells[0] == "0010" && cells[1] == "Kurztext"
                        && decimal.TryParse(cells[2], System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.CurrentCulture, out var quantity) && quantity == 9.75m
                        && cells[3] == "m2" && cells[4] == "12,50", "LV tree position cells were not populated from the X82 file: " + string.Join("|", cells));
                    position.IsSelected = true;
                    Check(window.LongTextView.Text.Contains("Langtext-Inhalt", StringComparison.Ordinal), "Selecting an LV position did not display its long text below the tree.");
                    var note = boq.Items.Cast<System.Windows.Controls.TreeViewItem>().Single(item => item.Header?.ToString()?.Contains("Relevanter Hinweistext", StringComparison.Ordinal) == true);
                    note.IsSelected = true;
                    Check(window.LongTextView.Text.Contains("Relevanter Hinweistext", StringComparison.Ordinal),
                        "The LV viewer omitted the retained GAEB note text.");
                }
                finally { window.Close(); File.Delete(path); }
            });
            Test("X82 viewer opens BoQs without expanding their first-level titles", () => {
                var path = Path.Combine(Path.GetTempPath(), "ava-nested-viewer-" + Guid.NewGuid().ToString("N") + ".x82");
                File.WriteAllText(path, """
                    <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3"><Award><BoQ ID="B">
                      <BoQInfo><Name>Test-LV</Name></BoQInfo>
                      <BoQBody><BoQCtgy ID="C" RNoPart="01"><LblTx>First title</LblTx>
                        <BoQBody><Itemlist><Item ID="I" RNoPart="0010"><Qty>1</Qty><QU>St</QU></Item></Itemlist></BoQBody>
                      </BoQCtgy></BoQBody>
                    </BoQ></Award></GAEB>
                    """);
                try
                {
                    var window = LvX82ViewerWindow.Create(path);
                    try
                    {
                        var boq = (System.Windows.Controls.TreeViewItem)window.PositionTree.Items[0];
                        var title = (System.Windows.Controls.TreeViewItem)boq.Items[0];
                        Check(boq.IsExpanded && title.HasItems && !title.IsExpanded, "X82 viewer expanded past the first-level titles");
                    }
                    finally { window.Close(); }
                }
                finally { File.Delete(path); }
            });
            Test("UTF16 parameters keep GUID and spec", () =>
            {
                var text = "*PARAM\tGUID\tNAME\tDATATYPE\tGROUP\nPARAM\t9af4d36c-6267-47f9-af4b-eb8ac2a0fc49\tAVA_Anzahl\tINTEGER\t1\n";
                var c = Read("ReadSharedParameters", Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray());
                Check(c["Entries"]![0]!["Spec"]!.GetValue<string>() == "INTEGER", "spec changed");
                Check(c["Entries"]![0]!["Guid"]!.GetValue<string>() == "9af4d36c-6267-47f9-af4b-eb8ac2a0fc49", "GUID changed");
            });
            Test("Readers reject wrong XML and DTD", () => {
                Reject(() => Read("ReadX82", Encoding.UTF8.GetBytes("<GAEB/>")));
                Reject(() => Read("ReadBgk", Encoding.UTF8.GetBytes("<!DOCTYPE Baugruppe [<!ENTITY x 'bad'>]><Baugruppe><Key>&x;</Key></Baugruppe>")));
            });
            if (args.Length > 0) Test("Actual read-only reference catalogs", () => {
                var lv = Read("ReadX82", File.ReadAllBytes(Path.Combine(args[0], "StammLV Stand 09.07.2026.x82")));
                var bg = Read("ReadBgk", File.ReadAllBytes(Path.Combine(args[0], "SEBD_67_203_BGK_StammLV_30.10.2026.xml")));
                var sp = Read("ReadSharedParameters", File.ReadAllBytes(Path.Combine(args[0], "SEBD-Vorlage Gemeinsamgenutze Parameter.txt")));
                Check(lv["Entries"]!.AsArray().Count == 2272, "LV count");
                Check(bg["Entries"]!.AsArray().Count == 254 && bg["Entries"]!.AsArray().Sum(x => x!["Types"]!.AsArray().Count) == 776, "BGK count");
                Check(sp["Entries"]!.AsArray().Count == 95, "parameter count");
                var editor = new TemplateEditor();
                using var lvStream = File.OpenRead(Path.Combine(args[0], "StammLV Stand 09.07.2026.x82"));
                using var bgkStream = File.OpenRead(Path.Combine(args[0], "SEBD_67_203_BGK_StammLV_30.10.2026.xml"));
                using var parameterStream = File.OpenRead(Path.Combine(args[0], "SEBD-Vorlage Gemeinsamgenutze Parameter.txt"));
                editor.ReplaceLv(CatalogReaders.ReadX82(lvStream, "StammLV.x82"));
                editor.ReplaceBgk(CatalogReaders.ReadBgk(bgkStream, "BGK.xml"));
                editor.ReplaceParameters(CatalogReaders.ReadSharedParameters(parameterStream, "Parameter.txt"));
                editor.Document.Name = "TECHNISCHER TEST – keine fachlich freigegebene Zuordnung";
                editor.Document.ReviewScope = "Testbereich unabhängig von BGK; kein ausführbarer Modellfilter";
                var b = editor.Document.BgkCatalog.Entries.First(b => b.Types.Count > 0);
                var l = editor.Document.LvCatalog.Entries.First(l => l.Unit == "St");
                var p = editor.Document.ParameterCatalog.Entries.Single(p => p.Name == "AVA_Anzahl");
                editor.UpsertMapping(new() { BgkKey = b.Key, TypeNumber = b.Types[0].Number, Positions = [new() { LvItemId = l.Id,
                        Quantity = new() { Source = new() { Kind = ParameterKind.SharedGuid, SharedGuid = p.Guid, Name = p.Name, Spec = p.Spec, Scope = ParameterScope.Instance }, Unit = "St" } }] });
                string directory = Path.Combine(Environment.GetEnvironmentVariable("TMPDIR") ?? Path.GetTempPath(), "ava-roundtrip-" + Guid.NewGuid());
                Directory.CreateDirectory(directory);
                try {
                    string saved = Path.Combine(directory, "saved.json"), exported = Path.Combine(directory, "export.json");
                    editor.SaveAs(saved); editor.Export(exported);
                    Check(!editor.IsDirty && editor.FilePath == saved, "export changed save state");
                    var imported = new TemplateEditor(); imported.ImportJson(File.ReadAllText(exported));
                    Check(imported.IsDirty && imported.FilePath == null, "import must be an unsaved portable copy");
                    Check(TemplateJson.Serialize(imported.Document) == TemplateJson.Serialize(editor.Document), "real catalogs or rule changed in roundtrip");
                    Check(ChecklistBuilder.Build(imported.Document).SequenceEqual(ChecklistBuilder.Build(editor.Document)), "derived checklist changed in roundtrip");
                    var dialog = new BIMassist.Ava.Views.MappingEditorWindow(imported.Document, imported.Document.Mappings[0]);
                    Check(TemplateJson.Serialize(new AvaTemplate { Mappings = [dialog.BuildRule()] }).Contains(p.Guid.ToString()), "shared quantity GUID lost by real-catalog dialog");
                    dialog.Close();
                } finally { Directory.Delete(directory, true); }
            });
            Console.WriteLine($"PASS {passed} tests");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    private static void Test(string name, Action action) { action(); passed++; Console.WriteLine("PASS " + name); }
    private static AvaTemplate ValidTemplate()
    {
        var p = new AvaTemplate { ReviewScope = "Kategorie Rohre, unabhängig von BGK" };
        p.BgkCatalog.Entries.Add(new("09-25", "Rohr", "", [new("100", "Typ")]));
        p.LvCatalog.Entries.Add(new("id", "b", ["09", "25", "0100"], "09.25.0100", "Rohr", "", "St"));
        p.Mappings.Add(new() { BgkKey = "09-25", TypeNumber = "100", Positions = [new() { LvItemId = "id", Quantity = new() { Source = new() { Kind = ParameterKind.LocalFamily, Name = "AVA_Anzahl", Spec = "NUMBER", Scope = ParameterScope.Instance }, Unit = "St" } }] });
        return p;
    }
    private static void TestBgkCatalogCollapse()
    {
        var path = Path.Combine(Path.GetTempPath(), "bgk-collapse-" + Guid.NewGuid().ToString("N") + ".json");
        var template = ValidTemplate();
        template.BgkCatalog.Entries.Add(new("09", "Wurzel A", "", []));
        template.BgkCatalog.Entries.Add(new("12", "Wurzel B", "", [new("300", "Typ B")]));
        var window = new AvaTemplateWindow { PendingPrompt = () => System.Windows.MessageBoxResult.No };
        try
        {
            TemplateJson.Save(path, template);
            Check(window.OpenPath(path, import: true), "Cannot open BGK hierarchy fixture");
            var tabs = (System.Windows.Controls.TabControl)window.FindName("EditorTabs");
            tabs.SelectedIndex = 1;
            window.Show();
            var tree = PrivateField<System.Windows.Controls.TreeView>(window, "bgkCatalogTree");
            var expand = PrivateField<System.Windows.Controls.Button>(window, "bgkExpandAll");
            var collapse = PrivateField<System.Windows.Controls.Button>(window, "bgkCollapseAll");
            Click(expand);
            Check(tree.Items.OfType<System.Windows.Controls.TreeViewItem>().All(row => row.HasItems && row.IsExpanded),
                "Fixture must exercise expanded nodes in both branches");
            Click(collapse);
            window.UpdateLayout();
            Check(tree.Items.Count == 2 && tree.Items.OfType<System.Windows.Controls.TreeViewItem>().All(row => row.IsVisible && !row.IsExpanded
                && row.Items.OfType<System.Windows.Controls.TreeViewItem>().All(child => !child.IsVisible)),
                "BGK has no synthetic root: collapse must hide all descendants of every top-level entry");
            var search = PrivateField<System.Windows.Controls.TextBox>(window, "bgkCatalogSearch");
            Click(expand);
            search.Text = "09";
            Check(tree.Items.Count == 1, "Search must hide one of the previously expanded roots");
            Click(collapse);
            search.Clear(); window.UpdateLayout();
            Check(tree.Items.Count == 2 && tree.Items.OfType<System.Windows.Controls.TreeViewItem>().All(row => !row.IsExpanded),
                "Clearing the search must not undo the collapsed BGK state");
        }
        finally { window.Close(); File.Delete(path); }
    }

    private static T PrivateField<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private static void Click(System.Windows.Controls.Button button) =>
        button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));

    private static void ClickMenu(System.Windows.Controls.Button button, string caption) =>
        button.ContextMenu!.Items.OfType<System.Windows.Controls.MenuItem>()
            .Single(item => Equals(item.Header, caption))
            .RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));

    private static void TestBgkNewType()
    {
        var existing = new BgkEntry("09-25", "Rohr", "Altkategorie", [new("100", "Vorhanden")]);
        var window = new BgkEntryEditorWindow(existing, "100");
        try
        {
            window.Show();
            var root = (System.Windows.Controls.DockPanel)window.Content;
            var panel = (System.Windows.Controls.StackPanel)root.Children.OfType<System.Windows.Controls.ScrollViewer>().Single().Content;
            var buttons = panel.Children.OfType<System.Windows.Controls.Button>().Concat(
                panel.Children.OfType<System.Windows.Controls.WrapPanel>().SelectMany(row => row.Children.OfType<System.Windows.Controls.Button>()));
            var newType = buttons.SingleOrDefault(button => Equals(button.Content, "Neuen Typ eingeben"));
            Check(newType != null, "A selected type needs an explicit action to start a new type");
            Click(newType!);
            var number = PrivateField<System.Windows.Controls.TextBox>(window, "typeNumber");
            var description = PrivateField<System.Windows.Controls.TextBox>(window, "typeDescription");
            Check(!number.IsReadOnly && number.Text == "" && description.Text == "", "New type input must be empty and writable");
            number.Text = "200"; description.Text = "Neu";
            Click(buttons.Single(button => Equals(button.Content, "Typ hinzufügen")));
            var rows = PrivateField<System.Windows.Controls.DataGrid>(window, "types").Items.OfType<BgkType>().ToArray();
            Check(rows.SequenceEqual([new BgkType("100", "Vorhanden"), new BgkType("200", "Neu")]), "Adding must not change the existing type");
            Check(!panel.Children.OfType<System.Windows.Controls.TextBlock>().Any(label => label.Text == "Kategorie"), "Category must not be editable");
        }
        finally { window.Close(); }
    }

    private static void TestBgkCatalogActions()
    {
        var path = Path.Combine(Path.GetTempPath(), "bgk-actions-" + Guid.NewGuid().ToString("N") + ".json");
        var template = ValidTemplate();
        template.BgkCatalog.Entries.Single(entry => entry.Key == "09-25").Types.Add(new("001:2", "Bauteil"));
        TemplateJson.Save(path, template);
        var window = new AvaTemplateWindow { PendingPrompt = () => System.Windows.MessageBoxResult.No };
        var editorErrors = new List<Exception>();
        window.ErrorReporter = editorErrors.Add;
        try
        {
            Check(window.OpenPath(path, import: true), "Cannot open BGK action fixture");
            var tabs = (System.Windows.Controls.TabControl)window.FindName("EditorTabs");
            tabs.SelectedIndex = 1;
            window.Show();
            var tree = PrivateField<System.Windows.Controls.TreeView>(window, "bgkCatalogTree");
            var editor = PrivateField<TemplateEditor>(window, "editor");
            var status = (System.Windows.Controls.TextBlock)window.FindName("BgkRevitStatus");
            string[] names = ["ApplyBgkToSelection", "ClearBgkFromSelection", "ImportBgkFromReference", "GenerateBgk3DText", "ReviewInvalidBgk", "QuantityExclusion", "ReviewExcludedElements"];
            var buttons = names.Select(name => (System.Windows.Controls.Button)window.FindName(name)).ToArray();
            var bgkToolbar = (System.Windows.Controls.WrapPanel)((System.Windows.Controls.DockPanel)tabs.SelectedContent).Children[0];
            Check(buttons.All(button => !button.IsEnabled) && status.Text.Contains("Revit-Projekt")
                && bgkToolbar.Children.OfType<System.Windows.Controls.Button>().All(button => !(button.Content?.ToString() ?? string.Empty).Contains("BGK-XML importieren", StringComparison.Ordinal))
                && window.FindName("TransferBgkCatalog") == null && window.FindName("SaveBgkCatalogExternally") == null,
                "A file-only editor must not expose enabled model actions or legacy XML output");
            var posted = new List<BgkRevitRequest>();
            window.PostBgkRevitAction = posted.Add;
            window.BgkRevitActionsEnabled = true;
            var parent = tree.Items.OfType<System.Windows.Controls.TreeViewItem>().Single();
            parent.IsSelected = true;
            Click(buttons[0]);
            Check(posted.Count == 0 && status.Text.Contains("Typ"), "BGK-only selection must not invent a type for assignment");
            Click(buttons[1]);
            Click(buttons[2]);
            parent.IsExpanded = true;
            window.UpdateLayout();
            var selected = parent.Items.OfType<System.Windows.Controls.TreeViewItem>()
                .Single(row => row.Tag is CatalogTreeNode node && node.SourceId == "001:2");
            selected.IsSelected = true;
            // Prove the request reads the edited catalog, not the original import snapshot or a label.
            var entry = editor.Document.BgkCatalog.Entries.Single();
            entry.Types[entry.Types.FindIndex(type => type.Number == "001:2")] = new("001:2", "Neu");
            var expected = new BgkRevitType(entry.Key, entry.Description, "001:2", "Neu");
            bool dirty = editor.IsDirty;
            Click(buttons[0]);
            Click(buttons[3]);
            ClickMenu(buttons[4], "Elemente ohne gültige BGK isolieren");
            ClickMenu(buttons[4], "Elemente ohne gültige BGK auswählen");
            ClickMenu(buttons[5], "Für Mengenermittlung ausschließen…");
            ClickMenu(buttons[5], "Mengenausschluss aufheben…");
            ClickMenu(buttons[6], "Ausgeschlossene Elemente isolieren");
            ClickMenu(buttons[6], "Ausgeschlossene Elemente auswählen");
            var snapshot = TemplateJson.Serialize(editor.Document);
            var requestSummary = string.Join(", ", posted.Select(request => request.GetType().Name));
            var isolateSnapshotMatches = posted.Count > 4 && posted[4] is BgkRevitRequest.IsolateInvalidBgk isolateRequest
                && isolateRequest.Catalog.TemplateJson == snapshot;
            var selectSnapshotMatches = posted.Count > 5 && posted[5] is BgkRevitRequest.SelectInvalidBgk selectRequest
                && selectRequest.Catalog.TemplateJson == snapshot;
            var expectedTypes = editor.Document.BgkCatalog.Entries.Single().Types
                .OrderBy(type => type.Number, StringComparer.Ordinal)
                .Select(type => new BgkRevitType("09-25", "Rohr", type.Number, type.Description)).ToArray();
            var expectedRequests = new BgkRevitRequest[] { new BgkRevitRequest.Clear(), new BgkRevitRequest.ChooseReference(),
                new BgkRevitRequest.Assign(expected), new BgkRevitRequest.ChooseTextSize(expectedTypes) };
            var requestMatches = posted.Take(4).Zip(expectedRequests, (actual, wanted) => actual.Equals(wanted)).ToArray();
            var menuRequestsMatch = posted.Count == 10
                && Equals(posted[6], new BgkRevitRequest.SetQuantityExclusion(true))
                && Equals(posted[7], new BgkRevitRequest.SetQuantityExclusion(false))
                && Equals(posted[8], new BgkRevitRequest.SelectQuantityExcluded(true))
                && Equals(posted[9], new BgkRevitRequest.SelectQuantityExcluded(false));
            Check(requestMatches.Length == 4 && requestMatches.All(match => match)
                && selectSnapshotMatches && isolateSnapshotMatches && menuRequestsMatch
                && editor.IsDirty == dirty && window.IsVisible,
                $"The model toolbar posted [{requestSummary}]; first four match={string.Join(",", requestMatches)}; invalid-BGK snapshots match current draft: select={selectSnapshotMatches}, isolate={isolateSnapshotMatches}; "
                + $"dirty preserved={editor.IsDirty == dirty}, window open={window.IsVisible}");
            MappingRule? openedDraft = null;
            window.BgkCatalogMappingEditor = draft =>
            {
                openedDraft = draft;
                draft.Positions.Add(new MappingPosition { LvItemId = "id", Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 1, Unit = "St" } });
                return draft;
            };
            var mappingButton = (System.Windows.Controls.Button)window.FindName("BgkCatalogMappingButton");
            Click(mappingButton);
            Check(editorErrors.Count == 0 && openedDraft is { BgkKey: "09-25", TypeNumber: "001:2" }
                && editor.Document.Mappings.Any(rule => rule.BgkKey == "09-25" && rule.TypeNumber == "001:2"
                    && rule.Positions.Any(position => position.LvItemId == "id"))
                && window.IsVisible,
                "The BGK catalog action did not create an exact selected-type mapping while keeping the editor open: "
                + string.Join(" | ", editorErrors.Select(error => error.Message)));
        }
        finally { window.Close(); File.Delete(path); }
    }
    private const string SupplementBreakdown = "<BoQBkdn><Type>BoQLevel</Type><Length>2</Length><Num>Yes</Num></BoQBkdn><BoQBkdn><Type>Item</Type><Length>4</Length><Num>Yes</Num></BoQBkdn>";
    private static Catalog<LvEntry> SupplementCatalog(string breakdown = SupplementBreakdown,
        string sourceNumber = "0010")
    {
        using var source = new MemoryStream(Encoding.UTF8.GetBytes($"""
            <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3"><GAEBInfo><Version>3.3</Version><VersDate>2021-05</VersDate><Date>2026-01-01</Date></GAEBInfo><Award><DP>82</DP><BoQ ID="b">
            <BoQInfo><Name>Stamm-LV</Name><LblBoQ>Stamm-LV</LblBoQ><Date>2026-01-01</Date><OutlCompl>AllTxt</OutlCompl>{breakdown}</BoQInfo><BoQBody>
              <BoQCtgy ID="titleA" RNoPart="01"><LblTx><p><span>Titel A</span></p></LblTx><BoQBody><Itemlist><Item ID="id" RNoPart="{sourceNumber}"><QU>St</QU></Item></Itemlist></BoQBody></BoQCtgy>
              <BoQCtgy ID="titleB" RNoPart="02"><LblTx><p><span>Titel B</span></p></LblTx><BoQBody><Itemlist><Item ID="idB" RNoPart="001"><QU>St</QU></Item></Itemlist></BoQBody></BoQCtgy>
            </BoQBody></BoQ></Award></GAEB>
            """));
        return CatalogReaders.ReadX82(source, "master.x82");
    }
    private static Catalog<LvEntry> MultiLevelSupplementCatalog()
    {
        using var source = new MemoryStream(Encoding.UTF8.GetBytes("""
            <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3"><GAEBInfo><Version>3.3</Version><VersDate>2021-05</VersDate><Date>2026-01-01</Date></GAEBInfo><Award><DP>82</DP><BoQ ID="b">
            <BoQInfo><Name>Stamm-LV</Name><LblBoQ>Stamm-LV</LblBoQ><Date>2026-01-01</Date><OutlCompl>AllTxt</OutlCompl>
              <BoQBkdn><Type>BoQLevel</Type><Length>2</Length><Num>Yes</Num></BoQBkdn>
              <BoQBkdn><Type>BoQLevel</Type><Length>2</Length><Num>Yes</Num></BoQBkdn>
              <BoQBkdn><Type>Item</Type><Length>4</Length><Num>Yes</Num></BoQBkdn></BoQInfo><BoQBody>
              <BoQCtgy ID="titleA" RNoPart="01"><LblTx><p><span>Titel A</span></p></LblTx><BoQBody><BoQCtgy ID="subA" RNoPart="01"><LblTx><p><span>Untertitel A</span></p></LblTx><BoQBody><Itemlist><Item ID="id" RNoPart="0010"><QU>St</QU></Item></Itemlist></BoQBody></BoQCtgy></BoQBody></BoQCtgy>
            </BoQBody></BoQ></Award></GAEB>
            """));
        return CatalogReaders.ReadX82(source, "master-multilevel.x82");
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static void Reject(Action action) { try { action(); } catch (InvalidDataException) { return; } throw new Exception("Expected InvalidDataException"); }
    private static JsonNode Read(string method, byte[] data)
    {
        var type = typeof(Program).Assembly.GetType("BIMassist.Ava.Core.CatalogReaders") ?? throw new Exception("CatalogReaders missing");
        try { return JsonSerializer.SerializeToNode(type.GetMethod(method)!.Invoke(null, new object[] { new MemoryStream(data), "source" }))!; }
        catch (TargetInvocationException e) when (e.InnerException is InvalidDataException) { throw (InvalidDataException)e.InnerException; }
    }
}
