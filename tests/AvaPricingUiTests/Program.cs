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
    private static AvaQuantityRunWindow Window(AvaQuantityRun run) => new(run, [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => { });
    private static void FinancialFooter()
    {
        var template = Template(); var window = Window(Run(template));
        try
        {
            window.Show(); Pump();
            var footer = Descendants(window).OfType<TextBlock>().SingleOrDefault(t => t.Name == "QuantityFinancialTotals");
            Check(footer != null, "Missing bottom net/gross totals");
            Check(footer!.Text.Contains("20,00") && footer.Text.Contains("Netto") && footer.Text.Contains("Brutto")
                && footer.Text.Contains("EP") && footer.Text.Contains("MwSt"), "Partial priced net, missing EP and unknown VAT must be visible: " + footer.Text);
            Check(Equals(footer.Foreground, window.FindResource("Brush.Error")), "Incomplete total must be red");
            var grid = Descendants(window).OfType<DataGrid>().Single();
            foreach (var row in grid.Items.Cast<object>())
            {
                var missing = (string)row.GetType().GetProperty("Ordinal")!.GetValue(row)! == "3";
                Check((bool)row.GetType().GetProperty("MissingPrice")!.GetValue(row)! == missing, "Zero EP must not be missing");
                var container = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(row);
                if (missing) Check(Equals(container.Foreground, window.FindResource("Brush.Error")), "Unpriced row is not red");
            }
            template.LvCatalog.Entries[2] = template.LvCatalog.Entries[2] with { UnitPrice = 5m };
            window.SetRun(Run(template)); Pump();
            Check(footer.Text.Contains("30,00") && !footer.Text.Contains("fehlende EP"), "Recalculation retained stale totals/warning");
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