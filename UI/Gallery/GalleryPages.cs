using System.Collections;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using BIMassist.UI.Controls;
using BIMassist.UI.Infrastructure;
using BIMassist.UI.Views;

namespace BIMassist.UI.Gallery;

internal static class GalleryPages
{
    internal static UIElement Foundations(FrameworkElement root)
    {
        var palette = new WrapPanel();
        foreach (var name in new[] { "Background", "Surface", "SurfaceElevated", "SurfaceHover", "SurfacePressed", "Border", "Accent", "AccentHover", "AccentPressed", "AccentSubtle", "TextPrimary", "TextSecondary", "TextMuted", "TextDisabled", "Success", "Warning", "Error", "Information" })
        {
            var swatch = new Border { Height = 44, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 0, 8) };
            swatch.SetResourceReference(Border.BackgroundProperty, "Brush." + name);
            var tile = KitUi.Card(KitUi.Stack(swatch, KitUi.Text(name, "Caption"))); tile.Width = 156; tile.Margin = new Thickness(0, 0, 12, 12); palette.Children.Add(tile);
        }
        var type = new StackPanel();
        foreach (var size in new[] { "Display", "Title", "Heading", "Subtitle", "Body", "Small", "Caption" }) type.Children.Add(KitUi.Text(size + " · The quick brown fox 012345", size));
        var spacing = new WrapPanel();
        foreach (var step in new[] { 4, 8, 12, 16, 20, 24, 32, 48 })
        {
            var sample = new Border { Width = step, Height = 32, Margin = new Thickness(0, 0, 0, 4) }; sample.SetResourceReference(Border.BackgroundProperty, "Brush.Accent");
            spacing.Children.Add(new StackPanel { Width = 70, Children = { sample, KitUi.Text(step + " DIP", "Caption") } });
        }
        return KitUi.Scroll(KitUi.Stack(KitUi.Text("Foundations", "Title"), KitUi.Text("Local dynamic resources · native Segoe typography · device-independent spacing", "Body", "TextSecondary"),
            KitUi.Heading("Semantic palette"), palette, KitUi.Card(type), KitUi.Card(KitUi.Stack(KitUi.Heading("Spacing scale"), spacing))));
    }

    internal static UIElement Buttons(Window owner)
    {
        var feedback = KitUi.Text("Activate a button to exercise its native Click event.", "Small", "TextSecondary");
        var buttons = new WrapPanel();
        foreach (var key in new[] { "PrimaryButton", "SecondaryButton", "OutlineButton", "GhostButton", "DangerButton" })
        {
            var button = KitUi.Button(key.Replace("Button", ""), key, () => feedback.Text = key + " activated (demo only).");
            button.Margin = new Thickness(0, 0, 12, 12); buttons.Children.Add(button);
        }
        var icon = KitUi.Button("+", "IconButton", () => feedback.Text = "Add icon button activated (demo only).");
        AutomationProperties.SetName(icon, "Add a mock component"); icon.ToolTip = new ToolTip { Content = "Add a mock component — illustrative action only" };
        var disabled = KitUi.Button("Disabled"); disabled.IsEnabled = false;
        var toggled = new ToggleButton { Content = "Selected toggle", IsChecked = true };
        var focus = KitUi.Button("Focus me with Tab", "OutlineButton");
        var menu = new Menu(); var file = new MenuItem { Header = "_Demo" }; menu.Items.Add(file);
        var action = new MenuItem { Header = "_Show message…" }; action.Click += (_, _) => KitDialog.Message(owner, "Demo message", "This is a themed owned message window. No model operation was performed.");
        file.Items.Add(action); file.Items.Add(new Separator()); var check = new MenuItem { Header = "_Show mock annotations", IsCheckable = true, IsChecked = true }; file.Items.Add(check);
        return KitUi.Scroll(KitUi.Stack(KitUi.Text("Buttons & menus", "Title"), KitUi.Card(KitUi.Stack(buttons, KitUi.Row(icon, disabled, toggled, focus), feedback)),
            KitUi.Card(KitUi.Stack(KitUi.Heading("Native menu and tooltip"), menu, KitUi.Text("Use Alt+D for the demo menu. Hover or keyboard-focus the icon button for its label. Right-click a data table for its native copy menu.", "Small", "TextSecondary")))));
    }

    internal static UIElement Inputs()
    {
        var text = new TextBox { Text = "Riverside Learning Centre" };
        var multiline = new TextBox { Text = "Fictional coordination notes.\nEditable native text, selection, undo and clipboard.", AcceptsReturn = true, Height = 84, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.Wrap };
        var readOnly = new TextBox { Text = "DEMO-042 (read-only)", IsReadOnly = true };
        var disabled = new TextBox { Text = "Disabled input", IsEnabled = false };
        var password = new PasswordBox();
        var numeric = new NumericInput { Minimum = 0, Maximum = 100, Value = 25 };
        var search = new SearchBox();
        var results = KitUi.Text("Search the mock categories below.", "Small", "TextSecondary");
        var source = new[] { "Walls", "Floors", "Columns", "Beams", "Foundations", "Stairs" };
        var list = new ListBox { ItemsSource = source, Height = 120 };
        var view = CollectionViewSource.GetDefaultView(list.ItemsSource);
        search.Editor.TextChanged += (_, _) => { view.Filter = item => item is string s && s.Contains(search.Text, StringComparison.CurrentCultureIgnoreCase); results.Text = view.Cast<object>().Count() + " matching mock categories"; };
        var combo = new ComboBox { ItemsSource = new[] { "Architecture", "Structure", "Coordination" }, SelectedIndex = 0 };
        var editable = new ComboBox { ItemsSource = new[] { "00 Ground", "01 First", "02 Roof" }, IsEditable = true, Text = "00 Ground" };
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = 40, TickFrequency = 10, IsSnapToTickEnabled = true, Width = 280, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(slider, "Mock quality threshold");
        var sliderValue = KitUi.Text(""); sliderValue.SetBinding(TextBlock.TextProperty, new Binding(nameof(Slider.Value)) { Source = slider, StringFormat = "Threshold: {0:N0}%" });
        var toggle = new ToggleButton { Content = "Show annotations", IsChecked = true }; toggle.SetResourceReference(FrameworkElement.StyleProperty, "ToggleSwitch");
        var date = new DatePicker { SelectedDate = new DateTime(2026, 10, 20) };
        return KitUi.Scroll(KitUi.Stack(KitUi.Text("Inputs & selection", "Title"),
            KitUi.Card(KitUi.Stack(KitUi.Field("_Project name", text), KitUi.Field("_Notes", multiline), KitUi.Field("Reference", readOnly), KitUi.Field("Unavailable", disabled), KitUi.Field("Demo password (not saved)", password))),
            KitUi.Card(KitUi.Stack(KitUi.Heading("Numeric validation"), KitUi.Field("Mock tolerance · 0 to 100", numeric), KitUi.Text("Enter commits. Invalid values retain the last valid number; Escape restores it. No model units are read.", "Small", "TextSecondary"))),
            KitUi.Card(KitUi.Stack(KitUi.Field("Search mock categories", search), results, list)),
            KitUi.Card(KitUi.Stack(KitUi.Field("Discipline", combo), KitUi.Field("Editable level", editable), KitUi.Field("Mock review date", date),
                KitUi.Row(new CheckBox { Content = "Include selected components", IsChecked = true }, new CheckBox { Content = "Mixed selection", IsThreeState = true, IsChecked = null }, new CheckBox { Content = "Unavailable option", IsEnabled = false }),
                KitUi.Row(new RadioButton { Content = "Current view", GroupName = "DemoScope", IsChecked = true }, new RadioButton { Content = "Entire mock dataset", GroupName = "DemoScope" }),
                toggle, slider, sliderValue))));
    }

    internal static UIElement Data(GalleryDemo demo)
    {
        var search = new SearchBox(); var grid = DemoTable.Create(demo, 410);
        // Independent view: a gallery filter must not filter the dashboard or mutate its collection.
        var view = new ListCollectionView(demo.Rows); grid.ItemsSource = view;
        search.Editor.TextChanged += (_, _) => view.Filter = item => item is DemoElement row && (row.Name + " " + row.Category + " " + row.Material).Contains(search.Text, StringComparison.CurrentCultureIgnoreCase);
        return KitUi.Scroll(KitUi.Stack(KitUi.Text("Data & editing", "Title"), new InformationBanner { Message = "Editable in-memory MOCK DATA. Changes are shared with the dashboard only for this gallery session." },
            KitUi.Field("Filter mock component table", search), grid,
            KitUi.Text("Click headers to sort; drag headers to reorder; F2/Enter/Escape edit/commit/cancel. Checkboxes include or exclude rows. Ctrl+C copies selected rows. Negative/non-numeric volumes and blank component names are validated.", "Small", "TextSecondary")));
    }

    internal static UIElement Structure()
    {
        var tree = new TreeView { Height = 220 };
        AutomationProperties.SetName(tree, "Mock building hierarchy");
        foreach (var name in new[] { "00 Ground", "01 First", "02 Roof" })
        {
            var level = new TreeViewItem { Header = name, IsExpanded = name == "00 Ground" };
            level.Items.Add(new TreeViewItem { Header = "Walls" }); level.Items.Add(new TreeViewItem { Header = "Floors" }); level.Items.Add(new TreeViewItem { Header = "Columns" }); tree.Items.Add(level);
        }
        var list = new ListBox { ItemsSource = new[] { "Review missing material", "Confirm roof deck quantity", "Prepare mock coordination report" }, SelectedIndex = 0, Height = 130 };
        AutomationProperties.SetName(list, "Mock review tasks");
        var records = new[]
        {
            new { Component = "External wall · 300 mm", Status = "Review" },
            new { Component = "Ground floor slab", Status = "Ready" },
            new { Component = "Roof deck", Status = "Incomplete" }
        };
        var table = new ListView { ItemsSource = records, SelectedIndex = 0, Height = 150, View = new GridView() };
        AutomationProperties.SetName(table, "Mock component review list");
        ((GridView)table.View).Columns.Add(new GridViewColumn { Header = "Component", DisplayMemberBinding = new Binding("Component"), Width = 260 });
        ((GridView)table.View).Columns.Add(new GridViewColumn { Header = "Status", DisplayMemberBinding = new Binding("Status"), Width = 100 });
        var tabs = new TabControl { Height = 170 };
        tabs.Items.Add(new TabItem { Header = "_Overview", Content = KitUi.Card(KitUi.Text("Native tab selection and keyboard traversal. All content is illustrative.")) });
        tabs.Items.Add(new TabItem { Header = "_Details", Content = KitUi.Card(KitUi.Text("A second tab with retained native focus and access-key behavior.")) });
        tabs.Items.Add(new TabItem { Header = "Unavailable", IsEnabled = false });
        var checklist = KitUi.Stack(new CheckBox { Content = "Names reviewed", IsChecked = true }, new CheckBox { Content = "Quantities reviewed" }, new CheckBox { Content = "Materials reviewed" });
        var expander = new Expander { Header = "_Review checklist", IsExpanded = true, Content = checklist };
        var group = new GroupBox { Header = "_Model review scope", Content = KitUi.Stack(
            new TextBlock { Text = "In-memory mock data only", Margin = new Thickness(0, 0, 0, 6) },
            new CheckBox { Content = "Include architectural rows", IsChecked = true },
            new CheckBox { Content = "Include structural rows", IsChecked = true }) };
        var status = new System.Windows.Controls.Primitives.StatusBar();
        status.Items.Add(new System.Windows.Controls.Primitives.StatusBarItem { Content = "Mock session ready" });
        status.Items.Add(new System.Windows.Controls.Primitives.StatusBarItem { Content = "No model connected", HorizontalAlignment = HorizontalAlignment.Right });
        AutomationProperties.SetName(status, "Gallery status bar");
        return KitUi.Scroll(KitUi.Stack(KitUi.Text("Lists & structure", "Title"),
            KitUi.Card(KitUi.Stack(KitUi.Heading("Building tree"), tree)), KitUi.Card(KitUi.Stack(KitUi.Heading("Review tasks · ListBox"), list)),
            KitUi.Card(KitUi.Stack(KitUi.Heading("Component summary · ListView"), table)), KitUi.Card(tabs),
            KitUi.Card(group), KitUi.Card(expander), status));
    }

    internal static UIElement Feedback(Window owner)
    {
        var banners = new StackPanel();
        foreach (var severity in Enum.GetValues<BannerSeverity>()) banners.Children.Add(new InformationBanner { Severity = severity, Message = severity switch {
            BannerSeverity.Information => "Mock session only. No project is connected.", BannerSeverity.Success => "Demo review completed. No model changes were made.",
            BannerSeverity.Warning => "A mock component is missing a material assignment.", _ => "Example validation failure. Correct the invalid mock value to continue." } });
        var progress = new ProgressBar { Height = 8, IsIndeterminate = true }; AutomationProperties.SetName(progress, "Loading state illustration — no operation is running");
        var confirmation = KitUi.Text("No confirmation requested.", "Small", "TextSecondary");
        var confirm = KitUi.Button("Open _confirmation…", "OutlineButton", () => confirmation.Text = KitDialog.Confirm(owner, "Confirm demo action", "Continue with this in-memory demonstration? Nothing in a model or file will be changed.") ? "Confirmed: demo action acknowledged." : "Cancelled: no action performed.");
        var message = KitUi.Button("Open _message…", "SecondaryButton", () => KitDialog.Message(owner, "Gallery message", "Native owned message dialog. Enter or Escape closes this window."));
        return KitUi.Scroll(KitUi.Stack(KitUi.Text("Feedback & dialogs", "Title"), banners,
            KitUi.Card(KitUi.Stack(KitUi.Heading("No results"), KitUi.Text("No mock components match the current filter. Clear the search or choose a different category.", "Body", "TextSecondary"))),
            KitUi.Card(KitUi.Stack(KitUi.Heading("Loading state"), KitUi.Text("Indeterminate visual sample only — no background task or model request is running.", "Small", "TextSecondary"), progress)),
            KitUi.Card(KitUi.Stack(KitUi.Heading("Owned dialogs"), KitUi.Row(confirm, message), confirmation))));
    }

    internal const string IconNotice = "The UI-kit icons are original drawings created for BIMassist on a 24 × 24 grid. They are local WPF vector geometries, not copied from an external icon library. No third-party icon font, image service or runtime download is used. Copyright and distribution follow the BIMassist project terms.";
    internal static UIElement Icons(FrameworkElement root)
    {
        var icons = new WrapPanel();
        foreach (var key in Keys(root.Resources).OfType<string>().Where(k => k.StartsWith("Icon.", StringComparison.Ordinal)).Distinct().OrderBy(k => k))
        {
            var name = key[5..];
            var tile = KitUi.Card(KitUi.Stack(KitUi.Icon(name, name), KitUi.Text(name, "Caption"))); tile.Width = 140; tile.Margin = new Thickness(0, 0, 12, 12); icons.Children.Add(tile);
        }
        var notice = new TextBox { Text = IconNotice, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 100 };
        AutomationProperties.SetName(notice, "Original icon drawings notice");
        return KitUi.Scroll(KitUi.Stack(KitUi.Text("Icons & attribution", "Title"), KitUi.Text("Compiled 24 × 24 vector geometries · dynamic foreground · original drawings", "Body", "TextSecondary"), icons,
            KitUi.Card(KitUi.Stack(KitUi.Heading("Accessible icon notice"), notice))));
    }
    private static IEnumerable<object> Keys(ResourceDictionary dictionary)
    {
        foreach (var key in dictionary.Keys) yield return key;
        foreach (var child in dictionary.MergedDictionaries) foreach (var key in Keys(child)) yield return key;
    }
}
