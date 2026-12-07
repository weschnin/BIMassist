using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using BIMassist.Ava.Core;
using BIMassist.Ava.Views;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        try
        {
            AddedPositionOpensItsQuantityEditor();
            Console.WriteLine("PASS Add uses one position editor; accepted quantities append and cancellation changes nothing");
            LvPickerExpansionOnOpen();
            Console.WriteLine("PASS LV pickers open at the first level; edit reveals the existing position");
            LegacyPickerCanAcceptWithoutModalState();
            PickerDisplaysSourceUnit();
            Console.WriteLine("PASS picker displays immutable source LV unit");
            DoubleClickOpensExactSourceLongTextWithoutSelecting();
            Console.WriteLine("PASS double-click opens exact long text separately without confirming selection");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void LvPickerExpansionOnOpen()
    {
        var template = Fixture();
        foreach (var existing in new[] { false, true })
        {
            var picker = new LvPositionPickerWindow(template, existing ? ["second"] : null);
            var positionEditor = new PositionEditorWindow(template, existing ? new() { LvItemId = "second" } : null);
            try
            {
                picker.ShowInTaskbar = positionEditor.ShowInTaskbar = false;
                picker.Show(); positionEditor.Show();
                var multiTree = ((DockPanel)picker.Content).Children.OfType<TreeView>().Single();
                var singleTree = (TreeView)typeof(PositionEditorWindow).GetField("lvTree", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(positionEditor)!;
                bool Collapsed(ItemsControl parent) => parent.Items.OfType<TreeViewItem>().All(item => !item.IsExpanded && Collapsed(item));
                bool ShowsFirstLevel(TreeView tree) => tree.Items.OfType<TreeViewItem>().All(root => root.IsExpanded
                    && root.Items.OfType<TreeViewItem>().All(child => child.IsVisible) && Collapsed(root));
                if (!existing) Check(ShowsFirstLevel(singleTree), "New-position editor must reveal unexpanded first-level rows on opening");
                else
                    Check(picker.SelectedPositionIds.SequenceEqual(["second"])
                        && singleTree.SelectedItem is TreeViewItem { IsVisible: true }
                        && positionEditor.BuildPosition().LvItemId == "second", "LV pickers did not restore the existing selection");
                Check(ShowsFirstLevel(multiTree), $"LV picker must reveal unexpanded first-level rows on opening (existing position: {existing})");
                Click(picker, "Alles aufklappen");
                Check(((TreeViewItem)multiTree.Items[0]).IsExpanded, "Explicit expand must still open the picker tree");
                Click(picker, "Alles zuklappen");
                Check(multiTree.Items.OfType<TreeViewItem>().All(root => root.IsExpanded && Collapsed(root)),
                    "Explicit collapse must leave the LV root open and close its descendants");
            }
            finally { positionEditor.Close(); picker.Close(); }
        }
    }

    private static void LegacyPickerCanAcceptWithoutModalState()
    {
        var picker = new LvPositionPickerWindow(Fixture(), ["second"]) { ShowInTaskbar = false };
        try
        {
            picker.Show();
            Click(picker, "Auswahl übernehmen");
            Check(!picker.IsVisible && picker.Result?.SequenceEqual(["second"]) == true,
                "Accept did not close the modeless picker with its exact selection");
        }
        finally { picker.Close(); }
    }

    private static AvaTemplate Fixture()
    {
        var template = new AvaTemplate { ReviewScope = "Mapping picker UI test" };
        template.BgkCatalog.Entries.Add(new("01-10", "BGK", "", [new("100", "Type")]));
        template.LvCatalog.Entries.AddRange([
            new("first", "boq", ["01"], "01", "First", "First source long text", "St"),
            new("second", "boq", ["02"], "02", "Second", "Exact source\nlong text, not a synthesized summary.", "m²"),
            new("third", "boq", ["03"], "03", "Third", "Third source long text", "m")]);
        return template;
    }

    private static void AddedPositionOpensItsQuantityEditor()
    {
        var template = Fixture();
        var saved = new MappingPosition { LvItemId = "first", Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 1, Unit = "St" } };
        var group = new MappingEditorWindow(template, new MappingRule { BgkKey = "01-10", TypeNumber = "100", Positions = [saved] });
        group.ShowInTaskbar = false; group.WindowStartupLocation = WindowStartupLocation.Manual; group.Left = -10000; group.Top = -10000;
        bool openedCheckboxPicker = false;
        string choice = "second";
        bool accept = false;
        int observed = 0;
        Exception? driverFailure = null;
        void ObserveAndClose()
        {
            if (group.OwnedWindows.OfType<LvPositionPickerWindow>().FirstOrDefault() is { } picker)
            {
                openedCheckboxPicker = true;
                picker.Close();
            }
            if (group.OwnedWindows.OfType<PositionEditorWindow>().FirstOrDefault() is { } editor)
            {
                observed++;
                try
                {
                    editor.ErrorReporter = error => driverFailure = error;
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    var tree = (TreeView)typeof(PositionEditorWindow).GetField("lvTree", flags)!.GetValue(editor)!;
                    var rows = tree.Items.OfType<TreeViewItem>().Select(Rows).SelectMany(items => items).ToArray();
                    Check(!rows.Single(row => row.Tag is CatalogTreeNode { Key: "item:first" }).IsEnabled, "Previously assigned LV item can be selected again");
                    rows.Single(row => row.Tag is CatalogTreeNode node && node.Key == "item:" + choice).IsSelected = true;
                    if (accept)
                    {
                        ((CheckBox)typeof(PositionEditorWindow).GetField("hasQuantity", flags)!.GetValue(editor)!).IsChecked = true;
                        ((TextBox)typeof(PositionEditorWindow).GetField("constantValue", flags)!.GetValue(editor)!).Text = "2";
                        Click(editor, "Position übernehmen");
                        Check(!editor.IsVisible, "Accepting a valid position did not close the editor");
                    }
                }
                catch (Exception ex) { driverFailure ??= ex; }
                finally { if (editor.IsVisible) editor.Close(); }
            }
            var frame = new DispatcherFrame();
            group.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
        try
        {
            group.Show();
            var groupTabs = ((DockPanel)group.Content).Children.OfType<TabControl>().Single();
            var commands = ((DockPanel)((TabItem)groupTabs.Items[2]).Content).Children.OfType<WrapPanel>().Single();
            var add = commands.Children.OfType<Button>().Single(b => b.Content.ToString()!.Contains("hinzufügen"));
            add.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            ObserveAndClose();
            Check(!openedCheckboxPicker && observed == 1, "Add must open one complete position editor, not a checkbox picker");
            Check(driverFailure == null && group.BuildRule().Positions.Select(p => p.Id).SequenceEqual([saved.Id]), "Cancelling Add changed the mapping: " + driverFailure);
            accept = true;
            add.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            ObserveAndClose();
            Check(driverFailure == null && group.BuildRule().Positions.Select(p => p.LvItemId).SequenceEqual(["first", "second"]), "One accepted position must append: " + driverFailure);
            choice = "third";
            add.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            ObserveAndClose();
            Check(driverFailure == null && observed == 3 && group.IsVisible, "Add must be repeatable without closing the mapping editor: " + driverFailure);
            var positionTab = (TabItem)((TabControl)((DockPanel)group.Content).Children.OfType<TabControl>().Single()).Items[2];
            var grid = ((DockPanel)positionTab.Content).Children.OfType<DataGrid>().Single();
            Check(grid.SelectedItem != null && grid.SelectedItem.GetType().GetProperty("Position")!.GetValue(grid.SelectedItem) is MappingPosition { LvItemId: "third" },
                "Last newly added position was not selected after returning from its quantity editor");
            Check(group.BuildRule().Positions.Select(p => (p.LvItemId, p.Quantity?.Unit, p.Quantity?.ConstantValue))
                .SequenceEqual(new (string, string?, decimal?)[] { ("first", "St", 1), ("second", "m²", 2), ("third", "m", 2) }),
                "Adding additional positions altered the saved sibling quantity");
            Check(template.LvCatalog.Entries.Single(p => p.Id == "second").Unit == "m²", "Source LV unit was mutated");
        }
        finally { group.Close(); }
    }

    private static void DoubleClickOpensExactSourceLongTextWithoutSelecting()
    {
        var template = Fixture();
        var picker = new LvPositionPickerWindow(template) { ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        try
        {
            picker.Show();
            var row = PickerRow(picker, "item:second");
            row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Control.MouseDoubleClickEvent });
            var detail = picker.OwnedWindows.OfType<Window>().SingleOrDefault();
            Check(detail != null, "Double-click did not open a separate long-text window");
            var text = ((DockPanel)detail!.Content).Children.OfType<TextBox>().Single();
            Check(text.IsReadOnly && text.Text == template.LvCatalog.Entries.Single(p => p.Id == "second").Description,
                "Detail window did not show the exact source LV long text");
            Check(picker.SelectedPositionIds.Count == 0 && picker.IsVisible,
                "Double-click confirmed selection or dismissed the picker");
            detail.Close();
        }
        finally { picker.Close(); }
    }

    private static void PickerDisplaysSourceUnit()
    {
        var template = Fixture();
        var picker = new LvPositionPickerWindow(template);
        try
        {
            var row = PickerRow(picker, "item:second");
            var label = ((StackPanel)row.Header).Children.OfType<TextBlock>().Single().Text;
            Check(label.Contains("m²", StringComparison.Ordinal) && label.Contains("02 Second", StringComparison.Ordinal),
                "LV picker overview omits the source unit beside the position");
            Check(template.LvCatalog.Entries.Single(p => p.Id == "second").Unit == "m²", "Picker modified LV source unit");
        }
        finally { picker.Close(); }
    }

    private static TreeViewItem PickerRow(LvPositionPickerWindow picker, string key)
    {
        var tree = (TreeView)((DockPanel)picker.Content).Children.OfType<TreeView>().Single();
        TreeViewItem? Find(ItemsControl parent)
        {
            foreach (TreeViewItem item in parent.Items)
            {
                if (item.Tag is CatalogTreeNode node && node.Key == key) return item;
                if (Find(item) is { } nested) return nested;
            }
            return null;
        }
        return Find(tree) ?? throw new Exception("Missing picker position " + key);
    }

    private static void Click(Window window, string label)
    {
        var buttons = ((DockPanel)window.Content).Children.OfType<WrapPanel>().SelectMany(panel => panel.Children.OfType<Button>())
            .Concat(((DockPanel)window.Content).Children.OfType<TabControl>().SelectMany(tabs => tabs.Items.OfType<TabItem>())
                .SelectMany(tab => (tab.Content as DockPanel)?.Children.OfType<WrapPanel>() ?? [])
                .SelectMany(panel => panel.Children.OfType<Button>()));
        var button = buttons.Single(b => Equals(b.Content, label));
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    private static IEnumerable<TreeViewItem> Rows(TreeViewItem row)
    {
        yield return row;
        foreach (var child in row.Items.OfType<TreeViewItem>().SelectMany(Rows)) yield return child;
    }

    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
}
