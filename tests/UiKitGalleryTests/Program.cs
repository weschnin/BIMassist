using System.Reflection;
using System.Windows;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        try
        {
            var numeric = Assembly.GetExecutingAssembly().GetType("BIMassist.UI.Controls.NumericInput");
            Check(numeric != null, "NumericInput must exist as a model-independent WPF control");
            dynamic input = Activator.CreateInstance(numeric!)!;
            input.Minimum = 0d; input.Maximum = 100d; input.Value = 12d;
            Check(!input.TryCommit("not a number"), "Non-numeric input is rejected");
            Check(input.Value == 12d && input.HasError, "Invalid input preserves last valid value");
            Check(!input.TryCommit("101"), "Out-of-range input is rejected");
            Check(!input.TryCommit("NaN"), "Non-finite input is rejected");
            Check(input.TryCommit("25"), "Valid input commits");
            Check(input.Value == 25d && !input.HasError, "Successful commit clears error");
            Console.WriteLine("PASS NumericInput validation and commit");
            var navigationType = Assembly.GetExecutingAssembly().GetType("BIMassist.UI.Controls.NavigationView");
            Check(navigationType != null, "NavigationView must provide a bindable items/selection/content architecture");
            dynamic navigation = Activator.CreateInstance(navigationType!)!;
            navigation.Items.Add("Dashboard"); navigation.Items.Add("Inputs");
            navigation.SelectedItem = "Inputs";
            navigation.PageContent = new System.Windows.Controls.TextBlock { Text = "Selected content" };
            navigation.IsPaneOpen = false;
            Check(navigation.SelectedItem == "Inputs" && navigation.PageContent != null, "Collapsed pane preserves selected content");
            navigation.IsPaneOpen = true;
            Check(navigation.Items.Count == 2, "Pane expands without recreating items");
            var searchType = Assembly.GetExecutingAssembly().GetType("BIMassist.UI.Controls.SearchBox");
            Check(searchType != null, "SearchBox exists");
            dynamic search = Activator.CreateInstance(searchType!)!;
            search.Text = "Walls"; search.Clear();
            Check(search.Text == "", "Clear updates bindable search text");
            Console.WriteLine("PASS bindable navigation and search controls");
            var galleryType = Assembly.GetExecutingAssembly().GetType("BIMassist.UI.Gallery.ComponentGalleryWindow");
            Check(galleryType != null, "Internal component gallery must exist");
            dynamic gallery = Activator.CreateInstance(galleryType!)!;
            var window = (Window)gallery;
            Check(window.WindowStyle != WindowStyle.None && !window.AllowsTransparency, "Gallery retains native caption and resize");
            Check(gallery.Navigation.Items.Count >= 7, "Gallery exposes dashboard and component families");
            Check(gallery.Demo.Rows.Count >= 4, "Dashboard uses editable in-memory mock rows");
            gallery.Demo.AnalyzeCommand.Execute(null);
            Check(gallery.Demo.AnalysisCompleted, "Demo analysis actually evaluates mock rows");
            string csv = gallery.Demo.CreateCsv();
            Check(csv.Contains("MOCK DATA") && csv.Contains("Category"), "Export explicitly identifies mock data");
            foreach (var item in gallery.Navigation.Items)
            {
                gallery.Navigation.SelectedItem = item;
                Check(gallery.Navigation.PageContent != null, "Navigation supplies content for " + item);
            }
            window.Close();
            Console.WriteLine("PASS gallery construction, native chrome, navigation, demo analysis/export");
            string command = System.IO.File.ReadAllText(System.IO.Path.Combine(Environment.CurrentDirectory, "Commands", "AboutBimassistCommand.cs"));
            Check(command.Contains("BIMASSIST_UI_GALLERY"), "About developer opt-in must exist");
            Check(command.IndexOf("BIMASSIST_UI_GALLERY", StringComparison.Ordinal) < command.IndexOf("Assembly assembly", StringComparison.Ordinal), "Gallery branch runs before normal About work");
            Check(command.Contains("WpfOwner.ShowDialog(new BIMassist.UI.Gallery.ComponentGalleryWindow(), commandData.Application)"), "Gallery uses existing host owner seam");
            Console.WriteLine("PASS opt-in entry source boundary (not live Revit)");
            GallerySpecs.Run();
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    internal static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
