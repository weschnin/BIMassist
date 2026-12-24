using System.IO;
using System.Windows;
using System.Windows.Input;
using BIMassist.Ava.Core;
using W = System.Windows.Controls;

namespace BIMassist.Ava.Views;

internal static class EditorUi
{
    internal static Action RememberTreeScroll(W.TreeView tree)
    {
        var scroll = TreeScroller(tree);
        if (scroll == null) return () => { };
        double vertical = scroll.VerticalOffset, horizontal = scroll.HorizontalOffset;
        return () =>
        {
            // Recreated items must have their extent before restoring either axis.
            // Explicit reveal of an added row runs afterwards and takes precedence.
            tree.UpdateLayout();
            // TabControl may recreate the TreeView template while a tab is detached.
            // Restore on its current ScrollViewer, not the one captured before the switch.
            var current = TreeScroller(tree);
            current?.ScrollToVerticalOffset(vertical);
            current?.ScrollToHorizontalOffset(horizontal);
        };
    }

    internal static W.ScrollViewer? TreeScroller(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is W.ScrollViewer viewer) return viewer;
            if (TreeScroller(child) is { } nested) return nested;
        }
        return null;
    }

    internal static void RevealTreeRow(W.TreeView tree, W.TreeViewItem target, bool focus = true)
    {
        var path = new Stack<W.TreeViewItem>();
        for (W.TreeViewItem? current = target; current != null;
             current = W.ItemsControl.ItemsControlFromItemContainer(current) as W.TreeViewItem)
            path.Push(current);

        W.ItemsControl parent = tree;
        while (path.Count > 0)
        {
            var item = path.Pop();
            if (parent is W.TreeViewItem parentItem) parentItem.IsExpanded = true;
            parent.ApplyTemplate();
            parent.UpdateLayout();
            int index = parent.ItemContainerGenerator.IndexFromContainer(item);
            if (index < 0) index = parent.Items.IndexOf(item);
            if (index >= 0 && FindVirtualizingPanel(parent) is { } panel)
                panel.BringIndexIntoViewPublic(index);
            parent.UpdateLayout();
            parent = item;
        }
        if (focus)
        {
            FocusManager.SetFocusedElement(FocusManager.GetFocusScope(tree), target);
            target.Focus();
        }
        (target.Header as FrameworkElement ?? target).BringIntoView();

        static W.VirtualizingStackPanel? FindVirtualizingPanel(DependencyObject root)
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is W.VirtualizingStackPanel panel && panel.IsItemsHost) return panel;
                if (child is not W.TreeViewItem && FindVirtualizingPanel(child) is { } nested) return nested;
            }
            return null;
        }
    }

    public static void SelectTreeItemOnClick(W.TreeViewItem item)
    {
        item.PreviewMouseDown += (_, args) =>
        {
            if (args.ChangedButton == MouseButton.Left) item.IsSelected = true;
        };
    }

    public static W.TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 7) };
    public static W.Button Button(string text, Action action)
    {
        var button = new W.Button { Content = text, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 7, 7), MinHeight = 30 };
        button.Click += (_, _) => action(); return button;
    }
    public static W.Button ActionMenuButton(string text, params (string Caption, Action? Invoke)[] actions)
    {
        var menu = new W.ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        W.ScrollViewer.SetVerticalScrollBarVisibility(menu, W.ScrollBarVisibility.Hidden);
        W.Button button = null!;
        button = Button(text + " ▾", () => { menu.PlacementTarget = button; menu.IsOpen = true; });
        foreach (var (caption, invoke) in actions)
        {
            var item = new W.MenuItem { Header = caption, IsEnabled = invoke != null };
            if (invoke != null) item.Click += (_, _) => { if (button.IsEnabled) invoke(); };
            menu.Items.Add(item);
        }
        button.ContextMenu = menu;
        menu.PlacementTarget = button;
        return button;
    }
    public static W.TextBox Input(string text = "") => new() { Text = text, MinHeight = 29, Padding = new Thickness(5), Margin = new Thickness(0, 0, 0, 8) };
    public static void Field(W.Panel panel, string label, UIElement input) { panel.Children.Add(Text(label)); panel.Children.Add(input); }
    public static W.ScrollViewer Scroll(UIElement content) => new() { Content = content, VerticalScrollBarVisibility = W.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = W.ScrollBarVisibility.Disabled };
    public static W.ComboBox Choice<T>(IEnumerable<(T Value, string Label)> choices, T selected) where T : notnull
    {
        var combo = new W.ComboBox { MinHeight = 29, Margin = new Thickness(0, 0, 0, 8) };
        foreach (var (value, label) in choices)
        {
            var item = new W.ComboBoxItem { Content = label, Tag = value }; combo.Items.Add(item);
            if (EqualityComparer<T>.Default.Equals(value, selected)) combo.SelectedItem = item;
        }
        return combo;
    }
    public static T Selected<T>(W.ComboBox combo) => (T)((W.ComboBoxItem)combo.SelectedItem).Tag;
    public static void Error(Window owner, Exception ex) => System.Windows.MessageBox.Show(owner, ex.Message, "AVA – Eingabe / Datei prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
    internal static bool IsInputError(Exception error) => error is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or FormatException;
    public static void Guard(Window owner, Action action) { try { action(); } catch (Exception ex) when (IsInputError(ex)) { Error(owner, ex); } }
}

/// <summary>Explicit shared GUID or exact-name lookup across available parameter sources.</summary>
internal sealed class ParameterSourceEditor : W.StackPanel
{
    private readonly W.ComboBox kind;
    private readonly W.ComboBox scope;
    private readonly W.ComboBox shared;
    private readonly W.ComboBox spec;
    private readonly W.TextBox name;
    private readonly W.TextBox search;
    private readonly W.StackPanel sharedPanel = new();
    private readonly W.StackPanel namePanel = new();
    private readonly IReadOnlyList<SharedParameter> catalog;
    public event Action? SourceChanged;

    public ParameterSourceEditor(IReadOnlyList<SharedParameter> catalog, ParameterSource initial)
    {
        this.catalog = catalog;
        var initialKind = initial.Kind == ParameterKind.SharedGuid && initial.SharedGuid != Guid.Empty
            ? ParameterKind.SharedGuid : ParameterKind.ByName;
        kind = EditorUi.Choice(new[]
        {
            (ParameterKind.ByName, "Parameter nach Name – Familie, Systemfamilie oder gemeinsam genutzte Parameter"),
            (ParameterKind.SharedGuid, "Gemeinsam genutzter Parameter – exakte GUID")
        }, initialKind);
        scope = EditorUi.Choice(new[] { (ParameterScope.Instance, "Instanz"), (ParameterScope.Type, "Typ") }, initial.Scope);
        EditorUi.Field(this, "Parameterquelle", kind);
        search = EditorUi.Input(); EditorUi.Field(sharedPanel, "Parameterkatalog durchsuchen (Name, Spezifikation, GUID)", search);
        shared = new W.ComboBox { MinHeight = 30, MaxDropDownHeight = 260, ItemsSource = catalog, SelectedItem = catalog.FirstOrDefault(p => p.Guid == initial.SharedGuid), Margin = new Thickness(0, 0, 0, 8) };
        sharedPanel.Children.Add(shared);
        sharedPanel.Children.Add(EditorUi.Text("Der TXT-Katalog enthält Definitionen, keine Instanz-/Typ-Bindung. Geltung unten ausdrücklich wählen."));
        name = EditorUi.Input(initial.Name);
        spec = new W.ComboBox { ItemsSource = new[] { "TEXT", "YESNO", "NUMBER", "INTEGER", "LENGTH", "AREA", "VOLUME", "ANGLE", "MASS_DENSITY" }, SelectedItem = initial.Spec, MinHeight = 30, Margin = new Thickness(0, 0, 0, 8) };
        EditorUi.Field(namePanel, "Exakter Parametername", name);
        EditorUi.Field(namePanel, "Erwartete Spezifikation", spec);
        namePanel.Children.Add(EditorUi.Text("Der Name wird im ausdrücklich gewählten Instanz- oder Typbereich unter den verfügbaren Familien-, Systemfamilien- und gemeinsamen Parametern gesucht. Bei mehreren gleichnamigen Treffern werden die Werte verglichen; unterschiedliche Werte erfordern eine Auswahl. Ohne auflösbare Auswahl bricht die Mengenermittlung mit den gefundenen Quellen und Werten ab."));
        Children.Add(sharedPanel); Children.Add(namePanel);
        EditorUi.Field(this, "Geltung / Lesequelle", scope);
        kind.SelectionChanged += (_, _) => { RefreshVisibility(); SourceChanged?.Invoke(); };
        shared.SelectionChanged += (_, _) => SourceChanged?.Invoke();
        spec.SelectionChanged += (_, _) => SourceChanged?.Invoke();
        scope.SelectionChanged += (_, _) => SourceChanged?.Invoke();
        name.TextChanged += (_, _) => SourceChanged?.Invoke();
        search.TextChanged += (_, _) => {
            var selected = shared.SelectedItem;
            shared.ItemsSource = catalog.Where(p => p.ToString().Contains(search.Text, StringComparison.OrdinalIgnoreCase)).ToList();
            if (selected != null && shared.Items.Contains(selected)) shared.SelectedItem = selected;
        };
        RefreshVisibility();
    }
    private void RefreshVisibility()
    {
        var value = EditorUi.Selected<ParameterKind>(kind);
        sharedPanel.Visibility = value == ParameterKind.SharedGuid ? Visibility.Visible : Visibility.Collapsed;
        namePanel.Visibility = value == ParameterKind.ByName ? Visibility.Visible : Visibility.Collapsed;
    }
    public ParameterSource ReadSource()
    {
        var value = EditorUi.Selected<ParameterKind>(kind);
        var selectedScope = EditorUi.Selected<ParameterScope>(scope);
        if (value == ParameterKind.SharedGuid)
        {
            if (shared.SelectedItem is not SharedParameter p) throw new InvalidDataException("Gemeinsamen Parameter aus dem Katalog auswählen.");
            return new() { Kind = value, SharedGuid = p.Guid, Name = p.Name, Spec = p.Spec, Scope = selectedScope };
        }
        if (string.IsNullOrWhiteSpace(name.Text) || spec.SelectedItem is not string selectedSpec) throw new InvalidDataException("Exakten Parameternamen und Spezifikation angeben.");
        return new() { Kind = ParameterKind.ByName, Name = name.Text, Spec = selectedSpec, Scope = selectedScope };
    }
}

internal sealed class ParameterSourceWindow : Window
{
    public ParameterSource? Result { get; private set; }
    public ParameterSourceWindow(AvaTemplate template, ParameterSource initial, Action<ParameterSource> validate)
    {
        BIMassist.UI.Services.ThemeService.Apply(this);
        Title = "Identifikationsquelle bearbeiten"; Width = 760; Height = 670; MinWidth = 620; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new W.DockPanel { Margin = new Thickness(18) };
        var buttons = new W.WrapPanel(); W.DockPanel.SetDock(buttons, W.Dock.Bottom); panel.Children.Add(buttons);
        var source = new ParameterSourceEditor(template.ParameterCatalog.Entries, initial);
        buttons.Children.Add(EditorUi.Button("Übernehmen", () => EditorUi.Guard(this, () => { var result = source.ReadSource(); validate(result); Result = result; Close(); })));
        buttons.Children.Add(EditorUi.Button("Abbrechen", Close));
        panel.Children.Add(EditorUi.Scroll(source)); Content = panel;
    }
}
