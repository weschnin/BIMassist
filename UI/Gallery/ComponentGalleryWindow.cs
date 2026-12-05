using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using BIMassist.UI.Controls;
using BIMassist.UI.Infrastructure;
using BIMassist.UI.Services;
using BIMassist.UI.Views;
using Microsoft.Win32;

namespace BIMassist.UI.Gallery;

/// <summary>Developer-only modal showcase. No model or AVA state is loaded by this window.</summary>
internal sealed class ComponentGalleryWindow : Window
{
    public NavigationView Navigation { get; } = new();
    public GalleryDemo Demo { get; } = new();
    internal ComboBox ThemeSelector { get; } = new() { MinWidth = 110, ItemsSource = Enum.GetValues<UiTheme>() };
    private readonly Dictionary<string, UIElement> pages = new();
    private readonly TextBlock themeStatus = KitUi.Text("", "Small", "Warning");

    public ComponentGalleryWindow()
    {
        Title = "BIMassist · Internal component gallery · MOCK DATA";
        Width = 1280; Height = 900; MinWidth = 900; MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.SingleBorderWindow; ResizeMode = ResizeMode.CanResize;
        ThemeService.Apply(this);
        Navigation.ItemTemplate = GalleryNavigation.CreateTemplate(this);
        AutomationProperties.SetName(this, "BIMassist internal component gallery — mock data only");
        var root = new DockPanel();
        var header = new DockPanel { Margin = new Thickness(20, 12, 20, 12) };
        var theme = KitUi.Field("_Theme", ThemeSelector); DockPanel.SetDock(theme, Dock.Right); header.Children.Add(theme);
        ThemeSelector.SelectedItem = ThemeService.Current;
        themeStatus.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(themeStatus, System.Windows.Automation.AutomationLiveSetting.Polite);
        ThemeSelector.SelectionChanged += (_, _) =>
        {
            if (ThemeSelector.SelectedItem is not UiTheme value || value == ThemeService.Current) return;
            bool saved = ThemeService.TrySetTheme(value, out string? error);
            themeStatus.Text = error ?? "";
            themeStatus.Visibility = saved ? Visibility.Collapsed : Visibility.Visible;
        };
        theme.Children.Add(themeStatus);
        header.Children.Add(KitUi.Stack(KitUi.Text("BIMassist / Design system", "Subtitle"), KitUi.Text("Internal native WPF gallery · Mock data only · No model connected", "Caption", "TextSecondary")));
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        var footer = KitUi.Text("Developer preview · Native Windows title bar · Tab / Shift+Tab to navigate · Escape cancels dialogs", "Caption", "TextMuted");
        footer.Margin = new Thickness(20, 8, 20, 8); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        root.Children.Add(Navigation); Content = root;
        Navigation.SelectionChanged += (_, _) => Navigate();
        foreach (var name in new[] { "Dashboard", "Foundations", "Buttons & menus", "Inputs & selection", "Data & editing", "Lists & structure", "Feedback & dialogs", "Icons & attribution" }) Navigation.Items.Add(name);
        Navigation.SelectedItem = "Dashboard";
    }
    private void Navigate()
    {
        if (Navigation.SelectedItem is not string key) return;
        if (!pages.TryGetValue(key, out var content))
        {
            content = key switch
            {
                "Dashboard" => new DashboardView(Demo, ExportMockCsv),
                "Foundations" => GalleryPages.Foundations(this),
                "Buttons & menus" => GalleryPages.Buttons(this),
                "Inputs & selection" => GalleryPages.Inputs(),
                "Data & editing" => GalleryPages.Data(Demo),
                "Lists & structure" => GalleryPages.Structure(),
                "Feedback & dialogs" => GalleryPages.Feedback(this),
                "Icons & attribution" => GalleryPages.Icons(this),
                _ => throw new InvalidOperationException("Unknown gallery page: " + key)
            };
            pages.Add(key, content);
        }
        Navigation.PageContent = content;
    }
    private void ExportMockCsv()
    {
        try
        {
            // Commit pending UI edits before taking the explicitly requested mock snapshot.
            foreach (var grid in pages.Values.SelectMany(DescendantGrids))
                if (!grid.CommitEdit(DataGridEditingUnit.Cell, true) || !grid.CommitEdit(DataGridEditingUnit.Row, true))
                { KitDialog.Message(this, "Correct mock input", "Finish or cancel invalid table edits before exporting."); return; }
            var csv = Demo.CreateCsv();
            var preview = new TextBox { Text = csv, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 230, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            AutomationProperties.SetName(preview, "Mock CSV export preview");
            var consent = new KitDialog("Export mock CSV", "MOCK DATA ONLY. Saving creates a CSV of the included in-memory sample rows, never a model export. Cancel leaves the filesystem untouched.", true, preview) { Owner = this };
            consent.AcceptButton.Content = "_Choose CSV file…";
            if (consent.ShowDialog() != true) return;
            var save = new SaveFileDialog { Title = "Save MOCK DATA CSV", FileName = "BIMassist-MOCK-DATA.csv", Filter = "CSV files (*.csv)|*.csv", DefaultExt = ".csv", AddExtension = true, OverwritePrompt = true };
            if (save.ShowDialog(this) != true) return;
            File.WriteAllText(save.FileName, csv, new UTF8Encoding(true));
            KitDialog.Message(this, "Mock CSV saved", "The explicitly selected CSV file was written. It contains mock gallery data, not a model quantity takeoff.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            KitDialog.Message(this, "Mock export unavailable", ex.Message);
        }
    }
    private static IEnumerable<DataGrid> DescendantGrids(DependencyObject root)
    {
        if (root is DataGrid grid) { yield return grid; yield break; }
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var match in DescendantGrids(child)) yield return match;
    }
}
