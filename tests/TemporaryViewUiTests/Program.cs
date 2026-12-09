using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using BIMassist.Core;
using BIMassist.Services;
using BIMassist.Views;
using BIMassist.UI.Services;

internal static class Program
{
    [STAThread] static void Main()
    {
        var requests = new List<TemporaryViewRequest>(); int closes = 0;
        var window = new TemporaryViewManagerWindow(true, requests.Add, () => closes++);
        var alpha = new TemporaryViewSnapshot(1, "a", "revision", "alpha", new long[] { 7 });
        var zulu = new TemporaryViewSnapshot(2, "z", "revision", "Zulu", new long[] { 8, 9 });
        window.Update(new[] { zulu, alpha }, "ready", false);
        var list = (ListBox)window.FindName("SnapshotList");
        var sort = (ComboBox)window.FindName("SortOrder");
        if (((TemporaryViewSnapshot)list.Items[0]).Name != "alpha") throw new Exception("A-Z sort missing");
        list.SelectedItem = zulu; sort.SelectedIndex = 1;
        if (!ReferenceEquals(list.SelectedItem, zulu) || ((TemporaryViewSnapshot)list.Items[0]).Name != "Zulu") throw new Exception("Z-A lost selection");
        window.PromptName = old => old.Length == 0 ? "new" : "renamed";
        window.Confirm = _ => true;
        foreach (var name in new[] { "NewButton", "ReplaceButton", "RestoreButton", "RenameButton", "DeleteButton", "RefreshButton" })
            ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!requests.Select(r => r.Action).SequenceEqual(new[] { TemporaryViewAction.Save, TemporaryViewAction.Replace, TemporaryViewAction.Restore, TemporaryViewAction.Rename, TemporaryViewAction.Delete, TemporaryViewAction.Refresh })) throw new Exception("UI action wiring failed");
        if (requests[1].Snapshot != zulu || requests[3].Name != "renamed") throw new Exception("Immutable target/name lost");
        var replacement = new TemporaryViewSnapshot(2, "z", "next", "Zulu", new long[] { 8 });
        window.Update(new[] { alpha, replacement }, "refreshed", false);
        if (!ReferenceEquals(list.SelectedItem, replacement) || ((TemporaryViewSnapshot)list.Items[0]).Name != "Zulu") throw new Exception("Reload lost sort/selection");
        window.Update(null, "pending", true);
        if (((Button)window.FindName("RestoreButton")).IsEnabled) throw new Exception("Busy restore enabled");
        window.Update(Array.Empty<TemporaryViewSnapshot>(), "empty", false);
        if (list.Items.Count != 0) throw new Exception("Empty list unsafe");
        window.Show();
        var prompt = new NamePromptWindow { Owner = window, ShowInTaskbar = false };
        prompt.Show(); prompt.UpdateLayout();
        foreach (var label in new[] { "Speichern", "Abbrechen" })
        {
            var button = ((Grid)prompt.Content).Children.OfType<StackPanel>().SelectMany(panel => panel.Children.OfType<Button>())
                .SingleOrDefault(item => Equals(item.Content, label));
            if (button == null || !button.IsVisible || button.ActualHeight <= 0)
                throw new Exception($"Name confirmation button {label} is not visible.");
            var point = button.TransformToAncestor(prompt).Transform(new Point(0, 0));
            if (point.Y < 0 || point.Y + button.ActualHeight > prompt.ActualHeight)
                throw new Exception($"Name confirmation button {label} is clipped by the prompt window.");
        }
        prompt.Close();
        ThemeService.SetTheme(UiTheme.Light); ThemeService.SetTheme(UiTheme.Dark);
        window.Close();
        if (closes != 1) throw new Exception("Close callback missing/repeated");
        Console.WriteLine("PASS native WPF manager sorting/actions/reload/busy/empty/live-theme/close");
    }
}
