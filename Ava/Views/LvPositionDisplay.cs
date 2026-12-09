using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Xml;
using System.Xml.Linq;
using BIMassist.Ava.Core;

namespace BIMassist.Ava.Views;

/// <summary>Read-only LV presentation. IDs and source units are never rewritten.</summary>
internal static class LvPositionDisplay
{
    internal static string Heading(LvEntry entry)
    {
        var price = entry.UnitPrice is { } unitPrice
            ? unitPrice.ToString("#,0.00#", System.Globalization.CultureInfo.GetCultureInfo("de-DE")) + " €/" + entry.Unit
            : "0,00 €/" + entry.Unit + "; EP fehlt";
        return entry.Ordinal + " " + entry.Text + " (" + price + ")";
    }

    internal static string Details(Catalog<LvEntry> catalog, LvEntry entry) => Heading(entry) + "\n\n" + LongText(catalog, entry);

    internal static string LongText(Catalog<LvEntry> catalog, LvEntry entry)
    {
        // Legacy JSON already stores plain text. Never strip '<...>' or decode entities
        // in that text: literal comparisons and escaped examples are valid LV content.
        var encoded = catalog.Source?.X82SnapshotBase64;
        if (string.IsNullOrWhiteSpace(encoded) || encoded.Length > ((CatalogReaders.MaxBytes + 2) / 3) * 4) return entry.Description;
        try
        {
            var bytes = Convert.FromBase64String(encoded);
            if (bytes.Length > CatalogReaders.MaxBytes || !Convert.ToHexString(SHA256.HashData(bytes))
                .Equals(catalog.Source!.Sha256, StringComparison.OrdinalIgnoreCase)) return entry.Description;
            using var stream = new MemoryStream(bytes, false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = CatalogReaders.MaxBytes
            });
            var document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            XNamespace ns = "http://www.gaeb.de/GAEB_DA_XML/DA82/3.3";
            if (document.Root?.Name != ns + "GAEB") return entry.Description;
            var items = document.Descendants(ns + "Item").Where(item => (string?)item.Attribute("ID") == entry.Id
                && (string?)item.Ancestors(ns + "BoQ").FirstOrDefault()?.Attribute("ID") == entry.BoqId).Take(2).ToArray();
            var detail = items.Length == 1 ? items[0].Descendants(ns + "DetailTxt").FirstOrDefault() : null;
            return detail == null ? entry.Description : PlainText(detail);
        }
        catch (Exception ex) when (ex is FormatException or XmlException or InvalidOperationException or ArgumentException)
        {
            return entry.Description;
        }
    }

    private static string PlainText(XElement element)
    {
        var text = new StringBuilder();
        void Boundary()
        {
            if (text.Length > 0 && text[^1] != '\n') text.Append('\n');
        }
        void Read(XNode node)
        {
            if (node is XText literal)
            {
                // Ignore only XML indentation between blocks, not whitespace separating
                // inline spans, nor explicitly preserved source whitespace.
                bool preserve = literal.Ancestors().Select(parent => (string?)parent.Attribute(XNamespace.Xml + "space"))
                    .FirstOrDefault(value => value != null) == "preserve";
                if (!preserve && string.IsNullOrWhiteSpace(literal.Value) && literal.Value.Contains('\n')
                    && literal.Parent?.HasElements == true)
                {
                    // Pretty-printed p/span indentation is not LV text. A line break
                    // between two inline elements still separates their words.
                    if (literal.PreviousNode is XElement previous && previous.Name.LocalName is not ("p" or "div" or "br")
                        && literal.NextNode is XElement next && next.Name.LocalName is not ("p" or "div" or "br")
                        && text.Length > 0 && !char.IsWhiteSpace(text[^1])) text.Append(' ');
                    return;
                }
                text.Append(literal.Value); return;
            }
            if (node is not XElement child) return;
            if (child.Name.LocalName == "br") { text.Append('\n'); return; }
            bool block = child.Name.LocalName is "p" or "div";
            if (block) Boundary();
            if (block && !child.Nodes().Any()) text.Append('\n');
            foreach (var nested in child.Nodes()) Read(nested);
            if (block) Boundary();
        }
        foreach (var node in element.Nodes()) Read(node);
        return text.ToString().Trim('\r', '\n');
    }
}

/// <summary>Selectable, plain source text below the bold OZ / Kurztext / Einheit heading.</summary>
internal sealed class LvPositionDetail : System.Windows.Controls.RichTextBox
{
    internal LvPositionDetail(double height)
    {
        IsReadOnly = true;
        Height = height;
        Margin = new Thickness(0, 12, 0, 0);
        Document.PagePadding = new Thickness(6);
        VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto;
        SetResourceReference(BackgroundProperty, "Brush.Surface");
        SetResourceReference(BorderBrushProperty, "Brush.Border");
        SetResourceReference(ForegroundProperty, "Brush.TextPrimary");
        SetResourceReference(SelectionBrushProperty, "Brush.Accent");
    }

    internal void ShowPosition(Catalog<LvEntry> catalog, LvEntry? entry)
    {
        Document.Blocks.Clear();
        Visibility = entry == null ? Visibility.Collapsed : Visibility.Visible;
        if (entry == null) return;
        var paragraph = new Paragraph { Margin = new Thickness(0), FontWeight = FontWeights.Normal };
        paragraph.Inlines.Add(new Run(LvPositionDisplay.Heading(entry)) { FontWeight = FontWeights.Bold });
        foreach (var line in ("\n" + LvPositionDisplay.LongText(catalog, entry)).ReplaceLineEndings("\n").Split('\n'))
        {
            paragraph.Inlines.Add(new LineBreak());
            if (line.Length > 0) paragraph.Inlines.Add(new Run(line));
        }
        Document.Blocks.Add(paragraph);
        ScrollToHome();
    }
}