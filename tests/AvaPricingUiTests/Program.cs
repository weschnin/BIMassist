using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BIMassist.Ava.Core;
using BIMassist.Ava.Views;

internal static class Program
{
    private const string MarkAll = "Alle Datensätze als geprüft markieren";
    private const string UnmarkAll = "Alle Datensätze als geprüft demarkieren";

    [STAThread] private static int Main()
    {
        try { FinancialColumnsAndFilters(); Console.WriteLine("PASS formatted EP/GP and totals follow the visible view");
            QuantityToolbar(); Console.WriteLine("PASS themed and grouped quantity toolbar fits minimum width");
            SetAllComputed(); Console.WriteLine("PASS both bulk computed actions target current run across filters");
            SetRowComputed(); Console.WriteLine("PASS one committed-state checkbox per row; mouse snapshot, virtualized selection, keyboard and UI Automation");
            FinancialFooter(); Console.WriteLine("PASS bottom partial totals and unpriced row state refresh after recalculation");
            FitEveryRow(); Console.WriteLine("PASS column fitting and valid quantity column order on default, restored and reordered WPF grid");
            RestorePreviousDefaults(); Console.WriteLine("PASS exact previous defaults migrate without losing custom presentation settings");
            SupplementPriceDraft(); Console.WriteLine("PASS modeless LV-position price draft validates before close without parent mutation"); return 0; }
        catch (Exception ex) { Console.WriteLine("FAIL " + ex); return 1; }
    }
    private static AvaTemplate Template() => new() { LvCatalog = new(new("source", "test", "hash"),
        [new("p", "b", ["1"], "1", "Priced", "", "m") { UnitPrice = 10m },
         new("z", "b", ["2"], "2", "Zero", "", "m") { UnitPrice = 0m },
         new("u", "b", ["3"], "3", "Missing", "", "m")]) };
    private static AvaQuantityRun Run(AvaTemplate template) => new(1, Guid.NewGuid(), DateTimeOffset.UtcNow, "Project", "", "Model", TemplateJson.Serialize(template),
        new[] { "p", "z", "u" }.Select((id, i) => new AvaQuantityRecord(Guid.NewGuid(), AvaQuantityRunCodec.CreateBimassistId(i+1), id, (i+1).ToString(), id, "m", (i+1).ToString(), "x", "2", "", "", "", "", 2m)).ToArray());
    private static AvaQuantityRunWindow Window(AvaQuantityRun run, Action<IReadOnlyList<string>, bool, bool>? mark = null,
        IReadOnlySet<long>? computed = null) =>
        new(run, [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => { }, postSetComputed: mark, initiallyComputedElementIds: computed);
    private static void RestorePreviousDefaults()
    {
        string[] oldOrder = ["Ordinal", "Kurztext", "RevitElementId", "FormulaWithParameters", "FormulaWithValues", "Result",
            "UnitPrice", "LinePrice", "Unit", "IsComputed", "GroupingValue", "FamilyName", "TypeName", "Bgk", "BgkTypeNumber", "BgkTypeDescription"];
        var run = Run(Template());
        foreach (var keys in new[] { oldOrder, oldOrder.Where(key => key is not ("UnitPrice" or "LinePrice")).ToArray() })
        {
            var old = new AvaQuantityViewSettings { Columns = keys.Select((key, index) =>
                new AvaQuantityColumnSetting(key, index, key != "FamilyName", 147, key == "Ordinal")).ToArray(),
                Sorts = [new("Result", true)], VisibleOnly = true };
            var window = new AvaQuantityRunWindow(run, [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => { }, settings: old);
            try
            {
                ShowPane(window); Pump(); var state = window.CaptureSettings();
                Check(state.Columns.Skip(5).Take(4).Select(col => col.Key).SequenceEqual(["Result", "Unit", "UnitPrice", "LinePrice"]),
                    "Projects still carrying an exact previous standard layout must show Ergebnis, Einheit, EP, GP in that order.");
                Check(state.Columns[0].Key == "RevitElementId" && state.Columns[1] is { Key: "Ordinal", Width: 147, ManuallySized: true }
                    && state.Columns.Single(col => col.Key == "FamilyName").Visible == false && state.Sorts.SequenceEqual(old.Sorts) && state.VisibleOnly,
                    "Migrating the previous default must retain widths, visibility, sorting and scope.");
                var grid = Descendants(window).OfType<DataGrid>().Single();
                foreach (var (key, index) in oldOrder.Select((key, index) => (key, index)))
                    grid.Columns.Single(col => col.SortMemberPath == (key == "RevitElementId" ? "RevitElementIdNumber" : key)).DisplayIndex = index;
                Pump();
                var custom = AvaQuantityViewSettingsCodec.Deserialize(AvaQuantityViewSettingsCodec.Serialize(window.CaptureSettings()));
                var reopened = new AvaQuantityRunWindow(run, [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => { }, settings: custom);
                try { Check(reopened.CaptureSettings().Columns.Select(col => col.Key).SequenceEqual(oldOrder),
                    "An explicitly rearranged layout remains untouched even when it matches the former default order."); }
                finally { ClosePane(reopened); }
            }
            finally { ClosePane(window); Pump(); }
        }
    }
    private static void QuantityToolbar()
    {
        var actions = new List<string>();
        var window = new AvaQuantityRunWindow(Run(Template()), [], (ids, isolate) => actions.Add($"model:{ids.Single()}:{isolate}"),
            () => actions.Add("export:X31"), () => actions.Add("export:X82"), _ => { }, visible => actions.Add($"calculate:{visible}"),
            postMissing: isolate => actions.Add($"missing:{isolate}"), postExcel: table => actions.Add($"excel:{table.Rows.Count}"),
            openX31Viewer: () => actions.Add("viewer:X31"), openX82Viewer: () => actions.Add("viewer:X82"),
            postReadSelection: () => actions.Add("read-selection"),
            postUncomputedIsolation: isolate => actions.Add(isolate ? "uncomputed-isolate" : "uncomputed-select"), postResetIsolation: () => actions.Add("reset-isolation"));
        var previousTheme = BIMassist.UI.Services.ThemeService.Current;
        try
        {
            window.Width = window.MinWidth;
            ShowPane(window); Pump();
            var layout = (Grid)window.Content;
            var toolbarButtons = Descendants(window).OfType<Button>().Where(button => button.Content is string && button.Name != "QuantityMissingSelectionDetails").ToArray();
            Check(toolbarButtons.Length >= 9 && toolbarButtons.Select(button => button.Content?.ToString()).Contains("Fehlende Elemente ▾"),
                "Compact action dropdowns must keep every requested action reachable.");
            foreach (var theme in new[] { BIMassist.UI.Services.UiTheme.Light, BIMassist.UI.Services.UiTheme.Dark })
            {
                BIMassist.UI.Services.ThemeService.SetTheme(theme);
                Pump();
                var outline = window.FindResource("OutlineButton");
                Check(toolbarButtons.All(button => Equals(button.Style, outline)
                    && Equals(button.BorderBrush, window.FindResource(button.IsEnabled ? "Brush.Accent" : "Brush.Border"))),
                    $"All Mengenermittlung actions must use the scoped blue-outline style and accessible disabled state in {theme}.");
                Check(toolbarButtons.Where(button => button.IsEnabled).All(button =>
                    Equals(button.Background, Brushes.Transparent)), "Enabled quantity actions must not use a filled accent background.");
                Check(toolbarButtons.Where(button => !button.IsEnabled).All(button =>
                    Equals(button.Foreground, window.FindResource("Brush.TextPrimary"))), "Disabled actions must retain readable foreground on the neutral disabled surface.");
                Check(toolbarButtons.Where(button => button.Parent is StackPanel parent && ReferenceEquals(parent.Parent, layout))
                    .Select(button => button.TranslatePoint(new Point(), layout).Y).Distinct().Count() == 2,
                    "Toolbar actions below the heading must occupy exactly two rows at minimum width.");
                foreach (var button in toolbarButtons)
                {
                    var right = button.TranslatePoint(new Point(button.ActualWidth, 0), layout).X;
                    Check(right <= layout.ActualWidth + 0.5, $"'{button.Content}' ends at {right:F1} in a {layout.ActualWidth:F1}-wide layout.");
                    var presenter = Descendants(button).OfType<ContentPresenter>().Single();
                    var caption = new FormattedText((string)button.Content, button.Language.GetEquivalentCulture(), button.FlowDirection,
                        new Typeface(button.FontFamily, button.FontStyle, button.FontWeight, button.FontStretch), button.FontSize,
                        Brushes.Black, VisualTreeHelper.GetDpi(button).PixelsPerDip);
                    Check(caption.WidthIncludingTrailingWhitespace <= presenter.ActualWidth + 1, $"'{button.Content}' caption is clipped.");
                }
            }
            var buttons = toolbarButtons.ToDictionary(button => (string)button.Content);
            var scope = Descendants(window).OfType<CheckBox>().Single(box => Equals(box.Content, "Nur sichtbare Elemente"));
            var options = (StackPanel)scope.Parent;
            Check(options.Children.Cast<UIElement>().Skip(options.Children.IndexOf(scope) + 1)
                    .SequenceEqual([buttons["Filter zurücksetzen"], buttons["Isolierung aufheben"], buttons["Ergebnisbericht speichern …"]]),
                "Table-filter reset, view-isolation reset and report must be adjacent, in that order, after the scope checkbox.");
            var clear = buttons["Filter zurücksetzen"];
            var reset = buttons["Isolierung aufheben"];
            Check(actions.Count == 0 && !clear.IsEnabled && reset.IsEnabled,
                "Only a click posts an action; isolation reset is available even without table filters or selected rows.");
            Check(reset.ToolTip is string resetHelp && resetHelp.Contains("aktiven Revit-Ansicht") && resetHelp.Contains("temporär")
                && buttons["Revit-Auswahl markieren"].ToolTip is string markHelp
                && markHelp.Contains("Tabellenfilter zurückgesetzt") && markHelp.Contains("Revit-Auswahl und -Ansicht bleiben unverändert"),
                "Tooltips must distinguish a Revit isolation reset from the table-only marking and filter changes.");
            Check(new[] { "Mengenermittlung ▾", "Tabellenzeilen ▾", "Fehlende Elemente ▾", "Nicht geprüfte Elemente ▾", "X31 Menge ▾", "X82 LV ▾" }
                .All(buttons.ContainsKey), "Calculation, model and file actions must be grouped into compact dropdown buttons.");
            ClickAction(buttons["X31 Menge ▾"], "X31 betrachten");
            ClickAction(buttons["X82 LV ▾"], "X82 betrachten");
            buttons["Isolierung aufheben"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ClickAction(buttons["X31 Menge ▾"], "Menge exportieren");
            ClickAction(buttons["X82 LV ▾"], "LV exportieren");
            buttons["Excel exportieren"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ClickAction(buttons["Mengenermittlung ▾"], "Neu berechnen");
            buttons["Revit-Auswahl markieren"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ClickAction(buttons["Fehlende Elemente ▾"], "Fehlende Elemente selektieren");
            ClickAction(buttons["Fehlende Elemente ▾"], "Fehlende Elemente isolieren");
            ClickAction(buttons["Nicht geprüfte Elemente ▾"], "Nicht geprüfte Elemente isolieren");
            ClickAction(buttons["Nicht geprüfte Elemente ▾"], "Nicht geprüfte Elemente selektieren");
            var grid = Descendants(window).OfType<DataGrid>().Single();
            grid.SelectedItem = grid.Items[0];
            ClickAction(buttons["Tabellenzeilen ▾"], "Ausgewählte Zeilen in Revit selektieren");
            ClickAction(buttons["Tabellenzeilen ▾"], "Ausgewählte Zeilen in Revit isolieren");
            Check(actions.SequenceEqual(new[] { "viewer:X31", "viewer:X82", "reset-isolation", "export:X31", "export:X82", "excel:3",
                "calculate:False", "read-selection", "missing:False", "missing:True", "uncomputed-isolate", "uncomputed-select", "model:1:False", "model:1:True" }),
                "Dropdown selections must invoke only the chosen calculation, model, export or viewer action.");
            typeof(AvaQuantityRunWindow).GetMethod("SetColumnFilter", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, [grid.Columns.Single(column => Equals(column.Header, "OZ")), new HashSet<object> { "1" }]);
            actions.Clear();
            reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(grid.Items.Count == 1 && clear.IsEnabled && actions.SequenceEqual(["reset-isolation"]),
                "Isolation reset must only post to Revit and must not clear table filters.");
            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(grid.Items.Count == 3 && !clear.IsEnabled && actions.SequenceEqual(["reset-isolation"]),
                "Table-filter reset must restore rows without posting a Revit action.");
        }
        finally { ClosePane(window); BIMassist.UI.Services.ThemeService.SetTheme(previousTheme); Pump(); }
    }
    private static void FinancialColumnsAndFilters()
    {
        var template = Template();
        template.LvCatalog.Entries[0] = template.LvCatalog.Entries[0] with { UnitPrice = 1234.565m, Unit = "m²" };
        template.LvCatalog.Entries[1] = template.LvCatalog.Entries[1] with { Unit = "St" };
        var fixture = Run(template);
        var run = fixture with { Records = [fixture.Records[0] with { Unit = "m²" },
            fixture.Records[1] with { Unit = "St" }, fixture.Records[2]] };
        var window = Window(run);
        try
        {
            ShowPane(window); Pump();
            var grid = Descendants(window).OfType<DataGrid>().Single();
            DataGridColumn Column(string caption) => grid.Columns.SingleOrDefault(column => Equals(column.Header, caption))
                ?? throw new Exception($"Missing money column: {caption}");
            var ep = Column("EP"); var gp = Column("GP");
            Check(Column("Einheit").DisplayIndex == Column("Ergebnis").DisplayIndex + 1
                && ep.DisplayIndex == Column("Einheit").DisplayIndex + 1 && gp.DisplayIndex == ep.DisplayIndex + 1,
                "Einheit follows Ergebnis, with EP and GP immediately after it.");
            void CheckPrices(int index, string expectedEp, string expectedGp)
            {
                var row = grid.Items[index];
                grid.ScrollIntoView(row, gp); Pump();
                var epText = ep.GetCellContent(row) as TextBlock;
                var gpText = gp.GetCellContent(row) as TextBlock;
                Check(epText?.Text == expectedEp && gpText?.Text == expectedGp,
                    $"Row {index + 1} prices: expected '{expectedEp}' / '{expectedGp}', got '{epText?.Text}' / '{gpText?.Text}'.");
                Check(epText is { TextAlignment: TextAlignment.Right, HorizontalAlignment: HorizontalAlignment.Stretch }
                    && gpText is { TextAlignment: TextAlignment.Right, HorizontalAlignment: HorizontalAlignment.Stretch },
                    "Both price cells must align their text with the right edge.");
            }
            CheckPrices(0, "1.234,57 €/m²", "2.469,13 €");
            CheckPrices(1, "0,00 €/St", "0,00 €");
            CheckPrices(2, "", "");
            var table = window.CaptureTable();
            Check(table.Rows.Select(row => row[ep.DisplayIndex]).SequenceEqual(new object?[] { 1234.57m, 0m, null })
                && table.Rows.Select(row => row[gp.DisplayIndex]).SequenceEqual(new object?[] { 2469.13m, 0m, null }),
                "Excel must receive unchanged numeric EP/GP values and null for missing prices.");
            var net = Descendants(window).OfType<TextBlock>().Single(t => t.Name == "QuantityNetAmount");
            Check(net.Text == "2.469,13 €", "Initial total must include all priced rows.");
            var filter = typeof(AvaQuantityRunWindow).GetMethod("SetColumnFilter", BindingFlags.NonPublic | BindingFlags.Instance)!;
            filter.Invoke(window, [Column("OZ"), new HashSet<object> { "2" }]); Pump();
            Check(grid.Items.Count == 1 && net.Text == "0,00 €", "Filtering must immediately change the net total.");
            filter.Invoke(window, [Column("OZ"), new HashSet<object>()]); Pump();
            Check(grid.Items.Count == 0 && net.Text == "0,00 €", "An empty view must not retain old totals.");
            window.SetRun(run with { Records = [run.Records[0] with { Result = 1m }] }); Pump();
            Check(grid.Items.Count == 1 && net.Text == "1.234,57 €", "Recalculation must refresh the new view and its rounded total.");
        }
        finally { ClosePane(window); Pump(); }
    }
    private static void FinancialFooter()
    {
        var template = Template(); var window = Window(Run(template));
        try
        {
            ShowPane(window); Pump();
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

            template.LvCatalog.Entries[2] = template.LvCatalog.Entries[2] with { UnitPrice = 5m };
            window.SetRun(Run(template)); Pump();
            Check(net!.Text.Contains("30,00") && vat!.Text.Contains("2,25") && gross!.Text.Contains("32,25"), "Recalculation retained stale totals or VAT rate.");
            Check(!Descendants(window).OfType<TextBlock>().Any(block => block.Text.Contains("Teilsummen", StringComparison.Ordinal)),
                "Complete recalculation must remove the partial-totals warning.");
            foreach (var amount in new[] { net!, vat!, gross! })
                Check(!Equals(amount.Foreground, window.FindResource("Brush.Error")), "Complete totals must clear the error color");
        }
        finally { ClosePane(window); Pump(); }
    }
    private static void SetAllComputed()
    {
        var run = Run(Template());
        run = run with { Records = [.. run.Records, run.Records[0] with { RecordId = Guid.NewGuid(), RevitElementId = "001" },
            run.Records[0] with { RecordId = Guid.NewGuid(), RevitElementId = "not-an-id" },
            run.Records[0] with { RecordId = Guid.NewGuid(), RevitElementId = "0" },
            run.Records[0] with { RecordId = Guid.NewGuid(), RevitElementId = "-5" },
            run.Records[0] with { RecordId = Guid.NewGuid(), RevitElementId = "+7" }] };
        var requests = new List<(IReadOnlyList<string> Ids, bool Value, bool FromCheckbox)>();
        var window = Window(run, (ids, value, fromCheckbox) => requests.Add((ids, value, fromCheckbox)));
        try
        {
            ShowPane(window); Pump();
            var grid = Descendants(window).OfType<DataGrid>().Single();
            var buttons = Descendants(window).OfType<Button>().Where(button => button.Content is string)
                .ToDictionary(button => (string)button.Content);
            Check(buttons.ContainsKey(MarkAll) && buttons.ContainsKey(UnmarkAll), "Both exact localized bulk computed captions must be present.");
            var ordinal = grid.Columns.Single(column => column.SortMemberPath == "Ordinal");
            var menu = OpenCellMenu(ordinal.GetCellContent(grid.Items[0]));
            MenuClick(menu, "Keine Werte");
            MenuClick(menu, "Anwenden");
            Check(grid.Items.Count == 0, "The filter must hide every run row for this bulk test.");

            buttons[MarkAll].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            buttons[UnmarkAll].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(requests.Count == 2 && requests[0].Value && !requests[1].Value
                && requests.All(request => !request.FromCheckbox && request.Ids.SequenceEqual(new[] { "1", "2", "3" })),
                "Each bulk button must post one explicit request for every valid distinct ElementID in the unfiltered run.");
            window.SetRun(run with { Records = [run.Records[1]] }); Pump();
            buttons[MarkAll].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(requests.Count == 3 && requests[2].Ids.SequenceEqual(new[] { "2" }), "Bulk actions must use the current run after refresh.");
        }
        finally { ClosePane(window); Pump(); }
    }

    private static void MenuClick(ContextMenu menu, string caption) => menu.Items.OfType<MenuItem>()
        .Single(item => Equals(item.Header, caption)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static void ClickAction(Button button, string caption) => MenuClick(button.ContextMenu
        ?? throw new Exception("Missing action dropdown: " + button.Content), caption);

    private static ContextMenu OpenCellMenu(FrameworkElement content)
    {
        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(content), 0, Key.Apps)
        { RoutedEvent = Keyboard.KeyUpEvent, Source = content });
        Pump();
        var cell = CellFor(content);
        var menu = cell.ContextMenu;
        Check(menu.IsOpen && ReferenceEquals(menu.PlacementTarget, cell), "The realized cell must open its filter menu.");
        return menu;
    }

    private static DataGridCell CellFor(DependencyObject content)
    {
        for (DependencyObject? element = content; element != null; element = VisualTreeHelper.GetParent(element))
            if (element is DataGridCell cell) return cell;
        throw new Exception("Cell content must be realized in the grid.");
    }

    private static void SetRowComputed()
    {
        var run = Run(Template());
        run = run with { Records = [.. run.Records, run.Records[0] with { RecordId = Guid.NewGuid(), RevitElementId = "001" },
            run.Records[0] with { RecordId = Guid.NewGuid(), RevitElementId = "not-an-id" },
            .. Enumerable.Range(4, 146).Select(id => run.Records[0] with { RecordId = Guid.NewGuid(), RevitElementId = id.ToString() })] };
        var requests = new List<(IReadOnlyList<string> Ids, bool Value, bool FromCheckbox)>();
        var window = Window(run, (ids, value, fromCheckbox) => requests.Add((ids, value, fromCheckbox)), new HashSet<long> { 2 });
        try
        {
            ShowPane(window); Pump();
            var grid = Descendants(window).OfType<DataGrid>().Single();
            var computed = grid.Columns.Single(column => Equals(column.Header, "geprüft"));
            var first = grid.Items[0]; var second = grid.Items[1]; var third = grid.Items[2]; var alias = grid.Items[3];
            var far = grid.Items[^1];
            Check(grid.EnableRowVirtualization && grid.ItemContainerGenerator.ContainerFromItem(far) == null,
                "The selection test requires a selected row whose checkbox has not been generated.");
            CheckBox Box(object row) => computed.GetCellContent(row) as CheckBox ?? throw new Exception("Expected a realized Berechnet checkbox.");
            void Select(params object[] items)
            {
                grid.SelectedItems.Clear();
                foreach (var item in items) grid.SelectedItems.Add(item);
            }
            void AssertLast(bool desired, params string[] ids) => Check(requests[^1].FromCheckbox && requests[^1].Value == desired
                && requests[^1].Ids.ToHashSet().SetEquals(ids) && requests[^1].Ids.Count == ids.Length,
                $"Expected {desired} for {string.Join(',', ids)}, got {requests[^1].Value} for {string.Join(',', requests[^1].Ids)}.");

            var clicked = Box(first);
            Check(clicked.IsEnabled && clicked.Focusable && clicked.IsHitTestVisible && clicked.IsChecked == false,
                "The Berechnet checkbox must be a single interactive, keyboard-focusable control bound to committed state.");
            Check(Descendants(CellFor(clicked)).OfType<CheckBox>().Count() == 1 && Box(second).IsChecked == true,
                "Each row must show one checkbox with its stored status.");
            Check(!Box(grid.Items[4]).IsEnabled, "Rows without a valid ElementID must not offer a write affordance.");
            Check(clicked.ToolTip is string tip && tip.Contains("ElementID") && tip.Contains("Zeilen"),
                "The checkbox tooltip must explain that rows with the same ElementID share state.");

            Select(first, second, far);
            MouseClick(clicked, () => Select(first));
            Check(requests.Count == 1, "One complete mouse gesture must post exactly once.");
            AssertLast(true, "1", "2", "149");
            Check(clicked.IsChecked == false, "A posted or failed request must not show uncommitted state.");

            Select(first, second);
            MouseClick(Box(third), () => Select(first, second, third));
            Check(requests.Count == 2, "Clicking outside the pre-click selection must post once.");
            AssertLast(true, "3");
            Check(Box(third).IsChecked == false, "An unanswered request must not update the checkbox.");

            window.SetComputedElementIds([1, 2, 149]); Pump();
            Check(requests.Count == 2 && Box(first).IsChecked == true && Box(alias).IsChecked == true && Box(third).IsChecked == false,
                "Only authoritative state may update checkboxes, including every row sharing an ElementID, without reposting.");

            Select(first, second, alias);
            var firstCell = CellFor(Box(first));
            firstCell.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(firstCell), 0, Key.Space)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = firstCell });
            Check(requests.Count == 3, "Space on the Berechnet cell must post exactly once.");
            AssertLast(false, "1", "2");

            var thirdBox = Box(third);
            var peer = UIElementAutomationPeer.CreatePeerForElement(thirdBox)!;
            Check(peer.GetName().Contains("geprüft"), "UI Automation must expose the checkbox's name.");
            var toggle = (IToggleProvider)peer.GetPattern(PatternInterface.Toggle);
            toggle.Toggle();
            Check(requests.Count == 4 && toggle.ToggleState == System.Windows.Automation.ToggleState.Off,
                "UI Automation must request a toggle without showing uncommitted state.");
            AssertLast(true, "3");

            var menu = OpenCellMenu(thirdBox);
            menu.Items.OfType<MenuItem>().Single(item => item.Header is TextBlock { Text: "True" }).IsChecked = false;
            MenuClick(menu, "Anwenden");
            Check(grid.Items.Contains(third) && !grid.Items.Contains(first), "The Berechnet context filter must use committed state.");
            window.SetComputedElementIds([1, 2, 3, 149]); Pump();
            Check(!grid.Items.Contains(third) && requests.Count == 4, "Committed state must also refresh membership in the active status filter.");
            Descendants(window).OfType<Button>().Single(button => Equals(button.Content, "Filter zurücksetzen"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            grid.ScrollIntoView(far, computed); Pump();
            Check(Box(far).IsChecked == true && requests.Count == 4,
                "Realizing a virtual row must display current committed status and must not post a change.");
            window.SetRun(run); Pump();
            Check(requests.Count == 4, "Refreshing bindings for a new snapshot must not post writes.");
        }
        finally { ClosePane(window); Pump(); }
    }

    private static void MouseClick(CheckBox check, Action mutateSelection)
    {
        void Route(RoutedEvent routedEvent) => check.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        { RoutedEvent = routedEvent, Source = check });
        Route(Mouse.PreviewMouseDownEvent);
        Route(Mouse.MouseDownEvent);
        mutateSelection();
        // On an unswitched desktop the synthetic down event cannot set the hardware button state.
        // Supply ButtonBase's associated pressed flag, then exercise the actual routed release/click path.
        var pressed = typeof(ButtonBase).GetProperty(nameof(ButtonBase.IsPressed))!;
        pressed.SetValue(check, true);
        try { Route(Mouse.MouseUpEvent); }
        finally { pressed.SetValue(check, false); }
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
            ShowPane(window); Pump(); var grid = Descendants(window).OfType<DataGrid>().Single();
            var defaultHeaders = grid.Columns.OrderBy(column => column.DisplayIndex)
                .Select(column => column.Header?.ToString()).ToArray();
            Check(defaultHeaders.SequenceEqual(new[] { "Revit-ElementID", "OZ", "Kurztext", "Formel mit Parametern",
                "Formel mit Werten", "Ergebnis", "Einheit", "EP", "GP", "geprüft", "Gruppenwert", "Familie",
                "Familien-Typ", "BGK", "Typ", "Beschreibung" }),
                "The default column order and labels must match the requested Mengenermittlung layout.");
            Check(grid.CanUserReorderColumns && grid.Columns.All(column => column.CanUserReorder),
                "Every Mengenermittlung column, including required BGK columns, must be user-reorderable.");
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
            var unit = grid.Columns.Single(c => c.Header.ToString() == "Einheit");
            var ep = grid.Columns.Single(c => c.Header.ToString() == "EP");
            var gp = grid.Columns.Single(c => c.Header.ToString() == "GP");
            Check(result.DisplayIndex == values.DisplayIndex + 1 && unit.DisplayIndex == result.DisplayIndex + 1
                && ep.DisplayIndex == unit.DisplayIndex + 1 && gp.DisplayIndex == ep.DisplayIndex + 1,
                "The default quantity order must place Ergebnis, Einheit, EP and GP consecutively.");
            var calculated = grid.Columns.Single(c => c.Header.ToString() == "geprüft");
            Check(calculated.DisplayIndex == gp.DisplayIndex + 1 && calculated is DataGridCheckBoxColumn,
                "Default view must place the status checkbox after the quantity and price columns.");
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
                ShowPane(reopened); Pump();
                var resized = Descendants(reopened).OfType<DataGrid>().Single().Columns.Single(column => column.Header.ToString() == "Ergebnis");
                reopened.SetRun(narrowRun); Pump();
                Check(resized.Width.Value == 222, "A project-saved manual width must survive reopening and recalculation.");
            }
            finally { ClosePane(reopened); Pump(); }

            var legacy = new AvaQuantityViewSettings { Columns = [new("Ordinal", 0, true, 181, true),
                new("Unit", 1, true, 91, true), new("FamilyName", 2, false, 155, true),
                new("FormulaWithValues", 3, true, 200, true), new("Kurztext", 4, true, 305, true), new("Result", 5, true, 120, true)] };
            var posts = new List<AvaQuantityViewSettings>();
            var restored = new AvaQuantityRunWindow(narrowRun, [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => { },
                settings: legacy, postSettings: posts.Add);
            try
            {
                ShowPane(restored); Pump();
                var rg = Descendants(restored).OfType<DataGrid>().Single();
                var expected = new[] { "Ordinal", "Unit", "FamilyName", "FormulaWithValues", "Kurztext", "Result" };
                Check(rg.Columns.OrderBy(column => column.DisplayIndex).Take(expected.Length).Select(column => column.SortMemberPath).SequenceEqual(expected),
                    "Restoring a saved order must retain every independently positioned column.");
                Check(rg.Columns.Single(column => column.SortMemberPath == "FamilyName") is { Visibility: Visibility.Collapsed, Width.Value: 155 }
                    && rg.Columns.Single(column => column.SortMemberPath == "Kurztext").Width.Value == 305,
                    "Restoring order must not reset unrelated width or visibility settings.");
                Check(restored.CaptureTable().Columns.Take(5).Select(column => column.Key).SequenceEqual(expected.Where(key => key != "FamilyName")),
                    "Excel snapshot must use the visible saved order.");
                var moved = rg.Columns.Single(column => column.SortMemberPath == "Bgk");
                moved.DisplayIndex = 0;
                Pump();
                Check(rg.Columns.OrderBy(column => column.DisplayIndex).First().SortMemberPath == "Bgk"
                    && posts[^1].Columns[0].Key == "Bgk",
                    "Dragging a mandatory BGK column must change and persist its actual display position.");
                var epColumn = rg.Columns.Single(column => column.SortMemberPath == "UnitPrice");
                epColumn.DisplayIndex = rg.Columns.Count - 1;
                Pump();
                Check(rg.Columns.OrderBy(column => column.DisplayIndex).Last().SortMemberPath == "UnitPrice"
                    && posts[^1].Columns[^1].Key == "UnitPrice",
                    "Dragging EP independently must not rejoin it to another quantity column.");
                var custom = AvaQuantityViewSettingsCodec.Deserialize(AvaQuantityViewSettingsCodec.Serialize(restored.CaptureSettings()));
                var customOrderWindow = new AvaQuantityRunWindow(narrowRun, [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => { }, settings: custom);
                try
                {
                    ShowPane(customOrderWindow); Pump();
                    var reopenedOrder = Descendants(customOrderWindow).OfType<DataGrid>().Single().Columns.OrderBy(column => column.DisplayIndex)
                        .Select(column => column.SortMemberPath).ToArray();
                    Check(reopenedOrder[0] == "Bgk" && reopenedOrder[^1] == "UnitPrice",
                        "Independently moved columns must retain their order after reopening.");
                }
                finally { ClosePane(customOrderWindow); Pump(); }
                var rgUnit = rg.Columns.Single(column => column.SortMemberPath == "Unit");
                rgUnit.DisplayIndex = 7;
                typeof(DataGrid).GetMethod("OnColumnReordered", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(rg, [new DataGridColumnEventArgs(rgUnit)]);
                Pump();
                Check(rgUnit.DisplayIndex == 7 && posts[^1].Columns.Single(column => column.Key == "Unit").DisplayIndex == 7,
                    "Dragging Einheit must retain its independent user-selected position.");
            }
            finally { ClosePane(restored); Pump(); }
        }
        finally { ClosePane(window); Pump(); }
    }
    private static void ShowPane(AvaQuantityRunWindow pane) => new Window
    {
        Content = pane, Width = double.IsNaN(pane.Width) ? 1560 : pane.Width + 32, Height = 760,
        ShowInTaskbar = false
    }.Show();

    private static void ClosePane(AvaQuantityRunWindow pane)
    {
        var owner = System.Windows.Window.GetWindow(pane);
        pane.ClosePresentation();
        owner?.Close();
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