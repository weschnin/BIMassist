using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BIMassist.UI.Services;
internal static class Program
{
    static int checks;
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); checks++; }
    static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    public sealed class Row { public string Name { get; set; } = ""; }
    static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    static void VerifyStates(Window window)
    {
        var scroller = new ScrollViewer { Content = new Border { Height = 2000, Width = 2000 }, Height = 150, Width = 400, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        window.Content = scroller; Pump(); window.UpdateLayout();
        var scrollBar = Descendants<System.Windows.Controls.Primitives.ScrollBar>(scroller).First(b => b.Orientation == Orientation.Vertical);
        Check(scrollBar.Template.FindName("PART_Track", scrollBar) is System.Windows.Controls.Primitives.Track, "Native scrollbar track");
        var scrollTrack = (System.Windows.Controls.Primitives.Track)scrollBar.Template.FindName("PART_Track", scrollBar);
        Check(scrollTrack.Thumb.Template.FindName("ThumbSurface", scrollTrack.Thumb) is Border, "Scrollbar thumb themed");
        scroller.ScrollToVerticalOffset(120); Pump(); Check(scroller.VerticalOffset > 0, "Native scroll offset");
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = 40, TickFrequency = 10, IsSnapToTickEnabled = true };
        var date = new DatePicker { SelectedDate = new DateTime(2026, 12, 5) };
        var panel = new StackPanel(); panel.Children.Add(slider); panel.Children.Add(date); window.Content = panel; Pump();
        Check(slider.Template.FindName("PART_Track", slider) is System.Windows.Controls.Primitives.Track, "Native slider track");
        var track = (System.Windows.Controls.Primitives.Track)slider.Template.FindName("PART_Track", slider);
        Check(track.Thumb.Template.FindName("ThumbSurface", track.Thumb) is Border, "Slider thumb has explicit theme surface");
        Slider.IncreaseLarge.Execute(null, slider); Check(slider.Value > 40, "Native slider large-step command");
        date.IsDropDownOpen = true; Pump();
        Check(date.Template.FindName("PART_Popup", date) is System.Windows.Controls.Primitives.Popup { IsOpen: true }, "Native date popup");
        var popup = (System.Windows.Controls.Primitives.Popup)date.Template.FindName("PART_Popup", date);
        var calendar = Descendants<Calendar>(popup.Child).First();
        Check(calendar.SelectedDate == date.SelectedDate, "Native calendar selection binding");
        var calendarItem = Descendants<System.Windows.Controls.Primitives.CalendarItem>(calendar).First();
        Check(calendarItem.Template.FindName("CalendarSurface", calendarItem) is Border, "Calendar popup explicit theme surface");
        calendar.DisplayMode = CalendarMode.Year; Pump();
        Check(((Grid)calendarItem.Template.FindName("PART_YearView", calendarItem)).IsVisible, "Calendar year mode native transition");
        calendar.DisplayMode = CalendarMode.Decade; Pump();
        Check(Descendants<System.Windows.Controls.Primitives.CalendarButton>(calendar).Any(), "Calendar decade buttons native population");
        calendar.DisplayMode = CalendarMode.Month; Pump();
        Check(Descendants<System.Windows.Controls.Primitives.CalendarDayButton>(calendar).Count() == 42, "Native calendar month day population");
        date.IsDropDownOpen = false;
        var text = new TextBox { Text = "state" }; panel.Children.Add(text); Pump(); text.Focus(); Pump();
        Check(text.IsKeyboardFocusWithin, "Keyboard focus reaches native text editor");
        Check(((SolidColorBrush)text.BorderBrush).Color == ((SolidColorBrush)window.FindResource("Brush.Accent")).Color, "Keyboard focus accent");
        var binding = new System.Windows.Data.Binding("Name") { Source = new Row(), Mode = System.Windows.Data.BindingMode.TwoWay };
        text.SetBinding(TextBox.TextProperty, binding);
        System.Windows.Controls.Validation.MarkInvalid(text.GetBindingExpression(TextBox.TextProperty)!, new ValidationError(new ExceptionValidationRule(), text.GetBindingExpression(TextBox.TextProperty)!, "Invalid", null)); Pump();
        Check(((SolidColorBrush)text.BorderBrush).Color == ((SolidColorBrush)window.FindResource("Brush.Error")).Color, "Validation border overrides focus");
        text.IsEnabled = false; Pump(); Check(((SolidColorBrush)text.Foreground).Color == ((SolidColorBrush)window.FindResource("Brush.TextDisabled")).Color, "Disabled foreground");
        foreach (UiTheme theme in new[] {UiTheme.Light, UiTheme.Dark})
        {
            ThemeService.SetTheme(theme); Pump();
            var primary = new Button { Style = (Style)window.FindResource("PrimaryButton"), Content = "Primary" }; panel.Children.Add(primary); Pump();
            Check(((SolidColorBrush)primary.Foreground).Color == ((SolidColorBrush)window.FindResource("Brush.TextOnAccent")).Color, "Primary uses on-accent text in " + theme);
        }
    }
    static void VerifyRetainedControls(Window window)
    {
        var panel = new StackPanel(); var list = new ListBox { ItemsSource = new[] {"One", "Two"}, Height = 60 }; var view = new ListView { ItemsSource = new[] {new Row { Name = "Listed" }}, Height = 60, View = new GridView() };
        ((GridView)view.View).Columns.Add(new GridViewColumn { Header = "Name", DisplayMemberBinding = new System.Windows.Data.Binding("Name") });
        var expander = new Expander { Header = "Header", Content = new TextBox { Text = "Expanded" } };
        var group = new GroupBox { Header = "Group", Content = new TextBox { Text = "Grouped" } };
        var progress = new ProgressBar { IsIndeterminate = true, Height = 10 };
        var status = new System.Windows.Controls.Primitives.StatusBar(); status.Items.Add(new System.Windows.Controls.Primitives.StatusBarItem { Content = "Ready" });
        var toggle = new System.Windows.Controls.Primitives.ToggleButton { Content = "Switch", Style = (Style)window.FindResource("ToggleSwitch") };
        var firstRadio = new RadioButton { GroupName = "Group", IsChecked = true }; var secondRadio = new RadioButton { GroupName = "Group" };
        foreach (var item in new FrameworkElement[] {list, view, expander, group, progress, status, toggle, firstRadio, secondRadio}) panel.Children.Add(item);
        window.Content = panel; Pump(); list.SelectedIndex = 1; view.SelectedIndex = 0; expander.IsExpanded = true; secondRadio.IsChecked = true; Pump();
        Check(list.SelectedItem?.ToString() == "Two" && view.SelectedItem is Row, "Native lists retain selection");
        Check(((FrameworkElement)expander.Content).IsVisible && ((FrameworkElement)group.Content).IsVisible, "Native expander/group content");
        Check(progress.IsIndeterminate && progress.Template.FindName("PART_Indicator", progress) is FrameworkElement, "Native indeterminate progress template");
        Check(firstRadio.IsChecked == false && secondRadio.IsChecked == true, "Native radio grouping");
        ((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(toggle)).Toggle(); Pump(); Check(toggle.IsChecked == true, "Toggle switch native automation click");
        var icon = new BIMassist.UI.Controls.VectorIcon { Geometry = (Geometry)window.FindResource("Icon.Building") };
        var button = new Button { Foreground = (Brush)window.FindResource("Brush.Warning"), Content = icon }; panel.Children.Add(button); Pump();
        Check(ReferenceEquals(icon.Foreground, button.Foreground), "VectorIcon inherits Foreground");
        Check(!icon.Focusable && !icon.IsHitTestVisible && icon.ActualWidth == 20, "Decorative icon does not intercept focus or input");
        var tooltip = new ToolTip { Content = "Description", PlacementTarget = button }; ThemeService.Apply(tooltip);
        tooltip.IsOpen = true; Pump();
        Check(tooltip.IsOpen && tooltip.Template is not null, "Themed native tooltip opens"); tooltip.IsOpen = false;
    }
    static void VerifyNativeData(Window window)
    {
        var rows = new System.Collections.ObjectModel.ObservableCollection<Row>(Enumerable.Range(0, 200).Select(i => new Row { Name = i.ToString("D3") }));
        var grid = new DataGrid { ItemsSource = rows, AutoGenerateColumns = false, Height = 240 };
        grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new System.Windows.Data.Binding("Name") { Mode = System.Windows.Data.BindingMode.TwoWay }, SortMemberPath = "Name" });
        window.Content = grid; Pump(); window.UpdateLayout();
        Check(grid.EnableRowVirtualization && grid.EnableColumnVirtualization && VirtualizingPanel.GetIsVirtualizing(grid), "DataGrid virtualization retained");
        Check(Descendants<DataGridRow>(grid).Count() < rows.Count, "DataGrid actually virtualizes rows");
        grid.SelectedItem = rows[0]; grid.CurrentCell = new DataGridCellInfo(rows[0], grid.Columns[0]);
        Check(grid.BeginEdit(), "Native DataGrid BeginEdit"); Pump();
        var editor = Descendants<TextBox>(grid).First(); editor.Text = "Edited";
        Check(grid.CommitEdit(DataGridEditingUnit.Cell, true) && grid.CommitEdit(DataGridEditingUnit.Row, true), "Native DataGrid CommitEdit");
        Check(rows[0].Name == "Edited", "DataGrid binding updates original item");
        var header = Descendants<System.Windows.Controls.Primitives.DataGridColumnHeader>(grid).First(h => h.Column == grid.Columns[0]);
        // WPF's header peer does not provide Invoke. Exercise its native click path directly.
        typeof(System.Windows.Controls.Primitives.DataGridColumnHeader).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(header, null); Pump();
        Check(grid.Items.SortDescriptions.Count == 1, "Native header invocation sorts grid");
        Check(grid.ClipboardCopyMode == DataGridClipboardCopyMode.IncludeHeader && System.Windows.Input.ApplicationCommands.Copy.CanExecute(null, grid), "Native clipboard route retained without mutating user clipboard");
        grid.SelectAll(); Check(grid.SelectedItems.OfType<Row>().Count() == rows.Count,  $"Native virtualized SelectAll: selected={grid.SelectedItems.Count} rows={rows.Count}");
        var tree = new TreeView(); var parent = new TreeViewItem { Header = "Parent" }; var child = new TreeViewItem { Header = "Child" }; parent.Items.Add(child); tree.Items.Add(parent);
        window.Content = tree; Pump(); parent.IsExpanded = true; child.IsSelected = true; Pump();
        Check(parent.IsExpanded && ReferenceEquals(tree.SelectedItem, child), "Native tree expansion and selection");
        Check(VirtualizingPanel.GetIsVirtualizing(tree), "Tree virtualization enabled");
        var tabs = new TabControl(); tabs.Items.Add(new TabItem { Header = "First", Content = new TextBox() }); tabs.Items.Add(new TabItem { Header = "Second", Content = new TextBox() });
        window.Content = tabs; Pump(); tabs.SelectedIndex = 1; Pump(); Check(tabs.SelectedContent is TextBox && tabs.SelectedIndex == 1, "Native tab selection content");
    }
    static void VerifyPopups(Window window)
    {
        var button = new Button { Content = "Menu target" }; var menu = new ContextMenu(); var submenu = new MenuItem { Header = "More" }; submenu.Items.Add(new MenuItem { Header = "Nested" }); menu.Items.Add(submenu); button.ContextMenu = menu;
        window.Content = button; Pump(); ThemeService.Apply(menu); menu.PlacementTarget = button; menu.IsOpen = true; Pump(); submenu.IsSubmenuOpen = true; Pump();
        Check(submenu.Template.FindName("PART_Popup", submenu) is System.Windows.Controls.Primitives.Popup { IsOpen: true } popup && popup.Child is not null, "Native submenu popup part");
        var part = (System.Windows.Controls.Primitives.Popup)submenu.Template.FindName("PART_Popup", submenu);
        var surface = Descendants<Border>(part.Child).FirstOrDefault(b => b.Name == "SubmenuSurface");
        Check(surface is not null, "Submenu has explicitly themed popup surface");
        ThemeService.SetTheme(UiTheme.Light); Pump();
        Check(((SolidColorBrush)surface!.Background).Color == ((SolidColorBrush)window.FindResource("Brush.SurfaceElevated")).Color, "Submenu live Light surface");
        ThemeService.SetTheme(UiTheme.Dark); Pump();
        Check(((SolidColorBrush)surface.Background).Color == ((SolidColorBrush)window.FindResource("Brush.SurfaceElevated")).Color, "Submenu live Dark surface");
        submenu.IsSubmenuOpen = false; menu.IsOpen = false;
    }
    [STAThread] static int Main()
    {
        try {
            var window = new Window { Width = 800, Height = 700, ShowInTaskbar = false };
            ThemeService.Apply(window);

            foreach (string key in new[] {"Ui.Button", "PrimaryButton", "SecondaryButton", "OutlineButton", "GhostButton", "DangerButton", "IconButton", "NavigationButton"})
                Check(window.TryFindResource(key) is Style, "Missing component resource: " + key);

            foreach (string type in new[] {"TextBox", "PasswordBox", "ComboBox", "ComboBoxItem", "CheckBox", "RadioButton", "ToggleButton", "Slider", "DatePicker"})
                Check(window.TryFindResource("Ui." + type) is Style, "Missing input resource: " + type);
            Check(window.TryFindResource("ToggleSwitch") is Style, "Missing ToggleSwitch");
            foreach (string type in new[] {"DataGrid", "DataGridColumnHeader", "DataGridRow", "DataGridCell", "ListBox", "ListBoxItem", "ListView", "ListViewItem", "TreeView", "TreeViewItem", "TabControl", "TabItem", "Expander", "GroupBox", "ScrollViewer", "ScrollBar", "ToolTip", "ContextMenu", "MenuItem", "StatusBar", "ProgressBar"})
                Check(window.TryFindResource("Ui." + type) is Style, "Missing native style: " + type);
            foreach (string key in new[] {"Card", "SectionHeader"}) Check(window.TryFindResource(key) is Style, "Missing " + key);

            foreach (string name in new[] {"Dashboard", "Layers", "Settings", "Search", "Filter", "Refresh", "Export", "Import", "Save", "Folder", "Add", "Delete", "Edit", "Check", "Warning", "Error", "Information", "Close", "ChevronDown", "ChevronRight", "ArrowLeft", "ArrowRight", "Visibility", "VisibilityOff", "Building", "Box", "Grid", "Table", "List", "Sun", "Moon"})
                Check(window.TryFindResource("Icon." + name) is Geometry geometry && !geometry.Bounds.IsEmpty && geometry.Bounds.Left >= 0 && geometry.Bounds.Top >= 0 && geometry.Bounds.Right <= 24 && geometry.Bounds.Bottom <= 24, "Missing/invalid original 24x24 icon: " + name);
            Check(typeof(Program).Assembly.GetType("BIMassist.UI.Controls.VectorIcon") is not null, "Missing VectorIcon");
            var text = new TextBox { Text = "editable" };
            var password = new PasswordBox { Password = "native" };
            var combo = new ComboBox { IsEditable = true, ItemsSource = new[] {"Alpha", "Beta"}, SelectedIndex = 1 };
            var check = new CheckBox { IsThreeState = true, IsChecked = null, Content = "Indeterminate" };
            var panel = new StackPanel(); panel.Children.Add(text); panel.Children.Add(password); panel.Children.Add(combo); panel.Children.Add(check);
            window.Content = panel; window.Show(); Pump();
            Check(text.Template.FindName("PART_ContentHost", text) is ScrollViewer, "Native TextBox content host");
            Check(password.Template.FindName("PART_ContentHost", password) is ScrollViewer, "Native PasswordBox content host");
            text.SelectAll(); text.SelectedText = "changed"; Check(text.Text == "changed", "Native text selection/replacement");
            text.IsReadOnly = true; Check(text.IsReadOnly && text.IsEnabled, "Read-only stays selectable");
            var editableNotes = new TextBox { Text = "Erste Zeile\nZweite Zeile", AcceptsReturn = true, Height = 96 };
            var longText = new TextBox { Text = "Langtext", IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Height = 96 };
            panel.Children.Add(editableNotes);
            panel.Children.Add(longText);
            Pump();
            foreach (var box in new[] { editableNotes, longText })
                Check(box.VerticalContentAlignment == VerticalAlignment.Top && box.GetRectFromCharacterIndex(0).Top < 24,
                    "Multiline content starts at the top even in a tall TextBox");
            Check(text.VerticalContentAlignment == VerticalAlignment.Center, "Compact single-line inputs keep centered alignment");
            Check(combo.SelectedItem?.ToString() == "Beta", "ComboBox selected value");
            combo.IsDropDownOpen = true; Pump();
            Check(combo.Template.FindName("PART_Popup", combo) is System.Windows.Controls.Primitives.Popup { IsOpen: true }, "Native combo popup opens");
            Check(combo.Template.FindName("PART_EditableTextBox", combo) is TextBox, "Editable combo part");
            combo.IsDropDownOpen = false;
            Check(check.IsChecked is null, "Indeterminate check state retained");
            VerifyStates(window);
            VerifyRetainedControls(window);
            VerifyNativeData(window);
            VerifyPopups(window);
            InputContractSpecs.Run(window);
            DataChromeSpecs.Run(window);
            ThemeScopeSpecs.Run(window);
            window.Close();
            Console.WriteLine($"PASS UiKitComponentTests: {checks} assertions"); return 0;
        } catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
