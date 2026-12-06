using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BIMassist.UI.Services;
using ShapePath = System.Windows.Shapes.Path;

/// <summary>Real WPF probes; the caller must supply its themed, shown, isolated-desktop window.</summary>
internal static class DataChromeSpecs
{
    private static int checks;
    private static readonly UiTheme[] Themes = [UiTheme.Dark, UiTheme.Light, UiTheme.Dark];

    public static int Run(Window window)
    {
        checks = 0;
        Check(window.IsVisible && window.Dispatcher.CheckAccess(), "Requires a shown STA test window");
        object? previousContent = window.Content;
        UiTheme previousTheme = ThemeService.Current;
        try
        {
            VerifyGrid(window);
            VerifyTabs(window);
            VerifyTree(window);
            VerifySidebar(window);
            Console.WriteLine($"PASS DataChromeSpecs: {checks} assertions");
            return checks;
        }
        finally
        {
            window.Content = previousContent;
            ThemeService.SetTheme(previousTheme);
            Layout(window);
        }
    }

    private static void VerifyGrid(Window window)
    {
        var rows = new ObservableCollection<GridRecord>
        {
            new() { Name = "B" }, new() { Name = "A" }, new() { Name = "Semantic", Semantic = true }
        };
        var grid = new DataGrid
        {
            ItemsSource = rows, AutoGenerateColumns = false, CanUserAddRows = false,
            Height = 210, VerticalAlignment = VerticalAlignment.Top
        };
        var firstColumn = new DataGridTextColumn
        {
            Header = "Name", Binding = new Binding(nameof(GridRecord.Name)),
            SortMemberPath = nameof(GridRecord.Name), Width = 220
        };
        var secondColumn = new DataGridTextColumn
        {
            Header = "Other", Binding = new Binding(nameof(GridRecord.Name)), Width = 220
        };
        grid.Columns.Add(firstColumn);
        grid.Columns.Add(secondColumn);
        // A consumer's semantic row trigger must outrank normal alternation and remain visible through cells.
        var rowStyle = new Style(typeof(DataGridRow), (Style)window.FindResource("Ui.DataGridRow"));
        var semantic = new DataTrigger { Binding = new Binding(nameof(GridRecord.Semantic)), Value = true };
        semantic.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Brush.Warning")));
        rowStyle.Triggers.Add(semantic);
        grid.RowStyle = rowStyle;
        window.Content = grid;
        Layout(window);
        var firstHeader = Descendants<DataGridColumnHeader>(grid).Single(h => h.Column == firstColumn);
        var secondHeader = Descendants<DataGridColumnHeader>(grid).Single(h => h.Column == secondColumn);
        var left = Part<Thumb>(firstHeader, "PART_LeftHeaderGripper");
        var right = Part<Thumb>(firstHeader, "PART_RightHeaderGripper");
        var nextLeft = Part<Thumb>(secondHeader, "PART_LeftHeaderGripper");
        var arrow = Part<ShapePath>(firstHeader, "SortArrow");
        Check(left.Visibility == Visibility.Collapsed && right.IsVisible && nextLeft.IsVisible,
            "WPF owns first/previous/current-column gripper visibility");
        double width = firstColumn.ActualWidth;
        Drag(right, 24);
        Layout(window);
        Check(firstColumn.ActualWidth > width + 20, "Right gripper runs WPF column-resize handlers");
        width = firstColumn.ActualWidth;
        Drag(nextLeft, 16);
        Layout(window);
        Check(firstColumn.ActualWidth > width + 12, "Left gripper resizes the previous visible column");
        firstColumn.CanUserResize = false;
        Layout(window);
        Check(!right.IsVisible && !nextLeft.IsVisible, "CanUserResize updates both adjacent grippers natively");
        firstColumn.CanUserResize = true;
        grid.CanUserResizeColumns = false;
        Layout(window);
        Check(!right.IsVisible && !nextLeft.IsVisible, "Grid-level resize restriction reaches both grippers");
        grid.CanUserResizeColumns = true;
        firstColumn.Width = 220;

        foreach (UiTheme theme in Themes)
        {
            ThemeService.SetTheme(theme);
            Layout(window);
            Check(ReferenceEquals(arrow, Part<ShapePath>(firstHeader, "SortArrow")), "Theme switch retains header template instance");
            var surface = Part<Border>(firstHeader, "HeaderSurface");
            ColorIs(surface.Background, Token(window, "Brush.SurfaceElevated"), $"Header surface / {theme}");
            ColorIs(firstHeader.Foreground, Token(window, "Brush.TextPrimary"), $"Header text / {theme}");
            Check(arrow.Visibility == Visibility.Collapsed, "Unsorted column has no visible sort vector");

            var normal = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(rows[0]);
            var alternate = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(rows[1]);
            var marked = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(rows[2]);
            Check(ItemsControl.GetAlternationIndex(normal) == 0 && ItemsControl.GetAlternationIndex(alternate) == 1,
                "Native row alternation indices");
            ColorIs(normal.Background, Token(window, "Brush.Surface"), "Normal row transferred from grid");
            ColorIs(alternate.Background, Token(window, "Brush.Background"), "Alternating row transferred from grid");
            ColorIs(marked.Background, Token(window, "Brush.Warning"), "Consumer semantic row trigger retained");
            foreach (var row in new[] { normal, alternate, marked })
            {
                var cell = Descendants<DataGridCell>(row).First();
                Check(cell.Background is SolidColorBrush { Color.A: 0 }, "Normal cell is transparent, not an opaque surface");
                PixelIs(grid, cell, cell.ActualWidth - 12, cell.ActualHeight / 2,
                    ((SolidColorBrush)row.Background).Color, "Rendered cell reveals its row background");
            }

            ClickHeader(firstHeader);
            Layout(window);
            Check(firstColumn.SortDirection == ListSortDirection.Ascending && ((GridRecord)grid.Items[0]).Name == "A",
                "Real header click sorts ascending");
            Check(arrow.IsVisible, "Ascending arrow becomes visible after sort");
            Check(HasInk(grid, arrow, Token(window, "Brush.SurfaceElevated")), $"Ascending arrow produces rendered vector pixels (actual={arrow.ActualWidth:R}x{arrow.ActualHeight:R}, stroke={arrow.Stroke}, data={arrow.Data}, bounds={arrow.Data?.Bounds})");
            ColorIs(arrow.Stroke, Token(window, "Brush.TextPrimary"), "Sort vector uses visible themed foreground");
            string ascendingGeometry = arrow.Data!.ToString();
            ClickHeader(firstHeader);
            Layout(window);
            Check(firstColumn.SortDirection == ListSortDirection.Descending && ((GridRecord)grid.Items[0]).Name == "Semantic",
                "Second native header click sorts descending");
            Check(arrow.IsVisible && arrow.Data!.ToString() != ascendingGeometry && HasInk(grid, arrow, Token(window, "Brush.SurfaceElevated")),
                "Descending arrow reverses geometry and renders");
            grid.Items.SortDescriptions.Clear();
            firstColumn.SortDirection = null;
            Layout(window);
            Check(arrow.Visibility == Visibility.Collapsed, "Clearing sort hides arrow");
            grid.IsEnabled = false;
            Layout(window);
            ColorIs(firstHeader.Foreground, Token(window, "Brush.TextDisabled"), "Disabled header text token");
            Check(grid.Opacity == 1 && firstHeader.Opacity == 1 && normal.Opacity == 1,
                "Disabled grid/header/row do not dim the disabled token again");
            grid.IsEnabled = true;
        }
    }

    private static void VerifyTabs(Window window)
    {
        var firstContent = new TextBox { Text = "First page" };
        var secondContent = new TextBox { Text = "Second page" };
        var first = new TabItem { Header = "_First", Content = firstContent, MinWidth = 110, MinHeight = 32 };
        var second = new TabItem { Header = "_Second", Content = secondContent, MinWidth = 110, MinHeight = 32 };
        var tabs = new TabControl { Height = 240, VerticalAlignment = VerticalAlignment.Top };
        tabs.Items.Add(first);
        tabs.Items.Add(second);
        window.Content = tabs;
        Layout(window);
        var surface = Part<Border>(first, "TabSurface");
        var presenter = Part<ContentPresenter>(first, "ContentSite");
        var indicator = Part<Border>(first, "SelectionIndicator");
        foreach (UiTheme theme in Themes)
        {
            ThemeService.SetTheme(theme);
            foreach (Dock placement in new[] { Dock.Top, Dock.Bottom, Dock.Left, Dock.Right })
            {
                tabs.TabStripPlacement = placement;
                tabs.SelectedIndex = 0;
                Layout(window);
                Check(ReferenceEquals(surface, Part<Border>(first, "TabSurface")), "Live theme/placement does not rebuild tab chrome");
                Check(presenter.RecognizesAccessKey && Equals(presenter.Content, first.Header), "Tab header keeps content/access-key contract");
                Check(firstContent.IsVisible && !secondContent.IsVisible && ReferenceEquals(tabs.SelectedContent, firstContent),
                    "Native selected-content presenter retains the correct page");
                var page = Part<ContentPresenter>(tabs, "PART_SelectedContentHost");
                Check(page.VerticalAlignment == VerticalAlignment.Stretch && page.HorizontalAlignment == HorizontalAlignment.Stretch,
                    "Centering tab labels must not center the content page");
                ColorIs(surface.Background, Token(window, "Brush.AccentSubtle"), $"Selected tab surface / {theme} / {placement}");
                ColorIs(first.Foreground, Token(window, "Brush.TextPrimary"), "Selected tab contrast token");
                PixelIs(tabs, surface, surface.ActualWidth - 8, surface.ActualHeight / 2,
                    Token(window, "Brush.AccentSubtle"), "Selected tab chrome actually renders themed fill");
                Check(indicator.IsVisible, "Selected tab has visible accent indicator");
                bool vertical = placement is Dock.Left or Dock.Right;
                Check(vertical ? Math.Abs(indicator.ActualWidth - 2) < 0.5 && indicator.ActualHeight > 10
                               : Math.Abs(indicator.ActualHeight - 2) < 0.5 && indicator.ActualWidth > 10,
                    $"Selection indicator follows tab-strip orientation ({placement}: {indicator.ActualWidth:R}x{indicator.ActualHeight:R})");
                Check(placement switch
                {
                    Dock.Top => indicator.VerticalAlignment == VerticalAlignment.Bottom,
                    Dock.Bottom => indicator.VerticalAlignment == VerticalAlignment.Top,
                    Dock.Left => indicator.HorizontalAlignment == HorizontalAlignment.Right,
                    _ => indicator.HorizontalAlignment == HorizontalAlignment.Left
                }, "Accent indicator is on content-facing edge for every placement");
                tabs.SelectedIndex = 1;
                Layout(window);
                Check(!firstContent.IsVisible && secondContent.IsVisible && !indicator.IsVisible,
                    "Switching native selection updates pages and header indicator");
                ColorIs(surface.Background, Token(window, "Brush.Surface"), "Unselected tab uses themed normal surface");
                // Exercise WPF's actual access-key manager rather than calling selection directly.
                var source = PresentationSource.FromVisual(window)!;
                Check(AccessKeyManager.IsKeyRegistered(source, "F"), "Tab header registers its access key");
                AccessKeyManager.ProcessKey(source, "F", false);
                Layout(window);
                Check(first.IsSelected && firstContent.IsVisible, "Native access-key route selects its tab and page");
            }
            var headerTemplate = new DataTemplate();
            first.HeaderTemplate = headerTemplate;
            first.HeaderStringFormat = "Header: {0}";
            Layout(window);
            Check(ReferenceEquals(presenter.ContentTemplate, headerTemplate) && presenter.ContentStringFormat == first.HeaderStringFormat,
                "ContentSource=Header forwards consumer header template and string format");
            first.HeaderTemplate = null;
            first.HeaderStringFormat = null;
            tabs.IsEnabled = false;
            Layout(window);
            ColorIs(first.Foreground, Token(window, "Brush.TextDisabled"), "Disabled selected tab retains disabled text token");
            Check(tabs.Opacity == 1 && first.Opacity == 1, "Disabled tabs do not composite opacity over token colors");
            tabs.IsEnabled = true;
        }
    }

    private static void VerifyTree(Window window)
    {
        var state = new TreeState();
        var root = new TreeViewItem { Header = "_Root" };
        var child = new TreeViewItem { Header = "Child" };
        root.Items.Add(child);
        foreach (int i in Enumerable.Range(0, 200)) root.Items.Add("Node " + i);
        root.SetBinding(TreeViewItem.IsExpandedProperty, new Binding(nameof(TreeState.Expanded)) { Source = state, Mode = BindingMode.TwoWay });
        root.SetBinding(TreeViewItem.IsSelectedProperty, new Binding(nameof(TreeState.Selected)) { Source = state, Mode = BindingMode.TwoWay });
        var tree = new TreeView { Height = 190, VerticalAlignment = VerticalAlignment.Top };
        tree.Items.Add(root);
        window.Content = tree;
        state.Expanded = true;
        Layout(window);
        var header = Part<Border>(root, "HeaderSurface");
        var presenter = Part<ContentPresenter>(root, "PART_Header");
        var host = Part<ItemsPresenter>(root, "ItemsHost");
        var expander = Part<ToggleButton>(root, "Expander");
        var glyph = Part<ShapePath>(expander, "ExpanderGlyph");
        foreach (UiTheme theme in Themes)
        {
            ThemeService.SetTheme(theme);
            state.Selected = true;
            state.Expanded = true;
            Layout(window);
            Check(ReferenceEquals(header, Part<Border>(root, "HeaderSurface")), "Tree chrome survives live theme switches");
            Check(presenter.RecognizesAccessKey && Equals(presenter.Content, root.Header), "Native PART_Header preserves content and access keys");
            Check(host.IsVisible && expander.IsChecked == true && child.IsVisible, "Bound expansion opens native child hierarchy");
            Check(VirtualizingPanel.GetIsVirtualizing(tree) && VirtualizingPanel.GetIsVirtualizing(root)
                && VirtualizingPanel.GetVirtualizationMode(tree) == VirtualizationMode.Recycling,
                "Tree keeps recycling virtualization enabled");
            Check(Descendants<VirtualizingStackPanel>(host).Any(p => p.IsItemsHost)
                && Descendants<TreeViewItem>(tree).Count() < root.Items.Count,
                "Native items host actually virtualizes expanded descendants");
            ColorIs(header.Background, Token(window, "Brush.AccentSubtle"), $"Selected tree header / {theme}");
            PixelIs(tree, header, header.ActualWidth - 10, header.ActualHeight / 2,
                Token(window, "Brush.AccentSubtle"), "Tree selected header fill is rendered");
            ColorIs(glyph.Stroke, Token(window, "Brush.TextSecondary"), "Tree expander uses themed stroke");
            Check(glyph.IsVisible && HasInk(tree, glyph, Token(window, "Brush.AccentSubtle")) && glyph.RenderTransform is RotateTransform { Angle: 90 },
                "Expanded tree chevron is a rendered downward vector");
            Check(child.TranslatePoint(new Point(), tree).X > root.TranslatePoint(new Point(), tree).X,
                "Child hierarchy retains native indentation");
            Check(Part<ToggleButton>(child, "Expander").Visibility == Visibility.Hidden,
                "Leaf expander is hidden without dropping hierarchy indent");
            child.IsSelected = true;
            Layout(window);
            Check(ReferenceEquals(tree.SelectedItem, child) && !state.Selected && root.GetBindingExpression(TreeViewItem.IsSelectedProperty) is not null,
                "Native child selection updates root model without replacing its selection binding");
            Check(header.Background is SolidColorBrush { Color.A: 0 }, "Child selection does not paint ancestor/subtree as selected");
            state.Selected = true;
            Layout(window);
            Check(ReferenceEquals(tree.SelectedItem, root), "Model selection still reaches tree after native selection change");
            Check(root.Focus(), "Keyboard can focus real tree container");
            SendKey(root, Key.Left);
            Layout(window);
            Check(!state.Expanded && expander.IsChecked == false && host.Visibility == Visibility.Collapsed,
                "Native Left collapses tree and writes through model/expander bindings");
            SendKey(root, Key.Right);
            Layout(window);
            Check(state.Expanded && host.IsVisible && expander.IsChecked == true,
                "Native Right expands tree without replacing binding");
            ((IToggleProvider)new ToggleButtonAutomationPeer(expander)).Toggle();
            Layout(window);
            Check(!state.Expanded && !root.IsExpanded, "Native expander toggle writes through to model");
            ((IToggleProvider)new ToggleButtonAutomationPeer(expander)).Toggle();
            Layout(window);
            Check(state.Expanded && root.GetBindingExpression(TreeViewItem.IsExpandedProperty) is not null,
                "Repeated native expander toggle preserves consumer binding");
            tree.IsEnabled = false;
            Layout(window);
            ColorIs(root.Foreground, Token(window, "Brush.TextDisabled"), "Disabled tree header text token");
            ColorIs(glyph.Stroke, Token(window, "Brush.TextDisabled"), "Disabled expander stroke token");
            Check(tree.Opacity == 1 && root.Opacity == 1 && expander.Opacity == 1, "Disabled tree colors are not dimmed twice");
            tree.IsEnabled = true;
        }
    }

    private static void VerifySidebar(Window window)
    {
        var sidebar = new ListBox
        {
            Style = (Style)window.FindResource("NavigationSidebar"), Width = 240, Height = 180,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
        };
        sidebar.Items.Add("Overview");
        sidebar.Items.Add("Data");
        window.Content = sidebar;
        Layout(window);
        var item = (ListBoxItem)sidebar.ItemContainerGenerator.ContainerFromIndex(0);
        var surface = Part<Border>(item, "NavigationSurface");
        Check(ReferenceEquals(item.Style.BasedOn, window.FindResource("Ui.ListBoxItem")), "NavigationItem derives from normal list-item contract");
        Check(sidebar.BorderThickness == new Thickness(0) && item.BorderThickness == new Thickness(0)
            && sidebar.Background is SolidColorBrush { Color.A: 0 }, "Opt-in sidebar is transparent and unboxed");
        Check(surface.CornerRadius.TopLeft > 0 && surface.ActualWidth >= sidebar.ActualWidth - 20,
            "Navigation item surface is rounded and spans sidebar width");
        foreach (UiTheme theme in Themes)
        {
            ThemeService.SetTheme(theme);
            sidebar.SelectedIndex = 0;
            Layout(window);
            ColorIs(surface.Background, Token(window, "Brush.AccentSubtle"), "Selected sidebar surface / " + theme);
            ColorIs(item.Foreground, Token(window, "Brush.TextPrimary"), "Selected sidebar text / " + theme);
            PixelIs(sidebar, surface, surface.ActualWidth - 10, surface.ActualHeight / 2,
                Token(window, "Brush.AccentSubtle"), "Sidebar selection actually renders themed fill");
            sidebar.SelectedIndex = 1;
            Layout(window);
            Check(surface.Background is SolidColorBrush { Color.A: 0 }, "Unselected sidebar item returns to transparent chrome");
            item.IsEnabled = false;
            Layout(window);
            ColorIs(item.Foreground, Token(window, "Brush.TextDisabled"), "Disabled navigation text token");
            Check(item.Opacity == 1, "Navigation disabled text is not composited again");
            item.IsEnabled = true;
        }
    }

    private static void ClickHeader(DataGridColumnHeader header) => typeof(DataGridColumnHeader)
        .GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(header, null);

    private static void Drag(Thumb thumb, double delta)
    {
        thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        thumb.RaiseEvent(new DragDeltaEventArgs(delta, 0) { RoutedEvent = Thumb.DragDeltaEvent });
        thumb.RaiseEvent(new DragCompletedEventArgs(delta, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
    }

    private static void SendKey(UIElement element, Key key) => element.RaiseEvent(new KeyEventArgs(
        Keyboard.PrimaryDevice, PresentationSource.FromVisual(element)!, Environment.TickCount, key)
        { RoutedEvent = Keyboard.KeyDownEvent });

    private static void Layout(Window window)
    {
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }

    private static T Part<T>(Control owner, string name) where T : DependencyObject
    {
        owner.ApplyTemplate();
        Check(owner.Template.FindName(name, owner) is T, owner.GetType().Name + " missing " + name);
        return (T)owner.Template.FindName(name, owner);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static Color Token(Window window, string name) => ((SolidColorBrush)window.FindResource(name)).Color;
    private static void ColorIs(Brush? brush, Color expected, string message) => Check(brush is SolidColorBrush solid && solid.Color == expected, message);

    private static RenderTargetBitmap Render(FrameworkElement element)
    {
        Check(element.IsVisible && element.ActualWidth > 0 && element.ActualHeight > 0, "Rendered probe has visible nonzero layout");
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        return bitmap;
    }

    private static void PixelIs(FrameworkElement root, FrameworkElement target, double x, double y, Color expected, string message)
    {
        Point point = target.TranslatePoint(new Point(x, y), root);
        RenderTargetBitmap bitmap = Render(root);
        int px = (int)Math.Floor(point.X), py = (int)Math.Floor(point.Y);
        Check(px >= 0 && py >= 0 && px < bitmap.PixelWidth && py < bitmap.PixelHeight, "Pixel probe lies inside rendered root");
        byte[] bytes = new byte[4];
        bitmap.CopyPixels(new Int32Rect(px, py, 1, 1), bytes, 4, 0);
        Color actual = Color.FromArgb(bytes[3], bytes[2], bytes[1], bytes[0]);
        Check(actual == expected, $"{message}: expected={expected}, actual={actual}");
    }

    private static bool HasInk(ShapePath path)
    {
        RenderTargetBitmap bitmap = Render(path);
        byte[] pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] > 32) return true;
        return false;
    }

    private static bool HasInk(FrameworkElement root, ShapePath target, Color surface)
    {
        RenderTargetBitmap bitmap = Render(root);
        Point origin = target.TranslatePoint(new Point(), root);
        int left = Math.Max(0, (int)Math.Floor(origin.X));
        int top = Math.Max(0, (int)Math.Floor(origin.Y));
        int right = Math.Min(bitmap.PixelWidth, (int)Math.Ceiling(origin.X + target.ActualWidth));
        int bottom = Math.Min(bitmap.PixelHeight, (int)Math.Ceiling(origin.Y + target.ActualHeight));
        if (right <= left || bottom <= top) return false;
        var rect = new Int32Rect(left, top, right - left, bottom - top);
        byte[] pixels = new byte[rect.Width * rect.Height * 4];
        bitmap.CopyPixels(rect, pixels, rect.Width * 4, 0);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] < 32) continue;
            var actual = Color.FromArgb(pixels[i + 3], pixels[i + 2], pixels[i + 1], pixels[i]);
            if (actual != surface) return true;
        }
        return false;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("DataChromeSpecs: " + message);
        checks++;
    }

    public sealed class GridRecord
    {
        public string Name { get; set; } = "";
        public bool Semantic { get; set; }
    }

    private sealed class TreeState : INotifyPropertyChanged
    {
        private bool expanded, selected;
        public bool Expanded { get => expanded; set { if (expanded == value) return; expanded = value; PropertyChanged?.Invoke(this, new(nameof(Expanded))); } }
        public bool Selected { get => selected; set { if (selected == value) return; selected = value; PropertyChanged?.Invoke(this, new(nameof(Selected))); } }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
