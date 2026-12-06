using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BIMassist.UI.Services;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        try
        {
            VectorMigrationSpecs.Run();
            var roots = new FrameworkElement[]
            {
                new BIMassist.Views.BoreholeManagerWindow(),
                new BIMassist.Fenster.DeleteMaterialsDialog(),
                new BIMassist.Views.ElementCoordinatesWindow(),
                new BIMassist.Hauptfenster(),
                new BIMassist.Views.LevelPickerWindow(),
                new BIMassist.Views.MaterialFavoritesWindow(),
                new BIMassist.Views.MetadataUserControl(),
                new BIMassist.Views.SectionBoxSaveWindow(),
                new BIMassist.Views.SnapshotManagerWindow(),
                new BIMassist.Views.SnapshotPickerWindow(),
                new BIMassist.Views.NamePromptWindow(),
                new BIMassist.Views.MaterialPickerWindow(new[] { "Steel", "Concrete", "Steel" }),
                new BIMassist.Einstellungen(new BIMassist.MainViewModel())
            };
            foreach (var root in roots)
            {
                root.Measure(new Size(1400, 900));
                root.Arrange(new Rect(0, 0, 1400, 900));
                Assert(root.TryFindResource("Ui.Button") is Style, root.GetType().Name + " kit");
                Assert(root.TryFindResource("Brush.Background") is Brush, root.GetType().Name + " palette");
            }
            var picker = roots.OfType<BIMassist.Views.MaterialPickerWindow>().Single();
            BgkLayoutSpecs.Run(roots.OfType<BIMassist.Hauptfenster>().Single());
            var materials = (ListBox)picker.FindName("MaterialListBox");
            Assert(materials.Items.Count == 2, "real material picker deduplicates");
            ((TextBox)picker.FindName("SearchTextBox")).Text = "Steel";
            Assert(materials.Items.Count == 1, "real material picker filters");
            var settings = roots.OfType<BIMassist.Einstellungen>().Single();
            var selector = (ComboBox)settings.FindName("ThemeSelector");
            foreach (var theme in new[] { UiTheme.Dark, UiTheme.Light, UiTheme.Dark })
            {
                selector.SelectedItem = theme;
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert(ThemeService.Current == theme, "real settings theme selector");
                foreach (var root in roots)
                {
                    var background = root is System.Windows.Controls.Page page ? page.Background : ((Control)root).Background;
                    Assert(Equals(background, root.FindResource("Brush.Background")), root.GetType().Name + " dynamic palette");
                }
            }
            UiTheme restoreTheme = ThemeService.Current;
            try
            {
                ThemeService.Configure(() => UiTheme.Dark, _ => throw new InvalidOperationException("Injected preference write failure."));
                selector.SelectedItem = UiTheme.Light;
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                var status = (TextBlock)settings.FindName("ThemeStatus");
                Assert(ThemeService.Current == UiTheme.Light && status.Visibility == Visibility.Visible
                    && status.Text.Contains("gespeichert", StringComparison.OrdinalIgnoreCase),
                    "theme persists-failure notice while keeping the chosen theme active");
                ThemeService.Configure(() => UiTheme.Light, _ => { });
                selector.SelectedItem = UiTheme.Dark;
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert(ThemeService.Current == UiTheme.Dark && status.Visibility == Visibility.Collapsed,
                    "successful theme retry hides the persistence warning");
            }
            finally { ThemeService.Configure(() => restoreTheme, _ => { }); }
            var metadata = roots.OfType<BIMassist.Views.MetadataUserControl>().Single();
            Assert(((Style)metadata.FindResource(typeof(Button))).BasedOn == metadata.FindResource("Ui.Button"), "metadata kit base");
            Assert(((Style)metadata.FindResource(typeof(TextBox))).BasedOn == metadata.FindResource("Ui.TextBox"), "metadata inputs base");
            var search = new BIMassist.SearchTextConverter();
            Assert(Equals(true, search.Convert(new object[] { "Concrete", "CON" }, typeof(bool), null!, System.Globalization.CultureInfo.InvariantCulture)), "semantic search match");
            Assert(Equals(false, search.Convert(new object[] { "Concrete", "" }, typeof(bool), null!, System.Globalization.CultureInfo.InvariantCulture)), "semantic empty search");
            foreach (var window in roots.OfType<Window>()) window.Close();
            Console.WriteLine($"PASS: {roots.Length} real compiled XAML roots; real settings/picker/name dialog; both theme palettes; metadata style composition; search semantics.");
            Console.WriteLine("API-bound code-behind is stubbed; no windows shown, no Revit or host behavior claimed.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
    }
}
