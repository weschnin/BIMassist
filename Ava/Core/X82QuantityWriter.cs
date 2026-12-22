using System.IO;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace BIMassist.Ava.Core;

/// <summary>Creates DA82 exports from the verified, immutable source snapshot.</summary>
public static partial class X82QuantityWriter
{
    private static readonly XNamespace Ns = "http://www.gaeb.de/GAEB_DA_XML/DA82/3.3";

    public static string Serialize(AvaTemplate template, IReadOnlyList<QuantityTakeoffRow> rows, bool includeRebDetails = true) =>
        Serialize(template, rows, includeRebDetails, out _);

    internal static string Serialize(AvaTemplate template, IReadOnlyList<QuantityTakeoffRow> rows, bool includeRebDetails,
        out string? vatNotice, bool includeQuantities = true)
    {
        vatNotice = null;
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0) throw new InvalidDataException("Keine Mengenzeilen für den X82-Export vorhanden.");
        var document = ReadVerifiedCatalog(template);

        var supplementEntries = X31Writer.PlaceMeasuredSupplements(document, template, rows);
        ApplyEffectivePrices(document, template);
        var catalog = template.LvCatalog.Entries.Concat(supplementEntries).ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        var totals = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (!catalog.TryGetValue(row.LvItemId, out var entry))
                throw new InvalidDataException("X82-Menge verweist auf eine unbekannte LV-Position: " + row.LvItemId);
            if (!string.Equals(row.Unit, entry.Unit, StringComparison.Ordinal))
                throw new InvalidDataException("X82-Export abgebrochen: Einheit der Position „" + entry.Ordinal + "“ wurde geändert (LV: " + entry.Unit + ", Menge: " + row.Unit + ").");
            totals[row.LvItemId] = includeQuantities ? totals.GetValueOrDefault(row.LvItemId) + row.Value : 0m;
        }

        var items = document.Descendants(Ns + "Item").ToDictionary(item => RequiredAttribute(item, "ID"), StringComparer.Ordinal);
        var rowsByItem = rows.GroupBy(row => row.LvItemId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var address = 0;
        foreach (var item in items.Values.ToArray())
        {
            if (!totals.TryGetValue(item.Attribute("ID")!.Value, out var total))
            {
                item.Remove();
                continue;
            }
            if (!includeQuantities) continue;
            var rounded = decimal.Round(total, 3, MidpointRounding.AwayFromZero);
            var formatted = rounded.ToString("0.###", CultureInfo.InvariantCulture);
            if (formatted.Replace("-", "", StringComparison.Ordinal).Replace(".", "", StringComparison.Ordinal).Length > 11)
                throw new InvalidDataException("Die summierte Menge überschreitet das GAEB-Feld Qty (11 Stellen, maximal 3 Nachkommastellen) bei OZ " + catalog[item.Attribute("ID")!.Value].Ordinal + ".");
            var quantity = item.Element(Ns + "Qty");
            if (quantity == null)
            {
                quantity = new XElement(Ns + "Qty");
                // Qty is optional in DA82; insert after the preceding flags/references,
                // before forecasts, unit, prices and description without changing them.
                var predecessor = item.Elements().TakeWhile(element => element.Name.Namespace == Ns && element.Name.LocalName is
                    "ALNGroupNo" or "ALNSerNo" or "Accepted" or "Provis" or "ProvisAccpt" or "LumpSumItem"
                    or "NotAppl" or "HourIt" or "KeyIt" or "UPBkdn" or "MarkupIt" or "CONo" or "COStatus"
                    or "RefDescr" or "RefRNo" or "RefPerfNo" or "HoldOutType" or "UseDur" or "UseDurLblTime"
                    or "RefBaseItem" or "QtyTBD").LastOrDefault();
                if (predecessor == null) item.AddFirst(quantity);
                else predecessor.AddAfterSelf(quantity);
            }
            quantity.Value = formatted;
            if (!includeRebDetails)
            {
                // The original extended amount no longer describes the measured quantity. Keep UP unchanged.
                item.Element(Ns + "IT")?.Remove();
                continue;
            }
            var determination = item.Element(Ns + "QtyDeterm");
            if (determination == null)
            {
                determination = new XElement(Ns + "QtyDeterm");
                var successor = item.Elements().FirstOrDefault(element => element.Name.LocalName is "BidUpDownReq" or "BidUpDownPct");
                if (successor == null) item.Add(determination);
                else successor.AddBeforeSelf(determination);
            }
            var determinationQuantity = determination.Element(Ns + "Qty");
            if (determinationQuantity == null) determination.AddFirst(determinationQuantity = new XElement(Ns + "Qty"));
            determinationQuantity.Value = formatted;
            determination.Elements(Ns + "QDetermItem").Remove();
            // A bare QtyDeterm/Qty is an optional total; interoperable quantity takeoff also
            // needs numeric REB rows and the method in the containing LV's BoQInfo.
            var boqInfo = item.Ancestors(Ns + "BoQ").Single().Element(Ns + "BoQInfo")
                ?? throw new InvalidDataException("BoQInfo fehlt im X82-Quell-LV.");
            var info = boqInfo.Element(Ns + "QtyDetermInfo");
            if (info == null) boqInfo.Add(info = new XElement(Ns + "QtyDetermInfo"));
            var method = info.Element(Ns + "MethodDescription");
            if (method == null) info.AddFirst(method = new XElement(Ns + "MethodDescription"));
            method.Value = "REB23003-2009";

            var measuredRows = rowsByItem[item.Attribute("ID")!.Value];
            // Round cumulative measured quantities, not each row independently: the
            // difference is sign-consistent with its input and the final sum is exact.
            var cumulative = 0m;
            var allocated = 0m;
            for (var i = 0; i < measuredRows.Length; i++)
            {
                cumulative += measuredRows[i].Value;
                var next = decimal.Round(cumulative, 3, MidpointRounding.AwayFromZero);
                var value = next - allocated;
                allocated = next;
                if (measuredRows[i].FormulaExpression != null || measuredRows[i].CalculationApproach != null)
                {
                    // Do not hide a real formula behind a rounded result or silently change the
                    // measured LV total to reconcile cumulative/per-approach REB rounding.
                    if (value != decimal.Round(measuredRows[i].Value, 3, MidpointRounding.AwayFromZero))
                        throw new InvalidDataException("X82-Formelpräzision kann nicht ohne Änderung des Rechenansatzes oder der LV-Aufmaßmenge auf drei Nachkommastellen verteilt werden. Export abgebrochen.");
                    X31Writer.AddQuantityRows(determination, measuredRows[i], ref address);
                    continue;
                }
                var literal = value.ToString("0.###", CultureInfo.InvariantCulture).Replace('.', ',') + "=";
                if (address >= 9999 * 260 || literal.Length > 38)
                    throw new InvalidDataException("X82-Mengenermittlung überschreitet den REB-Zeilenadressraum oder das Zahlenfeld.");
                var row = new string(' ', 29) + "91" + literal.PadRight(38)
                    + (address / 260 + 1).ToString(CultureInfo.InvariantCulture).PadLeft(4)
                    + (char)('A' + address % 260 / 10) + (address % 10).ToString(CultureInfo.InvariantCulture)
                    + new string(' ', 5);
                determination.Add(new XElement(Ns + "QDetermItem", new XElement(Ns + "QTakeoff", new XAttribute("Row", row))));
                address++;
            }
        }
        if (totals.Keys.Any(id => !items.ContainsKey(id)))
            throw new InvalidDataException("Mindestens eine X82-Position fehlt im eingebetteten Quell-LV.");
        PruneUnrelatedMarkup(document.Root!, totals.Keys.ToHashSet(StringComparer.Ordinal));
        PruneEmptyContainers(document.Root!);
        var staleTotals = document.Descendants(Ns + "Totals").ToArray();
        vatNotice = ApplyLvVatPolicy(document, includeQuantities);
        if (!includeQuantities) RemoveCatalogQuantities(document);
        else if (!includeRebDetails)
        {
            // An LV exchange carries cumulative Item/Qty. Transfer detailed REB rows separately as X31.
            // The input LV's computed financial totals no longer describe the reduced LV and new quantities.
            staleTotals.Where(element => element.Parent != null).Remove();
            document.Descendants().Where(element => element.Name.Namespace == Ns
                && element.Name.LocalName is "QtyDetermInfo" or "QtyDeterm").Remove();
            foreach (var markup in document.Descendants(Ns + "MarkupItem"))
            {
                markup.Element(Ns + "ITMarkup")?.Remove();
                markup.Element(Ns + "IT")?.Remove();
            }
        }
        SetExporterInfo(document.Root!);
        var result = WriteDocument(document);
        ValidateSerializedResult(result, totals, catalog, includeRebDetails, includeQuantities);
        return result;
    }

    /// <summary>Exports the full LV or only project supplement positions, without quantities in either output.</summary>
    public static string SerializeCatalog(AvaTemplate template, bool supplementsOnly) =>
        SerializeCatalog(template, supplementsOnly, out _);

    public static string SerializeCatalog(AvaTemplate template, bool supplementsOnly, out string? vatNotice)
    {
        ArgumentNullException.ThrowIfNull(template);
        var document = ReadVerifiedCatalog(template);
        var supplements = template.LvSupplements ?? [];
        if (supplementsOnly && supplements.Count == 0)
            throw new InvalidDataException("Keine LV-Ergänzungspositionen für den X82-Export vorhanden.");

        // Insert against the original anchors first, then remove the master items in the subset.
        var inserted = X31Writer.PlaceSupplements(document, template, supplements, includeEmptyProjectTitles: !supplementsOnly);
        ApplyEffectivePrices(document, template);
        if (supplementsOnly)
        {
            var ids = inserted.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
            var before = CatalogIds(document);
            document.Descendants(Ns + "Item").Where(item => !ids.Contains(RequiredAttribute(item, "ID"))).Remove();
            document.Descendants(Ns + "BoQBody").Concat(document.Descendants(Ns + "Itemlist"))
                .Elements().Where(element => element.Name.Namespace == Ns
                    && element.Name.LocalName is "MarkupItem" or "Remark" or "PerfDescr").Remove();
            PruneEmptyContainers(document.Root!);
            before.ExceptWith(CatalogIds(document));
            PruneCatalogReferences(document, before);
        }

        vatNotice = ApplyLvVatPolicy(document, includeQuantities: false);
        RemoveCatalogQuantities(document);
        SetExporterInfo(document.Root!);
        var result = WriteDocument(document);
        if (Encoding.UTF8.GetByteCount(result) > CatalogReaders.MaxBytes)
            throw new InvalidDataException("Der X82-Katalog überschreitet die Importgrenze von 32 MiB.");
        using var input = new StringReader(result);
        using var reader = XmlReader.Create(input, SafeSettings());
        var serialized = XDocument.Load(reader);
        ValidateCatalogSchema(serialized);
        return result;
    }

    internal static XDocument ReadCatalogImportSnapshot(Catalog<LvEntry> catalog, bool requireOfficialSchema)
    {
        var document = ReadVerifiedCatalog(new AvaTemplate { LvCatalog = catalog }, verifyPrices: requireOfficialSchema);
        if (requireOfficialSchema)
        {
            ValidateCatalogSchema(document);
            var boq = X31Writer.ValidateHierarchy(document);
            var breakdown = LvBoqBreakdown.Read(boq);
            if (document.Descendants(Ns + "Itemlist").Any(list =>
                list.Ancestors(Ns + "BoQCtgy").Count() != breakdown.ItemDepth))
                throw new InvalidDataException("Die Positionsebene stimmt nicht mit der originalen BoQBkdn überein.");
        }
        return document;
    }

    private static void ValidateCatalogSchema(XDocument document)
    {
        var errors = new List<string>();
        document.Validate(CatalogSchema.Value, (_, args) => { if (errors.Count < 5) errors.Add(args.Message); });
        if (errors.Count != 0)
            throw new InvalidDataException("Ungültiger GAEB DA82/3.3-Katalog: " + string.Join("; ", errors));
    }

    // These are the elements whose ID attribute is xs:ID in the pinned DA82 schema.
    // In particular, Description, TextComplement and QtyDetermInfo IDs are not reference targets.
    private static HashSet<string> CatalogIds(XDocument document) => document.Descendants()
        .Where(element => element.Name.Namespace == Ns && element.Name.LocalName is
            "BoQ" or "BoQCtgy" or "Item" or "MarkupItem" or "Remark" or "PerfDescr" or "LotGrp")
        .Attributes("ID").Select(attribute => XmlId(attribute.Value))
        .ToHashSet(StringComparer.Ordinal);

    // xs:ID and xs:IDREF collapse XML whitespace. Compare the normalized tokens
    // without modifying the original spelling of references retained in the output.
    private static string XmlId(string value) => value.Trim(' ', '\t', '\r', '\n');

    private static void PruneCatalogReferences(XDocument document, HashSet<string> removed)
    {
        bool WasRemoved(XElement reference) => (string?)reference.Attribute("IDRef") is { } id && removed.Contains(XmlId(id));
        document.Descendants(Ns + "LotGrp").Elements(Ns + "RefLotNo").Where(WasRemoved).Remove();
        foreach (var wageChange in document.Descendants(Ns + "WgChange").ToArray())
        {
            // In tgWgChange, each rate follows its group of one or more references.
            bool hasReferenceInGroup = false;
            foreach (var element in wageChange.Elements().ToArray())
            {
                if (element.Name == Ns + "WgChangeRate")
                {
                    if (!hasReferenceInGroup) element.Remove();
                    hasReferenceInGroup = false;
                }
                else if (WasRemoved(element)) element.Remove();
                else if (element.Attribute("IDRef") != null) hasReferenceInGroup = true;
            }
            if (!wageChange.Elements().Attributes("IDRef").Any()) wageChange.Remove();
        }
    }

    /// <summary>Saves a verified quantity-free catalog. Replacing a file requires checked consent.</summary>
    public static void SaveCatalog(string path, AvaTemplate template, bool supplementsOnly, IEnumerable<string?>? protectedPaths = null,
        AvaExportDestination? destination = null) => SaveCatalog(path, template, supplementsOnly, out _, protectedPaths, destination);

    public static void SaveCatalog(string path, AvaTemplate template, bool supplementsOnly, out string? vatNotice,
        IEnumerable<string?>? protectedPaths = null, AvaExportDestination? destination = null)
    {
        var content = SerializeCatalog(template, supplementsOnly, out vatNotice);
        SaveDocument(path, content, template.LvCatalog.Source, destination, protectedPaths);
    }

    private static string? ApplyLvVatPolicy(XDocument document, bool includeQuantities)
    {
        bool omitted = false;
        foreach (var boq in document.Descendants(Ns + "BoQ"))
        {
            var items = boq.Descendants(Ns + "Item").ToArray();
            // Read inherited declarations on the cloned, pruned LV, including the placed supplements.
            if (items.Length == 0) continue;
            var rates = items.Select(item => AvaPricing.ReadVat(boq, item)).Distinct().ToArray();
            var taxes = boq.Descendants().Where(element => element.Name.Namespace == Ns
                && element.Name.LocalName is "VAT" or "VATPart" or "VATAmount" or "TotalGross").ToArray();
            var hasBreakdown = taxes.Any(element => element.Name == Ns + "VATPart");
            taxes.Where(element => element.Parent != null).Remove();
            if (!includeQuantities)
            {
                // DA82 has no standalone LV tax field: a rate here would require inventing a Total.
                boq.Descendants(Ns + "Totals").Remove();
                omitted |= taxes.Length != 0;
                continue;
            }
            if (rates.Length > 1 || rates.Any(rate => rate.Invalid) || hasBreakdown)
                throw new InvalidDataException("X82-Export abgebrochen: Die ermittelten Positionen haben unterschiedliche, ungültige oder teilweise unbekannte MwSt-Sätze, oder das Quell-LV enthält eine MwSt-Aufteilung. "
                    + "X82 überträgt keine MwSt je Position. Wählen Sie „Ohne Mengen“ und prüfen Sie die MwSt im Zielprogramm, oder exportieren Sie die Mengen separat als X31.");
            if (rates.SingleOrDefault().Rate is not { } vat)
            {
                omitted |= taxes.Length != 0;
                continue;
            }

            // DA82 needs Total alongside VAT. Only calculate it for ordinary priced positions.
            var info = boq.Element(Ns + "BoQInfo");
            if (info == null || decimal.Round(vat, 2) != vat || !TryMeasuredSubtotal(boq, items, out var subtotal))
            {
                omitted = true;
                continue;
            }
            var totals = new XElement(Ns + "Totals", new XElement(Ns + "Total", subtotal), new XElement(Ns + "VAT", vat));
            if (info.Element(Ns + "Totals") is { } original) original.ReplaceWith(totals);
            else if (info.Elements().FirstOrDefault(element => element.Name == Ns + "Ctlg" || element.Name == Ns + "QtyDetermInfo") is { } successor)
                successor.AddBeforeSelf(totals);
            else info.Add(totals);
        }
        if (!omitted) return null;
        return includeQuantities
            ? "MwSt nicht übertragen: Die für den LV-weiten Satz erforderliche LV-Summe lässt sich nicht eindeutig neu berechnen. Bitte MwSt im Zielprogramm prüfen."
            : "MwSt nicht übertragen: Ohne Mengen gibt es keine belastbare LV-Summe für einen LV-weiten MwSt-Satz. Bitte MwSt im Zielprogramm prüfen.";
    }

    private static bool TryMeasuredSubtotal(XElement boq, IReadOnlyList<XElement> items, out decimal subtotal)
    {
        subtotal = 0;
        if (boq.Descendants(Ns + "MarkupItem").Any()
            || boq.Descendants(Ns + "Totals").Elements().Any(element => element.Name.Namespace == Ns
                && element.Name.LocalName is "DiscountPcnt" or "DiscountAmt" or "TotalLSUM")
            || boq.Descendants(Ns + "BoQCtgy").Elements().Any(element => element.Name.Namespace == Ns
                && (element.Name.LocalName is "ALNBGroupNo" or "AlterBidStatus"
                    || element.Name.LocalName == "NotApplBoQ" && element.Value.Trim() != "No")))
            return false;
        foreach (var item in items)
        {
            if (item.Elements().Any(element => element.Name.Namespace == Ns
                && (element.Name.LocalName is "ALNGroupNo" or "Provis" or "HoldOutType" or "UseDur" or "QtyTBD"
                    or "UP110" or "DiscountPcnt" or "BidUpDownReq" or "BidUpDownPct" or "TimeQu" or "SumDescr" or "AlterBidStatus"
                    || (element.Name.LocalName is "LumpSumItem" or "NotAppl" or "MarkupIt") && element.Value.Trim() != "No"))
                || item.Element(Ns + "UP") is not { } price || !CatalogReaders.TryReadXmlDecimal(price, out var unitPrice)
                || !CatalogReaders.TryReadXmlDecimal(item.Element(Ns + "Qty")!, out var quantity))
                return false;
            try { subtotal += decimal.Round(quantity * unitPrice, 2, MidpointRounding.AwayFromZero); }
            catch (OverflowException) { return false; }
        }
        // The DA82 Total type allows at most 13 digits, including up to two decimals.
        return subtotal.ToString("0.##", CultureInfo.InvariantCulture).Count(char.IsAsciiDigit) <= 13;
    }

    private static void ApplyEffectivePrices(XDocument document, AvaTemplate template)
    {
        var entries = template.EffectiveLvEntries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        var overrides = AvaPricing.ActivePriceOverrides(template);
        var supplements = (template.LvSupplements ?? []).ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        foreach (var item in document.Descendants(Ns + "Item"))
        {
            if (!entries.TryGetValue(RequiredAttribute(item, "ID"), out var entry)) continue;
            if (supplements.TryGetValue(entry.Id, out var supplement))
            {
                if (supplement.UnitPrice is { } supplementPrice) SetPrice(supplementPrice);
            }
            else if (overrides.TryGetValue((entry.BoqId, entry.Id), out var priceOverride))
                SetPrice(priceOverride.UnitPrice);

            void SetPrice(decimal value)
            {
                var formatted = value.ToString("0.###", CultureInfo.InvariantCulture);
                if (item.Element(Ns + "UP") is { } existing) { existing.Value = formatted; return; }
                var element = new XElement(Ns + "UP", formatted);
                string[] beforePrice = ["ALNGroupNo", "ALNSerNo", "Accepted", "Provis", "ProvisAccpt", "LumpSumItem", "NotAppl", "HourIt", "KeyIt", "UPBkdn", "MarkupIt", "CONo", "COStatus", "RefDescr", "RefRNo", "RefPerfNo", "HoldOutType", "UseDur", "UseDurLblTime", "RefBaseItem", "QtyTBD", "Qty", "QtySplit", "PredQty", "BillQty", "QU", "CtlgAssign"];
                var successor = item.Elements().FirstOrDefault(child => !beforePrice.Contains(child.Name.LocalName, StringComparer.Ordinal));
                if (successor == null) item.Add(element); else successor.AddBeforeSelf(element);
            }
        }
    }

    private static void RemoveCatalogQuantities(XDocument document)
    {
        // DA82's SubDescr groups optional QU with required Qty. Never drop or alter an LV unit just to pass the schema.
        foreach (var subDescription in document.Descendants(Ns + "SubDescr"))
        {
            if (subDescription.Element(Ns + "Qty") == null || subDescription.Element(Ns + "QU") == null) continue;
            var item = subDescription.Ancestors(Ns + "Item").First();
            throw new InvalidDataException($"Position „{RequiredAttribute(item, "ID")}“ enthält eine Unterbeschreibung mit eigener Mengeneinheit. DA82 erlaubt diese Einheit nicht ohne Menge; der Export würde die Einheit verlieren.");
        }

        // Remove optional amount groups, but preserve quantity flags, references, units, prices and rates.
        document.Descendants().Where(element => element.Name.Namespace == Ns && (element.Name.LocalName is
            "Qty" or "QtySplit" or "PredQty" or "BillQty" or "QtyDeterm" or "QtyDetermInfo" or "Totals"
            or "ITMarkup" or "IT" or "SubQty"
            || element.Name.LocalName == "Quantity" && element.Parent?.Name == Ns + "CtlgAssign"
                && (string?)element.Attribute("Type") != "Pct")).Remove();
    }

    private static string WriteDocument(XDocument document)
    {
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false, true), Indent = true, NewLineHandling = NewLineHandling.Entitize }))
            document.Save(writer);
        return new UTF8Encoding(false, true).GetString(output.ToArray());
    }

    public static void Save(string path, AvaTemplate template, IReadOnlyList<QuantityTakeoffRow> rows,
        bool includeRebDetails = true) => Save(path, template, rows, destination: null, includeRebDetails);

    public static void Save(string path, AvaTemplate template, IReadOnlyList<QuantityTakeoffRow> rows,
        AvaExportDestination? destination, bool includeRebDetails = true)
    {
        ArgumentNullException.ThrowIfNull(template);
        var content = Serialize(template, rows, includeRebDetails);
        SaveDocument(path, content, template.LvCatalog.Source, destination, protectedPaths: null);
    }

    private static void SaveDocument(string path, string content, SourceStamp? source, AvaExportDestination? destination,
        IEnumerable<string?>? protectedPaths)
    {
        var bytes = new UTF8Encoding(false, true).GetBytes(content);
        var paths = AvaExportDestination.UserSettingsPaths().Concat(protectedPaths ?? [])
            .Concat(source != null && Path.IsPathFullyQualified(source.FileName) ? [source.FileName] : [])
            .ToArray();
        (destination ?? AvaExportDestination.NewFile(path, paths)).SavePrepared(path, output =>
        {
            output.Write(bytes);
            output.Flush();
            output.Position = 0;
            var saved = new byte[bytes.Length];
            output.ReadExactly(saved);
            if (!bytes.AsSpan().SequenceEqual(saved)) throw new IOException("Die gespeicherte X82-Datei stimmt nicht mit der geprüften Ausgabe überein.");
        }, paths, source);
    }

    private static XDocument ReadVerifiedCatalog(AvaTemplate template, bool verifyPrices = false)
    {
        var source = template.LvCatalog.Source ?? throw new InvalidDataException("Die LV-Quelle fehlt.");
        var bytes = LoadSnapshot(source);
        // Verify through the depth-bounded catalog reader before building the preserved XML clone.
        VerifyCatalogSnapshot(source, template.LvCatalog.Entries, bytes, verifyPrices);
        using var input = new MemoryStream(bytes, false);
        using var reader = XmlReader.Create(input, SafeSettings());
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static byte[] LoadSnapshot(SourceStamp source)
    {
        if (string.IsNullOrWhiteSpace(source.X82SnapshotBase64) || source.X82SnapshotBase64.Length > ((CatalogReaders.MaxBytes + 2) / 3) * 4
            || source.Sha256.Length != 64 || !source.Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("Der verifizierbare X82-Quellsnapshot fehlt. Importieren Sie das LV erneut.");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(source.X82SnapshotBase64); }
        catch (FormatException ex) { throw new InvalidDataException("Der eingebettete X82-Snapshot ist ungültig.", ex); }
        if (bytes.Length > CatalogReaders.MaxBytes || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(source.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Der eingebettete X82-Snapshot stimmt nicht mit seinem SHA-256 überein.");
        return bytes;
    }

    private static void VerifyCatalogSnapshot(SourceStamp source, IReadOnlyList<LvEntry> entries, byte[] bytes, bool verifyPrices)
    {
        var read = CatalogReaders.ReadX82(new MemoryStream(bytes, false), source.FileName);
        if (read.Entries.Count != entries.Count) throw new InvalidDataException("Das AVA-LV weicht vom importierten X82-Snapshot ab.");
        var imported = read.Entries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!imported.Remove(entry.Id, out var actual) || actual.BoqId != entry.BoqId || actual.Ordinal != entry.Ordinal
                || !actual.NumberParts.SequenceEqual(entry.NumberParts, StringComparer.Ordinal)
                || actual.Text != entry.Text || actual.Description != entry.Description || actual.Unit != entry.Unit
                || (verifyPrices && actual.UnitPrice != entry.UnitPrice))
                throw new InvalidDataException("Die AVA-LV-Position „" + entry.Ordinal + "“ weicht vom unveränderten X82-Quellsnapshot ab.");
        }
    }


    private static void PruneEmptyContainers(XElement root)
    {
        foreach (var itemlist in root.Descendants(Ns + "Itemlist").Reverse().ToArray())
            if (!itemlist.Descendants(Ns + "Item").Any()) itemlist.Remove();
        foreach (var body in root.Descendants(Ns + "BoQBody").Reverse().ToArray())
            if (!body.Descendants(Ns + "Item").Any())
                body.Elements().Where(element => element.Name == Ns + "Remark" || element.Name == Ns + "PerfDescr").Remove();
        foreach (var category in root.Descendants(Ns + "BoQCtgy").Reverse().ToArray())
            if (!category.Descendants(Ns + "Item").Any()) category.Remove();
    }

    private static void SetExporterInfo(XElement root)
    {
        var info = root.Element(Ns + "GAEBInfo");
        if (info == null) root.AddFirst(info = new XElement(Ns + "GAEBInfo"));
        info.ReplaceNodes(new XElement(Ns + "Version", "3.3"), new XElement(Ns + "VersDate", "2021-05"),
            new XElement(Ns + "Date", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            new XElement(Ns + "ProgSystem", "BIMassist"));
    }

    private static void PruneUnrelatedMarkup(XElement root, IReadOnlySet<string> includedItemIds)
    {
        // A Zuschlagsposition is retained only while its GAEB IDREF still targets an included service or in-scope description.
        var relevantPerformanceDescriptions = root.Descendants(Ns + "PerfDescr")
            .Where(description =>
            {
                var itemlist = description.Ancestors(Ns + "Itemlist").FirstOrDefault();
                if (itemlist != null) return itemlist.Descendants(Ns + "Item").Any();
                var body = description.Ancestors(Ns + "BoQBody").FirstOrDefault();
                return body?.Descendants(Ns + "Item").Any() == true;
            })
            .Select(description => (string?)description.Attribute("ID"))
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var markup in root.Descendants(Ns + "MarkupItem").ToArray())
        {
            foreach (var reference in markup.Descendants(Ns + "RefRNo").Concat(markup.Descendants(Ns + "RefItem")).ToArray())
            {
                var id = (string?)reference.Attribute("IDRef");
                if (id != null && includedItemIds.Contains(id)) continue;
                var subQuantity = reference.Ancestors(Ns + "MarkupSubQty").FirstOrDefault();
                if (subQuantity != null) subQuantity.Remove();
                else reference.Remove();
            }
            foreach (var reference in markup.Descendants(Ns + "RefPerfNo").ToArray())
                if (!relevantPerformanceDescriptions.Contains((string?)reference.Attribute("IDRef") ?? "")) reference.Remove();
            if (!markup.Descendants(Ns + "RefRNo").Any()
                && !markup.Descendants(Ns + "RefItem").Any()
                && !markup.Descendants(Ns + "RefPerfNo").Any())
                markup.Remove();
        }
    }

    private static void ValidateSerializedResult(string content, IReadOnlyDictionary<string, decimal> totals,
        IReadOnlyDictionary<string, LvEntry> catalog, bool includeRebDetails, bool includeQuantities)
    {
        if (Encoding.UTF8.GetByteCount(content) > CatalogReaders.MaxBytes)
            throw new InvalidDataException("Der X82-Export überschreitet die Importgrenze von 32 MiB.");
        using var stream = new MemoryStream(new UTF8Encoding(false, true).GetBytes(content));
        using var reader = XmlReader.Create(stream, SafeSettings());
        var document = XDocument.Load(reader);
        if (document.Root?.Name != Ns + "GAEB") throw new InvalidDataException("Der X82-Export ist kein GAEB DA82/3.3-Dokument.");
        ValidateReferences(document.Root);
        // Historical embedded-REB extensions are not a plain, schema-validated LV exchange.
        if (!includeRebDetails) ValidateCatalogSchema(document);
        var output = document.Descendants(Ns + "Item").ToArray();
        if (output.Length != totals.Count || output.Select(item => (string?)item.Attribute("ID")).Distinct(StringComparer.Ordinal).Count() != totals.Count)
            throw new InvalidDataException("Die X82-Datei enthält nicht jede gemessene LV-Position genau einmal.");
        foreach (var item in output)
        {
            var id = RequiredAttribute(item, "ID");
            if (!catalog.ContainsKey(id))
                throw new InvalidDataException("Der X82-Export enthält eine unbekannte LV-Position.");
            if (!totals.TryGetValue(id, out var expected))
                throw new InvalidDataException("Der X82-Export enthält eine nicht gemessene LV-Position.");
            if ((item.Element(Ns + "QU")?.Value ?? "") != catalog[id].Unit)
                throw new InvalidDataException("Der X82-Export enthält eine falsche Einheit.");
            if (!includeQuantities)
            {
                if (item.Element(Ns + "Qty") != null) throw new InvalidDataException("Der X82-Export enthält noch Positionsmengen.");
                continue;
            }
            const NumberStyles quantityStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            if (!decimal.TryParse(item.Element(Ns + "Qty")?.Value, quantityStyles, CultureInfo.InvariantCulture, out var actual)
                || actual != decimal.Round(expected, 3, MidpointRounding.AwayFromZero))
                throw new InvalidDataException("Der X82-Export enthält eine falsche Position oder Menge.");
            if (!includeRebDetails) continue;
            if (!decimal.TryParse(item.Element(Ns + "QtyDeterm")?.Element(Ns + "Qty")?.Value,
                quantityStyles, CultureInfo.InvariantCulture, out var determinationQuantity) || determinationQuantity != actual)
                throw new InvalidDataException("Die X82-Aufmaßmenge weicht von der Positionsmenge ab.");
            var lines = item.Element(Ns + "QtyDeterm")!.Elements(Ns + "QDetermItem")
                .Select(line => (string?)line.Element(Ns + "QTakeoff")?.Attribute("Row")).ToArray();
            if (lines.Length == 0 || lines.Any(line => line is not { Length: 80 } || (line[12] != '*' && line.Substring(29, 2) != "91"))
                || item.Ancestors(Ns + "BoQ").Single().Element(Ns + "BoQInfo")?
                    .Element(Ns + "QtyDetermInfo")?.Element(Ns + "MethodDescription")?.Value != "REB23003-2009")
                throw new InvalidDataException("Der X82-Export enthält keine lesbaren REB-Mengenzeilen.");
            var sum = 0m;
            var approach = "";
            foreach (var line in lines)
            {
                if (line![12] == '*')
                {
                    if (approach.Length != 0) throw new InvalidDataException("REB-Kommentar unterbricht einen Rechenansatz.");
                    continue;
                }
                approach += line.Substring(31, 38).TrimEnd();
                if (!approach.EndsWith("=", StringComparison.Ordinal)) continue;
                sum += decimal.Round(X31Writer.EvaluateReb91(approach), 3, MidpointRounding.AwayFromZero);
                approach = "";
            }
            if (approach.Length != 0) throw new InvalidDataException("Unvollständiger REB91-Ansatz in X82.");
            if (sum != actual) throw new InvalidDataException("REB-Zeilen und X82-Aufmaßmenge weichen voneinander ab.");
        }
    }

    private static void ValidateReferences(XElement root)
    {
        var elements = root.DescendantsAndSelf().Where(element => element.Name.Namespace == Ns);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        // The DA82/2021-05 library types these three attributes as GUIDs, not xs:ID.
        foreach (var id in elements.Where(element => element.Name.LocalName is not ("Description" or "TextComplement" or "QtyDetermInfo"))
            .Select(element => element.Attribute("ID")).OfType<XAttribute>())
        {
            try { XmlConvert.VerifyNCName(id.Value); }
            catch (XmlException ex) { throw new InvalidDataException("Ungültige GAEB-ID: „" + id.Value + "“.", ex); }
            if (!ids.Add(id.Value)) throw new InvalidDataException("Doppelte GAEB-ID: „" + id.Value + "“.");
        }
        foreach (var reference in elements.Select(element => element.Attribute("IDRef")).OfType<XAttribute>())
        {
            if (ids.Contains(reference.Value)) continue;
            var item = reference.Parent!.AncestorsAndSelf(Ns + "Item").FirstOrDefault();
            var origin = item == null ? reference.Parent.Name.LocalName : "Position mit ID „" + (string?)item.Attribute("ID") + "“";
            throw new InvalidDataException("X82 kann nicht erstellt werden: " + origin + " verweist auf „" + reference.Value
                + "“, das im reduzierten LV fehlt. Prüfen Sie die Bezugseinträge im Quell-LV.");
        }
    }

    private static XmlReaderSettings SafeSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = CatalogReaders.MaxBytes,
        MaxCharactersFromEntities = 0
    };

    private static string RequiredAttribute(XElement element, string name) =>
        (string?)element.Attribute(name) is { Length: > 0 } value ? value : throw new InvalidDataException("Fehlendes " + name + " in X82-Position.");
}
