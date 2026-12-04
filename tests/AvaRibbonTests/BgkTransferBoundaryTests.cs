using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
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
        try
        {
            Check(editor.BgkManagerTransferEnabled, "transfer unavailable in a valid project");
            Post("wrong project");
            app.ActiveUIDocument = new(new Document(105));
            request.Dispatch(app);
            Check(BGKManagerCommandStartup.TransferredXml.Count == 0, "switched project accepted an old transfer");

            app.ActiveUIDocument = new(new Document(104)); // Distinct wrapper for the same project.
            BGKManagerCommandStartup.ConfirmTransfer = isCurrent =>
            {
                app.ActiveUIDocument = new(new Document(105));
                return isCurrent();
            };
            Post("project switches while confirming");
            request.Dispatch(app);
            Check(BGKManagerCommandStartup.TransferredXml.Count == 0, "confirmation did not revalidate the active project");

            app.ActiveUIDocument = new(new Document(104));
            BGKManagerCommandStartup.ConfirmTransfer = null;
            Post("first click");
            Post("coalesced click");
            request.Dispatch(app);
            Check(BGKManagerCommandStartup.TransferredXml.SequenceEqual(["first click"]) && editor.IsVisible && editor.ClosePrompts == 0,
                "successful transfer did not use the first snapshot or closed/prompted the template editor");
            Check(BGKManagerCommandStartup.TransferredProtectedPaths.Contains(app.ActiveUIDocument!.Document.PathName),
                "the active Revit project path was not protected in the ExternalEvent transfer");
            Post("discarded on close");
            editor.Close();
            request.Dispatch(app);
            Check(BGKManagerCommandStartup.TransferredXml.Count == 1 && editor.PostBgkManagerTransfer == null && request.DisposeCalls == 1,
                "closing the editor did not release its queued BGK action and event");
        }
        finally
        {
            if (editor.IsVisible) editor.Close();
            app.ActiveUIDocument = previous;
            BGKManagerCommandStartup.ConfirmTransfer = null;
        }
        Console.WriteLine("PASS BGK transfer validates project in the callback, keeps the template open, and discards requests on close");

        void Post(string xml)
        {
            app.AllowDocumentRead = false;
            try { editor.PostBgkManagerTransfer!(xml, ["template.json"]); }
            finally { app.AllowDocumentRead = true; }
        }
    }

    private static void Check(bool success, string failure)
    {
        if (!success) throw new Exception(failure);
    }
}
