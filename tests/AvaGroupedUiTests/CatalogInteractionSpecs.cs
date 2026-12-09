using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BIMassist.Ava.Core;
using BIMassist.Ava.Views;
using BIMassist.UI.Services;

internal static class CatalogInteractionSpecs
{
    internal static void Run()
    {
        ThemeSelectorIsAtTopRight();
        NewBgkIsCommittedAndRevealedThroughActiveFilter();
        CatalogTypesAreSortedAfterAdding();
        LvActionsUsePlainNames();
        LvPriceLabelsDistinguishMissingFromZero();
        DuplicateMappingIsRevealed();
        SavedScrollSnapshotRestoresBothOffsets();
        RefreshKeepsCatalogViewport();
    }

    private static void ThemeSelectorIsAtTopRight()
    {
        Check(ThemeService.Current == UiTheme.Light, "Default appearance must be Light.");
        var w = Window(new AvaTemplate());
        var old = ThemeService.Current;
        int saves = 0;
        ThemeService.Configure(() => old, _ => saves++);
        try
        {
            w.Show(); Pump(w);
            var selector = w.FindName("AvaThemeSelector") as ComboBox;
            Check(selector != null, "AVA editor lacks its top-right theme selector.");
            Check(selector!.SelectedItem is ComboBoxItem { Tag: UiTheme.Light }, "Theme selector must display the active Light theme.");
            var root = (DockPanel)w.Content;
            var top = selector.TranslatePoint(new Point(), root);
            Check(top.Y < 45 && top.X > root.ActualWidth / 2, "Theme selector must be at the top right.");
            selector.SelectedItem = selector.Items.OfType<ComboBoxItem>().Single(x => Equals(x.Tag, UiTheme.Dark));
            Pump(w);
            Check(ThemeService.Current == UiTheme.Dark && saves == 1, "AVA selector must apply and persist the theme once.");
            ThemeService.SetTheme(UiTheme.Light);
            w.Hide(); w.Show();
            Pump(w);
            Check(selector.SelectedItem is ComboBoxItem { Tag: UiTheme.Light }, "Theme selector must follow external theme changes.");
        }
        finally { ThemeService.Configure(() => old, _ => { }); w.Close(); }
    }

    private static void NewBgkIsCommittedAndRevealedThroughActiveFilter()
    {
        var t = Fixture();
        var w = Window(t);
        try
        {
            w.Show(); Tabs(w).SelectedIndex = 1; Pump(w);
            Field<TextBox>(w, "bgkCatalogSearch").Text = "not present";
            Click(w, "BGK hinzufügen…");
            var child = w.OwnedWindows.OfType<BgkEntryEditorWindow>().Single();
            Field<TextBox>(child, "key").Text = "03-05";
            Field<TextBox>(child, "description").Text = "New nested group";
            Field<TextBox>(child, "typeNumber").Text = "120";
            Field<TextBox>(child, "typeDescription").Text = "Added type";
            Click(child, "Übernehmen"); Pump(w);
            Check(Field<TemplateEditor>(w, "editor").Document.BgkCatalog.Entries.Any(e => e.Key == "03-05"),
                "Accept did not commit a new BGK to the actual catalog.");
            var tree = Field<TreeView>(w, "bgkCatalogTree");
            Check(tree.SelectedItem is TreeViewItem { Tag: CatalogTreeNode { SourceId: "03-05" } },
                "The accepted BGK is not selected/revealed through a stale search filter.");
            Check(Find(tree, "bgk:03").IsExpanded, "New nested BGK must expand its existing parent.");
            InViewport(tree, (TreeViewItem)tree.SelectedItem);
        }
        finally { w.Close(); }
    }

    private static void CatalogTypesAreSortedAfterAdding()
    {
        var t = Fixture();
        t.BgkCatalog.Entries[0] = t.BgkCatalog.Entries[0] with { Types = [new("120", "Later"), new("110", "Earlier")] };
        var types = CatalogTreeModel.BuildBgk(t).Single(n => n.SourceId == "03").Children
            .Where(n => n.Key.StartsWith("typ:", StringComparison.Ordinal)).Select(n => n.SourceId);
        Check(types.SequenceEqual(["110", "120"]), "BGK types must be sorted by their exact keys, not appended in creation order.");
    }

    private static void LvActionsUsePlainNames()
    {
        var w = Window(Fixture());
        try
        {
            foreach (var (name, label) in new[]
            {
                ("LvTitleAdd", "LV-Titel hinzufügen…"), ("LvSupplementAdd", "LV-Position hinzufügen…"),
                ("LvTitleEdit", "LV-Titel bearbeiten…"), ("LvTitleRemove", "LV-Titel löschen…"),
                ("LvSupplementEdit", "LV-Position bearbeiten…"), ("LvSupplementRemove", "LV-Position löschen…"),
                ("LvSupplementUp", "LV-Position nach oben"), ("LvSupplementDown", "LV-Position nach unten")
            }) Check(w.FindName(name) is Button b && Equals(b.Content, label), "Wrong LV action caption: " + name);
        }
        finally { w.Close(); }
    }

    private static void LvPriceLabelsDistinguishMissingFromZero()
    {
        var missing = new LvEntry("missing", "b", ["01"], "01", "Missing", "", "St");
        var zero = missing with { Id = "zero", NumberParts = ["02"], Ordinal = "02", Text = "Zero", UnitPrice = 0m };
        var priced = missing with { Id = "priced", NumberParts = ["03"], Ordinal = "03", Text = "Priced", UnitPrice = 12.5m };
        Check(LvPositionDisplay.Heading(missing) == "01 Missing (0,00 €/St; EP fehlt)", "The fallback amount must be explicitly marked as a missing EP.");
        Check(LvPositionDisplay.Heading(zero) == "02 Zero (0,00 €/St)", "An explicit zero EP must remain visibly zero.");
        Check(LvPositionDisplay.Heading(priced) == "03 Priced (12,50 €/St)", "A positive EP must retain its localized price display.");
    }

    private static void DuplicateMappingIsRevealed()
    {
        var t = Fixture();
        t.LvCatalog.Entries.Add(new("lv", "b", ["01"], "01", "Service", "", "St"));
        var source = new MappingRule { BgkKey = "03", TypeNumber = "110", Positions = [new() { LvItemId = "lv" }] };
        t.Mappings.Add(source);
        var w = Window(t);
        try
        {
            w.Show(); Tabs(w).SelectedIndex = 4; Pump(w);
            var tree = Field<TreeView>(w, "mappings");
            Find(tree, "bgk:03").IsExpanded = true;
            Find(tree, "bgk:03/typ:110").IsExpanded = true;
            var row = Find(tree, "rule:" + source.Id); row.IsSelected = true;
            Pump(w);
            Click(w, "Zuordnung duplizieren"); Pump(w);
            var clone = Field<TemplateEditor>(w, "editor").Document.Mappings.Single(m => m.Id != source.Id);
            Check(tree.SelectedItem is TreeViewItem { Tag: MappingTreeNode node } && node.Rule?.Id == clone.Id,
                "Duplicate must select the exact newly created mapping.");
            InViewport(tree, (TreeViewItem)tree.SelectedItem);
            Check(ReferenceEquals(FocusManager.GetFocusedElement(w), tree.SelectedItem), "Duplicate must focus its visible row.");
        }
        finally { w.Close(); }
    }

    private static void SavedScrollSnapshotRestoresBothOffsets()
    {
        var method = typeof(EditorUi).GetMethod("RememberTreeScroll", BindingFlags.Static | BindingFlags.NonPublic);
        Check(method != null, "Tree actions need an explicit reusable scroll snapshot.");
        var tree = new TreeView();
        for (int i = 0; i < 80; i++) tree.Items.Add(new TreeViewItem { Header = new string('W', 200) + i });
        var host = new Window { Content = tree, Width = 400, Height = 300, ShowInTaskbar = false };
        ThemeService.Apply(host);
        try
        {
            host.Show(); Pump(host);
            var scroll = Visual<ScrollViewer>(tree).First();
            scroll.ScrollToVerticalOffset(20); scroll.ScrollToHorizontalOffset(100); Pump(host);
            var top = scroll.VerticalOffset; var left = scroll.HorizontalOffset;
            Check(top > 0 && left > 0, "Scroll snapshot fixture must scroll on both axes.");
            var restore = (Action)method!.Invoke(null, [tree])!;
            scroll.ScrollToTop(); scroll.ScrollToLeftEnd(); Pump(host);
            restore(); Pump(host);
            Check(Math.Abs(scroll.VerticalOffset - top) < .6 && Math.Abs(scroll.HorizontalOffset - left) < .6,
                "Saved tree scroll must restore the captured offsets, not the current offsets.");
        }
        finally { host.Close(); }
    }

    private static void RefreshKeepsCatalogViewport()
    {
        var t = Fixture();
        for (int i = 10; i < 150; i++)
        {
            t.BgkCatalog.Entries.Add(new(i.ToString("000"), "Long BGK entry " + i, "", [new("110", "Type")]));
            t.LvCatalog.Entries.Add(new("lv" + i, "b", [i.ToString("000")], i.ToString("000"), "Long LV position " + i, "", "St"));
        }
        var w = Window(t);
        try
        {
            w.Show();
            foreach (var (index, field) in new[] { (1, "bgkCatalogTree"), (2, "lvCatalogTree"), (4, "mappings") })
            {
                Tabs(w).SelectedIndex = index; Pump(w);
                var tree = Field<TreeView>(w, field);
                if (field == "lvCatalogTree") foreach (var root in tree.Items.OfType<TreeViewItem>()) root.IsExpanded = true;
                tree.Items.OfType<TreeViewItem>().First().IsSelected = true;
                tree.Items.OfType<TreeViewItem>().First().Focus();
                Pump(w);
                var scroll = Visual<ScrollViewer>(tree).First();
                scroll.ScrollToVerticalOffset(Math.Min(60, scroll.ScrollableHeight / 2)); Pump(w);
                double before = scroll.VerticalOffset;
                Check(before > 0, "Fixture must have a nonzero scroll position: " + field);
                typeof(AvaTemplateWindow).GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null);
                Pump(w);
                Check(Math.Abs(scroll.VerticalOffset - before) < 0.6,
                    $"Refresh changed {field} viewport from {before} to {scroll.VerticalOffset}.");
            }
        }
        finally { w.Close(); }
    }

    private static AvaTemplate Fixture()
    {
        var t = new AvaTemplate { ReviewScope = "Catalog interaction" };
        t.BgkCatalog.Entries.AddRange([new("03", "Third", "", [new("110", "Type")]), new("03-01", "First child", "", []), new("03-10", "Last child", "", [])]);
        return t;
    }
    private static AvaTemplateWindow Window(AvaTemplate t)
    {
        var p = Path.Combine(Path.GetTempPath(), "catalog-interaction-" + Guid.NewGuid() + ".json");
        TemplateJson.Save(p, t);
        var w = new AvaTemplateWindow(new AvaWorkspace(p + ".workspace")) { Width = 900, Height = 620, ShowInTaskbar = false, PendingPrompt = () => MessageBoxResult.No,
            ErrorReporter = error => throw new Exception("Unexpected editor error", error) };
        Check(w.OpenPath(p, true), "Fixture did not open.");
        File.Delete(p);
        return w;
    }
    private static TabControl Tabs(AvaTemplateWindow w) => (TabControl)w.FindName("EditorTabs");
    private static T Field<T>(object o, string name) => (T)o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(o)!;
    private static IEnumerable<T> Visual<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var nested in Visual<T>(child)) yield return nested;
        }
    }
    private static IEnumerable<TreeViewItem> Rows(ItemsControl parent) => parent.Items.OfType<TreeViewItem>().SelectMany(r => new[] { r }.Concat(Rows(r)));
    private static TreeViewItem Find(TreeView tree, string key) => Rows(tree).Single(r => r.Tag switch { CatalogTreeNode n => n.Key == key, MappingTreeNode m => m.Key == key, _ => false });
    private static void InViewport(TreeView tree, TreeViewItem row)
    {
        var presenters = Visual<ScrollContentPresenter>(tree).ToArray();
        var viewport = presenters.First();
        var header = (FrameworkElement)row.Header;
        var top = header.TranslatePoint(new Point(), viewport).Y;
        var owner = System.Windows.Window.GetWindow(tree)!;
        var tabs = (TabControl)owner.FindName("EditorTabs");
        var content = (FrameworkElement)tabs.SelectedContent;
        Check(top >= -1 && top + header.ActualHeight <= viewport.ActualHeight + 1,
            $"Selected header outside viewport: {top}/{header.ActualHeight}/{viewport.ActualHeight}; tree={tree.ActualWidth}x{tree.ActualHeight}; content={content.ActualWidth}x{content.ActualHeight}; tabs={tabs.ActualWidth}x{tabs.ActualHeight}; window={owner.ActualWidth}x{owner.ActualHeight}; presenters={string.Join(";", presenters.Select(p => $"{p.ActualWidth}x{p.ActualHeight}"))}.");
    }
    private static void Click(DependencyObject root, string caption)
    {
        var b = Visual<Button>(root).Single(b => Equals(b.Content, caption));
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static void Pump(Window w) => w.Dispatcher.Invoke(() => { w.UpdateLayout(); }, DispatcherPriority.ApplicationIdle);
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
