using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using BIMassist.Ava.Core;

internal static class Program
{
    private static readonly string ActiveDigest = new('A', 64);
    private static readonly string OtherDigest = new('B', 64);

    private static int Main()
    {
        try { ComputedElementIds(); Console.WriteLine("PASS computed element IDs use canonical project-local chunks");
            ImportPrices(); Console.WriteLine("PASS imported prices distinguish absent from explicit zero");
            OverlayRoundTrip(); Console.WriteLine("PASS portable effective price overlay leaves master and stamp immutable");
            InvalidOverlaysDoNotReplaceOpenTemplate(); Console.WriteLine("PASS malformed price overlays are rejected before replacing the template");
            PartialTotals(); Console.WriteLine("PASS partial totals use authenticated legacy prices and VAT without defaults");
            CatalogExportIntoBodylessTitle(); Console.WriteLine("PASS LV-Ergänzungen preserves category metadata in DA82 schema order");
            ExportOverlay(); Console.WriteLine("PASS X82 overlay prices, zero and source identity; official XSD validated");
            MeasuredVatLimitations(); Console.WriteLine("PASS measured X82 blocks mixed VAT and reports when a uniform rate cannot be carried");
            MeasuredSubtotalRejectsBidAdjustments(); Console.WriteLine("PASS measured subtotal declines bid-up/down adjustment fields"); return 0; }
        catch (Exception ex) { Console.WriteLine("FAIL " + ex); return 1; }
    }
    private static void ComputedElementIds()
    {
        var chunks = AvaComputedElementIds.Encode([9007199254740993L, 12, 12, 7]);
        Check(chunks.SequenceEqual(["7\n12\n9007199254740993"]), "IDs must be unique and numerically sorted without 32-bit/float rounding.");
        Check(AvaComputedElementIds.Decode(chunks).SetEquals([7L, 12L, 9007199254740993L]), "Chunk round-trip lost computed element identities.");
        Check(AvaComputedElementIds.Decode([]).Count == 0, "An empty computed-ID set must round-trip as no chunks.");
        foreach (var invalid in new[] { (IReadOnlyList<string>)["12\n12"], new[] { "01" }, new[] { "-4" }, new[] { "not-an-id" }, new[] { "" } })
            Throws<InvalidDataException>(() => AvaComputedElementIds.Decode(invalid), "Invalid or noncanonical stored IDs must be rejected.");
        Throws<ArgumentOutOfRangeException>(() => AvaComputedElementIds.Encode([0]), "Non-element IDs must not be persisted.");
    }
    private static void Throws<T>(Action action, string message) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new Exception(message);
    }
    private static void ImportPrices()
    {
        var catalog = CatalogReaders.ReadX82(new MemoryStream(Encoding.UTF8.GetBytes("""
            <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3"><Award><BoQ ID="b"><BoQBody><Itemlist>
            <Item ID="absent" RNoPart="1"><QU>m</QU></Item>
            <Item ID="zero" RNoPart="2"><QU>m</QU><UP>0.00</UP></Item>
            <Item ID="priced" RNoPart="3"><QU>m</QU><UP>12.50</UP></Item>
            </Itemlist></BoQBody></BoQ></Award></GAEB>
            """)), "prices.x82");
        var property = typeof(LvEntry).GetProperty("UnitPrice");
        Check(property != null, "LvEntry must expose nullable UnitPrice");
        Equal(null, property!.GetValue(catalog.Entries[0]));
        Equal(0m, property.GetValue(catalog.Entries[1]));
        Equal(12.5m, property.GetValue(catalog.Entries[2]));
    }
    private static void OverlayRoundTrip()
    {
        var editor = new TemplateEditor();
        var template = new AvaTemplate { LvCatalog = new(new("master.x82", "test", ActiveDigest),
            [new("p", "b", ["1"], "1", "Position", "", "m")]) };
        editor.ImportJson(TemplateJson.Serialize(template));
        var before = TemplateJson.Serialize(editor.Document);
        var method = typeof(TemplateEditor).GetMethod("SetLvUnitPrice");
        Check(method != null, "Missing portable price edit API");
        method!.Invoke(editor, ["p", 0m]);
        Equal(null, editor.Document.LvCatalog.Entries.Single().UnitPrice);
        Equal(template.LvCatalog.Source, editor.Document.LvCatalog.Source);
        Equal(0m, editor.Document.EffectiveLvEntries.Single().UnitPrice);
        var restored = TemplateJson.Deserialize(TemplateJson.Serialize(editor.Document));
        Equal(0m, restored.EffectiveLvEntries.Single().UnitPrice);
        method.Invoke(editor, ["p", null]);
        Equal(before, TemplateJson.Serialize(editor.Document));
    }

    private static void InvalidOverlaysDoNotReplaceOpenTemplate()
    {
        var editor = new TemplateEditor();
        var source = new AvaTemplate { LvCatalog = new(new("master.x82", "test", ActiveDigest),
            [new("p", "b", ["1"], "1", "Position", "", "m")]) };
        editor.ImportJson(TemplateJson.Serialize(source));
        var previous = editor.Document;
        var valid = new LvPriceOverride(ActiveDigest, "b", "p", 2.5m);
        var lower = valid with { SourceSha256 = ActiveDigest.ToLowerInvariant() };
        foreach (var overlays in new List<LvPriceOverride>[]
        {
            [valid, valid with { UnitPrice = 3m }], [valid with { UnitPrice = -1m }],
            [valid with { UnitPrice = 10000000000m }], [valid with { UnitPrice = 0.0001m }],
            [valid with { BoqId = "other" }], [lower with { LvItemId = "unknown" }], [valid, lower],
            [valid with { SourceSha256 = "" }], [valid with { SourceSha256 = ActiveDigest + " " }],
            [valid with { SourceSha256 = new string('G', 64) }], [null!]
        })
        {
            source.LvPriceOverrides = overlays;
            try { editor.ImportJson(TemplateJson.Serialize(source)); throw new Exception("Malformed overlay was accepted."); }
            catch (InvalidDataException ex)
            {
                string path = overlays[0] == null ? "root.LvPriceOverrides[]" : "LV_PRICE_OVERRIDE";
                Check(ex.Message.Contains(path, StringComparison.Ordinal), ex.Message);
            }
            Check(ReferenceEquals(previous, editor.Document), "Rejected overlay replaced the open template.");
        }
        var inactive = valid with { SourceSha256 = OtherDigest, UnitPrice = 100m };
        source.LvPriceOverrides = [inactive, lower];
        editor.ImportJson(TemplateJson.Serialize(source));
        Equal(2.5m, AvaPricing.EffectiveUnitPrice(editor.Document, "p"));
        editor.SetLvUnitPrice("p", 4m);
        Equal(4m, AvaPricing.EffectiveUnitPrice(editor.Document, "p"));
        Equal(2, editor.Document.LvPriceOverrides!.Count);
        editor.SetLvUnitPrice("p", null);
        Equal(null, AvaPricing.EffectiveUnitPrice(editor.Document, "p"));
        Equal(inactive, editor.Document.LvPriceOverrides!.Single());
    }

    private static void PartialTotals()
    {
        foreach (var vat in new[] { " \t+7.00\n", "0.00", "" })
        {
            var xml = "<GAEB xmlns=\"http://www.gaeb.de/GAEB_DA_XML/DA82/3.3\"><Award><BoQ ID=\"b\"><BoQInfo>"
                + (vat.Length == 0 ? "" : "<Totals><VAT>" + vat + "</VAT></Totals>")
                + "</BoQInfo><BoQBody><Itemlist><Item ID=\"p\" RNoPart=\"1\"><QU>m</QU><UP>12.50</UP></Item>"
                + "<Item ID=\"missing\" RNoPart=\"2\"><QU>m</QU></Item><Item ID=\"zero\" RNoPart=\"3\"><QU>m</QU><UP>0</UP></Item>"
                + "</Itemlist></BoQBody></BoQ></Award></GAEB>";
            var catalog = CatalogReaders.ReadX82(new MemoryStream(Encoding.UTF8.GetBytes(xml)), "legacy.x82");
            var template = new AvaTemplate { LvCatalog = catalog with { Entries = catalog.Entries.Select(e => e with { UnitPrice = null }).ToList() } };
            Equal(12.5m, template.EffectiveLvEntries[0].UnitPrice);
            var method = typeof(AvaPricing).GetMethod("Calculate");
            Check(method != null, "Missing partial pricing summary API");
            var summary = method!.Invoke(null, [template, new (string, string, decimal)[] { ("p", "m", 2m), ("missing", "m", 100m), ("zero", "m", 10m) }])!;
            Equal(25m, summary.GetType().GetProperty("Net")!.GetValue(summary));
            Equal(1, summary.GetType().GetProperty("MissingPriceRows")!.GetValue(summary));
            Equal(vat == "" ? null : vat == "0.00" ? 25m : 26.75m, summary.GetType().GetProperty("Gross")!.GetValue(summary));
        }
    }
    private static void CatalogExportIntoBodylessTitle()
    {
        XNamespace ns = "http://www.gaeb.de/GAEB_DA_XML/DA82/3.3";
        const string xml = """
            <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3"><GAEBInfo><Version>3.3</Version><VersDate>2021-05</VersDate><Date>2026-01-01</Date></GAEBInfo><Award><DP>82</DP><BoQ ID="b">
            <BoQInfo><Name>Empty title</Name><LblBoQ>Source</LblBoQ><Date>2026-01-01</Date><OutlCompl>AllTxt</OutlCompl>
            <BoQBkdn><Type>BoQLevel</Type><Length>2</Length><Num>Yes</Num></BoQBkdn><BoQBkdn><Type>Item</Type><Length>4</Length><Num>Yes</Num></BoQBkdn></BoQInfo>
            <BoQBody><BoQCtgy ID="empty" RNoPart="01"><LblTx><p><span>Leer</span></p></LblTx><NotApplBoQ>No</NotApplBoQ>
            <CtlgAssign><CtlgID>ab</CtlgID><CtlgCode>abs</CtlgCode></CtlgAssign><Totals><Total>0</Total></Totals><AlterBidStatus>New</AlterBidStatus></BoQCtgy></BoQBody>
            </BoQ></Award></GAEB>
            """;
        ValidateDa82(XDocument.Parse(xml));
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var editor = new TemplateEditor();
        editor.ImportJson(TemplateJson.Serialize(new AvaTemplate { LvCatalog = CatalogReaders.ReadX82(source, "source.x82") }));
        editor.AddLvSupplement(new("s", new("b", "empty", ["01"]), "", "0010", "Supplement", "m²", ""));
        var before = TemplateJson.Serialize(editor.Document);
        foreach (var supplementsOnly in new[] { true, false })
        {
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".x82");
            try
            {
                X82QuantityWriter.SaveCatalog(path, editor.Document, supplementsOnly);
                var saved = XDocument.Load(path);
                ValidateDa82(saved);
                var title = saved.Descendants(ns + "BoQCtgy").Single();
                Check(title.Elements().Select(e => e.Name.LocalName).SequenceEqual(["LblTx", "NotApplBoQ", "CtlgAssign", "BoQBody", "AlterBidStatus"]),
                    "Adding BoQBody must preserve existing category metadata in phase order.");
                Equal("No", (string?)title.Element(ns + "NotApplBoQ"));
                Equal("m²", (string?)title.Descendants(ns + "QU").Single());
                Check(!title.Descendants(ns + "Qty").Any(), "Catalog supplement must not have a measured quantity.");
            }
            finally { File.Delete(path); }
        }
        Equal(before, TemplateJson.Serialize(editor.Document));
    }

    private static void ValidateDa82(XDocument document)
    {
        var schemas = new XmlSchemaSet { XmlResolver = new XmlUrlResolver() };
        schemas.Add("http://www.gaeb.de/GAEB_DA_XML/DA82/3.3", Path.Combine(AppContext.BaseDirectory, "Fixtures/Official/GAEB_DA_XML_82_3.3_2021-05.xsd"));
        document.Validate(schemas, (_, args) => throw new Exception(args.Message));
    }

    private static void ExportOverlay()
    {
        const string xml = """
            <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3"><GAEBInfo><Version>3.3</Version><VersDate>2021-05</VersDate><Date>2026-01-01</Date></GAEBInfo><Award><DP>82</DP><BoQ ID="b">
            <BoQInfo><Name>Prices</Name><LblBoQ>Source</LblBoQ><Date>2026-01-01</Date><OutlCompl>AllTxt</OutlCompl><BoQBkdn><Type>Item</Type><Length>4</Length><Num>Yes</Num></BoQBkdn><Totals><Total>123</Total><VAT> +7.00 </VAT></Totals></BoQInfo>
            <BoQBody><Itemlist><Item ID="p" RNoPart="0010"><QU>m</QU><UP> -1.25 </UP><Description><OutlineText><OutlTxt><TextOutlTxt><p><span>Position</span></p></TextOutlTxt></OutlTxt></OutlineText></Description></Item></Itemlist></BoQBody></BoQ></Award></GAEB>
            """;
        var editor = new TemplateEditor();
        editor.ImportJson(TemplateJson.Serialize(new AvaTemplate { LvCatalog = CatalogReaders.ReadX82(new MemoryStream(Encoding.UTF8.GetBytes(xml)), "source.x82") }));
        var stamp = editor.Document.LvCatalog.Source;
        Equal(-1.25m, AvaPricing.EffectiveUnitPrice(editor.Document, "p"));
        Equal(-2.675m, AvaPricing.Calculate(editor.Document, [("p", "m", 2m)]).Gross);
        var sourceOutput = XDocument.Parse(X82QuantityWriter.SerializeCatalog(editor.Document, false));
        XNamespace ns = "http://www.gaeb.de/GAEB_DA_XML/DA82/3.3";
        Equal(-1.25m, (decimal?)sourceOutput.Descendants(ns + "UP").Single());
        var persisted = TemplateJson.Copy(editor.Document);
        persisted.LvPriceOverrides = [new(stamp.Sha256.ToLowerInvariant(), "b", "p", 20m)];
        editor.ImportJson(TemplateJson.Serialize(persisted));
        Equal(20m, AvaPricing.EffectiveUnitPrice(editor.Document, "p"));
        editor.AddLvSupplement(new("s", new("b", "", []), "p", "0020", "Supplement", "m", "") { UnitPrice = 0m });
        foreach (var output in new[] { X82QuantityWriter.SerializeCatalog(editor.Document, false),
            X82QuantityWriter.SerializeCatalog(editor.Document, true) })
        {
            var doc = XDocument.Parse(output);
            foreach (var item in doc.Descendants(ns + "Item"))
            {
                Equal((string?)item.Attribute("ID") == "p" ? 20m : 0m, (decimal?)item.Element(ns + "UP"));
                Check(item.Element(ns + "VAT") == null, "Quantity-free catalog leaked position-level VAT");
            }
            Check(!doc.Descendants(ns + "Totals").Any() && !doc.Descendants(ns + "IT").Any(), "No invented financial totals");
            ValidateDa82(doc);
        }
        var records = new[] {
            new AvaQuantityRecord(Guid.NewGuid(), "B0000001", "p", "0010", "Position", "m", "1", "", "", "", "", "", "", 2m),
            new AvaQuantityRecord(Guid.NewGuid(), "B0000002", "s", "0020", "Supplement", "m", "2", "", "", "", "", "", "", 3m),
            new AvaQuantityRecord(Guid.NewGuid(), "B0000003", "p", "0010", "Position", "m", "3", "", "", "", "", "", "", .0005m)
        };
        var savedTemplate = TemplateJson.Serialize(editor.Document);
        var run = new AvaQuantityRun(AvaQuantityRunCodec.CurrentSchemaVersion, Guid.NewGuid(), DateTimeOffset.UtcNow,
            "Testprojekt", "", "alle Elemente", savedTemplate, records);
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".x82");
        try
        {
            AvaQuantityRunExport.SaveX82(path, run);
            var measured = XDocument.Load(path);
            ValidateDa82(measured);
            var items = measured.Descendants(ns + "Item").ToArray();
            Check(!items.Elements(ns + "VAT").Any(), "California X rejects position-level VAT in measured DA82");
            Check(!items.Elements(ns + "IT").Any(), "Measured DA82 must not copy extended amounts");
            Check(items.Elements(ns + "UP").Select(e => (decimal)e).SequenceEqual([20m, 0m]), "Effective unit prices changed");
            Check(items.Elements(ns + "Qty").Select(e => (decimal)e).SequenceEqual([2.001m, 3m]), "Measured quantities changed");
            Check(items.Elements(ns + "QU").All(e => e.Value == "m"), "Units changed");
            var totals = measured.Descendants(ns + "BoQInfo").Single().Element(ns + "Totals")!;
            Equal(7m, (decimal?)totals.Element(ns + "VAT"));
            Equal(40.02m, (decimal?)totals.Element(ns + "Total"));
            Equal(2, totals.Elements().Count());
        }
        finally { File.Delete(path); }
        Equal(savedTemplate, TemplateJson.Serialize(editor.Document));
        Equal(stamp, editor.Document.LvCatalog.Source);
        Equal(-1.25m, editor.Document.LvCatalog.Entries.Single().UnitPrice);
    }
    private static void MeasuredVatLimitations()
    {
        XNamespace ns = "http://www.gaeb.de/GAEB_DA_XML/DA82/3.3";
        const string xml = """
            <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3"><GAEBInfo><Version>3.3</Version><VersDate>2021-05</VersDate><Date>2026-01-01</Date></GAEBInfo><Award><DP>82</DP><BoQ ID="b">
            <BoQInfo><Name>Mixed</Name><LblBoQ>Source</LblBoQ><Date>2026-01-01</Date><OutlCompl>AllTxt</OutlCompl><BoQBkdn><Type>Item</Type><Length>4</Length><Num>Yes</Num></BoQBkdn><Totals><Total>81</Total><VAT>19</VAT></Totals></BoQInfo>
            <BoQBody><Itemlist><Item ID="p" RNoPart="0010"><Qty>98</Qty><QU>m</QU><UP>12</UP><VAT>0</VAT></Item>
            <Item ID="q" RNoPart="0020"><Qty>99</Qty><QU>m</QU></Item></Itemlist></BoQBody></BoQ></Award></GAEB>
            """;
        const string sourceTotals = "<Totals><Total>81</Total><VAT>19</VAT></Totals>";
        var records = new[] {
            new AvaQuantityRecord(Guid.NewGuid(), "B0000001", "p", "0010", "Position", "m", "1", "", "", "", "", "", "", 2m),
            new AvaQuantityRecord(Guid.NewGuid(), "B0000002", "q", "0020", "Position", "m", "2", "", "", "", "", "", "", 3m)
        };
        AvaQuantityRun Run(string input)
        {
            ValidateDa82(XDocument.Parse(input));
            using var source = new MemoryStream(Encoding.UTF8.GetBytes(input));
            var template = new AvaTemplate { LvCatalog = CatalogReaders.ReadX82(source, "source.x82") };
            return new(AvaQuantityRunCodec.CurrentSchemaVersion, Guid.NewGuid(), DateTimeOffset.UtcNow,
                "Testprojekt", "", "alle Elemente", TemplateJson.Serialize(template), records);
        }
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".x82");
        try
        {
            foreach (var run in new[] { Run(xml), Run(xml.Replace(sourceTotals, "", StringComparison.Ordinal)) })
            {
                try { AvaQuantityRunExport.SaveX82(path, run); throw new Exception("Mixed or partially unknown VAT was silently exported"); }
                catch (InvalidDataException ex) { Check(ex.Message.Contains("MwSt-Sätze", StringComparison.Ordinal), ex.Message); }
                Check(!File.Exists(path), "Mixed VAT left a published export");
            }
            var mixed = Run(xml);
            AvaQuantityRunExport.SaveX82(path, mixed with { Records = [records[0]] }, null, out var notice);
            var zero = XDocument.Load(path);
            ValidateDa82(zero);
            Equal(null, notice);
            var totals = zero.Descendants(ns + "BoQInfo").Single().Element(ns + "Totals")!;
            Equal(0m, (decimal)totals.Element(ns + "VAT")!);
            Equal(24m, (decimal)totals.Element(ns + "Total")!);
            File.Delete(path);

            var zeroTemplate = TemplateJson.Deserialize(mixed.TemplateJson);
            X82QuantityWriter.Save(path, zeroTemplate, [new("p", 2m, "m", "", "101")]);
            var legacy = XDocument.Load(path);
            ValidateDa82(legacy);
            Check(!legacy.Descendants(ns + "Item").Elements(ns + "VAT").Any(), "Embedded-REB export leaked position-level VAT");
            Equal(0m, (decimal?)legacy.Descendants(ns + "BoQInfo").Elements(ns + "Totals").Elements(ns + "VAT").Single());
            Check(legacy.Descendants(ns + "QTakeoff").Any(), "Embedded-REB quantity detail was removed");
            File.Delete(path);

            AvaQuantityRunExport.SaveX82(path, mixed with { Records = [records[0]] }, null, includeQuantities: false, out notice);
            var withoutQuantities = XDocument.Load(path);
            ValidateDa82(withoutQuantities);
            var position = withoutQuantities.Descendants(ns + "Item").Single();
            Equal("p", (string?)position.Attribute("ID"));
            Equal("0010", (string?)position.Attribute("RNoPart"));
            Equal("m", (string?)position.Element(ns + "QU"));
            Equal(12m, (decimal?)position.Element(ns + "UP"));
            Check(!withoutQuantities.Descendants().Any(e => e.Name.Namespace == ns && e.Name.LocalName is
                "Qty" or "QtyDeterm" or "QTakeoff" or "Totals" or "VAT"), "Quantity-free measured X82 retained quantities or invented amounts");
            Check(notice?.Contains("MwSt nicht übertragen", StringComparison.Ordinal) == true,
                "Known omitted VAT on measured export without quantities needs an explicit notice");
            File.Delete(path);

            AvaQuantityRunExport.SaveX82(path, mixed, null, includeQuantities: false, out notice);
            var mixedWithoutQuantities = XDocument.Load(path);
            ValidateDa82(mixedWithoutQuantities);
            Check(mixedWithoutQuantities.Descendants(ns + "Item").Count() == 2
                && !mixedWithoutQuantities.Descendants().Any(e => e.Name.Namespace == ns && e.Name.LocalName is "Qty" or "VAT")
                && notice?.Contains("MwSt nicht übertragen", StringComparison.Ordinal) == true,
                "Mixed rates must be omitted with disclosure, rather than relabelled, in quantity-free measured X82");
            File.Delete(path);

            AvaQuantityRunExport.SaveX82(path, mixed with { Records = [records[1]] }, null, out notice);
            var unpriced = XDocument.Load(path);
            ValidateDa82(unpriced);
            Check(!unpriced.Descendants(ns + "VAT").Any() && !unpriced.Descendants(ns + "Totals").Any(), "Unpriced quantities must not invent a subtotal or transfer item VAT");
            Check(notice?.Contains("MwSt nicht übertragen", StringComparison.Ordinal) == true, "Missing VAT on export needs an explicit notice");


        }
        finally { File.Delete(path); }
    }

    private static void MeasuredSubtotalRejectsBidAdjustments()
    {
        XNamespace ns = "http://www.gaeb.de/GAEB_DA_XML/DA82/3.3";
        var method = typeof(X82QuantityWriter).GetMethod("TryMeasuredSubtotal",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            ?? throw new Exception("Measured-subtotal guard was not found");
        foreach (var adjustment in new[] { "BidUpDownReq", "BidUpDownPct" })
        {
            var boq = new XElement(ns + "BoQ", new XElement(ns + "BoQBody", new XElement(ns + "Item",
                new XAttribute("ID", "adjusted"), new XElement(ns + "UP", "10"), new XElement(ns + "Qty", "2"),
                new XElement(ns + adjustment, adjustment == "BidUpDownReq" ? "Yes" : "5"))));
            var items = boq.Descendants(ns + "Item").ToArray();
            var args = new object?[] { boq, items, 0m };
            var safe = (bool)method.Invoke(null, args)!;
            Check(!safe, adjustment + " makes the measured subtotal incomplete; do not rebuild LV VAT totals");
        }
    }

    internal static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    internal static void Equal(object? expected, object? actual) => Check(Equals(expected, actual), $"Expected {expected ?? "null"}, actual {actual ?? "null"}");
}