using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BIMassist.Ava.Core;
using BIMassist.Ava.Views;

internal static class Program
{
    [STAThread] private static int Main()
    {
        try { FinancialFooter(); Console.WriteLine("PASS bottom partial totals and unpriced row state refresh after recalculation");
            FitEveryRow(); Console.WriteLine("PASS every column fits virtualized rows and headers; Ergebnis follows values");
            SupplementPriceDraft(); Console.WriteLine("PASS modeless LV-position price draft validates before close without parent mutation"); return 0; }
        catch (Exception ex) { Console.WriteLine("FAIL " + ex); return 1; }
    }
    private static AvaTemplate Template() => new() { LvCatalog = new(new("source", "test", "hash"),
        [new("p", "b", ["1"], "1", "Priced", "", "m") { UnitPrice = 10m },
         new("z", "b", ["2"], "2", "Zero", "", "m") { UnitPrice = 0m },
         new("u", "b", ["3"], "3", "Missing", "", "m")]) };
    private static AvaQuantityRun Run(AvaTemplate template) => new(1, Guid.NewGuid(), DateTimeOffset.UtcNow, "Project", "", "Model", TemplateJson.Serialize(template),
        new[] { "p", "z", "u" }.Select((id, i) => new AvaQuantityRecord(Guid.NewGuid(), AvaQuantityRunCodec.CreateBimassistId(i+1), id, (i+1).ToString(), id, "m", (i+1).ToString(), "x", "2", "", "", "", "", 2m)).ToArray());
    private static AvaQuantityRunWindow Window(AvaQuantityRun run, Action<IReadOnlyList<string>>? mark = null) =>
        new(run, [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => { }, postMarkComputed: mark);
    private static void FinancialFooter()
    {
        var template = Template(); var marked = new List<string>(); var window = Window(Run(template), ids => marked.AddRange(ids));
        try
        {
            window.Show(); Pump();
            var footer = Descendants(window).OfType<TextBlock>().SingleOrDefault(t => t.Name == "QuantityFinancialTotals");
            Check(footer != null, "Missing bottom net/gross totals");
            var rate = Descendants(window).OfType<TextBox>().SingleOrDefault(t => t.Name == "QuantityVatPercent");
            var net = Descendants(window).OfType<TextBlock>().SingleOrDefault(t => t.Name == "QuantityNetAmount");
            var vat = Descendants(window).OfType<TextBlock>().SingleOrDefault(t => t.Name == "QuantityVatAmount");
            var gross = Descendants(window).OfType<TextBlock>().SingleOrDefault(t => t.Name == "QuantityGrossAmount");
            Check(rate != null && rate.Text == "19", "VAT percentage input must default to 19%.");
            Check(net != null && net.Text.Contains("20,00") && vat != null && vat.Text.Contains("3,80")
                && gross != null && gross.Text.Contains("23,80"), "Net/VAT/gross must use the editable 19% rate.");
            var footerText = string.Join(" ", Descendants(window).OfType<TextBlock>().Select(block => block.Text));
            Check(footer!.Text.Contains("Kostenberechnung") && footerText.Contains("Netto-Betrag")
                && footerText.Contains("Prozentsatz MwSt") && footerText.Contains("MwSt-Betrag")
                && footerText.Contains("Brutto-Betrag") && !footerText.Contains("Grundlage:"), "Footer has stale or missing labels: " + footerText);
            foreach (var amount in new[] { net!, vat!, gross! })
                Check(Equals(amount.Foreground, window.FindResource("Brush.Error")), "Incomplete money amount must be red");
            var labels = Descendants(window).OfType<TextBlock>().ToArray();
            foreach (var (amount, label) in new[] { (net!, "Netto-Betrag:"), (vat!, "MwSt-Betrag:"), (gross!, "Brutto-Betrag:") })
            {
                var heading = labels.Single(text => text.Text == label);
                var center = amount.TranslatePoint(new Point(0, amount.ActualHeight / 2), window).Y;
                var labelCenter = heading.TranslatePoint(new Point(0, heading.ActualHeight / 2), window).Y;
                Check(Math.Abs(center - labelCenter) <= 2, $"{label} and its amount are vertically misaligned: {labelCenter} vs {center}.");
            }
            var buttons = Descendants(window).OfType<Button>().Where(b => b.Content is string).ToArray();
            Check(buttons.Length > 10 && buttons.All(b => Equals(b.BorderBrush, window.FindResource("Brush.Error"))),
                "All Mengenermittlung action buttons must have a red outline in the active theme: "
                + string.Join("; ", buttons.Where(b => !Equals(b.BorderBrush, window.FindResource("Brush.Error")))
                    .Select(b => $"{b.Content}: {b.BorderBrush}")));
            Check(Descendants(window).OfType<TextBlock>().Any(block => block.Text.Contains("Teilsummen", StringComparison.Ordinal)),
                "Missing prices must remain explained after the initial SetRun and filter-status refresh.");
            rate!.Text = "7,5"; Pump();
            Check(vat!.Text.Contains("1,50") && gross!.Text.Contains("21,50"), "Editing VAT percentage must immediately recalculate VAT and gross.");
            Check(Descendants(window).OfType<TextBlock>().Any(block => block.Text.Contains("Teilsummen", StringComparison.Ordinal)),
                "Changing VAT must preserve the partial-totals warning.");
            var grid = Descendants(window).OfType<DataGrid>().Single();
            foreach (var row in grid.Items.Cast<object>())
            {
                var missing = (string)row.GetType().GetProperty("Ordinal")!.GetValue(row)! == "3";
                Check((bool)row.GetType().GetProperty("MissingPrice")!.GetValue(row)! == missing, "Zero EP must not be missing");
                var container = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(row);
                if (missing) Check(Equals(container.Foreground, window.FindResource("Brush.Error")), "Unpriced row is not red");
            }
            var mark = Descendants(window).OfType<Button>().Single(button => button.Content?.ToString() == "Datensätze sind berechnet");
            mark.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(marked.SequenceEqual(new[] { "1", "2", "3" }), "The mark button must submit the whole unique table dataset, not selected rows.");
            template.LvCatalog.Entries[2] = template.LvCatalog.Entries[2] with { UnitPrice = 5m };
            window.SetRun(Run(template)); Pump();
            Check(net!.Text.Contains("30,00") && vat!.Text.Contains("2,25") && gross!.Text.Contains("32,25"), "Recalculation retained stale totals or VAT rate.");
            Check(!Descendants(window).OfType<TextBlock>().Any(block => block.Text.Contains("Teilsummen", StringComparison.Ordinal)),
                "Complete recalculation must remove the partial-totals warning.");
            foreach (var amount in new[] { net!, vat!, gross! })
                Check(!Equals(amount.Foreground, window.FindResource("Brush.Error")), "Complete totals must clear the error color");
        }
        finally { window.Close(); Pump(); }
    }
    private static void FitEveryRow()
    {
        var run = Run(Template());
        var longText = string.Concat(Enumerable.Repeat("Wide text ", 40));
        run = run with { Records = Enumerable.Range(0, 500).Select(i => run.Records[0] with
        { RecordId = Guid.NewGuid(), Kurztext = i == 499 ? longText : "short", FamilyName = i == 499 ? longText : "",
          TypeName = i == 499 ? longText : "", FormulaWithParameters = i == 499 ? longText : "x",
          FormulaWithValues = i == 499 ? longText : "2", BgkTypeDescription = i == 499 ? longText : "" }).ToArray() };
        var window = Window(run);
        try
        {
            window.Show(); Pump(); var grid = Descendants(window).OfType<DataGrid>().Single();
            foreach (var column in grid.Columns.OfType<DataGridTextColumn>())
            {
                var property = ((System.Windows.Data.Binding)column.Binding).Path.Path;
                var samples = grid.Items.Cast<object>().Select(row => row.GetType().GetProperty(property)!.GetValue(row)?.ToString() ?? "").Append(column.Header.ToString()!);
                var required = samples.Max(text => new FormattedText(text, grid.Language.GetEquivalentCulture(), grid.FlowDirection,
                    new Typeface(grid.FontFamily, grid.FontStyle, FontWeights.SemiBold, grid.FontStretch), grid.FontSize, Brushes.Black,
                    VisualTreeHelper.GetDpi(grid).PixelsPerDip).WidthIncludingTrailingWhitespace);
                Check(column.ActualWidth >= required, $"{column.Header} clips unrealized row or header: {column.ActualWidth} < {required}");
            }
            var values = grid.Columns.Single(c => c.Header.ToString() == "Formel mit Werten");
            var result = grid.Columns.Single(c => c.Header.ToString() == "Ergebnis");
            Check(result.DisplayIndex == values.DisplayIndex + 1, "Ergebnis must immediately follow Formel mit Werten");
            var calculated = grid.Columns.Single(c => c.Header.ToString() == "Berechnet");
            Check(calculated.DisplayIndex == result.DisplayIndex + 1 && calculated is DataGridCheckBoxColumn,
            "Computed status checkbox must be immediately right of Ergebnis");
            result.Width = new DataGridLength(222);
            var firstWidth = values.ActualWidth;
            var narrowRun = run with { Records = [run.Records[0] with { FormulaWithValues = "2" }] };
            window.SetRun(narrowRun); Pump();
            Check(values.ActualWidth < firstWidth, "Column width must refit each recalculated dataset instead of retaining an old oversized value.");
            Check(result.Width.Value == 222, "Manually resized result column must survive recalculation while automatic columns refit.");
            var saved = AvaQuantityViewSettingsCodec.Deserialize(AvaQuantityViewSettingsCodec.Serialize(window.CaptureSettings()));
            var reopened = new AvaQuantityRunWindow(narrowRun, [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => { }, settings: saved);
            try
            {
                reopened.Show(); Pump();
                var resized = Descendants(reopened).OfType<DataGrid>().Single().Columns.Single(column => column.Header.ToString() == "Ergebnis");
                reopened.SetRun(narrowRun); Pump();
                Check(resized.Width.Value == 222, "A project-saved manual width must survive reopening and recalculation.");
            }
            finally { reopened.Close(); Pump(); }
        }
        finally { window.Close(); Pump(); }
    }
    private static void SupplementPriceDraft()
    {
        var editor = new TemplateEditor();
        var draft = new LvSupplement("s", new("b", "", []), "", "0010", "Position", "m", "");
        var method = typeof(TemplateEditor).GetMethod("ValidateLvSupplementChange", BindingFlags.NonPublic | BindingFlags.Instance);
        Check(method != null, "Missing supplement validation-only seam for modeless parent");
        LvSupplement? validated = null;
        var window = new LvSupplementEditorWindow(draft, true, [], value => validated = value);
        try
        {
            window.Show(); Pump();
            var price = window.FindName("LvSupplementPrice") as TextBox;
            Check(price != null, "LV-position editor needs EP input");
            price!.Text = "not a price";
            var accept = Descendants(window).OfType<Button>().Single(button => button.IsDefault);
            accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Check(window.IsVisible && validated == null && window.Result == null, "Invalid EP must keep draft open");
            price.Text = "12,50";
            accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Check(!window.IsVisible && window.Result?.UnitPrice == 12.5m && validated?.UnitPrice == 12.5m, "Valid modeless draft must close with typed result");
            Check(editor.Document.LvSupplements == null, "Draft callback mutated actual parent");
        }
        finally { window.Close(); Pump(); }
    }
    internal static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var nested in Descendants(child)) yield return nested; }
    }
    internal static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    internal static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}