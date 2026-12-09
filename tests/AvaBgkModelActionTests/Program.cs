using System.Windows;
using W = System.Windows.Controls;
using BIMassist.Ava.Views;
using BIMassist.Core;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var first = new BgkRevitType("101", "Gruppe", "001", "Erster");
        var second = first with { Number = "002", TypeDescription = "Zweiter" };
        var input = new[] { first, second };
        var constructor = typeof(BgkRevitRequest.ChooseTextSize).GetConstructors(
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            .SingleOrDefault(c => c.GetParameters().Length == 1 && c.GetParameters()[0].ParameterType == typeof(IEnumerable<BgkRevitType>));
        Check(constructor != null, "ChooseTextSize must accept multiple scalar BGK types");
        var request = constructor!.Invoke([input]);
        input[0] = second;
        var types = (IReadOnlyList<BgkRevitType>)request.GetType().GetProperty("Types", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(request)!;
        Check(types.SequenceEqual([first, second]), "Queued multi-type options must own an immutable selection snapshot");
        Console.WriteLine("PASS immutable multi-type request");
        Check(new BgkRevitRequest.ChooseTextSize(first) == new BgkRevitRequest.ChooseTextSize(first)
            && new BgkRevitRequest.GenerateText(first, "120", "6") == new BgkRevitRequest.GenerateText(first, "120", "6"),
            "Historic scalar request value equality must survive immutable multi-selection snapshots");
        MultiTypeOptionsUseExtendedSelection(first, second);
        var application = new Autodesk.Revit.UI.UIApplication { ActiveUIDocument = new(new Autodesk.Revit.DB.Document()) };
        var editor = new AvaTemplateWindow();
        var actions = new BIMassist.Ava.Revit.AvaBgkRevitActions(editor);
        actions.Execute(application, new BgkRevitRequest.GenerateText(new[] { first, second }, "120", "6"), () => true, _ => { });
        Check(Bgk3DTextExternalEventHandler.LastBatch?.Types.Count == 2, "All selected BGK types must reach one existing multi-family builder request");
        Console.WriteLine("PASS one family batch with multiple types");
        InvalidCandidateTests.Run();
        Check(typeof(BgkRevitRequest).GetNestedType("SelectInvalidBgk", System.Reflection.BindingFlags.NonPublic) != null
            && typeof(BgkRevitRequest).GetNestedType("IsolateInvalidBgk", System.Reflection.BindingFlags.NonPublic) != null,
            "Separate select/isolate invalid BGK scalar requests are required");
        Check(typeof(BgkCatalogSnapshot).GetProperty("TemplateJson", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!.SetMethod == null,
            "Catalog snapshot text must not be mutable independently of its invalidation identity");
        SelectionTests.Run();
    }

    private static void MultiTypeOptionsUseExtendedSelection(BgkRevitType first, BgkRevitType second)
    {
        var application = new Autodesk.Revit.UI.UIApplication { ActiveUIDocument = new(new Autodesk.Revit.DB.Document()) };
        var editor = new AvaTemplateWindow { Width = 700, Height = 500, ShowInTaskbar = false };
        editor.Show(); editor.UpdateLayout();
        var actions = new BIMassist.Ava.Revit.AvaBgkRevitActions(editor);
        BgkRevitRequest? posted = null;
        try
        {
            actions.Execute(application, new BgkRevitRequest.ChooseTextSize([first, second]), () => true, request => posted = request);
            var prompt = (Window)typeof(BIMassist.Ava.Revit.AvaBgkRevitActions)
                .GetField("prompt", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(actions)!;
            var choices = Visual<W.ListBox>(prompt).Single();
            Check(choices.SelectionMode == W.SelectionMode.Extended && choices.SelectedItems.Count == 1,
                "3DText type options must expose extended multi-selection with the initiating type selected");
            ((W.ListBoxItem)choices.Items[1]).IsSelected = true;
            Check(choices.SelectedItems.Count == 2, "Extended type selection must retain both chosen BGK types");
            var accept = Visual<W.Button>(prompt).Single(button => Equals(button.Content, "Generieren"));
            accept.RaiseEvent(new System.Windows.RoutedEventArgs(W.Button.ClickEvent));
            Check(posted is BgkRevitRequest.GenerateText generate && generate.Types.SequenceEqual([first, second]),
                "Confirmed multi-selection must enqueue exactly the selected types in one generation request");
            Console.WriteLine("PASS WPF extended multi-type selection");
        }
        finally { actions.Close(false); editor.Close(); }
    }

    private static IEnumerable<T> Visual<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Visual<T>(child)) yield return nested;
        }
    }

    internal static void Check(bool success, string message) { if (!success) throw new Exception(message); }
}
