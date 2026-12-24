using BIMassist.Ava.Core;

internal static class Program
{
    private static int passed, failed;
    private static void Main()
    {
        BgkReferenceTransferTests.Run();
        Test("incremental run replaces addressed rows only, preserving unambiguous row identities", () =>
        {
            var template = Template();
            AvaQuantityRun Create(params TakeoffElement[] elements) => AvaQuantityRunFactory.Create(template,
                QuantityTakeoff.Calculate(template, elements), "Projekt", "", "Auswahl", Guid.NewGuid(), DateTimeOffset.UtcNow);
            var original = Create(Element("42", template), Element("43", template), Element("44", template));
            var fresh = Create(Element("43", template), Element("45", template));
            fresh = fresh with { Records = fresh.Records.Select(r => r with { Result = 9m }).ToArray() };
            var updated = AvaQuantityRunFactory.Upsert(original, fresh, new HashSet<long> { 42, 43, 45 });
            Equal("43,44,45", string.Join(",", updated.Records.Select(x => x.RevitElementId)));
            Equal(original.Records[1].RecordId, updated.Records[0].RecordId);
            Equal(original.Records[1].BimassistId, updated.Records[0].BimassistId);
            Equal(9m, updated.Records[0].Result);
            Equal(original.Records[2], updated.Records[1]);
            Equal(3, updated.Records.Select(x => x.BimassistId).Distinct().Count());
            Reject<InvalidDataException>(() => AvaQuantityRunFactory.Upsert(original,
                fresh with { TemplateJson = "{}" }, new HashSet<long> { 42, 43, 45 }));
            Reject<InvalidDataException>(() => AvaQuantityRunFactory.Upsert(original, fresh, new HashSet<long> { 42, 43 }));
            var empty = AvaQuantityRunFactory.Upsert(original, fresh with { Records = [] }, new HashSet<long> { 42, 43, 44 });
            Equal(0, AvaQuantityRunCodec.Deserialize(AvaQuantityRunCodec.Serialize(empty)).Records.Count);
        });
        Test("cumulative LV quantity can be used as a direct quantity source", () =>
        {
            var template = Template();
            template.Mappings[0].Positions[0].Quantity = new()
            {
                Kind = QuantityKind.Parameter,
                Source = new() { Kind = ParameterKind.CumulativeLvQuantity, LvItemId = "lv1", LvUnit = "St", Name = "01", Spec = "NUMBER", Scope = ParameterScope.Instance },
                Unit = "St"
            };
            TemplateEditor.EnsureValid(template);
            var reads = 0;
            var result = QuantityTakeoff.Calculate(template, [Element("42", template)], null, null, null, null,
                (source, unit) => { Equal("lv1", source.LvItemId); Equal("St", unit); reads++; return new(Number: 12.5m); });
            Equal(1, reads);
            Equal(12.5m, result.Rows.Single().Value);
        });
        Test("cumulative LV quantity can be used as a formula input", () =>
        {
            var template = Template();
            template.Mappings[0].Positions[0].Quantity = new()
            {
                Kind = QuantityKind.Formula, Source = null, Expression = "[Vorleistung] * 2", Unit = "St",
                Variables = [new() { Name = "Vorleistung", Unit = "St", Source = new()
                    { Kind = ParameterKind.CumulativeLvQuantity, LvItemId = "lv1", LvUnit = "St", Name = "01", Spec = "NUMBER", Scope = ParameterScope.Instance } }]
            };
            TemplateEditor.EnsureValid(template);
            var result = QuantityTakeoff.Calculate(template, [Element("42", template)], null, null, null, null,
                (source, unit) => { Equal("lv1", source.LvItemId); Equal("St", unit); return new(Number: 12.5m); });
            Equal(25m, result.Rows.Single().Value);
        });
        Test("portable LV supplements feed exact mapping, takeoff and run snapshots without changing the imported catalog", () =>
        {
            var template = Template();
            using var source = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("""
                <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3"><BoQ ID="boq"><BoQInfo>
                  <BoQBkdn><Type>BoQLevel</Type><Length>2</Length><Num>Yes</Num></BoQBkdn>
                  <BoQBkdn><Type>Item</Type><Length>4</Length><Num>Yes</Num></BoQBkdn></BoQInfo><BoQBody>
                  <BoQCtgy ID="title1" RNoPart="01"><BoQBody><Itemlist><Item ID="lv1" RNoPart="0010"><QU>St</QU></Item><Item ID="lv2" RNoPart="0030"><QU>St</QU></Item></Itemlist></BoQBody></BoQCtgy>
                </BoQBody></BoQ></GAEB>
                """));
            template.LvCatalog = CatalogReaders.ReadX82(source, "master.x82");
            var legacyJson = TemplateJson.Serialize(template);
            Equal(legacyJson, TemplateJson.Serialize(TemplateJson.Deserialize(legacyJson)));
            var payload = System.Text.Json.Nodes.JsonNode.Parse(legacyJson)!.AsObject();
            const string id = "BIMassistLV0123456789abcdef0123456789abcdef";
            payload["LvSupplements"] = System.Text.Json.Nodes.JsonNode.Parse("""
                [{"Id":"BIMassistLV0123456789abcdef0123456789abcdef","Title":{"BoqId":"boq","CategoryId":"title1","NumberParts":["01"]},"AfterSourceItemId":"lv1","Number":"0020","Text":"Zusatz","Unit":"St","Description":"A\n\nB"}]
                """);
            payload["Mappings"]![0]!["Positions"]![0]!["LvItemId"] = id;
            var editor = new TemplateEditor();
            editor.ImportJson(payload.ToJsonString());
            var loaded = editor.Document;
            Equal(template.LvCatalog.Source, loaded.LvCatalog.Source);
            Equal("lv1,lv2", string.Join(",", loaded.LvCatalog.Entries.Select(item => item.Id)));
            var takeoff = QuantityTakeoff.Calculate(loaded, [Element("42", loaded)]);
            Equal(id, takeoff.Rows.Single().LvItemId);
            Equal(2m, takeoff.Rows.Single().Value);
            var run = AvaQuantityRunFactory.Create(loaded, takeoff, "Projekt", "", "Gesamtes Modell", Guid.NewGuid(), DateTimeOffset.UnixEpoch);
            Equal("01.0020", run.Records.Single().Ordinal);
            Equal("Zusatz", run.Records.Single().Kurztext);
            Contains("LvSupplements", TemplateJson.Serialize(TemplateJson.Deserialize(run.TemplateJson)));
            Reject<InvalidDataException>(() => editor.ReplaceLv(template.LvCatalog));
        });
        Test("factory captures immutable independent per-element grouping snapshots and legacy JSON", GroupingSnapshotTests.FactoryCopiesIndependentSnapshots);
        Test("saved rows capture exact matched BGK type metadata, but never invent metadata for older records", () =>
        {
            var template = Template();
            const string description = "  Katalogtyp ä — Original  ";
            template.BgkCatalog.Entries[0] = new("001", "Group", "Category", [new("02", description)]);
            template.BgkCatalog.Entries.Add(new("002", "Other", "Category", [new("02", "Not this description")]));
            // Same LV position and type number in another BGK make reverse lookup from the LV or type unsafe.
            template.Mappings.Add(new() { BgkKey = "002", TypeNumber = "02", Positions = [Position(Constant(9))] });
            var result = QuantityTakeoff.Calculate(template,
                [Element("42", template, bgk: "001 Group"), Element("43", template, bgk: "002")]);
            Equal(2, result.Rows.Count);
            var run = AvaQuantityRunFactory.Create(template, result, "Projekt", "", "Gesamtes Modell", Guid.NewGuid(), DateTimeOffset.UnixEpoch);
            var json = AvaQuantityRunCodec.Serialize(run);
            var loaded = AvaQuantityRunCodec.FromStorageChunks(AvaQuantityRunCodec.ToStorageChunks(run));
            var saved = System.Text.Json.Nodes.JsonNode.Parse(AvaQuantityRunCodec.Serialize(loaded))!;
            Equal("001", saved["Records"]![0]!["Bgk"]?.GetValue<string>());
            Equal("02", saved["Records"]![0]!["BgkTypeNumber"]?.GetValue<string>());
            Equal(description, saved["Records"]![0]!["BgkTypeDescription"]?.GetValue<string>());
            Equal("002", saved["Records"]![1]!["Bgk"]?.GetValue<string>());
            Equal("Not this description", saved["Records"]![1]!["BgkTypeDescription"]?.GetValue<string>());
            foreach (var node in saved["Records"]!.AsArray())
                foreach (var key in new[] { "Bgk", "BgkTypeNumber", "BgkTypeDescription" }) node!.AsObject().Remove(key);
            var oldRun = AvaQuantityRunCodec.Deserialize(saved.ToJsonString());
            Equal("B0000001", oldRun.Records[0].BimassistId);
            Equal(run.TemplateJson, oldRun.TemplateJson); // The catalog alone does not establish a row's rule.
            if (AvaQuantityRunCodec.Serialize(oldRun).Contains("\"BgkTypeDescription\"", StringComparison.Ordinal))
                throw new Exception("A legacy run must not gain invented metadata on read/save.");
            Equal(json, AvaQuantityRunCodec.Serialize(loaded));
        });
        Test("codec validates grouping dictionaries, labels and values without rejecting empty values", GroupingSnapshotTests.CodecRejectsInvalidSnapshots);
        Test("measured run JSON round-trips every stored field and rejects unsupported schemas", () =>
        {
            var record = new AvaQuantityRecord(Guid.NewGuid(), "B0000001", "lv-1", "01.02.0030", "Wandfläche", "m²",
                "123456", "Länge × Höhe [L ← Shared:Länge; H ← Instanz:Höhe]", "2.4 m × 3.1 m = 7.44 m²",
                "Geschoss", "EG", "Wandfamilie", "Typ A", 7.44m);
            var run = new AvaQuantityRun(1, Guid.NewGuid(), DateTimeOffset.UnixEpoch, "Projekt", "P:/Projekt.rvt", "gesamtes Modell",
                "{template-json}", [record]);
            var json = AvaQuantityRunCodec.Serialize(run);
            var loaded = AvaQuantityRunCodec.Deserialize(json);
            Equal(run.SchemaVersion, loaded.SchemaVersion);
            Equal(run.ProjectTitle, loaded.ProjectTitle);
            Equal(run.ProjectPath, loaded.ProjectPath);
            Equal(run.ScopeDescription, loaded.ScopeDescription);
            Equal(run.TemplateJson, loaded.TemplateJson);
            Equal(record, loaded.Records.Single());
            Reject<InvalidDataException>(() => AvaQuantityRunCodec.Serialize(run with { SchemaVersion = 77 }));
            Reject<InvalidDataException>(() => AvaQuantityRunCodec.Deserialize(json.Replace("\"SchemaVersion\": 1", "\"SchemaVersion\": 77", StringComparison.Ordinal)));
        });
        Test("measured run storage chunks round-trip large payloads and BIMassist IDs are compact and unique", () =>
        {
            var random = new Random(20261127);
            const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
            var detail = new string(Enumerable.Range(0, 300_000).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
            var run = new AvaQuantityRun(1, Guid.NewGuid(), DateTimeOffset.UnixEpoch, "Projekt", "", "gesamtes Modell", "{}",
                [new AvaQuantityRecord(Guid.NewGuid(), "B0000001", "lv-1", "01", detail, "m²", "123", "Parameter", "1 m²", "", "", "Family", "Type", 1m)]);
            var chunks = AvaQuantityRunCodec.ToStorageChunks(run);
            if (chunks.Count < 2) throw new Exception("Large run was not split into storage-safe chunks");
            if (chunks.Any(chunk => chunk.Length > AvaQuantityRunCodec.MaxStorageChunkCharacters))
                throw new Exception("A storage chunk exceeded the configured field size");
            var restored = AvaQuantityRunCodec.FromStorageChunks(chunks);
            Equal(detail, restored.Records.Single().Kurztext);
            var ids = Enumerable.Range(1, 100).Select(AvaQuantityRunCodec.CreateBimassistId).ToList();
            Equal(100, ids.Distinct(StringComparer.Ordinal).Count());
            if (ids.Any(id => id.Length > 9)) throw new Exception("BIMassistID does not fit the X31 remark field");
        });
        Test("run factory preserves LV identity, takeoff formulas and element provenance", () =>
        {
            var template = Template();
            var takeoff = new TakeoffResult(
                [new TakeoffLine("lv1", 7.44m, "St", "diagnostic", "123", "A*B", "2*3",
                    "[A] × [B]", "2 × 3 = 7.44 St", "unique-123", "Family", "Type")],
                [], 1, 0, 0, []);
            var runId = Guid.Parse("ed3556c2-26fa-4b80-930d-cc9f3ff8dc88");
            var created = DateTimeOffset.Parse("2026-11-27T12:00:00Z");
            var run = AvaQuantityRunFactory.Create(template, takeoff, "Projekt", "P:/Projekt.rvt", "gesamtes Modell", runId, created,
                "Geschoss (Instanz)", new Dictionary<string, string> { ["123"] = "EG" });
            var record = run.Records.Single();
            Equal(runId, run.RunId);
            Equal("lv1", record.LvItemId);
            Equal(template.LvCatalog.Entries.Single().Ordinal, record.Ordinal);
            Equal(template.LvCatalog.Entries.Single().Text, record.Kurztext);
            Equal("123", record.RevitElementId);
            Equal("[A] × [B]", record.FormulaWithParameters);
            Equal("2 × 3 = 7.44 St", record.FormulaWithValues);
            Equal("Geschoss (Instanz)", record.GroupingParameter);
            Equal("EG", record.GroupingValue);
            Equal("Family", record.FamilyName);
            Equal("Type", record.TypeName);
            Equal(7.44m, record.Result);
            var partial = takeoff with { Errors = [new("123", "invalid")] };
            var savedPartial = AvaQuantityRunFactory.Create(template, partial, "Projekt", "", "gesamtes Modell", runId, created);
            Equal(7.44m, savedPartial.Records.Single().Result);
            Contains("Teilergebnis (1 Fehler)", savedPartial.ScopeDescription);
            Reject<InvalidDataException>(() => AvaQuantityRunFactory.Create(template,
                partial with { Rows = [] }, "Projekt", "", "gesamtes Modell", runId, created));
        });
        Test("takeoff presentation metadata is concise while diagnostics and machine calculations stay exact", () =>
        {
            var template = Template();
            var position = template.Mappings[0].Positions[0];
            position.Quantity = Constant(2.123456789m);
            position.Quantity.Unit = "m";
            template.LvCatalog.Entries[0] = template.LvCatalog.Entries[0] with { Unit = "m" };
            var constant = QuantityTakeoff.Calculate(template, [Element("42", template)]).Rows.Single();
            Equal("2.123456789", constant.FormulaWithParameters);
            Equal(2.123456789m, constant.Value);
            Contains("constant", constant.Explanation);
            template.LvCatalog.Entries[0] = template.LvCatalog.Entries[0] with { Unit = "m" };
            var source = Local("MeasuredLength", scope: ParameterScope.Type);
            position.Quantity = new() { Source = source, Unit = "m" };
            var direct = QuantityTakeoff.Calculate(template, [Element("42", template, (_, _) => new(Number: 1.23456789m))]).Rows.Single();
            Equal(source.Name, direct.FormulaWithParameters);
            Equal(1.23456789m, direct.Value);
            Contains(source.ToString(), direct.Explanation);
            Equal("1.23456789 m", direct.FormulaWithValues);
            Equal<string?>(null, direct.FormulaExpression);
            Equal<string?>(null, direct.CalculationApproach);
            position.Quantity = new() { Kind = QuantityKind.Formula, Source = null, Expression = "[L] * 2", Unit = "m",
                Variables = [new() { Name = "L", Source = source, Unit = "m" }] };
            var formula = QuantityTakeoff.Calculate(template, [Element("42", template, (_, _) => new(Number: 1.23456789m))]).Rows.Single();
            Equal("[L] * 2", formula.FormulaWithParameters);
            Equal("[L] * 2", formula.FormulaExpression);
            Equal(2.47m, formula.Value);
            Equal(QuantityFormula.CreateReb91Approach("[L] * 2", new Dictionary<string, (decimal Value, string Unit, string Spec)>
                { ["L"] = (1.235m, "m", "LENGTH") }, "m", "m"), formula.CalculationApproach);
            Contains(formula.CalculationApproach!, formula.FormulaWithValues);
            Contains("L=" + 1.235m.ToString(System.Globalization.CultureInfo.CurrentCulture), formula.FormulaWithValues);
            Contains(source.ToString(), formula.Explanation);
            Contains("1.235", formula.Explanation);
            if (formula.FormulaWithValues.Contains("1.23456789", StringComparison.Ordinal))
                throw new Exception("Formula inputs must be rounded to three decimal places before evaluation and reporting.");
            foreach (var (rawInput, expectedInput, expectedResult) in new[]
                { (1.2345m, 1.235m, 2.47m), (-1.2345m, -1.235m, -2.47m) })
            {
                var tie = QuantityTakeoff.Calculate(template,
                    [Element("42", template, (_, _) => new(Number: rawInput))]).Rows.Single();
                Equal(expectedResult, tie.Value);
                Contains("L=" + expectedInput.ToString(System.Globalization.CultureInfo.GetCultureInfo("de-DE")), tie.FormulaWithValues);
            }
        });
        Test("constant positions use no quantity parameter", () =>
        {
            var template = Template();
            var calls = new List<(ParameterSource Source, string Unit)>();
            var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (s, u) =>
            {
                calls.Add((s, u));
                throw new Exception("Constant tried to read quantity source.");
            })]);
            Equal(1, result.Examined);
            Equal(0, result.Unmarked);
            Equal(0, result.Unmapped);
            Equal(0, result.Errors.Count);
            var row = result.Rows.Single();
            Equal("lv1", row.LvItemId);
            Equal(2m, row.Value);
            Equal("St", row.Unit);
            Equal(0, calls.Count);
            Contains("e1", row.Explanation);
            Contains(template.Mappings[0].Id.ToString(), row.Explanation);
            Contains(template.Mappings[0].Positions[0].Id.ToString(), row.Explanation);
            Contains("2", row.Explanation);
            Contains("St", row.Explanation);
        });
        Test("zero rows explain unmarked, unmapped and failed conditions per element", () =>
        {
            var template = Template();
            template.Mappings[0].Conditions = [new() { Source = Local("DN"), Operand = OperandKind.Numeric,
                Operator = ConditionOperator.Equal, Number = 150m, Unit = "mm" }];
            var result = QuantityTakeoff.Calculate(template, [
                Element("unmarked", template, (_, _) => new(Number: 125m), bgk: "", type: "02"),
                Element("unmapped", template, (_, _) => new(Number: 125m), bgk: "001", type: "77"),
                Element("condition", template, (_, _) => new(Number: 125m))]);
            Equal(0, result.Rows.Count); Equal(0, result.Errors.Count);
            Equal(3, result.Skipped.Count);
            Contains("unmarked", result.Skipped[0].Message);
            Contains("BGK", result.Skipped[0].Message);
            Contains("77", result.Skipped[1].Message);
            Contains("DN", result.Skipped[2].Message);
            Contains("125", result.Skipped[2].Message);
            Contains("150", result.Skipped[2].Message);
        });
        Test("zero-row element details are bounded even when Revit text is oversized", () =>
        {
            var template = Template();
            var oversized = new string('X', 10000);
            var result = QuantityTakeoff.Calculate(template, [Element("long-id", template, (_, _) => new(Number: 0), bgk: oversized)]);
            Equal(1, result.Skipped.Count);
            if (result.Skipped[0].Message.Length > 600) throw new Exception("Skip diagnostic exceeds its UI bound");
            Contains("…", result.Skipped[0].Message);
        });
        Test("physical quantity values convert to the actual LV unit and incompatible units block export", () =>
        {
            var template = Template();
            var position = template.Mappings[0].Positions[0];
            position.Quantity = new() { Kind = QuantityKind.Parameter, Source = Local("Length"), Unit = "cm" };
            template.LvCatalog.Entries[0] = template.LvCatalog.Entries[0] with { Unit = "m" };
            var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (_, unit) => {
                Equal("cm", unit); return new(Number: 125m);
            })]);
            Equal(0, result.Errors.Count);
            Equal(1.25m, result.Rows.Single().Value);
            Equal("m", result.Rows.Single().Unit);
            Contains("125 cm", result.Rows.Single().Explanation);
            template.LvCatalog.Entries[0] = template.LvCatalog.Entries[0] with { Unit = "kg" };
            result = QuantityTakeoff.Calculate(template, [Element("e1", template, (_, _) => new(Number: 125m))]);
            Equal(0, result.Rows.Count); Equal(1, result.Errors.Count);
            Contains("nicht umrechenbar", result.Errors.Single().Message);
        });
        Test("unit conversion covers linear, square, cubic, angular and alias units without relabeling", () =>
        {
            Equal(1.25m, UnitCatalog.Convert(125m, "cm", "m"));
            Equal(1m, UnitCatalog.Convert(1000000m, "mm2", "m²"));
            Equal(1m, UnitCatalog.Convert(1000000m, "cm3", "m³"));
            Equal(1000m, UnitCatalog.Convert(1m, "km", "m"));
            Equal(180m, decimal.Round(UnitCatalog.Convert(3.1415926535897932384626433833m, "rad", "deg"), 8));
            Reject<InvalidDataException>(() => UnitCatalog.Convert(1m, "m", "St"));
            Reject<InvalidDataException>(() => UnitCatalog.Convert(decimal.MaxValue, "km", "mm"));
        });
        Test("a NUMBER/INTEGER parameter may explicitly carry the exact LV unit as an unconverted direct quantity", () =>
        {
            foreach (var spec in new[] { "NUMBER", "INTEGER" })
            {
                var template = Template();
                template.LvCatalog.Entries[0] = template.LvCatalog.Entries[0] with { Unit = "h" };
                template.Mappings[0].Positions[0].Quantity = new() { Source = Local("AVA_Anzahl", spec), Unit = "h", AllowCustomUnit = true };
                var expected = spec == "INTEGER" ? 7m : 7.5m;
                var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (_, unit) =>
                {
                    Equal("1", unit); return new(Number: expected);
                })]);
                Equal(0, result.Errors.Count); Equal(expected, result.Rows.Single().Value);
                Equal("h", result.Rows.Single().Unit);
                Contains("Rohwert ohne Umrechnung", result.Rows.Single().Explanation);
                var diagnostics = TemplateValidator.Validate(template);
                if (diagnostics.Any(d => d.Code == "QUANTITY_UNIT_UNVERIFIABLE"))
                    throw new Exception("Explicit direct scalar unit was incorrectly reported as an export-blocking unverifiable unit");

                template.LvCatalog.Entries[0] = template.LvCatalog.Entries[0] with { Unit = "min" };
                result = QuantityTakeoff.Calculate(template, [Element("e1", template, (_, _) => new(Number: expected))]);
                Equal(0, result.Rows.Count); Equal(1, result.Errors.Count);
                Contains("Manuell deklarierte Einheit", result.Errors.Single().Message);
                Contains("bleibt unverändert", result.Errors.Single().Message);
            }
        });
        Test("NUMBER/INTEGER retain established direct St and psch quantities", () =>
        {
            foreach (var spec in new[] { "NUMBER", "INTEGER" })
            foreach (var unit in new[] { "St", "psch" })
            {
                var template = Template();
                template.LvCatalog.Entries[0] = template.LvCatalog.Entries[0] with { Unit = unit };
                template.Mappings[0].Positions[0].Quantity = new() { Source = Local("AVA_Anzahl", spec), Unit = unit };
                var expected = spec == "INTEGER" ? 7m : 7.5m;
                var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (_, requestedUnit) =>
                {
                    Equal(unit, requestedUnit); return new(Number: expected);
                })]);
                Equal(0, result.Errors.Count); Equal(expected, result.Rows.Single().Value); Equal(unit, result.Rows.Single().Unit);
            }
        });
        Test("invalid templates are rejected before enumerating elements", () =>
        {
            var template = Template();
            template.Mappings[0].Positions[0].Quantity!.ConstantValue = -1;
            Reject<InvalidDataException>(() => QuantityTakeoff.Calculate(template, ForbiddenElements()));
            template = Template(); template.Mappings.Clear();
            Reject<InvalidDataException>(() => QuantityTakeoff.Calculate(template, ForbiddenElements()));
        });
        Test("parameter siblings retain their declared unit and decimal value", () =>
        {
            var template = Template();
            template.LvCatalog.Entries.Add(new("lv2", "boq", ["02"], "02", "Length", "", "cm"));
            var source = Local("Length");
            template.Mappings[0].Positions.Add(new() { LvItemId = "lv2", Quantity = new() { Source = source, Unit = "cm" } });
            var calls = new List<string>();
            var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (s, u) =>
            {
                Equal(source, s); calls.Add(u); return new(Number: 125.125m);
            })]);
            Equal(0, result.Errors.Count);
            Equal(2, result.Rows.Count);
            Equal(125.125m, result.Rows[1].Value);
            Equal("cm", result.Rows[1].Unit);
            Equal("cm", calls.Single());
            Contains("125.125", result.Rows[1].Explanation);
            Contains("Length", result.Rows[1].Explanation);
        });
        Test("formula siblings bind numeric values in their own declared input units", () =>
        {
            var template = Template();
            template.LvCatalog.Entries.Add(new("lv2", "boq", ["02"], "02", "Length", "", "cm"));
            template.LvCatalog.Entries.Add(new("lv3", "boq", ["03"], "03", "Formula", "", "m2"));
            template.Mappings[0].Positions.Add(new() { LvItemId = "lv2", Quantity = new() { Source = Local("Length"), Unit = "cm" } });
            template.Mappings[0].Positions.Add(new() { LvItemId = "lv3", Quantity = new()
            {
                Kind = QuantityKind.Formula, Source = null, Expression = "[Length] * Width / 2", Unit = "m2",
                Variables = [new() { Name = "Length", Source = Local("Length"), Unit = "m" },
                    new() { Name = "Width", Source = Local("Width"), Unit = "m" }]
            } });
            var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (s, u) =>
                new(Number: (s.Name, u) switch { ("Length", "cm") => 400, ("Length", "m") => 4,
                    ("Width", "m") => 3, _ => throw new Exception("Wrong binding or unit") }))]);
            Equal(0, result.Errors.Count);
            Equal(3, result.Rows.Count);
            Equal(400m, result.Rows[1].Value);
            Equal(6m, result.Rows[2].Value);
            Equal("m2", result.Rows[2].Unit);
            Contains("[Length] * Width / 2", result.Rows[2].Explanation);
            Contains("Length=4 m", result.Rows[2].Explanation);
            Contains("Width=3 m", result.Rows[2].Explanation);
        });
        Test("beam formulas retain instance/type identities, physical area and immutable LV units", () =>
        {
            var template = Template();
            template.LvCatalog.Entries[0] = template.LvCatalog.Entries[0] with { Unit = "m²" };
            var b = Local("B", scope: ParameterScope.Type);
            var h = Local("H", scope: ParameterScope.Type);
            var cut = Local("Schnittlänge");
            var volume = Local("Volumen", "VOLUME");
            template.Mappings[0].Positions = [
                Position(new() { Kind = QuantityKind.Formula, Source = null, Unit = "m²",
                    Expression = "(2*H+B)*Schnittlänge", Variables = [
                        new() { Name = "H", Source = h, Unit = "m" }, new() { Name = "B", Source = b, Unit = "m" },
                        new() { Name = "Schnittlänge", Source = cut, Unit = "m" }] }),
                Position(new() { Kind = QuantityKind.Formula, Source = null, Unit = "cm2",
                    Expression = "sqrt(Volumen/Schnittlänge)*Schnittlänge", Variables = [
                        new() { Name = "Volumen", Source = volume, Unit = "m3" },
                        new() { Name = "Schnittlänge", Source = cut, Unit = "m" }] }) ];
            var reads = new List<(ParameterSource Source, string Unit)>();
            var result = QuantityTakeoff.Calculate(template, [new TakeoffElement("beam-42", (source, unit) =>
            {
                if (ReferenceEquals(source, template.BgkIdentification)) return new(Text: "001");
                if (ReferenceEquals(source, template.TypeIdentification)) return new(Text: "02");
                reads.Add((source, unit));
                return source switch
                {
                    { Name: "B" or "H", Scope: ParameterScope.Type, Spec: "LENGTH" } when unit == "m" => new(Number: 0.3000m),
                    { Name: "Schnittlänge", Scope: ParameterScope.Instance, Spec: "LENGTH" } when unit == "m" => new(Number: 14.4540m),
                    { Name: "Volumen", Scope: ParameterScope.Instance, Spec: "VOLUME" } when unit == "m3" => new(Number: 1.30086m),
                    _ => throw new InvalidDataException("Wrong source identity, scope or unit: " + source)
                };
            }, "Structural Framing / Wood / 300x300")
            { ElementUniqueId = "unique-42", FamilyName = "Timber Beam", TypeName = "300x300" }]);
            Equal(0, result.Errors.Count); Equal(2, result.Rows.Count);
            Equal("unique-42", result.Rows[1].ElementUniqueId);
            Equal("Timber Beam", result.Rows[1].FamilyName);
            Equal("300x300", result.Rows[1].TypeName);
            Equal(13.0086m, result.Rows[0].Value);
            Equal(4.3364333270557729168790803108m, result.Rows[1].Value);
            Equal("m²", result.Rows[0].Unit); Equal("m²", result.Rows[1].Unit);
            Equal("m²", template.LvCatalog.Entries[0].Unit);
            Equal(4, reads.Count); // Shared Schnittlänge is read once from the same source/unit.
            Contains("Volumen=1.301 m3", result.Rows[1].Explanation);
            Contains("sqrt(Volumen/Schnittlänge)*Schnittlänge", result.Rows[1].FormulaWithParameters);
            Contains("Volumen", result.Rows[1].FormulaWithParameters);
            Contains("**", result.Rows[1].FormulaWithValues);
            Contains(1.301m.ToString(System.Globalization.CultureInfo.CurrentCulture), result.Rows[1].FormulaWithValues);
            Contains("Structural Framing", result.Rows[1].Explanation);
            var symbolic = typeof(TakeoffLine).GetProperty("FormulaExpression");
            var numeric = typeof(TakeoffLine).GetProperty("CalculationApproach");
            if (symbolic == null || numeric == null) throw new Exception("Takeoff loses stored and substituted formulas before export");
            Equal("sqrt(Volumen/Schnittlänge)*Schnittlänge", symbolic.GetValue(result.Rows[1]));
            var approach = (string)numeric.GetValue(result.Rows[1])!;
            Contains("**(0,5)", approach);
            Equal(result.Rows[1].Value, QuantityFormula.Evaluate(approach.Replace("**", "^"), new Dictionary<string, decimal>()));
            template.Mappings[0].Positions[1].Quantity!.Expression = "Volumen^(1/2)/Schnittlänge";
            Equal(true, TemplateValidator.Validate(template).Any(d => d.Code == "FORMULA_DIMENSION"));
            Reject<InvalidDataException>(() => TemplateEditor.EnsureValid(template));
        });
        Test("a unitless Revit NUMBER cannot acquire a physical formula result unit", () =>
        {
            var template = Template();
            template.LvCatalog.Entries[0] = template.LvCatalog.Entries[0] with { Unit = "m" };
            template.Mappings[0].Positions[0].Quantity = new() { Kind = QuantityKind.Formula, Source = null,
                Unit = "cm", Expression = "x", Variables = [new() { Name = "x", Source = Local("x", "NUMBER"), Unit = "1" }] };
            Equal(true, TemplateValidator.Validate(template).Any(d => d.Code == "FORMULA_DIMENSION"));
            Reject<InvalidDataException>(() => TemplateEditor.EnsureValid(template));
        });
        Test("unitless NUMBER or INTEGER formula values cannot become item counts or lump sums", () =>
        {
            foreach (var spec in new[] { "NUMBER", "INTEGER" })
            foreach (var unit in new[] { "St", "psch" })
            {
                var template = Template();
                template.LvCatalog.Entries[0] = template.LvCatalog.Entries[0] with { Unit = unit };
                template.Mappings[0].Positions[0].Quantity = new() { Kind = QuantityKind.Formula, Source = null,
                    Unit = unit, Expression = "x", Variables = [new() { Name = "x", Source = Local("x", spec), Unit = "1" }] };
                Equal(true, TemplateValidator.Validate(template).Any(d => d.Code == "FORMULA_DIMENSION"));
                Reject<InvalidDataException>(() => TemplateEditor.EnsureValid(template));
            }
        });
        Test("NUMBER or INTEGER formula variables cannot be declared with St or psch input units", () =>
        {
            foreach (var spec in new[] { "NUMBER", "INTEGER" })
            foreach (var unit in new[] { "St", "psch" })
            {
                if (UnitCatalog.AllowsFormulaInput(spec, unit) || UnitCatalog.ForFormulaInputSpec(spec).Contains(unit, StringComparer.Ordinal))
                    throw new Exception($"Formula editor still allows {spec} input unit {unit}");
                var template = Template();
                template.Mappings[0].Positions[0].Quantity = new() { Kind = QuantityKind.Formula, Source = null,
                    Unit = unit, Expression = "x", Variables = [new() { Name = "x", Source = Local("x", spec), Unit = unit }] };
                Reject<InvalidDataException>(() => QuantityTakeoff.Calculate(template,
                    [Element("e1", template, (_, _) => new(Number: 100))]));
            }
        });
        Test("physical formula variables use a common base unit before multiplication and LV conversion", () =>
        {
            var template = Template();
            template.LvCatalog.Entries[0] = template.LvCatalog.Entries[0] with { Unit = "m2" };
            template.Mappings[0].Positions[0].Quantity = new() { Kind = QuantityKind.Formula, Source = null,
                Unit = "cm2", Expression = "Length * Width", Variables = [
                    new() { Name = "Length", Source = Local("Length"), Unit = "cm" },
                    new() { Name = "Width", Source = Local("Width"), Unit = "m" }] };
            var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (s, u) =>
                new(Number: (s.Name, u) switch { ("Length", "cm") => 100, ("Width", "m") => 2,
                    _ => throw new Exception("Unexpected formula read") }))]);
            Equal(0, result.Errors.Count);
            Equal(2m, result.Rows.Single().Value);
            Equal("m2", result.Rows.Single().Unit);
        });
        Test("formula addition accepts matching physical dimensions and explicit literal result units", () =>
        {
            var template = Template();
            template.LvCatalog.Entries[0] = template.LvCatalog.Entries[0] with { Unit = "m" };
            template.Mappings[0].Positions[0].Quantity = new() { Kind = QuantityKind.Formula, Source = null,
                Unit = "cm", Expression = "A + B + 0.5", Variables = [
                    new() { Name = "A", Source = Local("A"), Unit = "cm" },
                    new() { Name = "B", Source = Local("B"), Unit = "m" }] };
            var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (s, _) =>
                new(Number: s.Name == "A" ? 100 : 2))]);
            Equal(0, result.Errors.Count);
            Equal(3.005m, result.Rows.Single().Value);
        });
        Test("formula rejects addition of unlike physical dimensions", () =>
        {
            var template = Template();
            template.LvCatalog.Entries[0] = template.LvCatalog.Entries[0] with { Unit = "m" };
            template.Mappings[0].Positions[0].Quantity = new() { Kind = QuantityKind.Formula, Source = null,
                Unit = "m", Expression = "A + B", Variables = [
                    new() { Name = "A", Source = Local("A"), Unit = "m" },
                    new() { Name = "B", Source = Local("B", "AREA"), Unit = "m2" }] };
            Equal(true, TemplateValidator.Validate(template).Any(d => d.Code == "FORMULA_DIMENSION"));
            Reject<InvalidDataException>(() => TemplateEditor.EnsureValid(template));
        });
        Test("conditions are typed ordinal AND predicates using declared units", () =>
        {
            var template = Template();
            template.Mappings[0].Conditions =
            [
                new() { Source = Local("Length"), Operand = OperandKind.Numeric, Operator = ConditionOperator.GreaterOrEqual, Number = 100, Unit = "mm" },
                new() { Source = Local("Label", "TEXT"), Operand = OperandKind.Text, Operator = ConditionOperator.Equal, Text = "Valve" },
                new() { Source = Local("Enabled", "YESNO"), Operand = OperandKind.Boolean, Operator = ConditionOperator.Equal, Boolean = true }
            ];
            var cases = new[] { (100m, "Valve", true, 1), (99m, "Valve", true, 0),
                (100m, "valve", true, 0), (100m, "Valve ", true, 0), (100m, "Valve", false, 0) };
            foreach (var (length, label, enabled, count) in cases)
            {
                var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (s, u) => s.Name switch
                {
                    "Length" => u == "mm" ? new(Number: length) : throw new Exception("Condition unit lost"),
                    "Label" => new(Text: label), "Enabled" => new(Boolean: enabled), _ => throw new Exception("Unexpected read")
                })]);
                Equal(0, result.Errors.Count);
                Equal(count, result.Rows.Count);
                Equal(0, result.Unmapped); // BGK/type matched, even when predicates did not.
            }
            foreach (var op in Enum.GetValues<ConditionOperator>())
            {
                template.Mappings[0].Conditions = [new() { Source = Local("Length"), Operand = OperandKind.Numeric,
                    Operator = op, Number = 10, Unit = "mm" }];
                foreach (var number in new[] { 9m, 10m, 11m })
                {
                    bool expected = op switch { ConditionOperator.Equal => number == 10, ConditionOperator.NotEqual => number != 10,
                        ConditionOperator.Greater => number > 10, ConditionOperator.GreaterOrEqual => number >= 10,
                        ConditionOperator.Less => number < 10, ConditionOperator.LessOrEqual => number <= 10, _ => false };
                    Equal(expected ? 1 : 0, QuantityTakeoff.Calculate(template,
                        [Element("e1", template, (_, _) => new(Number: number))]).Rows.Count);
                }
            }
            foreach (var operand in new[] { OperandKind.Text, OperandKind.Boolean })
            {
                template.Mappings[0].Conditions = [new() { Source = Local("x", operand == OperandKind.Text ? "TEXT" : "YESNO"),
                    Operand = operand, Operator = ConditionOperator.NotEqual, Text = "X", Boolean = true }];
                Equal(1, QuantityTakeoff.Calculate(template, [Element("e1", template, (_, _) =>
                    operand == OperandKind.Text ? new(Text: "x") : new(Boolean: false))]).Rows.Count);
                Equal(0, QuantityTakeoff.Calculate(template, [Element("e1", template, (_, _) =>
                    operand == OperandKind.Text ? new(Text: "X") : new(Boolean: true))]).Rows.Count);
            }
        });
        Test("Angle and length rules match sub-nanounit unit-conversion noise", () =>
        {
            var template = Template();
            template.Mappings[0].Conditions =
            [
                new() { Source = Local("AVA_DN"), Operand = OperandKind.Numeric, Operator = ConditionOperator.Equal, Number = 125m, Unit = "mm" },
                new() { Source = Local("AVA_Winkel", "ANGLE"), Operand = OperandKind.Numeric, Operator = ConditionOperator.Equal, Number = 30m, Unit = "deg" }
            ];
            var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (source, _) =>
                new(Number: source.Name == "AVA_DN" ? 125.00000000000001m : 29.999999999999996m))]);
            Equal(0, result.Errors.Count);
            Equal(1, result.Rows.Count);
            foreach (var (dn, angle) in new[] { (125.00000001m, 30m), (125m, 30.00000001m), (125m, 45m) })
            {
                result = QuantityTakeoff.Calculate(template, [Element("e1", template, (source, _) =>
                    new(Number: source.Name == "AVA_DN" ? dn : angle))]);
                Equal(0, result.Errors.Count);
                Equal(0, result.Rows.Count);
            }
            template.Mappings[0].Conditions = [new() { Source = Local("Count", "NUMBER"), Operand = OperandKind.Numeric,
                Operator = ConditionOperator.Equal, Number = 30m, Unit = "1" }];
            result = QuantityTakeoff.Calculate(template, [Element("e1", template, (_, _) => new(Number: 30.000000000000001m))]);
            Equal(0, result.Errors.Count);
            Equal(0, result.Rows.Count); // Unitless values remain exact.
        });
        Test("Conversion tolerance does not change ordered length comparisons", () =>
        {
            var template = Template();
            var condition = new RuleCondition { Source = Local("AVA_DN"), Operand = OperandKind.Numeric,
                Operator = ConditionOperator.Greater, Number = 125m, Unit = "mm" };
            template.Mappings[0].Conditions = [condition];
            Equal(1, QuantityTakeoff.Calculate(template, [Element("e1", template, (_, _) =>
                new(Number: 125.00000000000001m))]).Rows.Count);
            condition.Operator = ConditionOperator.Less;
            Equal(1, QuantityTakeoff.Calculate(template, [Element("e1", template, (_, _) =>
                new(Number: 124.99999999999999m))]).Rows.Count);
        });
        Test("unverifiable NUMBER/INTEGER physical condition units are blocked", () =>
        {
            foreach (var (spec, unit) in new[] { ("NUMBER", "m"), ("INTEGER", "d") })
            {
                var template = Template();
                template.Mappings[0].Conditions = [new RuleCondition
                {
                    Source = Local("LängeAlsZahl", spec), Operand = OperandKind.Numeric,
                    Operator = ConditionOperator.Equal, Number = 2, Unit = unit, AllowCustomUnit = true
                }];
                string? readUnit = null;
                var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (_, requestedUnit) =>
                {
                    readUnit = requestedUnit;
                    return new(Number: 2);
                })]);
                Equal(null, readUnit);
                Equal(0, result.Rows.Count);
                Equal(1, result.Errors.Count);
            }
        });
        Test("OR joins group AND predicates with standard AND precedence", () =>
        {
            var template = Template();
            template.Mappings[0].Conditions =
            [
                new() { Source = Local("DN"), Operand = OperandKind.Numeric, Operator = ConditionOperator.Equal, Number = 150, Unit = "mm" },
                new() { Source = Local("Angle", "ANGLE"), Operand = OperandKind.Numeric, Operator = ConditionOperator.Equal, Number = 90, Unit = "deg" },
                new() { Source = Local("DN"), Operand = OperandKind.Numeric, Operator = ConditionOperator.Equal, Number = 125, Unit = "mm", JoinWithPrevious = ConditionJoin.Or },
                new() { Source = Local("Angle", "ANGLE"), Operand = OperandKind.Numeric, Operator = ConditionOperator.Equal, Number = 90, Unit = "deg" }
            ];
            TakeoffResult Calculate(decimal dn, decimal angle) => QuantityTakeoff.Calculate(template,
                [Element("e1", template, (source, _) => new(Number: source.Name == "DN" ? dn : angle))]);
            Equal(1, Calculate(150, 90).Rows.Count);
            Equal(1, Calculate(125, 90).Rows.Count);
            Equal(0, Calculate(150, 45).Rows.Count);
            Equal(0, Calculate(100, 90).Rows.Count);
            template.Mappings[0].Conditions =
            [
                new() { Source = Local("DN"), Operand = OperandKind.Numeric, Operator = ConditionOperator.Equal, Number = 150, Unit = "mm" },
                new() { Source = Local("Missing", "ANGLE"), Operand = OperandKind.Numeric, Operator = ConditionOperator.Equal, Number = 90, Unit = "deg", JoinWithPrevious = ConditionJoin.Or }
            ];
            var missing = QuantityTakeoff.Calculate(template, [Element("e1", template, (source, _) =>
                source.Name == "DN" ? new(Number: 150) : throw new InvalidDataException("Missing angle"))]);
            Equal(1, missing.Errors.Count);
            Equal(0, missing.Rows.Count); // An unvalidated OR alternative must not be hidden by the matching first branch.
        });
        Test("invalid required quantity inputs produce contextual errors rather than fabricated zero", () =>
        {
            foreach (var value in new[] { new TakeoffValue(), new(Text: "5"), new(Boolean: false),
                new(Number: 5, Text: "5"), new(Number: 5, Boolean: true) })
            {
                var template = Template();
                var position = Position(new() { Source = Local("Length"), Unit = "m" });
                template.Mappings[0].Positions.Add(position);
                var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (_, _) => value)]);
                Equal(1, result.Rows.Count); // Valid siblings may be retained, but Errors blocks ALL export.
                Equal(2m, result.Rows[0].Value);
                var issue = result.Errors.Single();
                Equal("e1", issue.ElementId);
                Contains("e1", issue.Message);
                Contains(template.Mappings[0].Id.ToString(), issue.Message);
                Contains(position.Id.ToString(), issue.Message);
                Contains("Length", issue.Message);
            }
            foreach (var exception in new Exception[] { new InvalidDataException("missing parameter"), new OverflowException("adapter overflow") })
            {
                var template = Template();
                template.Mappings[0].Positions[0].Quantity = new() { Source = Local("Length"), Unit = "m" };
                var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (_, _) => throw exception)]);
                Equal(0, result.Rows.Count);
                Contains(exception.Message, result.Errors.Single().Message);
            }
        });
        Test("condition failures are errors even after an earlier false AND input", () =>
        {
            foreach (var operand in Enum.GetValues<OperandKind>())
            foreach (var actual in new[] { new TakeoffValue(), new(Number: 1, Text: "x", Boolean: true) })
            {
                var template = Template();
                template.Mappings[0].Conditions =
                [
                    new() { Source = Local("False", "YESNO"), Operand = OperandKind.Boolean, Boolean = true },
                    new() { Source = Local("Missing", operand == OperandKind.Numeric ? "LENGTH" : operand == OperandKind.Text ? "TEXT" : "YESNO"),
                        Operand = operand, Unit = operand == OperandKind.Numeric ? "m" : "" }
                ];
                var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (s, _) =>
                    s.Name == "False" ? new(Boolean: false) : actual)]);
                Equal(0, result.Rows.Count);
                Equal(0, result.Unmapped);
                Contains(template.Mappings[0].Id.ToString(), result.Errors.Single().Message);
                Contains("Missing", result.Errors.Single().Message);
            }
            var withReaderError = Template();
            withReaderError.Mappings[0].Conditions.Add(new() { Source = Local("Missing"), Operand = OperandKind.Numeric, Unit = "m" });
            Equal(1, QuantityTakeoff.Calculate(withReaderError, [Element("e1", withReaderError)]).Errors.Count);
        });
        Test("draft quantities and runtime formula failures produce per-position errors", () =>
        {
            var template = Template();
            template.LvCatalog.Entries.Add(template.LvCatalog.Entries[0] with { Id = "lv2", NumberParts = ["02"], Ordinal = "02", Unit = "m2" });
            template.LvCatalog.Entries.Add(template.LvCatalog.Entries[0] with { Id = "lv3", NumberParts = ["03"], Ordinal = "03", Unit = "1" });
            template.LvCatalog.Entries.Add(template.LvCatalog.Entries[0] with { Id = "lv4", NumberParts = ["04"], Ordinal = "04", Unit = "m" });
            var divideByZero = new QuantitySource { Kind = QuantityKind.Formula, Source = null, Expression = "1[1]/x", Unit = "1",
                Variables = [new() { Name = "x", Source = Local("Zero", "NUMBER"), Unit = "1" }] };
            var overflow = new QuantitySource { Kind = QuantityKind.Formula, Source = null, Expression = "x*x", Unit = "m2",
                Variables = [new() { Name = "x", Source = Local("Huge"), Unit = "m" }] };
            var missingInput = new QuantitySource { Kind = QuantityKind.Formula, Source = null, Expression = "x", Unit = "m",
                Variables = [new() { Name = "x", Source = Local("Missing"), Unit = "m" }] };
            var dividePosition = Position(divideByZero); dividePosition.LvItemId = "lv3";
            template.Mappings[0].Positions.Add(dividePosition);
            var overflowPosition = Position(overflow); overflowPosition.LvItemId = "lv2";
            template.Mappings[0].Positions.Add(overflowPosition);
            var missingPosition = Position(missingInput); missingPosition.LvItemId = "lv4";
            template.Mappings[0].Positions.Add(missingPosition);
            template.Mappings[0].Positions.Add(Position(null));
            var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (source, _) => source.Name switch
            {
                "Zero" => new(Number: 0m),
                "Huge" => new(Number: decimal.MaxValue),
                "Missing" => throw new InvalidDataException("missing parameter"),
                _ => new()
            })]);
            Equal(1, result.Rows.Count);
            Equal(4, result.Errors.Count);
            for (int i = 1; i < template.Mappings[0].Positions.Count; i++)
                Contains(template.Mappings[0].Positions[i].Id.ToString(), result.Errors[i - 1].Message);
        });
        Test("all elements are examined with exact identification and separate missing/unmapped counts", () =>
        {
            var template = Template();
            var result = QuantityTakeoff.Calculate(template,
            [
                Element("valid", template), Element("leading-zero-bgk", template, bgk: "1"),
                Element("leading-zero-type", template, type: "2"), Element("space-bgk", template, bgk: "001 "),
                Element("missing-bgk", template, bgk: ""), Element("missing-type", template, type: ""),
                new("absent-both", (_, _) => new())
            ]);
            Equal(7, result.Examined);
            Equal(3, result.Unmarked);
            Equal(3, result.Unmapped);
            Equal(0, result.Errors.Count);
            Equal(1, result.Rows.Count);
            Contains("valid", result.Rows[0].Explanation);
            var empty = QuantityTakeoff.Calculate(template, []);
            Equal(0, empty.Examined); Equal(0, empty.Rows.Count);
        });
        Test("BGK assignment value with the catalog description maps back to its exact key", () =>
        {
            var template = Template();
            template.BgkCatalog = new(template.BgkCatalog.Source,
                [new("02-10", "Bodenaushub", "Category", [new("110", "Type")])]);
            template.Mappings[0].BgkKey = "02-10";
            template.Mappings[0].TypeNumber = "110";
            var result = QuantityTakeoff.Calculate(template,
                [Element("composite-bgk", template, bgk: "02-10 Bodenaushub", type: "110")]);
            Equal(1, result.Examined);
            Equal(0, result.Unmarked);
            Equal(0, result.Unmapped);
            Equal(0, result.Errors.Count);
            Equal(1, result.Rows.Count);
            Equal("lv1", result.Rows[0].LvItemId);
            Equal(2m, result.Rows[0].Value);
        });
        Test("identification reader errors and mistyped identification are not hidden as unmarked", () =>
        {
            var template = Template();
            foreach (var value in new[] { new TakeoffValue(Number: 1), new(Boolean: true), new(Text: "001", Number: 1) })
            {
                var result = QuantityTakeoff.Calculate(template, [new("bad-id", (_, _) => value)]);
                Equal(1, result.Examined); Equal(0, result.Unmarked); Equal(0, result.Unmapped);
                Equal(0, result.Rows.Count); Equal(1, result.Errors.Count);
                Contains("bad-id", result.Errors.Single().Message);
            }
            foreach (var exception in new Exception[] { new InvalidDataException("identification failed"), new OverflowException("ID overflow") })
            {
                var result = QuantityTakeoff.Calculate(template, [new("read-error", (_, _) => throw exception)]);
                Equal(0, result.Unmarked); Equal(1, result.Errors.Count);
                Contains(exception.Message, result.Errors[0].Message);
            }
        });
        Test("per-element snapshots cache by full semantic source identity plus requested unit", () =>
        {
            var template = Template();
            template.LvCatalog.Entries.Add(new("length", "boq", ["02"], "02", "Length", "", "m"));
            template.LvCatalog.Entries.Add(new("centimetre", "boq", ["03"], "03", "Centimetre", "", "cm"));
            template.LvCatalog.Entries.Add(new("number", "boq", ["04"], "04", "Number", "", "1"));
            var shared1 = Guid.NewGuid(); var shared2 = Guid.NewGuid();
            template.ParameterCatalog.Entries.AddRange([new(shared1, "Length", "LENGTH", ""), new(shared2, "Length", "LENGTH", "")]);
            ParameterSource Shared(Guid guid) => new() { Kind = ParameterKind.SharedGuid, SharedGuid = guid, Name = "Length", Spec = "LENGTH", Scope = ParameterScope.Instance };
            var sources = new[] { Local("Length"), Local("Length", scope: ParameterScope.Type), Local("length"),
                Local("Length", "NUMBER"), Shared(shared1), Shared(shared2) };
            template.Mappings[0].Conditions = [new() { Source = Local("Length"), Operand = OperandKind.Numeric, Unit = "m", Number = 1 },
                new() { Source = TemplateJson.Copy(template.BgkIdentification), Operand = OperandKind.Text, Text = "001" }];
            template.Mappings[0].Positions.Clear();
            foreach (var source in sources)
            {
                var unit = source.Spec == "NUMBER" ? "1" : "m";
                template.Mappings[0].Positions.Add(new() { LvItemId = source.Spec == "NUMBER" ? "number" : "length", Quantity = new() { Source = source, Unit = unit } });
                template.Mappings[0].Positions.Add(new() { LvItemId = source.Spec == "NUMBER" ? "number" : "length", Quantity = new() { Source = TemplateJson.Copy(source), Unit = unit } });
            }
            template.Mappings[0].Positions.Add(new() { LvItemId = "centimetre", Quantity = new() { Source = Local("Length"), Unit = "cm" } });
            template.Mappings[0].Positions.Add(new() { LvItemId = "length", Quantity = new() { Kind = QuantityKind.Formula, Source = null, Unit = "m", Expression = "x",
                Variables = [new() { Name = "x", Source = Local("Length"), Unit = "m" }] } });
            int reads = 0;
            var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (_, _) => { reads++; return new(Number: 1); }),
                Element("e2", template, (_, _) => { reads++; return new(Number: 1); })]);
            Equal(0, result.Errors.Count);
            Equal(28, result.Rows.Count);
            Equal(14, reads); // Six identities, one extra unit, independently for each element.
        });
        Test("duplicate or empty element identifiers are rejected instead of double-counted", () =>
        {
            var template = Template();
            Reject<InvalidDataException>(() => QuantityTakeoff.Calculate(template, [Element("same", template), Element("same", template)]));
            Reject<InvalidDataException>(() => QuantityTakeoff.Calculate(template, [Element("", template)]));
            Equal(2, QuantityTakeoff.Calculate(template, [Element("e", template), Element("E", template)]).Examined);
        });
        Test("failed source reads are snapshotted with position context and no scope fallback", () =>
        {
            foreach (var exception in new Exception[] { new InvalidDataException("missing"), new OverflowException("conversion overflow") })
            {
                var template = Template();
                var source = Local("Length", scope: ParameterScope.Type);
                template.Mappings[0].Positions = [Position(new() { Source = source, Unit = "m" }),
                    Position(new() { Source = TemplateJson.Copy(source), Unit = "m" })];
                int reads = 0;
                var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (s, u) =>
                {
                    Equal(ParameterScope.Type, s.Scope); Equal("m", u);
                    reads++; throw exception;
                })]);
                Equal(1, reads);
                Equal(0, result.Rows.Count); Equal(2, result.Errors.Count);
                foreach (var issue in result.Errors) { Contains("Length", issue.Message); Contains(exception.Message, issue.Message); }
            }
        });
        Test("fractional INTEGER adapter values are type errors", () =>
        {
            var template = Template();
            template.Mappings[0].Positions[0].Quantity = new() { Source = Local("Count", "INTEGER"), Unit = "St", AllowCustomUnit = true };
            var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (_, _) => new(Number: 1.5m))]);
            Equal(0, result.Rows.Count); Equal(1, result.Errors.Count);
            Contains("INTEGER", result.Errors[0].Message);
            Equal(-2m, QuantityTakeoff.Calculate(template, [Element("e1", template, (_, _) => new(Number: -2))]).Rows.Single().Value);
        });
        Test("overlapping rules are additive and do not stop at a matching or failed rule", () =>
        {
            var template = Template();
            template.Mappings.Add(new() { BgkKey = "001", TypeNumber = "02", Positions = [Position(Constant(3)), Position(Constant(4))] });
            Equal(true, TemplateValidator.Validate(template).Any(d => d.Code == "MULTIPLE_RULES"));
            var result = QuantityTakeoff.Calculate(template, [Element("e1", template)]);
            Equal("2,3,4", string.Join(",", result.Rows.Select(r => r.Value)));
            Equal(0, result.Errors.Count);
            Contains(template.Mappings[1].Id.ToString(), result.Rows[1].Explanation);
            template.Mappings[0].Positions[0].Quantity = null;
            result = QuantityTakeoff.Calculate(template, [Element("e1", template)]);
            Equal(1, result.Errors.Count); Equal(2, result.Rows.Count);
        });
        Test("deterministic output preserves zero and negative amounts without mutation or rounding", () =>
        {
            var template = Template();
            template.LvCatalog.Entries.Add(new("lv2", "boq", ["02"], "02", "Length", "", "m"));
            template.Mappings[0].Positions.Add(new() { LvItemId = "lv2", Quantity = new() { Source = Local("Length"), Unit = "m" } });
            template.Mappings[0].Positions.Add(new() { LvItemId = "lv2", Quantity = new() { Kind = QuantityKind.Formula, Source = null, Expression = "-1.125", Unit = "m" } });
            template.Mappings[0].Positions.Add(new() { LvItemId = "lv2", Quantity = new() { Kind = QuantityKind.Formula, Source = null, Expression = "-0", Unit = "m" } });
            var original = TemplateJson.Serialize(template);
            var previousCulture = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                TakeoffResult? previous = null;
                foreach (var culture in new[] { "en-US", "de-DE", "fr-FR" })
                {
                    System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(culture);
                    var result = QuantityTakeoff.Calculate(template, [Element("b", template, (_, _) => new(Number: 0)), Element("a", template, (_, _) => new(Number: -0.123456789m))]);
                    Equal(8, result.Rows.Count); Equal(0, result.Errors.Count);
                    Equal(0m, result.Rows[1].Value); Equal(-1.125m, result.Rows[2].Value); Equal(0m, result.Rows[3].Value);
                    Equal(-0.123456789m, result.Rows[5].Value);
                    Contains("b", result.Rows[0].Explanation); Contains("a", result.Rows[4].Explanation);
                    if (previous != null) Equal(true, previous.Rows.SequenceEqual(result.Rows));
                    previous = result;
                }
            }
            finally { System.Globalization.CultureInfo.CurrentCulture = previousCulture; }
            Equal(original, TemplateJson.Serialize(template));
        });
        Test("unknown and process-critical reader failures propagate unchanged", () =>
        {
            var template = Template();
            Reject<OutOfMemoryException>(() => QuantityTakeoff.Calculate(template, [new("id", (_, _) => throw new OutOfMemoryException("test signal"))]));
            template.Mappings[0].Conditions.Add(new() { Source = Local("Condition"), Operand = OperandKind.Numeric, Unit = "m" });
            Reject<InvalidOperationException>(() => QuantityTakeoff.Calculate(template, [Element("e1", template, (_, _) => throw new InvalidOperationException("test signal"))]));
            template.Mappings[0].Conditions.Clear();
            template.Mappings[0].Positions[0].Quantity = new() { Source = Local("Length"), Unit = "m" };
            Reject<InvalidOperationException>(() => QuantityTakeoff.Calculate(template, [Element("e1", template, (_, _) => throw new InvalidOperationException("test signal"))]));
        });
        Test("mixed sibling quantities use independent LV identities and never borrow a sibling source", () =>
        {
            var template = Template();
            template.LvCatalog.Entries.Add(new("lv2", "boq", ["02"], "02", "Length", "", "m"));
            template.LvCatalog.Entries.Add(new("lv3", "boq", ["03"], "03", "Formula", "", "m2"));
            template.Mappings[0].Conditions = [new() { Source = Local("Length"), Operand = OperandKind.Numeric,
                Operator = ConditionOperator.Greater, Number = 0, Unit = "m" },
                new() { Source = Local("Enabled", "YESNO"), Operand = OperandKind.Boolean, Boolean = true }];
            template.Mappings[0].Positions.Add(new() { LvItemId = "lv2", Quantity = new() { Source = Local("Length"), Unit = "cm" } });
            template.Mappings[0].Positions.Add(new() { LvItemId = "lv3", Quantity = new() { Kind = QuantityKind.Formula,
                Source = null, Expression = "L*W", Unit = "m2", Variables = [new() { Name = "L", Source = Local("Length"), Unit = "m" },
                    new() { Name = "W", Source = Local("Width"), Unit = "m" }] } });
            var result = QuantityTakeoff.Calculate(template, [Element("e1", template, (s, u) => s.Name switch
            {
                "Enabled" => new(Boolean: true), "Length" => new(Number: u == "cm" ? 200 : 2),
                "Width" => new(Number: 3), _ => throw new InvalidDataException("unexpected source")
            })]);
            Equal(0, result.Errors.Count);
            Equal("lv1,lv2,lv3", string.Join(",", result.Rows.Select(r => r.LvItemId)));
            Equal(2m, result.Rows[0].Value); Equal("St", result.Rows[0].Unit);
            Equal(2m, result.Rows[1].Value); Equal("m", result.Rows[1].Unit);
            Contains("200 cm", result.Rows[1].Explanation);
            Equal(6m, result.Rows[2].Value); Equal("m2", result.Rows[2].Unit);
        });
        Test("built-in identity cache distinguishes BuiltInId even with equal display names", () =>
        {
            var template = Template();
            template.BgkIdentification.Name = template.TypeIdentification.Name = "Identity";
            template.Mappings[0].Conditions.Add(new() { Source = TemplateJson.Copy(template.TypeIdentification),
                Operand = OperandKind.Text, Text = "02" });
            var result = QuantityTakeoff.Calculate(template, [Element("e1", template)]);
            Equal(1, result.Rows.Count); Equal(0, result.Errors.Count);
        });
        Test("quantity explanations retain exact GUID scope spec and formula binding provenance", () =>
        {
            var template = Template();
            template.LvCatalog.Entries.Add(new("cm", "boq", ["02"], "02", "Length", "", "cm"));
            template.LvCatalog.Entries.Add(new("m", "boq", ["03"], "03", "Length", "", "m"));
            var guid = Guid.NewGuid();
            template.ParameterCatalog.Entries.Add(new(guid, "MeasuredLength", "LENGTH", ""));
            var shared = new ParameterSource { Kind = ParameterKind.SharedGuid, SharedGuid = guid,
                Name = "MeasuredLength", Spec = "LENGTH", Scope = ParameterScope.Type };
            template.Mappings[0].Positions[0].LvItemId = "cm";
            template.Mappings[0].Positions[0].Quantity = new() { Source = shared, Unit = "cm" };
            template.Mappings[0].Positions.Add(new() { LvItemId = "m", Quantity = new() { Kind = QuantityKind.Formula, Source = null,
                Expression = "L*2", Unit = "m", Variables = [new() { Name = "L", Source = shared, Unit = "m" }] } });
            var result = QuantityTakeoff.Calculate(template, [Element("42", template, (_, unit) => new(Number: unit == "cm" ? 125 : 1.25m))]);
            Equal(0, result.Errors.Count);
            foreach (var line in result.Rows)
            {
                Contains(guid.ToString(), line.Explanation);
                Contains("LENGTH", line.Explanation);
                Contains("Type", line.Explanation);
            }
            Contains("L=1.25 m", result.Rows[1].Explanation);
        });
        Test("optional document and UniqueId provenance is retained verbatim without changing numeric element identity", () =>
        {
            var template = Template();
            var identity = "Dokument: C:\\Models\\A&B <building>.rvt; UniqueId: full-unique-id-00000042";
            var original = Element("42", template);
            var constructor = typeof(TakeoffElement).GetConstructor([typeof(string), typeof(Func<ParameterSource, string, TakeoffValue>), typeof(string)]);
            Equal(true, constructor != null);
            var element = (TakeoffElement)constructor!.Invoke([original.Id, original.Read, identity]);
            var result = QuantityTakeoff.Calculate(template, [element]);
            Equal("42", element.Id);
            Equal(0, result.Errors.Count);
            Contains(identity, result.Rows.Single().Explanation);
            Contains("Element 42;", result.Rows.Single().Explanation);
        });
        Console.WriteLine($"{passed} passed; {failed} failed");
        Environment.ExitCode = failed == 0 ? 0 : 1;
    }

    private static IEnumerable<TakeoffElement> ForbiddenElements()
    {
        throw new Exception("Must validate before enumeration.");
#pragma warning disable CS0162
        yield break;
#pragma warning restore CS0162
    }
    private static AvaTemplate Template()
    {
        var stamp = new SourceStamp("fixture", "test", "");
        return new()
        {
            ReviewScope = "all host instances",
            BgkCatalog = new(stamp, [new("001", "Group", "Category", [new("02", "Type")])]),
            LvCatalog = new(stamp, [new("lv1", "boq", ["01"], "01", "Item", "", "St")]),
            Mappings = [new() { BgkKey = "001", TypeNumber = "02", Positions = [Position(Constant(2))] }]
        };
    }

    private static MappingPosition Position(QuantitySource? quantity) => new() { LvItemId = "lv1", Quantity = quantity };
    private static QuantitySource Constant(decimal value) => new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = value, Unit = "St" };
    private static ParameterSource Local(string name, string spec = "LENGTH", ParameterScope scope = ParameterScope.Instance) =>
        new() { Kind = ParameterKind.LocalFamily, Name = name, Spec = spec, Scope = scope };
    private static TakeoffElement Element(string id, AvaTemplate template, Func<ParameterSource, string, TakeoffValue>? read = null,
        string bgk = "001", string type = "02") => new(id, (source, unit) =>
        {
            if (ReferenceEquals(source, template.BgkIdentification)) { Equal("", unit); return new(Text: bgk); }
            if (ReferenceEquals(source, template.TypeIdentification)) { Equal("", unit); return new(Text: type); }
            return read?.Invoke(source, unit) ?? throw new InvalidDataException("Missing " + source.Name);
        });
    private static void Test(string name, Action body)
    {
        try { body(); passed++; Console.WriteLine("PASS " + name); }
        catch (Exception e) { failed++; Console.WriteLine("FAIL " + name + ": " + e); }
    }
    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}; actual {actual}");
    }
    private static void Contains(string expected, string actual)
    {
        if (!actual.Contains(expected, StringComparison.Ordinal)) throw new Exception($"Missing '{expected}' in '{actual}'");
    }
    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
}
