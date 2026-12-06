using System.Windows;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using BIMassist;

internal static class BgkLayoutSpecs
{
    private sealed class PaneState
    {
        public ObservableCollection<Baugruppe> Baugruppen { get; set; } = new();
        public Baugruppe? SelectedNode { get; set; }
        public int SelectedTypCount { get; set; }
    }

    internal static void Run(Hauptfenster page)
    {
        Layout(page, 320, 760);
        var tree = (TreeView)page.FindName("BG_Liste");
        var types = (DataGrid)page.FindName("Typmarkierung");
        var editor = Descendants<TextBlock>(page).Single(text => text.Text == "Baugruppe:");
        var search = (TextBox)page.FindName("txtSearchEntry");
        var splitter = Descendants<GridSplitter>(page).SingleOrDefault();
        Check(splitter != null, "BGK needs a native splitter between the editor and search.");
        Check(editor.TranslatePoint(new Point(0, editor.ActualHeight), page).Y <= splitter!.TranslatePoint(new Point(), page).Y &&
              splitter.TranslatePoint(new Point(0, splitter.ActualHeight), page).Y <= search.TranslatePoint(new Point(), page).Y,
              "Only the upper pane contains the editor; Suchen starts the lower pane.");
        Check(splitter.ActualWidth >= tree.ActualWidth - 1 && splitter.ActualHeight > 0,
              "The horizontal splitter needs a usable drag surface across the panes.");
        var originalTreeHeight = tree.ActualHeight;
        var originalGridHeight = types.ActualHeight;
        Drag(splitter, 30);
        Layout(page, 320, 760);
        Check(tree.ActualHeight >= originalTreeHeight + 29 && types.ActualHeight <= originalGridHeight - 29,
              $"A native downward drag must grow the BGK tree and shrink the type grid: {originalTreeHeight}->{tree.ActualHeight}, {originalGridHeight}->{types.ActualHeight}.");
        Console.WriteLine("PASS: native BGK splitter placement and drag exchange height between both lists.");
        foreach (var width in new[] { 240, 320, 500 })
        {
            Layout(page, width, 700);
            Check(page.ActualWidth == width, "The docked page must use the host's available width.");
            foreach (var caption in new[] { "Baugruppe:", "Suchen", "Typenliste", "Ausgewählt: " })
            {
                var label = Descendants<TextBlock>(page).Single(text => text.Text == caption);
                var full = new TextBlock { Text = caption, FontFamily = label.FontFamily, FontSize = label.FontSize, FontWeight = label.FontWeight };
                TextOptions.SetTextFormattingMode(full, TextOptions.GetTextFormattingMode(label));
                full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double available = LayoutInformation.GetLayoutSlot(label).Width - label.Margin.Left - label.Margin.Right;
                Check(Math.Min(available, label.ActualWidth) + 0.5 >= full.DesiredSize.Width && RightOf(label, page) <= width + 0.1,
                      $"'{caption}' must fit at {width} DIP: {available:0.##}/{full.DesiredSize.Width:0.##} DIP.");
            }
            Check(RightOf((FrameworkElement)page.FindName("ProtectedToggleButton"), page) <= width &&
                  RightOf((FrameworkElement)page.FindName("SelectAllBgkTypes"), page) <= width &&
                  RightOf((FrameworkElement)page.FindName("ClearBgkTypes"), page) <= width,
                  $"Primary and type-selection actions must stay in the dockpane at {width} DIP.");
        }
        Console.WriteLine("PASS: BGK captions and actions remain in bounds at 240, 320, and 500 DIP.");
        Layout(page, 240, 700);
        Drag(splitter, 1000);
        Layout(page, 240, 700);
        Check(types.ActualHeight >= 80, "Wrapped action rows cannot consume the type viewport at the lower splitter limit.");
        Drag(splitter, -1000);
        Layout(page, 240, 700);
        Check(tree.ActualHeight >= 40, "Wrapped action rows cannot consume the tree viewport at the upper splitter limit.");
        ProtectionTypography(page, tree, types);
        TypeColumnSizing(page, types);
    }

    private static void Drag(GridSplitter splitter, double delta)
    {
        splitter.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        splitter.RaiseEvent(new DragDeltaEventArgs(0, delta) { RoutedEvent = Thumb.DragDeltaEvent });
        splitter.RaiseEvent(new DragCompletedEventArgs(0, delta, false) { RoutedEvent = Thumb.DragCompletedEvent });
    }

    private static void TypeColumnSizing(Hauptfenster page, DataGrid types)
    {
        var group = new Baugruppe { NodeProtection = true, Typmarkierungen = new() };
        for (int i = 1; i <= 160; i++)
            group.Typmarkierungen.Add(new Typmarkierung(group) { Typnummer = i, Typbezeichnung = $"Typ {i}" });
        var last = group.Typmarkierungen.Last();
        var first = group.Typmarkierungen.First();
        last.Typbezeichnung = string.Concat(Enumerable.Repeat("Lange Typbezeichnung – Wände und Stützen / ", 5)) + "ENDE";
        page.DataContext = new PaneState { SelectedNode = group };
        Layout(page, 320, 620);
        var designation = types.Columns.Single(column => Equals(column.Header, "Typbezeichnung"));
        var number = types.Columns.Single(column => Equals(column.Header, "Typnummer"));
        Check(types.EnableRowVirtualization && types.ItemContainerGenerator.ContainerFromItem(last) == null,
              "The longest row must be unrealized when initial sizing is measured.");
        Check(types.ItemContainerGenerator.ContainerFromItem(first) is DataGridRow,
              $"The fixture must display the first rows with later rows virtualized; grid height {types.ActualHeight} DIP.");
        Check(designation.ActualWidth >= TextWidth(last.Typbezeichnung, types.FontFamily, types.FontSize, FontWeights.Bold) + 4,
              $"The designation column must fit the long unrealized row; actual {designation.ActualWidth:0.##} DIP.");
        var scroll = (ScrollViewer)types.Template.FindName("DG_ScrollViewer", types)!;

        Check(scroll.ScrollableWidth > 100 && scroll.ComputedHorizontalScrollBarVisibility == Visibility.Visible,
              "Wide designations must create a visible and usable horizontal scroll range.");
        scroll.ScrollToRightEnd();
        Layout(page, 320, 620);
        Check(Math.Abs(scroll.HorizontalOffset - scroll.ScrollableWidth) <= 0.5 &&
              Math.Abs(scroll.HorizontalOffset + scroll.ViewportWidth - types.Columns.Sum(column => column.ActualWidth)) <= 2,
              "Scrolling right must reach the far edge of the complete designation column.");

        last.Typbezeichnung += last.Typbezeichnung;
        Layout(page, 320, 620);
        Check(types.ItemContainerGenerator.ContainerFromItem(last) == null &&
              designation.ActualWidth >= TextWidth(last.Typbezeichnung, types.FontFamily, types.FontSize, FontWeights.Bold) + 4,
              "Changing the designation in an unrealized row must update the horizontal extent.");
        scroll.ScrollToVerticalOffset(group.Typmarkierungen.Count - Math.Max(1, scroll.ViewportHeight));
        Layout(page, 320, 620);
        scroll.ScrollToRightEnd();
        Layout(page, 320, 620);
        var row = types.ItemContainerGenerator.ContainerFromItem(last) as DataGridRow
            ?? throw new InvalidOperationException($"Last row was not realized at {scroll.VerticalOffset}/{scroll.ScrollableHeight} with viewport {scroll.ViewportHeight}.");
        var lastText = Descendants<TextBlock>(row).Single(text => text.Text == last.Typbezeichnung);
        var viewport = (ScrollContentPresenter)scroll.Template.FindName("PART_ScrollContentPresenter", scroll)!;
        double lastTextWidth = TextWidth(lastText.Text, lastText.FontFamily, lastText.FontSize, lastText.FontWeight);
        var textEnd = lastText.TranslatePoint(new Point(lastTextWidth, 0), viewport);
        Check(lastText.ActualWidth >= lastTextWidth &&
              textEnd.X > 0 && textEnd.X <= viewport.ActualWidth + 0.5,
              $"The actual last glyph must be reachable inside the viewport: {textEnd.X:0.##}/{viewport.ActualWidth:0.##} DIP.");

        group.Typmarkierungen.Remove(last);
        Layout(page, 320, 620);
        Check(designation.ActualWidth < 220, "Removing the longest row must shrink the column.");
        group.Typmarkierungen.Add(last);
        Layout(page, 320, 620);
        Check(designation.ActualWidth > 1000, "Adding a long row must expand the column.");
        var shortGroup = new Baugruppe { Typmarkierungen = new() { new Typmarkierung { Typnummer = 1, Typbezeichnung = "Kurz" } } };
        page.DataContext = new PaneState { SelectedNode = shortGroup };
        Layout(page, 320, 620);
        Check(designation.ActualWidth < 220, "Selecting a short BGK must drop the previous long group's extent.");

        scroll.ScrollToLeftEnd();
        foreach (var column in new[] { number, designation })
        {
            column.Width = new DataGridLength(1);
            column.SortDirection = ListSortDirection.Ascending;
            Layout(page, 240, 620);
            var header = Descendants<DataGridColumnHeader>(types).Single(control => Equals(control.Content, column.Header));
            var label = Descendants<TextBlock>(header).Single(text => Equals(text.Text, column.Header));
            var arrow = (FrameworkElement)header.Template.FindName("SortArrow", header)!;
            Check(arrow.Visibility == Visibility.Visible && RightOf(arrow, header) <= header.ActualWidth + 0.1 &&
                  label.TranslatePoint(new Point(), header).X + TextWidth(label.Text, label.FontFamily, label.FontSize, label.FontWeight)
                      <= arrow.TranslatePoint(new Point(), header).X + 0.5,
                  $"The full {column.Header} header and sort arrow must fit at the user-resize minimum ({column.ActualWidth:0.##} DIP).");
        }
        Console.WriteLine("PASS: unrealized/edited BGK text contributes to width, the last glyph is reachable, and both narrow sorting headers fit.");
    }

    private static double TextWidth(string text, FontFamily font, double size, FontWeight weight)
    {
        var block = new TextBlock { Text = text, FontFamily = font, FontSize = size, FontWeight = weight };
        block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return block.DesiredSize.Width;
    }

    private static void ProtectionTypography(Hauptfenster page, TreeView tree, DataGrid types)
    {
        var locked = new Baugruppe { Key = "Locked", Description = "Protected parent", NodeProtection = true, ExpandNode = true };
        var child = new Baugruppe { Key = "Child", Description = "Inherited lock", ParentNode = locked };
        var writable = new Baugruppe { Key = "Writable", Description = "Open group" };
        locked.Baugruppen.Add(child);
        var inheritedType = new Typmarkierung(child) { Typnummer = 41, Typbezeichnung = "Protected type" };
        var writableType = new Typmarkierung(writable) { Typnummer = 42, Typbezeichnung = "Normal type" };
        child.Typmarkierungen = new() { inheritedType };
        writable.Typmarkierungen = new() { writableType };
        var groups = new ObservableCollection<Baugruppe> { locked, writable };

        page.DataContext = new PaneState { Baugruppen = groups, SelectedNode = child };
        Layout(page, 500, 700);
        foreach (var value in new[] { locked.Key, locked.Description, child.Key, child.Description })
            Check(TreeText(value).FontWeight == FontWeights.Bold, $"'{value}' must display bold for effective BGK protection.");
        foreach (var value in new[] { writable.Key, writable.Description })
            Check(TreeText(value).FontWeight == FontWeights.Normal, $"'{value}' must display normal for writable BGKs.");
        Check(types.IsReadOnly && TypeText(inheritedType.Typbezeichnung).FontWeight == FontWeights.Bold &&
              TypeText("41").FontWeight == FontWeights.Bold, "Both type texts must display bold for an inherited lock.");

        page.DataContext = new PaneState { Baugruppen = groups, SelectedNode = writable };
        Layout(page, 500, 700);
        Check(!types.IsReadOnly && TypeText(writableType.Typbezeichnung).FontWeight == FontWeights.Normal &&
              TypeText("42").FontWeight == FontWeights.Normal, "Switching to a writable BGK must restore normal type text.");

        writable.NodeProtection = true;
        Layout(page, 500, 700);
        var toggle = (ToggleButton)page.FindName("ProtectedToggleButton");
        Check(toggle.IsChecked == true && types.IsReadOnly && TreeText(writable.Key).FontWeight == FontWeights.Bold &&
              TypeText(writableType.Typbezeichnung).FontWeight == FontWeights.Bold,
              "Changing the selected BGK's protection must update the existing toggle and both lists in place.");

        Console.WriteLine("PASS: actual BGK tree and type texts use bold only for effective protection, including inheritance.");

        TextBlock TreeText(string value) => Descendants<TextBlock>(tree).Single(text => text.Text == value);
        TextBlock TypeText(string value) => Descendants<TextBlock>(types).Single(text => text.Text == value);
    }

    private static double RightOf(FrameworkElement element, FrameworkElement ancestor) =>
        element.TranslatePoint(new Point(element.ActualWidth, 0), ancestor).X;

    private static void Layout(FrameworkElement element, double width, double height)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        element.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        element.UpdateLayout();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject source) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(source); i++)
        {
            var child = VisualTreeHelper.GetChild(source, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}