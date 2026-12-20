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
        var source = new Document(104);
        app.ActiveUIDocument = new(source);
        Check(AvaTemplateCommand.Open(app) == Result.Succeeded, "editor failed to open");
        var editor = WpfOwner.LastWindow!;
        var request = ExternalEvent.LastBgkEvent!;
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
            request.NextRaise = ExternalEventRequest.Denied;
            Post(reference);
            request.Dispatch(app);
            Check(executed.Count == 0 && editor.BgkStatus?.Contains("nicht angenommen") == true && editor.IsVisible,
                "A denied raise must clear the request and leave the workspace available for an explicit retry.");

            Post(reference);
            var host = app.MainWindowHandle;
            app.MainWindowHandle = IntPtr.Zero;
            request.Dispatch(app);
            app.MainWindowHandle = host;
            Check(executed.Count == 0, "A stale Revit host HWND must not receive the BGK click.");

            Post(assign);
            app.ActiveUIDocument = new(new Document(105));
            request.Dispatch(app);
            Check(executed.Count == 0 && editor.BgkStatus?.Contains("nicht aktiv") == true, "switched project accepted an old BGK action or did not report it in the tab");

            app.ActiveUIDocument = new(new Document(104)); // Distinct wrapper for the same project.
            request.NextRaise = ExternalEventRequest.Pending;
            var raises = request.RaiseCalls;
            Post(assign);
            Post(clear);
            request.Dispatch(app);
            Check(request.RaiseCalls == raises + 1 && executed.SequenceEqual([assign]) && editor.IsVisible && editor.ClosePrompts == 0,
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

            Post(reference);
            source.IsValidObject = false;
            request.Dispatch(app);
            Check(executed.Count == 5 && editor.IsVisible,
                "A closed origin cannot authorize reference transfer even if the active wrapper has the same document identity.");

            Post(clear);
            app.ActiveUIDocument = new(new Document(105));
            Check(AvaTemplateCommand.Open(app) == Result.Succeeded, "editor failed to rebind");
            WithoutDocumentRead(() => modelessResult(text));
            request.Dispatch(app);
            Check(executed.Count == 5 && AvaBgkRevitActions.CloseCalls == 1,
                "A rebound editor consumed a queued click or stale options result, or retained the previous operation session");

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
        ActiveDocumentActions(app, assign, clear, reference);

        void Post(BgkRevitRequest action) => WithoutDocumentRead(() => editor.PostBgkRevitAction!(action));
        void WithoutDocumentRead(Action action)
        {
            app.AllowDocumentRead = false;
            try { action(); }
            finally { app.AllowDocumentRead = true; }
        }
    }

    private static void ActiveDocumentActions(UIApplication app, BgkRevitRequest assign, BgkRevitRequest clear,
        BgkRevitRequest reference)
    {
        var previous = app.ActiveUIDocument;
        app.ActiveUIDocument = new(new Document(201));
        Check(AvaTemplateCommand.Open(app) == Result.Succeeded, "editor failed to open in first project");
        var editor = WpfOwner.LastWindow!;
        var signal = ExternalEvent.LastBgkEvent!;
        var executed = AvaBgkRevitActions.Executed;
        int start = executed.Count;
        try
        {
            Post(assign);
            Activate(new Document(202));
            signal.Dispatch(app);
            Check(executed.Count == start, "a click queued in project A wrote after switching to project B");

            Post(assign);
            app.ActiveUIDocument = new(new Document(202));
            signal.Dispatch(app);
            Check(executed.Count == start + 1 && executed.Last() == assign,
                "the open editor did not accept assignment in the second project with an equal document wrapper");

            Post(reference);
            signal.Dispatch(app);
            Check(executed.Count == start + 1, "switching projects silently redirected reference import");

            Post(clear);
            Activate(new Document(203) { IsFamilyDocument = true });
            signal.Dispatch(app);
            Check(executed.Count == start + 1, "a clear queued in a project reached a newly active family");

            Post(assign);
            signal.Dispatch(app);
            Post(clear);
            signal.Dispatch(app);
            Check(executed.Skip(start).SequenceEqual([assign, assign, clear]), "assignment and clear did not follow the separately opened family");

            Post(clear);
            Activate(null);
            signal.Dispatch(app);
            Check(executed.Count == start + 3, "a queued clear ran after its document was closed");
        }
        finally
        {
            editor.Close();
            app.ActiveUIDocument = previous;
        }
        Console.WriteLine("PASS AVA BGK active-document routing: second project, equal wrappers, family, stale clicks and unchanged reference scope");

        void Activate(Document? document)
        {
            app.ActiveUIDocument = document == null ? null : new UIDocument(document);
            AvaTemplateWindowHost.CaptureActiveDocument(app);
        }

        void Post(BgkRevitRequest action)
        {
            app.AllowDocumentRead = false;
            try { editor.PostBgkRevitAction!(action); }
            finally { app.AllowDocumentRead = true; }
        }
    }

    private static void Check(bool success, string failure)
    {
        if (!success) throw new Exception(failure);
    }
}
