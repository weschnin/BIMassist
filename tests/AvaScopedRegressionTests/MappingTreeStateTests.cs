using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using BIMassist.Ava.Core;
using BIMassist.Ava.Views;

internal static class MappingTreeStateTests
{
    internal static void Run()
    {
        var template = OverlapDiagnosticsTests.Fixture();
        template.BgkCatalog.Entries.Add(new("00", "Parent", "", [new("110", "Parent type")]));
        template.BgkCatalog.Entries.Add(new("00-01", "Nested", "", [new("110", "Nested type")]));
        template.BgkCatalog.Entries.Add(new("00-02", "Empty nested BGK", "", []));
        var rule = OverlapDiagnosticsTests.Rule("one"); rule.BgkKey = "00-01";
        using var owner = new WindowScope(new MappingEditorWindow(template, rule));
        var window = owner.Window;
        var tabs = ((DockPanel)window.Content).Children.OfType<TabControl>().Single(); tabs.SelectedIndex = 0;
        window.Show(); Pump(window);
        var tree = Field<TreeView>(window, "bgk");
        Check(tree.Items.Cast<TreeViewItem>().Select(NodeKey).SequenceEqual(["bgk:00", "bgk:13-05"]),
            "BGK tree must expose real first-level rows without a synthetic root");
        Check(NodeKey((TreeViewItem)tree.SelectedItem) == "typ:00-01:110" && Find(tree, "bgk:00").IsExpanded
            && Find(tree, "bgk:00-01").IsExpanded && !Find(tree, "bgk:13-05").IsExpanded,
            "Initial open must reveal only the exact saved type path");
        Field<Button>(window, "bgkExpandAll").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(All(tree).All(item => item.IsExpanded), "Expand all must open every level");
        Field<Button>(window, "bgkCollapseAll").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(All(tree).All(item => !item.IsExpanded), "Collapse all must close first-level BGK rows too");
        Check(window.BuildRule().BgkKey == "00-01" && window.BuildRule().TypeNumber == "110", "Collapse must not retarget the saved mapping");
        Refresh(window); Pump(window);
        Check(All(tree).All(item => !item.IsExpanded), "Refresh must not reopen the saved type path after a user collapse");
        Check(window.BuildRule().BgkKey == "00-01" && window.BuildRule().TypeNumber == "110", "Refresh must retain the logical target under collapsed ancestors");
        Field<TextBox>(window, "bgkSearch").Text = "not-a-real-bgk"; Pump(window);
        Check(tree.Items.Count == 0 && window.BuildRule().BgkKey == "00-01", "A filter hiding selection must not retarget the mapping");
        Field<TextBox>(window, "bgkSearch").Text = ""; Pump(window);
        Check(All(tree).All(item => !item.IsExpanded), "Clearing a filter must retain the user's collapse state");
        Find(tree, "bgk:00").IsExpanded = true;
        Find(tree, "bgk:00-01").IsExpanded = true;
        Find(tree, "typ:00-01:110").IsSelected = true;
        Refresh(window); Pump(window);
        Check(Find(tree, "bgk:00").IsExpanded && Find(tree, "bgk:00-01").IsExpanded
            && !Find(tree, "bgk:13-05").IsExpanded && NodeKey((TreeViewItem)tree.SelectedItem) == "typ:00-01:110",
            "Refresh must preserve selective expansion and the exact selected type");
        Console.WriteLine("PASS mapping tree initial exact path, no synthetic root, expand/collapse, refresh/filter target retention");
        Find(tree, "bgk:00-02").IsSelected = true;
        Check(Field<string>(window, "selectedBgkKey") == "00-02" && Field<string>(window, "selectedTypeNumber") == "",
            "An empty nested BGK is still a BGK, never a type of its parent");
        Refresh(window); Pump(window);
        Check(NodeKey((TreeViewItem)tree.SelectedItem) == "bgk:00-02", "Refresh must restore a selected BGK independently of whether it has children");
        Find(tree, "typ:00:110").IsSelected = true;
        Check(window.BuildRule().BgkKey == "00" && window.BuildRule().TypeNumber == "110",
            "A BGK containing both nested BGKs and its own types must retain exact type ownership");
        Console.WriteLine("PASS key-prefix identity for empty/nested BGKs and mixed BGK/type children");
        TestScrollRetention();
        TestSupplementPositionLabel();
    }

    private static void TestSupplementPositionLabel()
    {
        var template = OverlapDiagnosticsTests.Fixture();
        template.LvSupplements = [new("supplement", new("boq", "", []), "", "03", "Project service", "St", "Details") { IsUnresolved = true }];
        var rule = OverlapDiagnosticsTests.Rule("supplement");
        using var owner = new WindowScope(new MappingEditorWindow(template, rule));
        var window = owner.Window; window.Show(); Pump(window);
        var grid = Field<DataGrid>(window, "positions");
        var item = grid.Items[0];
        Check((string)item.GetType().GetProperty("Text")!.GetValue(item)! == "Project service",
            "Project supplement metadata must not be appended to the position short text");
        var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
        Check((row.ToolTip as string)?.Contains("nicht eingeordnet", StringComparison.Ordinal) == true,
            "An unresolved supplement still needs its separate warning tooltip");
        Check(grid.RowStyle.BasedOn == (Style)window.FindResource(typeof(DataGridRow)),
            "The warning tooltip must preserve the themed DataGrid row style");
        Console.WriteLine("PASS supplement short text stays clean; unresolved warning retained in row tooltip");
    }

    private static void TestScrollRetention()
    {
        var template = OverlapDiagnosticsTests.Fixture();
        for (int i = 0; i < 100; i++) template.BgkCatalog.Entries.Add(new($"10-{i:000}", new string('W', 100), "", [new("110", "Saved type")]));
        var rule = OverlapDiagnosticsTests.Rule("one"); rule.BgkKey = "10-099";
        using var owner = new WindowScope(new MappingEditorWindow(template, rule));
        var window = owner.Window; window.Width = window.MinWidth; window.Height = window.MinHeight;
        ((DockPanel)window.Content).Children.OfType<TabControl>().Single().SelectedIndex = 0;
        window.Show(); Pump(window);
        var tree = Field<TreeView>(window, "bgk");
        var scroll = VisualChildren(tree).OfType<ScrollViewer>().First();
        var header = (FrameworkElement)Find(tree, "typ:10-099:110").Header;
        var point = header.TranslatePoint(new Point(), scroll);
        Check(point.Y >= 0 && point.Y + header.ActualHeight <= scroll.ViewportHeight + 1,
            "Initial exact saved type header must be scrolled into the actual viewport at minimum window size");
        scroll.ScrollToVerticalOffset(150); scroll.ScrollToHorizontalOffset(20); Pump(window);
        double before = scroll.VerticalOffset, horizontal = scroll.HorizontalOffset;
        Check(before > 0, "Scroll retention fixture must have a nonzero offset");
        Check(horizontal > 0, "Scroll retention fixture must overflow horizontally");
        Refresh(window); Pump(window);
        Check(Math.Abs(scroll.VerticalOffset - before) < 1 && Math.Abs(scroll.HorizontalOffset - horizontal) < 1,
            $"Refresh changed user scroll offsets: ({before}, {horizontal}) -> ({scroll.VerticalOffset}, {scroll.HorizontalOffset})");
        Check(window.BuildRule().BgkKey == "10-099", "Scrolling away and refreshing must retain the saved logical type");
        Field<TextBox>(window, "bgkSearch").Text = "10"; Pump(window);
        scroll.ScrollToVerticalOffset(200); Pump(window); before = scroll.VerticalOffset;
        Refresh(window); Pump(window);
        Check(Field<TextBox>(window, "bgkSearch").Text == "10" && Math.Abs(scroll.VerticalOffset - before) < 1,
            "Refresh must preserve active filter text and scroll without revealing the selection again");
        Console.WriteLine("PASS initial saved header viewport at minimum size, refresh preserves user scroll/filter");
    }

    private static IEnumerable<DependencyObject> VisualChildren(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); yield return child;
            foreach (var nested in VisualChildren(child)) yield return nested;
        }
    }

    internal static T Field<T>(object instance, string name) => (T)instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(instance)!;
    internal static string NodeKey(TreeViewItem item) => ((CatalogTreeNode)item.Tag).Key;
    internal static IEnumerable<TreeViewItem> All(ItemsControl parent) => parent.Items.Cast<TreeViewItem>().SelectMany(item => new[] { item }.Concat(All(item)));
    internal static TreeViewItem Find(TreeView tree, string key) => All(tree).Single(item => NodeKey(item) == key);
    internal static void Refresh(MappingEditorWindow window) => typeof(MappingEditorWindow).GetMethod("RefreshBgkTree", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
    internal static void Pump(Window window) { window.UpdateLayout(); window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); }
    internal static void Check(bool success, string message) => OverlapDiagnosticsTests.Check(success, message);
    private sealed class WindowScope(MappingEditorWindow window) : IDisposable
    {
        internal MappingEditorWindow Window { get; } = window;
        public void Dispose() => Window.Close();
    }
}
