using BIMassist.Ava.Core;
using BIMassist.Ava.Views;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

internal static class QuantityRunWindowTests
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    internal static AvaQuantityRecord Record(string id = "00012", decimal result = 3.123456m) => new(
        Guid.NewGuid(), "B0000001", "item", "0010", "Menge", "m", id,
        "Length", "Length=3.123456", "Teilbereich (Instanz)", "Raum A", "Familie", "Typ", result)
    {
        GroupingValues = new Dictionary<string, string> { ["Teilbereich (Instanz)"] = "Raum A", ["Gewerk (Typ)"] = "Rohbau" }
    };

    internal static AvaQuantityRun Run(params AvaQuantityRecord[] records) => new(1, Guid.NewGuid(),
        DateTimeOffset.UtcNow, "Testprojekt", "", "aktive Ansicht", "{}", records);

    internal static IEnumerable<StackPanel> Toolbars(AvaQuantityRunWindow window) => ((Grid)window.Content).Children
        .OfType<StackPanel>().Where(panel => panel.Orientation == Orientation.Horizontal);
    internal static DataGrid Grid(AvaQuantityRunWindow window) => ((Grid)window.Content).Children.OfType<DataGrid>().Single();
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
    }
    private static IEnumerable<T> VisualDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var descendant in VisualDescendants<T>(child)) yield return descendant;
        }
    }
    private static TextBlock Status(AvaQuantityRunWindow window) => Descendants<TextBlock>(window)
        .Single(text => text.Name == "QuantityStatus");
    internal static ComboBox Grouping(AvaQuantityRunWindow window) => Descendants<ComboBox>((Grid)window.Content)
        .Single(combo => combo.DisplayMemberPath == "DisplayName");
    internal static StackPanel RunOptions(AvaQuantityRunWindow window) =>
        (StackPanel)System.Windows.LogicalTreeHelper.GetParent(Grouping(window))!;
    internal static Button Button(AvaQuantityRunWindow window, string label) => Descendants<Button>((Grid)window.Content)
        .Single(button => Equals(button.Content, label));
    internal static void Choose(AvaQuantityRunWindow window, string label)
    {
        var selector = Grouping(window);
        selector.SelectedItem = selector.Items.Cast<object>().Single(item =>
            Equals(item.GetType().GetProperty("DisplayName")!.GetValue(item), label));
    }
    private static object? Value(object row, string key) => row.GetType().GetProperty(key)!.GetValue(row);
    private static AvaQuantityViewSettings Capture(AvaQuantityRunWindow window) => window.CaptureSettings();

    internal static Window ShowPane(AvaQuantityRunWindow pane, bool atMinimumHeight = false)
    {
        var owner = new Window
        {
            Content = pane, Width = 1560, Height = atMinimumHeight ? pane.MinHeight + 40 : 760,
            ShowActivated = false, ShowInTaskbar = false
        };
        owner.Show();
        return owner;
    }

    internal static void ClosePane(AvaQuantityRunWindow pane)
    {
        var owner = Window.GetWindow(pane);
        pane.ClosePresentation();
        owner?.Close();
    }

    internal static void X82QuantityChoice()
    {
        var saved = Run(Record());
        var pane = new AvaQuantityRunWindow(saved, [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => { });
        var owner = ShowPane(pane);
        try
        {
            foreach (var (label, expected) in new (string? Label, bool? Expected)[]
                { ("Kumulierte Mengen", true), ("Ohne Mengen", false), ("Abbrechen", null), (null, null) })
            {
                Exception? failure = null;
                owner.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    var dialog = owner.OwnedWindows.Cast<Window>().SingleOrDefault(w => w.IsVisible);
                    try
                    {
                        Check(dialog is { Title: "X82-LV exportieren" }, "Quantity choice must be a modal owned by the AVA window");
                        var buttons = Descendants<Button>(dialog!).ToDictionary(b => (string)b.Content);
                        Check(buttons["Abbrechen"].IsCancel && buttons["Abbrechen"].IsDefault,
                            "Cancel must be the safe default and Escape action");
                        if (label == null) dialog!.Close();
                        else buttons[label].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        Check(!dialog!.IsVisible, "The choice did not close the modal");
                    }
                    catch (Exception ex) { failure = ex; dialog?.Close(); }
                }));
                var result = pane.PromptX82Quantities();
                if (failure != null) throw failure;
                Check(result == expected && ReferenceEquals(saved, pane.CurrentRun), "The modal returned the wrong choice or changed the stored run");
            }
            Console.WriteLine("PASS measured X82 modal: cumulative, without quantities, cancel and close");
        }
        finally { ClosePane(pane); }
    }

    internal static void LatestAttemptRemainsSeparateFromTheTable()
    {
        var saved = Run(Record("12", 3m));
        var window = new AvaQuantityRunWindow(saved, [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => { });
        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "Mengenermittlung", Content = window });
        tabs.Items.Add(new TabItem { Header = "Editor", Content = new TextBlock { Text = "Editor" } });
        var owner = new Window { Content = tabs, Width = 1560, Height = 760, ShowInTaskbar = false };
        void Settle() => owner.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        try
        {
            tabs.SelectedIndex = 0;
            owner.Show();
            Settle();
            var button = Button(window, "Ergebnisbericht speichern …");
            var status = Descendants<TextBlock>((Grid)window.Content).Single(text => text.Name == "QuantityAttemptStatus");
            Check(!button.IsEnabled, "Opening a quantity table is not a new calculation attempt.");
            var paths = new List<string>();
            window.SetAttemptReport("Keine Mengen ermittelt.", "Geprüfte Elemente: 4\nKeine Mengenzeilen.",
                (path, _) => { paths.Add(path); return true; });
            Check(button.IsEnabled && status.Text.Contains("Keine Mengen ermittelt."), "A zero-result attempt must offer a report.");
            var reportWindow = owner.OwnedWindows.OfType<Window>().Single(report => report.Title == "Mengenermittlung – Ergebnisbericht");
            var reportText = Descendants<TextBox>(reportWindow).Single(text => text.Name == "AttemptReportDetails");
            Check(reportWindow.IsVisible && reportText.Text.Contains("Geprüfte Elemente: 4"),
                "Every completed recalculation must immediately show the detailed report, not only a one-line status.");
            Window? pickerOwner = null;
            bool noncreatingPicker = false;
            window.SaveAttemptReport((actualOwner, picker) =>
            {
                pickerOwner = actualOwner;
                noncreatingPicker = !picker.OverwritePrompt && !picker.CreateTestFile && !picker.CreatePrompt && !picker.CheckFileExists;
                return false;
            });
            Check(ReferenceEquals(pickerOwner, owner), "The report picker must use the visible workspace as its owner.");
            Check(noncreatingPicker, "Only the checked report writer may create a file.");
            Check(paths.Count == 0, "Cancelling the picker cannot invoke the report writer.");
            window.ShowStatus("Filter geändert");
            window.SetRun(saved);
            Check(ReferenceEquals(saved, window.CurrentRun) && window.CaptureTable().Rows.Count == 1,
                "Reporting an uncommitted attempt must not replace the quantity table.");
            Check(button.IsEnabled && status.Text.Contains("Keine Mengen ermittelt."), "Run and status refreshes must not remove the latest attempt.");
            Choose(window, "OZ");
            var grid = Grid(window);
            var selected = grid.SelectedItem = grid.Items[0];
            var result = grid.Columns.Single(column => column.SortMemberPath == "Result");
            result.Width = 210;
            tabs.SelectedIndex = 1;
            Settle();
            Check(!window.IsLoaded, "The test must detach the quantity pane like a real tab switch.");
            tabs.SelectedIndex = 0;
            Settle();
            Check(window.IsLoaded && ReferenceEquals(grid.SelectedItem, selected) && result.Width.Value == 210
                && window.CaptureSettings().Grouping == "OZ" && button.IsEnabled && status.Text.Contains("Keine Mengen ermittelt."),
                "A tab switch must preserve the quantity selection, grouping, layout and latest report.");
            window.SetRun(null);
            Check(button.IsEnabled && status.Text.Contains("Keine Mengen ermittelt."),
                "Clearing the last saved run must leave the latest report available.");
            var overwriteTargets = new List<string>();
            window.SetAttemptReport("Vorlage konnte nicht geladen werden.", "Fehler: Vorlage konnte nicht geladen werden.",
                (path, confirm) => { if (!confirm(path)) return false; paths.Add(path); return true; });
            window.SaveAttemptReport((_, picker) => { picker.FileName = "Versuch.txt"; return true; },
                (_, path) => { overwriteTargets.Add(path); return false; });
            Check(overwriteTargets.SequenceEqual(["Versuch.txt"]) && paths.Count == 0
                && Status(window).Text.Contains("abgebrochen; die vorhandene Datei blieb unverändert"),
                "A declined overwrite must reach the writer as an exact target and report cancellation without saving: targets="
                + string.Join(",", overwriteTargets) + "; paths=" + string.Join(",", paths) + "; status=" + Status(window).Text);
            window.SaveAttemptReport((_, picker) => { picker.FileName = "Versuch.txt"; return true; },
                (_, path) => { overwriteTargets.Add(path); return true; });
            Check(paths.SequenceEqual(["Versuch.txt"]) && Status(window).Text.Contains("Ergebnisbericht gespeichert: Versuch.txt"),
                "Confirmed overwrite must invoke the writer; the new attempt supersedes the zero result.");
            Check(reportText.Text.Contains("Fehler: Vorlage konnte nicht geladen werden."), "An open report must refresh to the latest attempt.");
            reportWindow.Close();
            status.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Check(owner.OwnedWindows.OfType<Window>().Any(report =>
                    report.Title == "Mengenermittlung – Ergebnisbericht" && report.IsVisible),
                "The visible attempt summary must reopen its full report after the report window is closed.");
        }
        finally { window.ClosePresentation(); owner.Close(); }
        Console.WriteLine("PASS: separate recalculation report survives tab changes and uses the real workspace as picker owner (real WPF).");
    }

    internal static void MandatoryCatalogColumns()
    {
        var old = Record();
        var current = Record("9007199254740993") with { Bgk = "001", BgkTypeNumber = "007", BgkTypeDescription = "  Original _ α  " };
        var run = Run(old, current);
        var settings = new AvaQuantityViewSettings
        {
            Columns = [new("BgkTypeDescription", 0, false, 130), new("BgkTypeNumber", 1, false, 111),
                new("Bgk", 2, false, 112), new("BimassistId", 3, true, 120), new("Ordinal", 4, true, 177)],
            Sorts = [new("BimassistId", false), new("Ordinal", false)]
        };
        var window = WithSettings(run, settings, _ => { });
        try
        {
            var grid = Grid(window);
            void CheckMandatoryColumns()
            {
                var table = window.CaptureTable();
                Check(!grid.Columns.Any(col => col.SortMemberPath == "BimassistId")
                    && !table.Columns.Any(col => col.Key == "BimassistId"), "Legacy BIMassistID must never be shown or exported.");
                var required = new[] { (Key: "Bgk", Header: "BGK"), (Key: "BgkTypeNumber", Header: "Typ"),
                    (Key: "BgkTypeDescription", Header: "Beschreibung") };
                Check(required.All(item => grid.Columns.Single(col => col.SortMemberPath == item.Key) is
                    { Visibility: Visibility.Visible, CanUserReorder: true })
                    && required.All(item => table.Columns.Any(col => col.Key == item.Key && col.Header == item.Header)),
                    "Required BGK columns must remain visible and user-reorderable regardless of their position.");
                Check(required.Select(item => table.Columns.ToList().IndexOf(table.Columns.Single(col => col.Key == item.Key)))
                    .All(index => table.Rows[0][index] is null or "")
                    && required.Select((item, index) => (item, index: table.Columns.ToList().IndexOf(table.Columns.Single(col => col.Key == item.Key))))
                        .All(value => Equals(table.Rows[1][value.index], value.item.Key switch
                        { "Bgk" => "001", "BgkTypeNumber" => "007", _ => "  Original _ α  " })),
                    "New runs must show exact catalog text; old runs must not guess it.");
            }
            CheckMandatoryColumns();
            Check(Capture(window).Sorts.SequenceEqual([new AvaQuantitySortSetting("Ordinal", false)])
                && grid.ContextMenu.Items.OfType<MenuItem>().All(item => item.Tag is DataGridColumn col && col.CanUserReorder),
                "Ignore retired sorts and do not offer hiding the mandatory columns.");
            grid.Columns.Single(col => col.SortMemberPath == "Ordinal").DisplayIndex = grid.Columns.Count - 1;
            grid.Columns.Single(col => col.SortMemberPath == "Bgk").Visibility = Visibility.Collapsed;
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            CheckMandatoryColumns();
            Check(grid.Columns.OrderBy(col => col.DisplayIndex).Last().SortMemberPath == "Ordinal",
                "A required BGK column must not prevent another column from being moved to the end.");
            var reopened = WithSettings(run, Capture(window), _ => { });
            try { Check(reopened.CaptureTable().Columns.SequenceEqual(window.CaptureTable().Columns), "Custom movable layout must round-trip."); }
            finally { ClosePane(reopened); }
        }
        finally { ClosePane(window); }
        Console.WriteLine("PASS: required movable BGK metadata, exact values and retired column (real WPF).");
    }

    internal static void DescriptionFitsAllRecords()
    {
        var longest = string.Concat(Enumerable.Repeat("Weit spannendes Bauteil — Maßangaben α  ", 6));
        var records = Enumerable.Range(1, 150).Select(i => Record(i.ToString()) with
            { BgkTypeDescription = i == 150 ? longest : "Kurz" }).ToArray();
        var settings = new AvaQuantityViewSettings { Columns = [new("BgkTypeDescription", 0, true, 110)] };
        var window = WithSettings(Run(records), settings, _ => { });
        try
        {
            ShowPane(window);
            window.UpdateLayout();
            var grid = Grid(window);
            var description = grid.Columns.Single(column => column.SortMemberPath == "BgkTypeDescription");
            var text = new TextBlock { Text = longest, FontFamily = grid.FontFamily, FontSize = grid.FontSize };
            text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Check(grid.ItemContainerGenerator.ContainerFromIndex(149) == null, "The longest row must start unrealized");
            Check(description.ActualWidth >= text.DesiredSize.Width && grid.EnableRowVirtualization,
                "Beschreibung must fit even a row outside the viewport, ignoring a narrower saved width");
            grid.ScrollIntoView(grid.Items[149], description);
            window.UpdateLayout();
            var cell = description.GetCellContent(grid.Items[149]);
            Check(cell is TextBlock { IsVisible: true, Text: var value } && value == longest
                && cell.RenderSize.Width >= text.DesiredSize.Width, "The last description must be reachable through the grid scrollbars");
            var wide = description.ActualWidth;
            window.SetRun(Run(Record() with { BgkTypeDescription = "Kurz" }));
            window.UpdateLayout();
            Check(description.ActualWidth < wide && description.ActualWidth >= description.MinWidth,
                "Beschreibung must refit when a recalculation replaces the long records");
        }
        finally { ClosePane(window); }
    }

    private static void SettleHeaderLayout(DataGrid grid)
    {
        grid.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        grid.UpdateLayout();
    }

    private static (Thumb? Thumb, DataGridColumnHeader? Header) HeaderHitAt(DataGrid grid, Point position)
    {
        Thumb? thumb = null;
        for (var hit = grid.InputHitTest(position) as DependencyObject; hit is Visual; hit = VisualTreeHelper.GetParent(hit))
        {
            if (hit is Thumb gripper) thumb = gripper;
            if (hit is DataGridColumnHeader header) return (thumb, header);
        }
        return (null, null);
    }

    private static Point HeaderEdge(DataGrid grid, DataGridColumn column, bool right)
    {
        var header = VisualDescendants<DataGridColumnHeader>(grid).Single(item => item.Column == column);
        return header.TranslatePoint(new Point(right ? header.ActualWidth : 0, header.ActualHeight / 2), grid);
    }

    private static void DragHeaderThumb(Thumb thumb, double delta)
    {
        thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        thumb.RaiseEvent(new DragDeltaEventArgs(delta, 0) { RoutedEvent = Thumb.DragDeltaEvent });
        thumb.RaiseEvent(new DragCompletedEventArgs(delta, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
    }

    private static void ProbeResize(DataGrid grid, string scenario, Point position, DataGridColumn? expectedColumn,
        DataGridColumn? expectedHeader, double delta = 24)
    {
        var widths = grid.Columns.ToDictionary(column => column, column => column.ActualWidth);
        var (thumb, header) = HeaderHitAt(grid, position);
        if (thumb != null) DragHeaderThumb(thumb, delta);
        SettleHeaderLayout(grid);
        var changes = grid.Columns.Where(column => Math.Abs(column.ActualWidth - widths[column]) > 0.1)
            .Select(column => $"{column.Header} {widths[column]:0.##}->{column.ActualWidth:0.##}").ToArray();
        var diagnostic = $"{scenario}: header={header?.Column?.Header ?? "filler/none"}, "
            + $"gripper={thumb?.Name ?? "none"}, width changes=[{string.Join(", ", changes)}]";
        Console.WriteLine(diagnostic);
        Check(expectedHeader == null || header?.Column == expectedHeader, diagnostic);
        Check(expectedColumn == null ? thumb == null : thumb?.Name == "PART_RightHeaderGripper" && header?.Column == expectedColumn,
            diagnostic);
        Check(grid.Columns.All(column => Math.Abs(column.ActualWidth - widths[column] - (column == expectedColumn ? delta : 0)) < 0.1),
            diagnostic);
    }

    internal static void RightEdgeOwnsResizeAtSharedBoundary()
    {
        var pane = WithSettings(Run(Record()), new(), _ => { });
        try
        {
            ShowPane(pane);
            var grid = Grid(pane);
            SettleHeaderLayout(grid);
            var columns = grid.Columns.Where(column => column.Visibility == Visibility.Visible).OrderBy(column => column.DisplayIndex).ToArray();
            var left = columns[0];
            var right = columns[1];
            var boundary = HeaderEdge(grid, left, right: true);
            ProbeResize(grid, "2 DIP inside the first right edge", boundary + new Vector(-2, 0), left, left);
            boundary = HeaderEdge(grid, right, right: false);
            ProbeResize(grid, "2 DIP inside the following left edge", boundary + new Vector(2, 0), null, right);
            // If device rounding makes the exact seam hit a thumb, it may only be the preceding right thumb.
            var (exactThumb, _) = HeaderHitAt(grid, boundary);
            ProbeResize(grid, "exact shared boundary", boundary, exactThumb == null ? null : left, null);
        }
        finally { ClosePane(pane); }
    }

    internal static void RightmostEdgeResizesWithFillerAndWithHorizontalScroll()
    {
        var pane = WithSettings(Run(Record()), new(), _ => { });
        try
        {
            ShowPane(pane);
            var grid = Grid(pane);
            var result = grid.Columns.Single(column => column.SortMemberPath == "Result");
            var unit = grid.Columns.Single(column => column.SortMemberPath == "Unit");
            var kept = grid.Columns.Where(column => column.SortMemberPath is "Result" or "Unit" or "Bgk" or "BgkTypeNumber" or "BgkTypeDescription").ToArray();
            foreach (var column in grid.Columns.Except(kept)) column.Visibility = Visibility.Collapsed;
            result.DisplayIndex = grid.Columns.Count - 1;
            foreach (var column in kept) column.Width = new DataGridLength(115);
            SettleHeaderLayout(grid);
            var presenter = VisualDescendants<DataGridColumnHeadersPresenter>(grid).Single();
            var scroll = VisualDescendants<ScrollViewer>(grid).First();
            Point ViewportRight() => presenter.TranslatePoint(new Point(presenter.ActualWidth, 0), grid);
            var edge = HeaderEdge(grid, result, right: true);
            Check(scroll.ScrollableWidth == 0 && ViewportRight().X > edge.X + 20, "The reordered rightmost header must have empty space after it.");
            ProbeResize(grid, "reordered rightmost edge beside filler", edge + new Vector(-2, 0), result, result);
            edge = HeaderEdge(grid, result, right: true);
            ProbeResize(grid, "filler after the rightmost edge", edge + new Vector(2, 0), null, null);
            var (rightThumb, _) = HeaderHitAt(grid, edge + new Vector(-2, 0));
            var beforeAutofit = result.ActualWidth;
            var otherWidths = kept.Where(column => column != result).ToDictionary(column => column, column => column.ActualWidth);
            var doubleClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = Control.MouseDoubleClickEvent };
            rightThumb!.RaiseEvent(doubleClick);
            SettleHeaderLayout(grid);
            Check(doubleClick.Handled && result.Width.IsAuto && result.ActualWidth < beforeAutofit
                && otherWidths.All(pair => pair.Key.ActualWidth == pair.Value),
                "Double-clicking the hit rightmost thumb must autofit only its own column.");

            // Hide a column next to the reordered column, then make the visible columns overflow.
            unit.DisplayIndex = result.DisplayIndex - 1;
            unit.Visibility = Visibility.Collapsed;
            var visible = kept.Where(column => column.Visibility == Visibility.Visible).OrderBy(column => column.DisplayIndex).ToArray();
            Check(visible[^1] == result && unit.DisplayIndex == result.DisplayIndex - 1, "The rightmost column must follow a hidden column.");
            foreach (var column in visible) column.Width = new DataGridLength(520);
            SettleHeaderLayout(grid);
            scroll.ScrollToRightEnd();
            SettleHeaderLayout(grid);
            edge = HeaderEdge(grid, result, right: true);
            Check(scroll.ContentHorizontalOffset > 0 && Math.Abs(ViewportRight().X - edge.X) <= 2,
                $"The rightmost edge must be at the horizontally scrolled viewport boundary (edge={edge.X}, viewport={ViewportRight().X}).");
            ProbeResize(grid, "scrolled rightmost at the viewport edge", edge + new Vector(-2, 0), result, result, -24);

            var previous = visible[^2];
            ProbeResize(grid, "scrolled edge before a hidden column", HeaderEdge(grid, previous, right: true) + new Vector(-2, 0), previous, previous);
            ProbeResize(grid, "scrolled left edge after a hidden column", HeaderEdge(grid, result, right: false) + new Vector(2, 0), null, result);
        }
        finally { ClosePane(pane); }
    }

    internal static void FilteredAndClearedHeadersKeepRightEdgeOnly()
    {
        var pane = WithSettings(Run(Record("1") with { FamilyName = "Show" }, Record("2") with { FamilyName = "Hide" }), new(), _ => { });
        try
        {
            ShowPane(pane);
            var grid = Grid(pane);
            var family = grid.Columns.Single(column => column.SortMemberPath == "FamilyName");
            family.DisplayIndex = 1;
            var menu = OpenCellMenu(grid, "FamilyName");
            Toggle(menu, "Hide");
            Invoke(menu, "Anwenden");
            SettleHeaderLayout(grid);
            var clear = Button(pane, "Filter zurücksetzen");
            Check(clear.IsEnabled && grid.Items.Count == 1, "The column filter must be active.");
            ProbeResize(grid, "left edge of filtered header", HeaderEdge(grid, family, right: false) + new Vector(2, 0), null, family);
            clear.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            SettleHeaderLayout(grid);
            Check(!clear.IsEnabled && grid.Items.Count == 2, "The column filter must be cleared.");
            ProbeResize(grid, "left edge after clearing filter", HeaderEdge(grid, family, right: false) + new Vector(2, 0), null, family);
        }
        finally { ClosePane(pane); }
    }

    internal static void ThemedGridWithoutOptInKeepsBothResizeTargets()
    {
        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, ItemsSource = new[] { "row" } };
        var left = new DataGridTextColumn { Header = "Left", Width = new DataGridLength(100) };
        var right = new DataGridTextColumn { Header = "Right", Width = new DataGridLength(100) };
        grid.Columns.Add(left);
        grid.Columns.Add(right);
        var owner = new Window { Content = grid, Width = 400, Height = 250, ShowActivated = false, ShowInTaskbar = false };
        BIMassist.UI.Services.ThemeService.Apply(owner);
        try
        {
            owner.Show();
            SettleHeaderLayout(grid);
            ProbeResize(grid, "default themed grid's right edge", HeaderEdge(grid, left, right: true) + new Vector(-2, 0), left, left);
            var (thumb, header) = HeaderHitAt(grid, HeaderEdge(grid, right, right: false) + new Vector(2, 0));
            Check(thumb?.Name == "PART_LeftHeaderGripper" && header?.Column == right,
                "The default themed grid must retain its native left-edge thumb.");
            DragHeaderThumb(thumb!, 24);
            SettleHeaderLayout(grid);
            Check(left.ActualWidth == 148 && right.ActualWidth == 100,
                "In other grids the left-edge thumb must still resize the previous column.");
        }
        finally { owner.Close(); }
    }

    internal static void NativeHeaderGrippersPersistManualWidths()
    {
        var saved = new AvaQuantityViewSettings
        {
            Columns = [new("BgkTypeDescription", 0, true, 110), new("Result", 1, true, 170, true)],
            UsesIndependentColumnOrder = true
        };
        var run = Run(Record() with { BgkTypeDescription = "Eine Bauteilbeschreibung" });
        var changed = new List<AvaQuantityViewSettings>();
        var pane = WithSettings(run, saved, changed.Add);
        try
        {
            ShowPane(pane);
            var grid = Grid(pane);
            pane.UpdateLayout();
            foreach (var (column, index) in grid.Columns.OrderBy(column => column.DisplayIndex).Select((column, i) => (column, i)))
            {
                grid.ScrollIntoView(grid.Items[0], column);
                pane.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                pane.UpdateLayout();
                ProbeResize(grid, $"manual width for {column.Header}", HeaderEdge(grid, column, right: true) + new Vector(-2, 0),
                    column, column, 26);
                Check(changed.Count > 0 && changed[^1].Columns[index] is { ManuallySized: true } resized
                    && Math.Abs(resized.Width - column.ActualWidth) < 1,
                    $"Dragging {column.Header} must resize it and post its manual width.");
                Check(changed[^1].Columns.Count(setting => setting.ManuallySized) == Math.Max(2, index + 1),
                    $"Dragging {column.Header} must not turn untouched auto widths into manual widths.");
            }
            var manual = Capture(pane);
            var recalculated = Run(Record() with { BgkTypeDescription = new string('W', 250), Kurztext = new string('X', 80) });
            pane.SetRun(recalculated);
            Check(Capture(pane).Columns.SequenceEqual(manual.Columns), "Recalculation must retain manually dragged widths and order.");
            var decoded = AvaQuantityViewSettingsCodec.Deserialize(AvaQuantityViewSettingsCodec.Serialize(manual));
            var reopened = WithSettings(recalculated, decoded, _ => { });
            try
            {
                ShowPane(reopened);
                reopened.UpdateLayout();
                Check(Capture(reopened).Columns.SequenceEqual(manual.Columns), "Reopening must restore every width and the saved order, including Beschreibung.");
            }
            finally { ClosePane(reopened); }
        }
        finally { ClosePane(pane); }
        Console.WriteLine("PASS: native header resize on every quantity column, with manual widths retained on recalculation and reopen (real WPF).");
    }

    internal static void ActionDropdownsFitTheirEntries()
    {
        var pane = new AvaQuantityRunWindow(Run(Record()), [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => { });
        try
        {
            var menus = Descendants<Button>(pane).Select(button => button.ContextMenu).Where(menu => menu != null).Cast<ContextMenu>().ToArray();
            Check(menus.Length >= 4, "The quantity actions must expose their context menus.");
            var update = Descendants<Button>(pane).Single(button => Equals(button.Content, "Mengenermittlung ▾"));
            var updateHelp = update.ToolTip as string ?? "";
            Check(updateHelp.Contains("bei Revit-Auswahl nur diese Elemente", StringComparison.Ordinal)
                && updateHelp.Contains("sonst gilt der gewählte Ansichts-/Modellumfang", StringComparison.Ordinal)
                && updateHelp.Contains("Läufe nicht vermischt", StringComparison.Ordinal),
                "The quantity-action tooltip must distinguish selected, view-scoped and whole-model updates.");
            var invalid = menus.Where(menu => !double.IsPositiveInfinity(menu.MaxHeight)
                || ScrollViewer.GetVerticalScrollBarVisibility(menu) != ScrollBarVisibility.Hidden)
                .Select(menu => $"height={menu.MaxHeight}, scrollbar={ScrollViewer.GetVerticalScrollBarVisibility(menu)}").ToArray();
            Check(invalid.Length == 0, "Action dropdowns must size to their entries and keep the vertical scrollbar hidden: "
                + string.Join("; ", invalid));
        }
        finally { ClosePane(pane); }
    }

    internal static void MarksCurrentRevitSelection()
    {
        var records = new[] { Record("12") with { FamilyName = "Show", TypeName = "A" },
            Record("00012") with { FamilyName = "Show", TypeName = "A" },
            Record("12") with { FamilyName = "Hide", TypeName = "C" },
            Record("9007199254740993") with { FamilyName = "Hide", TypeName = "C" },
            Record("2") with { FamilyName = "Show", TypeName = "B" },
            Record("1") with { FamilyName = "Show", TypeName = "A" },
            Record("3") with { FamilyName = "Show", TypeName = "A", Unit = "" } }
            .Concat(Enumerable.Range(20, 200).Reverse().Select(id => Record(id.ToString()) with { FamilyName = "Show", TypeName = "A" }));
        var run = Run(records.ToArray());
        var requests = 0;
        var outbound = 0;
        var settings = new List<AvaQuantityViewSettings>();
        var window = new AvaQuantityRunWindow(run, [], (_, _) => outbound++, () => { }, () => { }, _ => { }, _ => { },
            postReadSelection: () => requests++, postSettings: settings.Add);
        try
        {
            ShowPane(window, atMinimumHeight: true);
            var button = Button(window, "Revit-Auswahl markieren");
            var grid = Grid(window);
            var unit = OpenCellMenu(grid, "Unit");
            Toggle(unit, "(Leer)");
            Invoke(unit, "Anwenden");
            var family = OpenCellMenu(grid, "FamilyName");
            Toggle(family, "Hide");
            Invoke(family, "Anwenden");
            Choose(window, "Familie und Typ");
            Invoke(OpenCellMenu(grid, "Result"), "Absteigend sortieren");
            var idColumn = grid.Columns.Single(column => Equals(column.Header, "Revit-ElementID"));
            var leadingMatches = grid.Items.Cast<object>().Where(item => Value(item, "RevitElementId") is "12" or "00012").ToArray();
            var farAway = grid.Items.Cast<object>().Single(item => Equals(Value(item, "RevitElementId"), "2"));
            grid.SelectedItem = farAway;
            grid.ScrollIntoView(farAway, idColumn);
            grid.UpdateLayout();
            Check(leadingMatches.All(item => !IsInGridViewport(grid, idColumn, item)), "The first matches must start outside the viewport.");
            Check(button.IsVisible && button.IsEnabled && requests == 0 && outbound == 0,
                "Selecting rows must not read or write Revit selection without an explicit click.");
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(requests == 1 && outbound == 0 && grid.SelectedItems.Count == 1,
                "The explicit click must post only a read request, without modifying table selection before the result.");
            window.MarkRevitSelection([12, 12, 9007199254740993L, 2, 999, 808, 999]);
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var selected = grid.SelectedItems.Cast<object>().Select(item => Value(item, "RevitElementId")).ToHashSet();
            Check(selected.SetEquals(["12", "00012", "2", "9007199254740993"]) && grid.SelectedItems.Count == 5 && outbound == 0,
                "The result must replace stale selection with every matching run row, including duplicates and previously hidden rows.");
            var ids = GridIds(grid);
            Check(ids[0] == "1" && ids[1..3].ToHashSet().SetEquals(["12", "00012"]) && ids[3] == "20"
                && ids[^3..].SequenceEqual(["2", "12", "9007199254740993"])
                && settings[^1].Sorts.SequenceEqual([new AvaQuantitySortSetting("RevitElementId", false)])
                && settings[^1].Grouping == "Familie und Typ" && window.GroupingDescriptionCount == 1,
                "Marking must sort numerically ascending within the preserved grouping and persist the normal ID sort.");
            Check(IsInGridViewport(grid, idColumn, grid.Items[1]) && !IsInGridViewport(grid, idColumn, farAway),
                "Marking must scroll to the first match in the displayed group order, not the lowest matched ID.");
            var status = Status(window);
            var clear = Button(window, "Filter zurücksetzen");
            var mixedStatus = status.Text;
            var owner = Window.GetWindow(window)!;
            var detailButton = Descendants<Button>(window).SingleOrDefault(item => item.Name == "QuantityMissingSelectionDetails");
            Check(detailButton is { IsVisible: true, IsEnabled: true } && !mixedStatus.Contains("808"),
                "Missing selection IDs must be available from a visible action, not embedded in the footer status.");
            void OpenDetails() => detailButton!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            OpenDetails();
            var detailWindow = owner.OwnedWindows.OfType<Window>().Single();
            var detail = Descendants<TextBox>(detailWindow).Single();
            Check(detail.Text.Split(Environment.NewLine).SequenceEqual(["808", "999"]),
                "The action must show exactly the distinct missing IDs for a mixed selection.");
            detailWindow.Close();
            Check(mixedStatus.Contains("5 Tabellenzeile(n) markiert") && mixedStatus.Contains("Tabellenfilter zurückgesetzt") && mixedStatus.EndsWith("Familie.")
                && mixedStatus.Contains("2 Revit-Element(e) ohne Datensatz") && !ids.Contains("3") && clear.IsEnabled,
                "A mixed selection must report the missing count from the complete run, disclose conflicting filters and retain compatible filters.");
            family = OpenCellMenu(grid, "FamilyName");
            Toggle(family, "Hide");
            Invoke(family, "Anwenden");
            window.MarkRevitSelection([9007199254740993L]);
            Check(grid.SelectedItems.Count == 1 && Equals(Value(grid.SelectedItems[0]!, "RevitElementId"), "9007199254740993")
                && status.Text.Contains("0 Revit-Element(e) ohne Datensatz") && !status.Text.Contains("ElementIDs:")
                && status.Text.Contains("Tabellenfilter zurückgesetzt"),
                "A conflicting filter must refresh the visible rows even when the numeric ID sort is already in place.");
            var beforeUnmatched = GridIds(grid);
            var heightBeforeMissing = grid.ActualHeight;
            var missing = Enumerable.Range(10000, 2000).Select(id => (long)id).Append(9007199254740994L).ToArray();
            window.MarkRevitSelection(missing.Reverse().Concat(missing.Take(2)).ToArray());
            window.UpdateLayout();
            var entirelyUnmatchedStatus = status.Text;
            Check(grid.SelectedItems.Count == 0 && clear.IsEnabled && GridIds(grid).SequenceEqual(beforeUnmatched)
                && entirelyUnmatchedStatus.Contains("0 Tabellenzeile(n) markiert. 2001 Revit-Element(e) ohne Datensatz")
                && !entirelyUnmatchedStatus.Contains("Tabellenfilter zurückgesetzt"),
                "An entirely unmatched selection must report the missing count, clear stale marks, and keep filters and row order.");
            Check(grid.ActualHeight >= heightBeforeMissing - 32 && !entirelyUnmatchedStatus.Contains("9007199254740994"),
                "A large missing selection must not consume the grouped table viewport.");
            window.ShowStatus("Status einer anderen Aktion");
            OpenDetails();
            OpenDetails();
            detailWindow = owner.OwnedWindows.OfType<Window>().Single();
            detail = Descendants<TextBox>(detailWindow).Single();
            detailWindow.UpdateLayout();
            Check(detail is { IsReadOnly: true, VerticalScrollBarVisibility: ScrollBarVisibility.Auto }
                && detail.Text.Split(Environment.NewLine).SequenceEqual(missing.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                && detail.ActualHeight < 600 && VisualDescendants<ScrollViewer>(detail).Any(scroll => scroll.ScrollableHeight > 0),
                "Unrelated status changes must leave every missing ID available in one bounded, scrollable detail window.");
            detail.SelectAll();
            Check(detail.SelectedText == detail.Text && ApplicationCommands.Copy.CanExecute(null, detail),
                "All IDs must be selectable and copyable with the native command.");
            window.MarkRevitSelection([]);
            Check(grid.SelectedItems.Count == 0 && status.Text.Contains("Keine Elemente in Revit ausgewählt") && outbound == 0
                && !detailWindow.IsVisible && !detailButton!.IsVisible,
                "An empty selection must clear the details and stale row marks without writing back to Revit.");
            window.MarkRevitSelection([999]);
            OpenDetails();
            var closingDetail = owner.OwnedWindows.OfType<Window>().Single();
            window.ClosePresentation();
            Check(!closingDetail.IsVisible, "Closing the pane must close its missing-ID details.");
        }
        finally { ClosePane(window); }
        Console.WriteLine("PASS: Revit-selection marking, exact missing IDs for mixed/unmatched selections, and filter/group/scroll behavior (real WPF).");
    }

    internal static void ColumnSearchOnlyHighlights()
    {
        var records = new[] { Record("0012") with { Kurztext = "Treffer B", TypeName = "B" },
            Record("00999") with { Kurztext = "Treffer A", TypeName = "A" },
            Record("00998") with { Kurztext = "Anderer Wert", TypeName = "A" },
            Record("00997") with { Kurztext = "Treffer ausgeschlossen", TypeName = "A" },
            Record("1") with { Kurztext = "Manuell", TypeName = "B" } }
            .Concat(Enumerable.Range(10, 160).Select(id => Record(id.ToString()) with { TypeName = "A" }));
        var settings = new List<AvaQuantityViewSettings>();
        var requests = new List<(IReadOnlyList<string> Ids, bool Isolate)>();
        AvaQuantityTable? exported = null;
        var pane = new AvaQuantityRunWindow(Run(records.ToArray()), [], (ids, isolate) => requests.Add((ids, isolate)),
            () => { }, () => { }, _ => { }, _ => { }, postSettings: settings.Add, postExcel: table => exported = table);
        try
        {
            var owner = ShowPane(pane, atMinimumHeight: true);
            owner.Width = pane.MinWidth + 18;
            var grid = Grid(pane);
            var idColumn = grid.Columns.Single(column => Equals(column.Header, "Revit-ElementID"));
            void Settle()
            {
                pane.UpdateLayout();
                pane.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
            Settle();
            var idSearch = SearchBox(pane, "Revit-ElementID");
            var textSearch = SearchBox(pane, "Kurztext");
            Button ClearButton(TextBox input) => VisualDescendants<Button>(VisualTreeHelper.GetParent(input))
                .SingleOrDefault(button => Equals(button.Content, "×")) ?? throw new Exception("A column search field needs its own clear button.");
            var clearId = ClearButton(idSearch);
            var clearText = ClearButton(textSearch);
            Check(!clearId.IsVisible && !clearText.IsVisible, "Empty search fields must not show a clear button.");
            Choose(pane, "Familie und Typ");
            var filter = OpenCellMenu(grid, "RevitElementId");
            Toggle(filter, "00997");
            Invoke(filter, "Anwenden");
            var header = ColumnHeader(grid, idColumn.SortMemberPath);
            var click = typeof(DataGridColumnHeader).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            click.Invoke(header, null);
            click.Invoke(header, null);
            Settle();
            var before = GridIds(grid);
            Check(before.Take(2).SequenceEqual(["00999", "00998"]) && before[^2..].SequenceEqual(["0012", "1"]) && !before.Contains("00997"),
                "Fixture must have separate sorted groups and an independent active cell filter.");
            var first = grid.Items[0];
            var andMiss = grid.Items[1];
            var lastMatch = grid.Items[^2];
            var manual = grid.Items[^1];
            var settingsCount = settings.Count;
            grid.SelectedItem = manual;
            grid.ScrollIntoView(lastMatch, idColumn);
            Settle();
            Check(!IsInGridViewport(grid, idColumn, first) && IsInGridViewport(grid, idColumn, lastMatch),
                "Fixture must start near the later group, with the first match outside the viewport.");

            idSearch.Text = "00"; // Only the literal displayed ID has the leading zeroes.
            textSearch.Text = "treffer";
            Settle();
            var clearTopLeft = clearId.TranslatePoint(new Point(), idSearch);
            var clearPoint = clearId.TranslatePoint(new Point(clearId.ActualWidth / 2, clearId.ActualHeight / 2), pane);
            var clearHit = pane.InputHitTest(clearPoint) as DependencyObject;
            while (clearHit is Visual && clearHit != clearId) clearHit = VisualTreeHelper.GetParent(clearHit);
            Check(clearId.IsVisible && clearText.IsVisible && ReferenceEquals(clearHit, clearId) && clearTopLeft.X > 0
                && clearTopLeft.X + clearId.ActualWidth <= idSearch.ActualWidth,
                "A nonempty field must show a clickable clear button inside its right edge.");
            bool Highlighted(object item) => VisualDescendants<DataGridRow>(grid)
                .Any(row => ReferenceEquals(row.Item, item) && Equals(row.BorderBrush, pane.FindResource("Brush.Warning")));
            Check(IsInGridViewport(grid, idColumn, first) && !IsInGridViewport(grid, idColumn, lastMatch),
                "Search must bring only the first matching row in the grouped and sorted viewport into view.");
            Check(Highlighted(first) && !Highlighted(andMiss), "Nonempty column searches must be combined with AND.");
            Check(GridIds(grid).SequenceEqual(before) && ReferenceEquals(grid.SelectedItem, manual) && grid.SelectedItems.Count == 1
                && settings.Count == settingsCount && requests.Count == 0 && Button(pane, "Filter zurücksetzen").IsEnabled,
                "Search must not change row order, selected rows, filters, settings, or Revit action scope.");
            InvokeMenu(Button(pane, "Tabellenzeilen ▾"), "Ausgewählte Zeilen in Revit selektieren");
            InvokeMenu(Button(pane, "X31 Menge ▾"), "Excel exportieren");
            Check(requests.Count == 1 && requests[0].Ids.SequenceEqual(["1"]) && !requests[0].Isolate,
                "Explicit Revit actions must still use only manual selection.");
            Check(exported != null && exported.Rows.Select(row => row[0]).SequenceEqual(before),
                "Excel must retain the full independently filtered and sorted view.");
            grid.ScrollIntoView(lastMatch, idColumn);
            Settle();
            Check(IsInGridViewport(grid, idColumn, lastMatch) && Highlighted(lastMatch) && !Highlighted(manual),
                "Later matches must become highlighted on manual scrolling without yanking the viewport back.");
            clearId.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Settle();
            Check(idSearch.Text == "" && !clearId.IsVisible && textSearch.Text == "treffer" && clearText.IsVisible,
                "Clicking the cross must clear only its own field and hide its own button.");
            clearText.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Settle();
            Check(!Highlighted(lastMatch) && ReferenceEquals(grid.SelectedItem, manual) && GridIds(grid).SequenceEqual(before),
                "Clearing search must remove the visual marks only.");
        }
        finally { ClosePane(pane); }
        Console.WriteLine("PASS: highlight-only column search follows grouped/sorted viewport, AND, filters, selection and export.");
    }

    internal static void ColumnSearchTracksNativeHeaders()
    {
        var records = Enumerable.Range(1, 150).Select(id => Record(id.ToString(), id == 1 ? 3.123456m : id)
            with { Kurztext = id == 1 ? "Genaue Menge" : "Andere Menge", BgkTypeDescription = "Beschreibung " + new string('W', 94) });
        var pane = new AvaQuantityRunWindow(Run(records.ToArray()), [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => { },
            settings: new AvaQuantityViewSettings { Grouping = "" });
        pane.Language = System.Windows.Markup.XmlLanguage.GetLanguage("de-DE");
        try
        {
            var owner = ShowPane(pane, atMinimumHeight: true);
            owner.Width = pane.MinWidth + 18;
            var grid = Grid(pane);
            void Settle()
            {
                pane.UpdateLayout();
                pane.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
            Settle();
            var scroll = VisualDescendants<ScrollViewer>(grid).First();
            var result = grid.Columns.Single(column => Equals(column.Header, "Ergebnis"));
            var resultSearch = SearchBox(pane, "Ergebnis");
            var unit = grid.Columns.Single(column => Equals(column.Header, "Einheit"));
            var unitSearch = SearchBox(pane, "Einheit");
            var originalHeader = ColumnHeader(grid, result.SortMemberPath);
            var originalSlot = (FrameworkElement)VisualTreeHelper.GetParent(resultSearch);
            var strip = (FrameworkElement)VisualTreeHelper.GetParent(originalSlot);
            var laidOut = VisualDescendants<TextBox>(strip).ToArray();
            Check(laidOut.Length == grid.Columns.Count && laidOut.All(input => ReferenceEquals(input.Style, pane.FindResource("Ui.TextBox"))),
                "Each column must use a real themed TextBox in the search strip.");
            AssertAligned(originalHeader, resultSearch);
            var dataViewport = VisualDescendants<ScrollContentPresenter>(scroll).First();
            Check(strip.ActualHeight <= 34 && dataViewport.ActualHeight >= 4 * (double)pane.FindResource("Size.Row") && scroll.ScrollableHeight > 0,
                $"At minimum dimensions the search strip must be compact and leave data space (strip={strip.ActualHeight}, viewport={dataViewport.ActualHeight}).");

            result.DisplayIndex = 0;
            Settle();
            var resultHeader = ColumnHeader(grid, result.SortMemberPath);
            AssertAligned(resultHeader, resultSearch);
            var thumb = (Thumb)resultHeader.Template.FindName("PART_RightHeaderGripper", resultHeader);
            var gripperCentre = thumb.TranslatePoint(new Point(thumb.ActualWidth / 2, thumb.ActualHeight / 2), pane);
            var hit = pane.InputHitTest(gripperCentre) as DependencyObject;
            while (hit is Visual && hit != thumb) hit = VisualTreeHelper.GetParent(hit);
            Check(ReferenceEquals(thumb, hit), "The search strip must not cover the native header resize target.");
            var oldWidth = resultSearch.ActualWidth;

            thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            thumb.RaiseEvent(new DragDeltaEventArgs(43, 0) { RoutedEvent = Thumb.DragDeltaEvent });
            thumb.RaiseEvent(new DragCompletedEventArgs(43, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
            Settle();
            AssertAligned(resultHeader, resultSearch);
            Check(Math.Abs(resultSearch.ActualWidth - oldWidth - 43) < 1, "A real gripper drag must resize the corresponding search field.");

            var first = grid.Items[0];
            var displayedResult = ((TextBlock)result.GetCellContent(first)).Text;

            Check(displayedResult == "3,123", "Fixture must display a localized, rounded result.");
            bool FirstHighlighted() => VisualDescendants<DataGridRow>(grid).Any(row => ReferenceEquals(row.Item, first)
                && Equals(row.BorderBrush, pane.FindResource("Brush.Warning")));
            resultSearch.Text = "3,123456";
            Settle();
            Check(!FirstHighlighted(), "Undisplayed precision must not be searchable.");
            resultSearch.Text = displayedResult;
            Settle();
            Check(FirstHighlighted(), "Search must match the exact rounded display with its decimal separator.");

            var resultMenu = grid.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Ergebnis"));

            resultMenu.IsChecked = false;
            resultMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Settle();
            Check(!resultSearch.IsVisible && !FirstHighlighted(), "Hiding a column must hide its input and suspend its criterion.");
            AssertAligned(ColumnHeader(grid, unit.SortMemberPath), unitSearch);
            resultMenu.IsChecked = true;
            resultMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Settle();
            Check(resultSearch.IsVisible && resultSearch.Text == displayedResult && FirstHighlighted(),
                "Showing the column again must retain its search text and restore matching marks.");

            unitSearch.Text = "m";
            resultHeader = ColumnHeader(grid, result.SortMemberPath);
            thumb = (Thumb)resultHeader.Template.FindName("PART_RightHeaderGripper", resultHeader);
            thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            thumb.RaiseEvent(new DragDeltaEventArgs(-500, 0) { RoutedEvent = Thumb.DragDeltaEvent });
            thumb.RaiseEvent(new DragCompletedEventArgs(-500, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
            AssertAligned(ColumnHeader(grid, result.SortMemberPath), resultSearch);
            var clear = VisualDescendants<Button>(originalSlot).Single(button => Equals(button.Content, "×"));
            var clearEdge = clear.TranslatePoint(new Point(), resultSearch).X;
            var textLeft = resultSearch.GetRectFromCharacterIndex(0, false).Left;
            var textRight = resultSearch.GetRectFromCharacterIndex(displayedResult.Length - 1, true).Right;
            var clearPoint = clear.TranslatePoint(new Point(clear.ActualWidth / 2, clear.ActualHeight / 2), pane);
            var clearHit = pane.InputHitTest(clearPoint) as DependencyObject;
            while (clearHit is Visual && clearHit != clear) clearHit = VisualTreeHelper.GetParent(clearHit);
            Check(textLeft >= 0 && textRight > textLeft && textRight < clearEdge && clearEdge + clear.ActualWidth <= resultSearch.ActualWidth
                && ReferenceEquals(clearHit, clear) && FirstHighlighted(), "At minimum column width, the typed value and the clear button must both fit.");
            clear.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Settle();
            Check(resultSearch.Text.Length == 0 && !clear.IsVisible && unitSearch.Text == "m" && FirstHighlighted(),
                "The narrow field's clear button must clear only its own criterion.");

            var description = grid.Columns.Single(column => Equals(column.Header, "Beschreibung"));
            // Use the native horizontal scrollbar path: ScrollIntoView(item, column) tries
            // to reveal the whole column, which is not possible for this oversized header.
            scroll.ScrollToRightEnd();
            Settle();
            var descriptionHeader = VisualDescendants<DataGridColumnHeader>(grid).Single(header => header.Column == description);
            AssertAligned(descriptionHeader, SearchBox(pane, "Beschreibung"));
            var headers = VisualDescendants<DataGridColumnHeadersPresenter>(grid).Single();
            var dx = headers.TranslatePoint(new Point(), strip).X;
            var clip = strip.Clip.Bounds;
            Check(scroll.ContentHorizontalOffset > 0 && Math.Abs(clip.Left - dx) <= 1
                && Math.Abs(clip.Width - headers.ActualWidth) <= 1, "Far search fields must scroll with the headers and clip to their viewport.");

            var descriptionSearch = SearchBox(pane, "Beschreibung");
            var descriptionClear = VisualDescendants<Button>(VisualTreeHelper.GetParent(descriptionSearch))
                .Single(button => Equals(button.Content, "×"));
            descriptionSearch.Text = "Beschreibung";
            Settle();
            var rightEnd = scroll.ContentHorizontalOffset;
            var shift = Math.Min(120, (descriptionSearch.ActualWidth - clip.Width) / 2);
            Check(shift > 30, "Fixture must have a description field wider than the viewport.");
            foreach (var offset in new[] { rightEnd - shift, rightEnd - shift / 2, rightEnd })
            {
                scroll.ScrollToHorizontalOffset(offset);
                Settle();
                var inputLeft = descriptionSearch.TranslatePoint(new Point(), strip).X;
                var inputRight = inputLeft + descriptionSearch.ActualWidth;
                var buttonLeft = descriptionClear.TranslatePoint(new Point(), strip).X;
                var buttonRight = buttonLeft + descriptionClear.ActualWidth;
                if (offset < rightEnd) Check(inputRight > clip.Right + 1, "The description field's right edge must be clipped.");
                var clearCenter = descriptionClear.TranslatePoint(new Point(descriptionClear.ActualWidth / 2, descriptionClear.ActualHeight / 2), pane);
                var descriptionHit = pane.InputHitTest(clearCenter) as DependencyObject;
                while (descriptionHit is Visual && descriptionHit != descriptionClear) descriptionHit = VisualTreeHelper.GetParent(descriptionHit);
                Check(buttonLeft >= Math.Max(clip.Left, inputLeft) && buttonRight <= Math.Min(clip.Right, inputRight)
                    && ReferenceEquals(descriptionHit, descriptionClear), "The clear button of an oversized column must follow its visible right edge.");
            }
            scroll.ScrollToHorizontalOffset(rightEnd - shift);
            Settle();
            descriptionClear.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Settle();
            Check(descriptionSearch.Text.Length == 0 && !descriptionClear.IsVisible && unitSearch.Text == "m",
                "Clearing a clipped field must still leave the other criterion untouched.");

            void AssertAligned(DataGridColumnHeader header, TextBox input)
            {
                Settle();
                var headerOrigin = header.TranslatePoint(new Point(), pane);
                var inputOrigin = input.TranslatePoint(new Point(), pane);
                Check(input.IsVisible && Math.Abs(inputOrigin.X - headerOrigin.X - 1) <= 1
                    && Math.Abs(input.ActualWidth - header.ActualWidth + 2) <= 1
                    && inputOrigin.Y + input.ActualHeight <= headerOrigin.Y,
                    $"{header.Content} search must occupy its real column above the header (input x/width {inputOrigin.X}/{input.ActualWidth}, header {headerOrigin.X}/{header.ActualWidth}).");
            }
        }
        finally { ClosePane(pane); }
        Console.WriteLine("PASS: native styled, clipped column inputs track header scroll, drag resize, reorder and visibility at minimum size; localized display text is searchable.");
    }

    internal static void NarrowColumnsWrapAndGrowRows()
    {
        const string description = "Beschreibung mit mehreren Wörtern und einem SehrLangemZusammengesetztemBegriff";
        const string shortText = "Kurzer Text, der in einem schmalen Feld trotzdem umbricht";
        var pane = new AvaQuantityRunWindow(Run(Record("1") with { Kurztext = shortText, BgkTypeDescription = description },
            Record("2") with { Kurztext = "Kurz", BgkTypeDescription = "Kurz" }), [], (_, _) => { },
            () => { }, () => { }, _ => { }, _ => { }, settings: new AvaQuantityViewSettings { Grouping = "" });
        try
        {
            ShowPane(pane);
            var grid = Grid(pane);
            var descriptions = grid.Columns.Single(column => Equals(column.Header, "Beschreibung"));
            var shortTexts = grid.Columns.Single(column => Equals(column.Header, "Kurztext"));
            descriptions.DisplayIndex = 0;
            shortTexts.DisplayIndex = 1;
            var first = grid.Items[0];
            var second = grid.Items[1];
            void Settle()
            {
                grid.ScrollIntoView(first);
                pane.UpdateLayout();
                pane.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                pane.UpdateLayout();
            }
            double Height(object item) => ((DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(item)).ActualHeight;
            descriptions.Width = shortTexts.Width = new DataGridLength(540);
            Settle();
            var wideHeight = Height(first);
            Check(Math.Abs(wideHeight - Height(second)) <= 1, "Wide columns must fit both rows on one line.");
            descriptions.Width = new DataGridLength(105);
            Settle();
            Check(Height(first) > wideHeight + 10 && Math.Abs(Height(second) - wideHeight) <= 1
                && ((TextBlock)descriptions.GetCellContent(first)).Text == description,
                "A narrow description must wrap all of its text and grow only the affected row.");
            descriptions.Width = new DataGridLength(540);
            shortTexts.Width = new DataGridLength(105);
            Settle();
            Check(Height(first) > wideHeight + 10 && ((TextBlock)shortTexts.GetCellContent(first)).Text == shortText,
                "Other text cells must also grow the row when their column narrows.");
            shortTexts.Width = new DataGridLength(540);
            Settle();
            Check(Math.Abs(Height(first) - wideHeight) <= 1, "The row must shrink again when the text fits.");
        }
        finally { ClosePane(pane); }
        Console.WriteLine("PASS: native row layout grows and shrinks with wrapped quantity-cell text.");
    }

    private static TextBox SearchBox(AvaQuantityRunWindow pane, string header) => VisualDescendants<TextBox>(pane)
        .SingleOrDefault(input => System.Windows.Automation.AutomationProperties.GetName(input) == $"{header} durchsuchen")
        ?? throw new Exception($"Missing separate column search input for {header}.");

    private static bool IsInGridViewport(DataGrid grid, DataGridColumn column, object item)
    {
        var content = column.GetCellContent(item);
        if (content is not { IsVisible: true }) return false;
        var viewport = VisualDescendants<ScrollContentPresenter>(grid).First();
        var y = content.TranslatePoint(new Point(0, content.ActualHeight / 2), viewport).Y;
        return y >= 0 && y <= viewport.ActualHeight;
    }

    private static AvaQuantityRunWindow WithSettings(AvaQuantityRun run, AvaQuantityViewSettings settings,
        Action<AvaQuantityViewSettings> changed, Action<bool>? missing = null, Action<AvaQuantityTable>? excel = null)
        => new(run, [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => { },
            settings: settings, postSettings: changed, postMissing: missing, postExcel: excel);

    internal static void SettingsRoundTripAndRefresh()
    {
        var custom = new AvaQuantityViewSettings
        {
            // Partial saved layouts retain their exact columns; all new columns append independently.
            Columns = [new("Result", 0, true, 177), new("RevitElementId", 1, false, 123), new("Unit", 2, true, 75)],
            Sorts = [new("Result", true), new("Ordinal", false)],
            Grouping = "Gewerk (Typ)", VisibleOnly = true
        };
        var changes = new List<AvaQuantityViewSettings>();
        var run = Run(Record());
        var window = WithSettings(run, custom, changes.Add);
        AvaQuantityViewSettings captured;
        var beforeClose = -1;
        try
        {
            Check(changes.Count == 0, "Restore and initialization must not post settings changes.");
            var grid = Grid(window);
            var result = grid.Columns.Single(column => column.SortMemberPath == "Result");
            var id = grid.Columns.Single(column => column.SortMemberPath == "RevitElementIdNumber");
            var formulaValues = grid.Columns.Single(column => column.SortMemberPath == "FormulaWithValues");
            var ep = grid.Columns.Single(column => Equals(column.Header, "EP"));
            var gp = grid.Columns.Single(column => Equals(column.Header, "GP"));
            var unit = grid.Columns.Single(column => column.SortMemberPath == "Unit");
            Check(result.DisplayIndex == 0 && id.DisplayIndex == 1 && unit.DisplayIndex == 2
                && formulaValues.DisplayIndex == 6 && ep.DisplayIndex == 7 && gp.DisplayIndex == 8
                && result.Width.Value == 177 && id.Visibility == Visibility.Collapsed,
                $"Restore must apply stable column keys, visibility, display order, and widths (result={result.DisplayIndex}/{result.Width.Value}, id={id.DisplayIndex}/{id.Visibility}, unit={unit.DisplayIndex}, ep={ep.DisplayIndex}, gp={gp.DisplayIndex}, formula={formulaValues.DisplayIndex}).");
            captured = Capture(window);
            Check(captured.Sorts.SequenceEqual(custom.Sorts) && captured.Grouping == custom.Grouping && captured.VisibleOnly,
                "Capture must retain all sort keys/directions, grouping and view scope.");
            Check(grid.Items.SortDescriptions.Count == 2 && result.SortDirection == System.ComponentModel.ListSortDirection.Descending,
                "Sort restoration must affect the actual collection view and sort glyph.");
            result.Width = 201;
            Check(changes.Count > 0 && changes[^1].Columns.Single(column => column.Key == "Result").Width == 201,
                "Resizing a column must post the current settings.");
            id.Visibility = Visibility.Visible;
            Check(changes[^1].Columns.Single(column => column.Key == "RevitElementId").Visible, "Column visibility changes must post settings.");
            id.DisplayIndex = 0;
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Check(changes[^1].Columns.Single(column => column.Key == "RevitElementId").DisplayIndex == 0, "Column order changes must post settings.");
            grid.Items.SortDescriptions.Clear();
            grid.Items.SortDescriptions.Add(new("Ordinal", System.ComponentModel.ListSortDirection.Ascending));
            Check(changes[^1].Sorts.SequenceEqual([new AvaQuantitySortSetting("Ordinal", false)]), "Sort changes must post settings.");
            var before = Capture(window);
            var count = changes.Count;
            window.SetRun(run with { Records = [Record("17", 8m)] });
            captured = Capture(window);
            Check(captured.Columns.Select(column => (column.Key, column.DisplayIndex, column.Visible))
                    .SequenceEqual(before.Columns.Select(column => (column.Key, column.DisplayIndex, column.Visible)))
                && captured.Sorts.SequenceEqual(before.Sorts)
                && captured.Grouping == before.Grouping && captured.VisibleOnly,
                "SetRun must preserve column order/visibility, sorting, grouping and view scope while refitting widths to the new records.");
            Check(changes.Count == count, "SetRun must suppress transient restore notifications.");
            window.SetRun(run with { Records = [Record() with { GroupingValues = new Dictionary<string, string>(), GroupingParameter = "", GroupingValue = "" }] });
            Check(Capture(window).Grouping == "" && Equals(Value(grid.Items[0], "GroupingValue"), ""),
                "A parameter absent from the refreshed snapshot must fall back to no grouping, never reuse stale values.");
            window.SetRun(run);
            Check(Capture(window).Grouping == "", "An explicitly selected/fallback none must stay none on later refresh.");
            captured = Capture(window);
            beforeClose = changes.Count;
        }
        finally { ClosePane(window); }
        window.ClosePresentation();
        Grid(window).Columns.Single(column => column.SortMemberPath == "Result").Width = 240;
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Check(changes.Count == beforeClose,
            "The host captures final settings; final pane cleanup must not post settings or retain active observers.");
        var reopened = WithSettings(run, captured, _ => { });
        try
        {
            var restored = Capture(reopened);
            Check(restored.Columns.SequenceEqual(captured.Columns) && restored.Sorts.SequenceEqual(captured.Sorts)
                && restored.Grouping == "" && restored.VisibleOnly,
                "Reopening must restore all captured settings, including an explicit no-grouping choice.");
        }
        finally { ClosePane(reopened); }
        Console.WriteLine("PASS: settings restore/capture, change callbacks, close/reopen, and refresh retention (real WPF).");
    }

    internal static void CloseCapturesSettledColumnOrder()
    {
        foreach (var scenario in new[] { "reordered", "unchanged", "restored" })
        {
            var changes = new List<AvaQuantityViewSettings>();
            var pane = WithSettings(Run(Record()), new(), changes.Add);
            try
            {
                ShowPane(pane); pane.UpdateLayout();
                pane.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var result = Grid(pane).Columns.Single(column => column.SortMemberPath == "Result");
                var originalIndex = result.DisplayIndex;
                if (scenario != "unchanged") result.DisplayIndex = 0;
                if (scenario == "restored") result.DisplayIndex = originalIndex;
                // Deliberately do not pump the dispatcher before closing/replacing the pane.
                Check(changes.Count == 0, $"{scenario}: Only settled column changes should be posted.");
                ClosePane(pane);
                pane.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Check(changes.Count == (scenario == "reordered" ? 1 : 0),
                    $"{scenario}: Closing must capture an actual, not-yet-dispatched column change exactly once (got {changes.Count}).");
                if (scenario == "reordered")
                    Check(changes[0].Columns.Select(c => c.Key).SequenceEqual(Capture(pane).Columns.Select(c => c.Key))
                        && changes[0].Columns[0].Key == "Result", "The old pane must post the whole settled order, not an intermediate index.");
            }
            finally { ClosePane(pane); }
        }
        Console.WriteLine("PASS: settled column order is posted synchronously on close only when preferences changed (real WPF).");
    }

    internal static void SortByHeader()
    {
        var changes = new List<AvaQuantityViewSettings>();
        var source = Run(Record("10", 2m), Record("2", 10m), Record("1", 1m));
        var window = WithSettings(source, new() { Grouping = "" }, changes.Add);
        try
        {
            ShowPane(window); window.UpdateLayout();
            var grid = Grid(window);
            void Click(string property)
            {
                var header = VisualDescendants<DataGridColumnHeader>(grid)
                    .Single(h => (h.Column as DataGridTextColumn)?.Binding is System.Windows.Data.Binding binding && binding.Path.Path == property);
                typeof(System.Windows.Controls.Primitives.DataGridColumnHeader)
                    .GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(header, null);
            }
            string[] Ids() => grid.Items.Cast<object>().Select(item => (string)Value(item, "RevitElementId")!).ToArray();
            Click("Result");
            Check(Ids().SequenceEqual(["1", "10", "2"]), "Clicking Ergebnis must sort numerically ascending.");
            Click("Result");
            Check(Ids().SequenceEqual(["2", "10", "1"]), "Second click must reverse numeric order.");
            Choose(window, "Familie und Typ");
            Click("RevitElementId");
            Check(Ids().SequenceEqual(["1", "2", "10"]), "Clicking Revit-ElementID must sort numerically even when grouped.");
            Check(changes[^1].Sorts.SequenceEqual([new AvaQuantitySortSetting("RevitElementId", false)]), "Header sorting must persist the stable sort key.");
        }
        finally { ClosePane(window); }
        Console.WriteLine("PASS: actual DataGrid header sorts numeric values in both directions and with grouping.");
    }

    internal static void SingleActionRowAndMissingCallbacks()
    {
        bool? missing = null;
        var changes = new List<AvaQuantityViewSettings>();
        var window = WithSettings(Run(Record()), new(), changes.Add, isolate => missing = isolate);
        try
        {
            var toolbars = Toolbars(window).OrderBy(System.Windows.Controls.Grid.GetRow).ToArray();
            Check(toolbars.Length == 1, "Calculation, model and export actions must share one row.");
            var runOptions = RunOptions(window);
            Check(runOptions.Orientation == Orientation.Horizontal
                && runOptions.Children.OfType<TextBlock>().Any(text => text.Text == "Gruppierung:")
                && runOptions.Children.OfType<CheckBox>().Single().Content?.ToString() == "Nur sichtbare Elemente",
                "Grouping and visible-only scope must remain together in the heading options row.");
            Check(toolbars[0].Children.OfType<Button>().Select(button => button.Content?.ToString())
                .SequenceEqual(["Mengenermittlung ▾", "Tabellenzeilen ▾", "Revit-Auswahl markieren",
                    "Fehlende Elemente ▾", "Nicht geprüfte Elemente ▾", "X31 Menge ▾", "X82 LV ▾"]),
                "Only the seven requested actions must appear, in order, without bulk review buttons.");
            var x31 = Button(window, "X31 Menge ▾");
            Check(MenuLabels(x31).SequenceEqual(["Menge exportieren", "X31 betrachten", "Excel exportieren"])
                && !((MenuItem)x31.ContextMenu.Items[2]).IsEnabled, "Excel must be the third X31 action and be disabled without an Excel callback.");
            Check(missing == null, "Initialization must not post missing actions.");
            var missingButton = Button(window, "Fehlende Elemente ▾");
            Check(MenuLabels(missingButton).SequenceEqual(["Fehlende Elemente isolieren", "Fehlende Elemente selektieren"]),
                "Missing-element dropdown must list isolate first and select second.");
            InvokeMenu(missingButton, "Fehlende Elemente isolieren");
            Check(missing == true, "Missing isolate must post true independently of row selection.");
            InvokeMenu(missingButton, "Fehlende Elemente selektieren");
            Check(missing == false, "Missing select must post false without any row selection.");
            Check(missingButton.ToolTip is string missingHelp && missingHelp.Contains("aktiven Ansicht") && missingHelp.Contains("im aktuellen Lauf nicht enthalten")
                && Button(window, "Nicht geprüfte Elemente ▾").ToolTip is string unreviewedHelp
                && unreviewedHelp.Contains("aktiven Ansicht") && unreviewedHelp.Contains("im aktuellen Lauf enthalten")
                && unreviewedHelp.Contains("noch nicht als geprüft markiert"),
                "Tooltips must distinguish missing elements outside the run from unreviewed ones in the run, both scoped to the active view.");
            Check(!VisualDescendants<TextBlock>(window).Any(text => text.IsVisible && text.Text == "Mengenermittlung"),
                "The tab already identifies the register; do not repeat its heading inside the result pane.");
            Check(((Grid)window.Content).Margin == new Thickness(8) && RunOptions(window).Margin.Bottom <= 2,
                "The register header should use compact vertical spacing.");
            Choose(window, "OZ");
            Check(changes[^1].Grouping == "OZ", "Grouping choices must post current settings.");
            var visible = runOptions.Children.OfType<CheckBox>().Single();
            visible.IsChecked = true;
            Check(changes[^1].VisibleOnly, "Visible-only changes must post settings.");
        }
        finally { ClosePane(window); }
        var runScope = new AvaQuantityRunWindow(Run(Record()) with { VisibleOnly = true }, [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => { });
        try { Check(Capture(runScope).VisibleOnly, "Without saved view settings the checkbox must use the run's captured VisibleOnly scope."); }
        finally { ClosePane(runScope); }
        var savedScope = WithSettings(Run(Record()) with { VisibleOnly = true }, new() { VisibleOnly = false }, _ => { });
        try { Check(!Capture(savedScope).VisibleOnly, "Stored view settings must override run scope, including an explicit false."); }
        finally { ClosePane(savedScope); }
        int updates = 0, recalculations = 0;
        var excluded = new List<bool>();
        var uncomputed = new List<bool>();
        var freshPane = new AvaQuantityRunWindow(null, [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => recalculations++,
            postUpdate: _ => updates++, postExcluded: excluded.Add, postUncomputedIsolation: uncomputed.Add);
        try
        {
            freshPane.Measure(new Size(freshPane.MinWidth, 700));
            freshPane.Arrange(new Rect(0, 0, freshPane.MinWidth, 700));
            freshPane.UpdateLayout();
            var run = Button(freshPane, "Mengenermittlung ▾");
            var excludedButton = Button(freshPane, "Ausgeschlossene Elemente ▾");
            var uncomputedButton = Button(freshPane, "Nicht geprüfte Elemente ▾");
            Check(run.IsEnabled && excludedButton.IsEnabled && !uncomputedButton.IsEnabled && updates == 0 && recalculations == 0 && excluded.Count == 0,
                "Recalculation and exclusion review are available without a saved run; unreviewed items require one.");
            var row = Toolbars(freshPane).Single();
            var bounds = row.Children.OfType<Button>().Select(button => new Rect(button.TranslatePoint(new Point(), freshPane), button.RenderSize)).ToArray();
            Check(bounds.All(button => button.Width > 0 && button.Right <= freshPane.ActualWidth - 12 && button.Top == bounds[0].Top)
                && bounds.Zip(bounds.Skip(1), (left, right) => left.Right <= right.Left).All(fits => fits),
                "All seven rendered toolbar buttons must fit on one row at the pane minimum width without overlap or clipping.");
            Check(MenuLabels(run).SequenceEqual(["Neu berechnen", "Mengen aktualisieren"])
                && MenuLabels(excludedButton).SequenceEqual(["Ausgeschlossene Elemente isolieren", "Ausgeschlossene Elemente selektieren"])
                && MenuLabels(uncomputedButton).SequenceEqual(["Nicht geprüfte Elemente isolieren", "Nicht geprüfte Elemente selektieren"]),
                "Calculation and review dropdowns must expose the requested actions in order.");
            InvokeMenu(run, "Neu berechnen"); InvokeMenu(run, "Mengen aktualisieren");
            InvokeMenu(excludedButton, "Ausgeschlossene Elemente isolieren");
            InvokeMenu(excludedButton, "Ausgeschlossene Elemente selektieren");
            Check(recalculations == 1 && updates == 1 && excluded.SequenceEqual([true, false]) && uncomputed.Count == 0,
                "Available dropdown choices must post distinct callbacks with their isolate/select intent.");
        }
        finally { ClosePane(freshPane); }
        Console.WriteLine("PASS: single ordered toolbar row, action dropdown callbacks, scope defaults, and settings controls (real WPF).");
    }

    internal static void RegisterUsesVerticalSpaceForTheRunTable()
    {
        var pane = new AvaQuantityRunWindow(Run(Record()), [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => { });
        var owner = ShowPane(pane, atMinimumHeight: true);
        try
        {
            owner.UpdateLayout();
            Check(!VisualDescendants<TextBlock>(pane).Any(text => text.IsVisible && text.Text == "Mengenermittlung"),
                "The duplicate in-register Mengenermittlung heading must be removed.");
            var title = VisualDescendants<TextBlock>(pane).Single(text => text.Name == "QuantityFinancialTotals");
            var net = VisualDescendants<TextBlock>(pane).Single(text => text.Name == "QuantityNetAmount");
            Check(ReferenceEquals(LogicalTreeHelper.GetParent(title), LogicalTreeHelper.GetParent(net)),
                "The cost label and amounts must share a line instead of spending a separate row.");
            Check(Grid(pane).ActualHeight >= 250,
                $"Compact metadata and footer must reserve vertical space for the result table; grid={Grid(pane).ActualHeight}.");
            Check(Status(pane).Text.Contains("Zelle rechtsklicken", StringComparison.Ordinal),
                "The compact footer must retain the essential filter/sort instruction.");
        }
        finally { ClosePane(pane); }
    }

    internal static void ExcelCapturesCurrentPresentation()
    {
        var records = new[]
        {
            Record("00012", 3.123456m) with { Ordinal = "A" },
            Record("00013", 2.987654m) with { Ordinal = "B", BimassistId = "B0000002" },
            Record("00014", 1.99999m) with { Ordinal = "A", BimassistId = "B0000003" }
        };
        AvaQuantityTable? exported = null;
        var window = WithSettings(Run(records), new() { Grouping = "OZ", Sorts = [new("Result", true)] }, _ => { }, excel: table => exported = table);
        try
        {
            var grid = Grid(window);
            foreach (var column in grid.Columns) column.Visibility = Visibility.Collapsed;
            var id = grid.Columns.Single(column => column.Header?.ToString() == "Revit-ElementID");
            var result = grid.Columns.Single(column => column.SortMemberPath == "Result");
            var groupingValue = grid.Columns.Single(column => column.SortMemberPath == "GroupingValue");
            result.Visibility = id.Visibility = groupingValue.Visibility = Visibility.Visible;
            groupingValue.DisplayIndex = 0;
            grid.Columns.Single(column => column.SortMemberPath == "FormulaWithValues").DisplayIndex = 1;
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            id.DisplayIndex = 4;
            result.Width = 185;
            InvokeMenu(Button(window, "X31 Menge ▾"), "Excel exportieren");
            var expectedColumns = grid.Columns.OrderBy(column => column.DisplayIndex).Where(column => column.Visibility == Visibility.Visible)
                .Select(column => column.SortMemberPath == "RevitElementIdNumber" ? "RevitElementId" : column.SortMemberPath).ToArray();
            Check(exported != null && exported.Columns.Select(column => column.Key).SequenceEqual(expectedColumns)
                && new[] { "Bgk", "BgkTypeNumber", "BgkTypeDescription" }.All(key => expectedColumns.Contains(key)),
                "Excel must follow the actual visible column order and retain required catalog columns.");
            var resultIndex = exported!.Columns.ToList().FindIndex(column => column.Key == "Result");
            var idIndex = exported.Columns.ToList().FindIndex(column => column.Key == "RevitElementId");
            Check(resultIndex >= 0 && exported.Columns[resultIndex].Header == "Ergebnis" && exported.Columns[resultIndex].Width == 185,
                "Excel must keep current headers and display widths.");
            var groupedIds = grid.Items.Groups!.Cast<System.Windows.Data.CollectionViewGroup>().SelectMany(group => group.Items)
                .Select(row => Value(row, "RevitElementId")).ToArray();
            Check(exported.Rows.Select(row => row[idIndex]).SequenceEqual(groupedIds)
                && exported.Rows.Select(row => row[idIndex]).SequenceEqual(["00012", "00014", "00013"]),
                "Excel must use the actual sorted/grouped leaf-row order, not the original records.");
            Check(exported.Rows.Select(row => row[resultIndex]).SequenceEqual([3.123m, 2m, 2.988m]),
                "Excel results must be rounded numeric decimals with no more than three places.");
            Check(exported.Rows.All(row => row[idIndex] is string) && records[0].Result == 3.123456m,
                "The table must pass exact source ID text to the XLSX writer and not mutate the full stored result.");
            Choose(window, "Keine Gruppierung");
            grid.Items.SortDescriptions.Clear();
            grid.Items.SortDescriptions.Add(new("Result", System.ComponentModel.ListSortDirection.Ascending));
            InvokeMenu(Button(window, "X31 Menge ▾"), "Excel exportieren");
            Check(exported.Rows.Select(row => row[idIndex]).SequenceEqual(["00014", "00013", "00012"])
                && exported.Rows.All(row => Equals(row[exported.Columns.ToList().FindIndex(column => column.Key == "GroupingValue")], "")),
                "Each export must recapture current sorting and grouping, not reuse a stale table.");
        }
        finally { ClosePane(window); }
        Console.WriteLine("PASS: Excel visible columns/order/widths, live sorted/grouped rows, numeric quantities, and exact ID payloads (real WPF).");
        FilterCurrentPresentation();
    }

    private static void FilterCurrentPresentation()
    {
        var records = new[]
        {
            Record("10", 2.123456m) with { FamilyName = "Alpha", Unit = "m" },
            Record("2", 10m) with { FamilyName = "Beta", Unit = "m" },
            Record("1", 1m) with { FamilyName = "_Gamma", Unit = "m" },
            Record("13", 3m) with { FamilyName = "Alpha", Unit = "" }
        };
        AvaQuantityTable? exported = null;
        var actions = new List<(string Id, bool Isolate)>();
        var window = new AvaQuantityRunWindow(Run(records), [], (ids, isolate) => actions.Add((ids.Single(), isolate)),
            () => { }, () => { }, _ => { }, _ => { }, settings: new() { Grouping = "" }, postExcel: table => exported = table);
        try
        {
            ShowPane(window);
            var grid = Grid(window);
            grid.Language = System.Windows.Markup.XmlLanguage.GetLanguage("de-DE");
            grid.SelectedItem = grid.Items[1];
            var family = OpenCellMenu(grid, "FamilyName");
            Check(MenuChoice(family, "Alpha").IsChecked && MenuChoice(family, "Beta").IsChecked,
                "A data cell's menu must offer its own column values, selected initially.");
            Check(actions.Count == 0, "Opening a cell menu must not post model selection or isolation.");
            Toggle(family, "_Gamma");
            Invoke(family, "Anwenden");
            Check(GridIds(grid).SequenceEqual(["10", "2", "13"]), "Selected values in one column must be ORed.");

            var unit = OpenCellMenu(grid, "Unit");
            Toggle(unit, "(Leer)");
            Invoke(unit, "Anwenden");
            Check(GridIds(grid).SequenceEqual(["10", "2"]), "Different column filters must be ANDed.");
            InvokeMenu(Button(window, "X31 Menge ▾"), "Excel exportieren");
            var idIndex = Array.FindIndex(exported!.Columns.ToArray(), column => column.Key == "RevitElementId");
            Check(exported.Rows.Select(row => row[idIndex]).SequenceEqual(GridIds(grid)), "Excel must use the filtered view order and rows.");
            Check(window.CurrentRun?.Records.SequenceEqual(records) == true, "Filtering must not alter the run used by the source exports.");
            grid.SelectedItem = grid.Items[1];
            InvokeMenu(Button(window, "Tabellenzeilen ▾"), "Ausgewählte Zeilen in Revit selektieren");
            InvokeMenu(Button(window, "Tabellenzeilen ▾"), "Ausgewählte Zeilen in Revit isolieren");
            Check(actions.SequenceEqual([("2", false), ("2", true)]), "Selection and isolation must remain distinct explicit actions on selected rows.");

            family = OpenCellMenu(grid, "FamilyName");
            Invoke(family, "Alle");
            Invoke(family, "Anwenden");
            Check(GridIds(grid).SequenceEqual(["10", "2", "1"]), "Alle must clear only the corresponding column filter.");
            unit = OpenCellMenu(grid, "Unit");
            Check(!MenuChoice(unit, "(Leer)").IsChecked, "Reopening must show the active selections.");
            Invoke(unit, "Keine Werte");
            Check(unit.IsOpen && grid.Items.Count == 3 && !MenuChoice(unit, "m").IsChecked,
                "Deselect all must clear the checklist without closing the menu, so a subset can be picked before applying.");
            Toggle(unit, "(Leer)");
            Invoke(unit, "Anwenden");
            Check(GridIds(grid).SequenceEqual(["13"]), "The explicit blank choice must select blank rows.");
            unit = OpenCellMenu(grid, "Unit");
            Invoke(unit, "Keine Werte");
            Invoke(unit, "Anwenden");
            Check(grid.Items.Count == 0 && window.CaptureTable().Rows.Count == 0, "Keine Werte must select no rows, not just blanks.");
            var clear = Button(window, "Filter zurücksetzen");
            Check(clear.IsEnabled && Status(window).Text.Contains("0 von 4"),
                "An empty filtered view must show zero of four records and offer recovery without a data cell.");
            clear.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(GridIds(grid).SequenceEqual(["10", "2", "1", "13"]) && !clear.IsEnabled, "Reset must restore all rows and remove filters.");

            var result = OpenCellMenu(grid, "Result");
            Check(MenuChoice(result, "2,123").IsChecked, "The filter label must use the same localized rounded display as the result cell.");
            Invoke(result, "Aufsteigend sortieren");
            Check(GridIds(grid).SequenceEqual(["1", "10", "13", "2"]), "Cell-menu result sort must be numeric, not lexical.");
            var idMenu = OpenCellMenu(grid, "RevitElementId");
            Toggle(idMenu, "13");
            Invoke(idMenu, "Anwenden");
            Invoke(OpenCellMenu(grid, "RevitElementId"), "Absteigend sortieren");
            Check(GridIds(grid).SequenceEqual(["10", "2", "1"]), "Cell-menu ID sort must be numeric and retain the filter.");
            Check(grid.Columns.Single(column => column.SortMemberPath == "RevitElementIdNumber").SortDirection == System.ComponentModel.ListSortDirection.Descending,
                "Cell-menu sorting must drive the standard header sort direction.");

            var idHeader = ColumnHeader(grid, "RevitElementIdNumber");
            Check(idHeader.FontWeight == FontWeights.Bold && ReferenceEquals(idHeader.ContextMenu, grid.ContextMenu),
                "A filtered header must visibly stay marked after sorting and retain the column-selection menu.");
            InvokeMenu(Button(window, "X31 Menge ▾"), "Excel exportieren");
            Check(exported.Columns[idIndex].Header == "Revit-ElementID" && exported.Rows.Select(row => row[idIndex]).SequenceEqual(GridIds(grid)),
                "A filter mark must not alter the exported header or the filtered numeric sort order.");

            Choose(window, "OZ");
            var grouping = OpenCellMenu(grid, "GroupingValue");
            Check(MenuChoice(grouping, "0010").IsChecked, "The group column must offer values from the actual current grouping.");
            Invoke(grouping, "Keine Werte");
            Invoke(grouping, "Anwenden");
            Check(grid.Items.Count == 0, "The dynamic grouping column must itself be filterable.");
            Choose(window, "Gewerk (Typ)");
            Check(GridIds(grid).SequenceEqual(["10", "2", "1"]), "Changing the grouping must clear only the filter for the redefined group column.");
            grouping = OpenCellMenu(grid, "GroupingValue");
            Check(MenuChoice(grouping, "Rohbau").IsChecked, "Changing grouping must rebuild the column's menu from its new displayed values.");
            Invoke(grouping, "Alle");
            Invoke(grouping, "Anwenden");

            window.SetRun(Run(Record("30"), Record("100")));
            Check(GridIds(grid).SequenceEqual(["100", "30"]) && !clear.IsEnabled
                && ColumnHeader(grid, "RevitElementIdNumber").FontWeight != FontWeights.Bold,
                "A refreshed run must discard old selections and header marks while retaining sorting.");
        }
        finally { ClosePane(window); }
        Console.WriteLine("PASS: actual WPF cell menus, multi-column filters, and filtered Excel capture.");
    }

    private static ContextMenu OpenCellMenu(DataGrid grid, string property)
    {
        var column = grid.Columns.OfType<DataGridTextColumn>().Single(candidate =>
            ((System.Windows.Data.Binding)candidate.Binding).Path.Path == property);
        var row = grid.Items[0];
        grid.ScrollIntoView(row, column);
        grid.UpdateLayout();
        var content = column.GetCellContent(row);
        var cell = (DataGridCell)content.Parent;
        var menu = cell.ContextMenu ?? throw new Exception("A data cell must have its own column context menu: " + property);
        // The Apps key goes through WPF's popup service, which also resolves the right-click target.
        System.Windows.Input.InputManager.Current.ProcessInput(new System.Windows.Input.KeyEventArgs(
            System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(content), 0, System.Windows.Input.Key.Apps)
            { RoutedEvent = System.Windows.Input.Keyboard.KeyUpEvent, Source = content });
        Check(menu.IsOpen && ReferenceEquals(menu.PlacementTarget, cell), "WPF must open the targeted cell's menu: " + property);
        return menu;
    }

    private static MenuItem MenuChoice(ContextMenu menu, string label) => menu.Items.OfType<MenuItem>().Single(item =>
        (item.Header is TextBlock text ? text.Text : item.Header?.ToString()) == label);

    private static void Invoke(ContextMenu menu, string label) => MenuChoice(menu, label).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static string[] MenuLabels(Button button) => button.ContextMenu?.Items.OfType<MenuItem>()
        .Select(item => item.Header?.ToString() ?? "").ToArray() ?? [];

    private static void InvokeMenu(Button button, string label) => Invoke(button.ContextMenu
        ?? throw new Exception("Expected action dropdown: " + button.Content), label);

    private static void Toggle(ContextMenu menu, string label)
    {
        var item = MenuChoice(menu, label);
        Check(item.IsCheckable, "Individual filter values must be checkable.");
        item.IsChecked = !item.IsChecked;
    }

    private static string[] GridIds(DataGrid grid) => grid.Items.Cast<object>().Select(item => (string)Value(item, "RevitElementId")!).ToArray();

    private static System.Windows.Controls.Primitives.DataGridColumnHeader ColumnHeader(DataGrid grid, string sortPath)
    {
        grid.ScrollIntoView(grid.Items[0], grid.Columns.Single(column => column.SortMemberPath == sortPath));
        grid.UpdateLayout();
        return Descendants(grid).OfType<System.Windows.Controls.Primitives.DataGridColumnHeader>()
            .Single(header => header.Column?.SortMemberPath == sortPath);

        static IEnumerable<DependencyObject> Descendants(DependencyObject node)
        {
            for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); index++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(node, index);
                yield return child;
                foreach (var nested in Descendants(child)) yield return nested;
            }
        }
    }

    internal static void ExcelEmptyStateIsVisible()
    {
        var posts = 0;
        var window = WithSettings(Run(), new(), _ => { }, excel: _ => posts++);
        try
        {
            InvokeMenu(Button(window, "X31 Menge ▾"), "Excel exportieren");
            Check(posts == 0 && Status(window).Text.Contains("Keine Datensätze"),
                "An empty run must visibly explain why Excel export cannot proceed, without posting an empty table.");
            window.SetRun(Run(Record()));
            foreach (var column in Grid(window).Columns) column.Visibility = Visibility.Collapsed;
            InvokeMenu(Button(window, "X31 Menge ▾"), "Excel exportieren");
            Check(posts == 1, "Hiding all optional columns must still allow export of the mandatory columns.");
            var captured = window.CaptureTable();
            Check(captured.Columns.Select(column => column.Header).SequenceEqual(["BGK", "Typ", "Beschreibung"])
                && captured.Rows.All(row => row.Count == 3), "Only mandatory fields may remain when optional columns are hidden.");
            var hidden = Capture(window);
            var reopened = WithSettings(Run(Record()), hidden, _ => { });
            try { Check(Grid(reopened).Columns.Count(column => column.Visibility == Visibility.Visible) == 3,
                "Hidden optional columns must stay hidden on reopen; never silently restore defaults."); }
            finally { ClosePane(reopened); }
            var menu = Grid(window).ContextMenu;
            Check(menu != null && menu.Items.Count == Grid(window).Columns.Count - 3,
                "The table must keep a reachable column menu for optional fields, excluding mandatory columns.");
            var showColumn = menu!.Items.OfType<MenuItem>().First();
            showColumn.IsChecked = true;
            showColumn.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(Grid(window).Columns[0].Visibility == Visibility.Visible, "The all-hidden state must be recoverable through the table menu.");
            InvokeMenu(Button(window, "X31 Menge ▾"), "Excel exportieren");
            Check(posts == 2 && window.CaptureTable().Columns.Count == 4,
                "Excel export must include the restored optional column.");
        }
        finally { ClosePane(window); }
        Console.WriteLine("PASS: visible Excel empty/all-hidden states without data leakage (real WPF).");
    }

    internal static void DisplayRoundsWithoutChangingStoredValues()
    {
        var record = Record() with
        {
            FormulaWithParameters = "x * y [x ← Volumen | VOLUME | Instance | HOST_VOLUME_COMPUTED; y ← Länge | LENGTH | Instance | CURVE_ELEM_LENGTH]",
            FormulaWithValues = "3.123456 * 2.987654"
        };
        var window = WithSettings(Run(record), new(), _ => { });
        try
        {
            var grid = Grid(window);
            var result = (DataGridTextColumn)grid.Columns.Single(column => column.SortMemberPath == "Result");
            Check(((System.Windows.Data.Binding)result.Binding).StringFormat == "0.###", "Numeric result display must use max-three-decimal binding formatting.");
            var row = grid.Items[0];
            Check(Equals(Value(row, "Result"), 3.123m), "Display must round results through the shared helper.");
            Check(Equals(Value(row, "FormulaWithParameters"), "x * y"), "Symbolic display must remove legacy technical source bindings through the shared helper.");
            Check(Equals(Value(row, "FormulaWithValues"), "3.123 * 2.988"), "Numeric formula display must round literals through the shared helper.");
            Check(record.Result == 3.123456m && record.FormulaWithValues == "3.123456 * 2.987654" && record.FormulaWithParameters.Contains("HOST_VOLUME_COMPUTED"),
                "Display cleanup must not mutate the stored full result or formulas.");
            var table = window.CaptureTable();
            var symbolicIndex = table.Columns.Select(column => column.Key).ToList().IndexOf("FormulaWithParameters");
            var numericIndex = table.Columns.Select(column => column.Key).ToList().IndexOf("FormulaWithValues");
            Check(Equals(table.Rows[0][symbolicIndex], "x * y") && Equals(table.Rows[0][numericIndex], "3.123 * 2.988"),
                "Excel must use the same cleaned display formulas, not hidden legacy metadata.");
        }
        finally { ClosePane(window); }
        Console.WriteLine("PASS: max-three-decimal result and formula displays, preserving full run values (real WPF).");
    }

    internal static void GroupingAlwaysReflectsCurrentChoice()
    {
        var window = new AvaQuantityRunWindow(Run(Record()), [], (_, _) => { }, () => { }, () => { }, _ => { }, _ => { });
        try
        {
            var grid = Grid(window);
            Check(!grid.Columns.Any(column => Equals(column.Header, "Gruppierungsparameter")),
                "Only Gruppenwert, not a redundant parameter column, belongs in the grid.");
            Choose(window, "Keine Gruppierung");
            Check(Equals(Value(grid.Items[0], "GroupingValue"), ""), "No grouping must show an empty grouping value, not the initial parameter value.");
            Choose(window, "OZ");
            Check(Equals(Value(grid.Items[0], "GroupingValue"), "0010"), "OZ grouping must show the ordinal in Gruppenwert.");
            Choose(window, "Familie und Typ");
            Check(Equals(Value(grid.Items[0], "GroupingValue"), "Familie — Typ"), "Family grouping must show family/type.");
            Choose(window, "Gewerk (Typ)");
            Check(Equals(Value(grid.Items[0], "GroupingValue"), "Rohbau"), "Parameter grouping must show its own snapshot value.");
            Console.WriteLine("PASS: current grouping value and single grouping column (real WPF, no live Revit).");
        }
        finally { ClosePane(window); }
    }
}
