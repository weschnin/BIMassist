using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Revit;
using BIMassist.Ava.Views;
using BIMassist.Commands;
using BIMassist.Views;

internal static class BgkTransferBoundaryTests
{
    internal static void Run(UIApplication app)
    {
        var previous = app.ActiveUIDocument;
        app.ActiveUIDocument = new(new Document(104));
        Check(AvaTemplateCommand.Open(app) == Result.Succeeded, "editor failed to open");
        var editor = WpfOwner.LastWindow!;
        var request = ExternalEvent.LastCreated!;
        var type = new BgkRevitType("101", "Gruppe", "001:2", "Typ");
        var assign = new BgkRevitRequest.Assign(type);
        var clear = new BgkRevitRequest.Clear();
        var size = new BgkRevitRequest.ChooseTextSize(type);
        var text = new BgkRevitRequest.GenerateText(type, "120", "6");
        var reference = new BgkRevitRequest.ChooseReference();
        var executed = AvaBgkRevitActions.Executed;
        try
        {
            Check(editor.BgkRevitActionsEnabled, "BGK actions unavailable in a valid project");
            Post(assign);
            app.ActiveUIDocument = new(new Document(105));
            request.Dispatch(app);
            Check(executed.Count == 0 && editor.BgkStatus?.Contains("nicht aktiv") == true, "switched project accepted an old BGK action or did not report it in the tab");

            app.ActiveUIDocument = new(new Document(104)); // Distinct wrapper for the same project.
            Post(assign);
            Post(clear);
            request.Dispatch(app);
            Check(executed.SequenceEqual([assign]) && editor.IsVisible && editor.ClosePrompts == 0,
                "successful BGK assignment did not use the first exact snapshot or closed/prompted the template editor");
            Post(clear);
            request.Dispatch(app);
            Post(reference);
            request.Dispatch(app);
            Post(size);
            request.Dispatch(app);
            Check(executed.SequenceEqual(new BgkRevitRequest[] { assign, clear, reference, size }), "Four catalog BGK actions did not route through the same validated event");
            var modelessResult = AvaBgkRevitActions.EnqueueResult!;
            WithoutDocumentRead(() => modelessResult(text));
            Check(executed.Count == 4, "Modeless acceptance ran model code immediately");
            request.Dispatch(app);
            Check(executed.Last() == text, "Typed modeless result did not reach the callback unchanged");

            app.ActiveUIDocument = new(new Document(105));
            Check(AvaTemplateCommand.Open(app) == Result.Succeeded, "editor failed to rebind");
            WithoutDocumentRead(() => modelessResult(text));
            request.Dispatch(app);
            Check(executed.Count == 5 && AvaBgkRevitActions.CloseCalls == 1, "A rebound editor consumed a stale options result or retained the previous operation session");

            Post(clear);
            editor.Close();
            request.Dispatch(app);
            Check(executed.Count == 5 && editor.PostBgkRevitAction == null && AvaBgkRevitActions.CloseCalls == 1 && request.DisposeCalls == 1,
                "closing the editor did not release its queued BGK action and event");
        }
        finally
        {
            if (editor.IsVisible) editor.Close();
            app.ActiveUIDocument = previous;
        }
        Console.WriteLine("PASS AVA BGK action wiring: exact typed requests, modeless result requeue, project rebinding, status and close");

        void Post(BgkRevitRequest action) => WithoutDocumentRead(() => editor.PostBgkRevitAction!(action));
        void WithoutDocumentRead(Action action)
        {
            app.AllowDocumentRead = false;
            try { action(); }
            finally { app.AllowDocumentRead = true; }
        }
    }

    private static void Check(bool success, string failure)
    {
        if (!success) throw new Exception(failure);
    }
}
