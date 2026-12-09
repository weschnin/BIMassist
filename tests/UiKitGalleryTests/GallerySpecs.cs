using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BIMassist.UI.Controls;
using BIMassist.UI.Gallery;
using BIMassist.UI.Services;
using BIMassist.UI.Views;
using static Program;

internal static class GallerySpecs
{
    internal static void Run()
    {
        ValidateMockAnalysis();
        var oldTheme = ThemeService.Current;
        ThemeService.Configure(() => UiTheme.Dark, _ => { });
        var root = new ComponentGalleryWindow();
        int renders = 0;
        string output = Path.Combine(Environment.GetEnvironmentVariable("TMPDIR") ?? throw new InvalidOperationException("Isolated scratch directory required"), "gallery-renders");
        Directory.CreateDirectory(output);
        try
        {
            Check(root.TryFindResource("PrimaryButton") is Style && root.TryFindResource("Card") is Style
                && root.TryFindResource("Icon.Box") is Geometry, "Production root provides complete component resources without test supplementation");
            root.Show(); Pump();
            root.Navigation.SelectedItem = "Dashboard"; Pump();
            Check(Visuals<MetricCard>(root).Count() == 4, "Dashboard renders exactly four metric cards");
            Check(typeof(MetricCard).GetProperty("IconKey") != null, "Metric cards support named original vector icons");
            Check(Visuals<TextBlock>(root).First(t => t.Text == "Project overview").FontWeight == FontWeights.SemiBold, "Dashboard title uses heading typography weight");
            Check(Equals(Visuals<ScrollViewer>((DependencyObject)root.Navigation.PageContent!).First().Background, root.FindResource("Brush.Background")), "Gallery page uses background token behind surface cards");
            root.Demo.AnalyzeCommand.Execute(null); Pump();
            var metrics = Visuals<MetricCard>(root).ToDictionary(card => card.Title, card => card.Value, StringComparer.Ordinal);
            Check(metrics["Components"] == "8" && metrics["Needs attention"] == "2" && metrics["Model quality"] == "75%",
                "Dashboard metric cards reflect computed mock analysis");
            var bars = Visuals<ProgressBar>(root).ToArray();
            Check(bars.Length == 4 && Math.Abs(bars[0].Value - root.Demo.Readiness) < 0.01
                && bars.Any(bar => Math.Abs(bar.Value - root.Demo.ParameterCoverage) < 0.01)
                && bars.Any(bar => Math.Abs(bar.Value - root.Demo.GeometryCoverage) < 0.01)
                && bars.Any(bar => Math.Abs(bar.Value - root.Demo.ClassificationCoverage) < 0.01),
                "Dashboard renders readiness plus data-driven parameter, geometry and classification coverage");
            var dark = ((SolidColorBrush)root.Background).Color;
            root.ThemeSelector.SelectedItem = UiTheme.Light; Pump();
            Check(ThemeService.Current == UiTheme.Light, "Runtime selector uses ThemeService");
            Check(((SolidColorBrush)root.Background).Color != dark, "Actual window dynamic background changes");
            root.ThemeSelector.SelectedItem = UiTheme.Dark; Pump();
            Check(((SolidColorBrush)root.Background).Color == dark, "Theme switch is reversible");
            foreach (var theme in new[] { UiTheme.Dark, UiTheme.Light })
            {
                root.ThemeSelector.SelectedItem = theme;
                foreach (string page in root.Navigation.Items)
                {
                    root.Navigation.SelectedItem = page; Pump();
                    Check(root.Navigation.PageContent is FrameworkElement element && element.ActualWidth > 200 && element.ActualHeight > 200, "Page participates in actual layout: " + page);
                    Render(root, Path.Combine(output, theme + "-" + page.Replace(" & ", "-") + ".png"), 1); renders++;
                }
                root.Navigation.SelectedItem = "Dashboard";
                Pump();
                var dashboardScroll = Visuals<ScrollViewer>((DependencyObject)root.Navigation.PageContent!)
                    .Single(scroll => scroll.Content is StackPanel);
                dashboardScroll.ScrollToEnd(); Pump();
                var dashboardFooter = Visuals<TextBlock>(dashboardScroll).Single(text =>
                    text.Text == "No Revit selection, transaction, ExternalEvent or file access is used by this demo.");
                Rect footerBounds = dashboardFooter.TransformToAncestor(dashboardScroll)
                    .TransformBounds(new Rect(new Point(0, 0), dashboardFooter.RenderSize));
                Render(root, Path.Combine(output, theme + "-Dashboard-bottom.png"), 1); renders++;
                var dashboardBody = (FrameworkElement)dashboardScroll.Content;
                double visibleBottom = dashboardScroll.ViewportHeight + dashboardScroll.Padding.Bottom;
                Check(dashboardScroll.ScrollableHeight > 0
                    && Math.Abs(dashboardScroll.VerticalOffset - dashboardScroll.ScrollableHeight) < 0.5
                    && footerBounds.Top >= 0 && footerBounds.Bottom <= visibleBottom,
                    $"{theme} dashboard footer bounds={footerBounds}; viewport={dashboardScroll.ViewportHeight}; extent={dashboardScroll.ExtentHeight}; scroll={dashboardScroll.VerticalOffset}/{dashboardScroll.ScrollableHeight}; content={dashboardBody.DesiredSize}/{dashboardBody.RenderSize}; viewer={dashboardScroll.RenderSize}");
                dashboardScroll.ScrollToTop(); Pump();
                foreach (double scale in new[] { 1.25, 1.5, 2.0 })
                {
                    root.Width = 960; root.Height = 720; root.Navigation.IsPaneOpen = scale != 1.5; Pump();
                    Check(Visuals<MetricCard>(root).All(c => c.ActualWidth >= 160 && c.ActualHeight > 80), "Metric cards remain legible at minimum DIP layout");
                    Render(root, Path.Combine(output, theme + "-minimum-" + scale.ToString(CultureInfo.InvariantCulture) + "x.png"), scale); renders++;
                }
                root.Width = 1280; root.Height = 900; root.Navigation.IsPaneOpen = true;
            }
            foreach (var theme in new[] { UiTheme.Dark, UiTheme.Light })
            {
                root.ThemeSelector.SelectedItem = theme;
                root.Navigation.SelectedItem = "Lists & structure"; Pump();
                Check(Visuals<TreeView>(root).Any() && Visuals<ListBox>(root).Any() && Visuals<ListView>(root).Any()
                    && Visuals<GroupBox>(root).Any() && Visuals<StatusBar>(root).Any() && Visuals<TabControl>(root).Any()
                    && Visuals<Expander>(root).Any(), "Gallery demonstrates tree, ListBox/ListView, GroupBox, StatusBar, tabs and expander");
                Check(Visuals<ListView>(root).Single().SelectedItem != null, "Gallery demonstrates native selected ListView state");
                var taskList = Visuals<ListBox>((DependencyObject)root.Navigation.PageContent!).Single(list => list.GetType() == typeof(ListBox));
                var selectedTask = Visuals<ListBoxItem>(taskList).Single(item => item.IsSelected);
                Color actual = RenderedBackground(root, selectedTask);
                Color expected = ((SolidColorBrush)root.FindResource("Brush.AccentSubtle")).Color;
                Color inactiveSelection = ((SolidColorBrush)root.FindResource(SystemColors.InactiveSelectionHighlightBrushKey)).Color;
                Color itemBackground = (selectedTask.Background as SolidColorBrush)?.Color ?? Colors.Transparent;
                Check(actual == expected,
                    $"{theme} inactive selected ListBox row rendered {actual}, expected {expected}; item={itemBackground}, inactive-resource={inactiveSelection}");
            }
            root.Navigation.SelectedItem = "Inputs & selection"; Pump();
            var numeric = Visuals<NumericInput>(root).Single();
            AutomationProperties.SetName(numeric, "Mock tolerance"); Pump();
            Check(AutomationProperties.GetName(numeric.Editor) == "Mock tolerance", "Numeric editor inherits accessible label");
            Check(Visuals<Label>(root).All(label => Equals(label.Foreground, root.FindResource("Brush.TextPrimary"))), "Dark input labels use semantic foreground");
            Check(Visuals<Label>(root).Where(l => Equals(l.Content, "Mock tolerance · 0 to 100")).Single().Target == numeric.Editor, "Numeric label access key targets real editor");
            Check(Visuals<Label>(root).Where(l => Equals(l.Content, "Search mock categories")).Single().Target is TextBox, "Search label targets real editor");
            Check(AutomationProperties.GetName(Visuals<TextBox>(root).First(t => t.Text == "Riverside Learning Centre")) == "Project name", "Accessible names omit access-key underscore");
            numeric.Editor.Text = "-1"; numeric.Editor.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, numeric.Editor, null) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
            Check(numeric.HasError && numeric.Value == 25, "Actual focus-loss route validates native editor");
            numeric.Editor.Text = "35"; numeric.Editor.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, numeric.Editor, null) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
            Check(!numeric.HasError && numeric.Value == 35, "Actual editor commits a valid value");
            var search = Visuals<SearchBox>(root).Single(); search.Text = "wall"; Pump();
            Check(Visuals<ListBox>(root.Navigation.PageContent as DependencyObject ?? root).Single().Items.Count == 1, "Search filters real mock list");
            var clear = Visuals<Button>(search).Single(); clear.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump();
            Check(search.Text.Length == 0, "Native clear button updates search binding");
            var radios = Visuals<RadioButton>(root).ToArray(); radios[1].IsChecked = true;
            Check(radios[0].IsChecked == false, "Native radio grouping retained");
            var toggle = Visuals<ToggleButton>(root).First(t => t is not CheckBox && t is not RadioButton && Equals(t.Content, "Show annotations"));
            Check(toggle.IsChecked == true, "Toggle sample is initialized"); toggle.IsChecked = false;
            root.Navigation.SelectedItem = "Data & editing"; Pump();
            var grid = Visuals<DataGrid>(root).Single();
            Check(grid.CanUserSortColumns && grid.EnableRowVirtualization && grid.EnableColumnVirtualization, "Native grid sorting and virtualization retained");
            var header = Visuals<DataGridColumnHeader>(grid).First(h => Equals(h.Content, "Category"));
            // Drive the native header OnClick path without requiring an active desktop/UIA bridge.
            typeof(DataGridColumnHeader).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(header, null); Pump();
            Check(grid.Columns[1].SortDirection == ListSortDirection.Ascending, "Invoking real grid header sorts ascending");
            grid.SelectedIndex = 0; grid.CurrentCell = new DataGridCellInfo(grid.Items[0], grid.Columns[2]); grid.Focus();
            Check(grid.BeginEdit(), "Native grid enters edit mode"); Pump();
            var edit = Visuals<TextBox>(grid).First(t => !t.IsReadOnly);
            edit.Text = "Edited mock component"; edit.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            Check(grid.CommitEdit(DataGridEditingUnit.Cell, true) && grid.CommitEdit(DataGridEditingUnit.Row, true), "Native grid commits edits");
            Check(((DemoElement)grid.Items[0]).Name == "Edited mock component", "Grid editing updates in-memory row");
            Check(grid.ContextMenu?.Items.OfType<MenuItem>().Any(i => i.Command == ApplicationCommands.Copy) == true, "Context menu retains native copy command");
            TestDialogs(root);
            Console.WriteLine($"PASS STA resource/theme/layout/control/grid/dialog interaction; renders={renders}; output={output}");
            Console.WriteLine("Synthetic DPI PNGs cover 125/150/200%; not live monitor-DPI or Revit verification.");
        }
        finally { root.Close(); ThemeService.SetTheme(oldTheme); }
    }

    private static void ValidateMockAnalysis()
    {
        var demo = new GalleryDemo();
        demo.AnalyzeCommand.Execute(null!);
        Check(demo.Rows.Count(r => r.Status == "Ready") == 6 && demo.Rows.Count(r => r.Status == "Review") == 1 && demo.Rows.Count(r => r.Status == "Incomplete") == 1, "Analysis computes real statuses from eight mock rows");
        demo.Rows[0].Name = "Wall, \"quoted\""; Check(!demo.AnalysisCompleted, "Editing invalidates previous analysis");
        Check(demo.CreateCsv().Contains("\"Wall, \"\"quoted\"\"\""), "CSV escapes comma and quote values");
        demo.Rows[0].Included = false; Check(!demo.CreateCsv().Contains("quoted"), "Export respects included checkboxes");
        demo.Rows[1].Volume = double.NaN;
        bool rejected = false; try { demo.CreateCsv(); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "Invalid model-independent numeric data cannot be exported");
        demo.AnalyzeCommand.Execute(null!); Check(demo.Rows[1].Status == "Incomplete", "Analysis flags invalid data instead of invoking a model");
        var input = new NumericInput { Minimum = 0, Maximum = 100, Value = 10 };
        var old = CultureInfo.CurrentCulture;
        try { CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE"); Check(input.TryCommit("12,5") && input.Value == 12.5, "Numeric control honors decimal comma culture"); }
        finally { CultureInfo.CurrentCulture = old; }
        Console.WriteLine("PASS deterministic mock analysis, edit invalidation, inclusion, CSV escaping, invalid-data guard, numeric culture");
    }
    private static void TestDialogs(Window owner)
    {
        var confirm = new KitDialog("Confirm demo action", "Mock action", true) { Owner = owner };
        confirm.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => confirm.CancelButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent))));
        Check(confirm.ShowDialog() == false, "Confirmation cancellation returns false");
        confirm = new KitDialog("Confirm demo action", "Mock action", true) { Owner = owner };
        confirm.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => confirm.AcceptButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent))));
        Check(confirm.ShowDialog() == true, "Explicit confirmation returns true");
        var message = new KitDialog("Message", "Mock message") { Owner = owner };
        Check(message.AcceptButton.IsDefault && message.AcceptButton.IsCancel && message.WindowStyle != WindowStyle.None, "Message keeps native caption, Enter close and Escape close");
        message.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => message.AcceptButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent))));
        Check(message.ShowDialog() == true, "Message closes through its real button handler");
    }

    private static void Render(FrameworkElement element, string path, double scale)
    {
        element.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * scale), (int)Math.Ceiling(element.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        image.Render(element);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create(path)) encoder.Save(stream);
        Check(new FileInfo(path).Length > 4000, "Nonempty PNG rendered from actual visual: " + path);
    }
    private static Color RenderedBackground(FrameworkElement root, FrameworkElement element)
    {
        root.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(root);
        var pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(pixels, image.PixelWidth * 4, 0);
        var point = element.TransformToAncestor(root).Transform(new Point(element.ActualWidth - 12, element.ActualHeight / 2));
        int x = Math.Clamp((int)Math.Round(point.X), 0, image.PixelWidth - 1);
        int y = Math.Clamp((int)Math.Round(point.Y), 0, image.PixelHeight - 1);
        int offset = (y * image.PixelWidth + x) * 4;
        return Color.FromArgb(pixels[offset + 3], pixels[offset + 2], pixels[offset + 1], pixels[offset]);
    }
    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) foreach (var item in Visuals<T>(VisualTreeHelper.GetChild(root, i))) yield return item;
    }
    private static void Pump()
    {
        var frame = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame);
    }
}
