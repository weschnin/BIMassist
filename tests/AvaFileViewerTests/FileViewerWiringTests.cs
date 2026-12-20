using System.IO;
using System.Text.RegularExpressions;

internal static class FileViewerWiringTests
{
    internal static void Run()
    {
        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "App.cs"))) root = Directory.GetParent(root)?.FullName;
        Program.Check(root != null, "Repository root not found.");
        string Read(string path) => File.ReadAllText(Path.Combine(root!, path));
        var app = Read("App.cs");
        Program.Check(Regex.Matches(app, @"new\s+PushButtonData\(\s*""[^""]+""\s*,\s*""LV/AVA""\s*,[^;]*?""BIMassist\.Commands\.AvaTemplateCommand""").Count == 1
            && !app.Contains("AvaLvViewerCommand") && !app.Contains("BgkTransferFromReferenceCommand")
            && !app.Contains("BGKManagerCommandStartup") && !app.Contains("AvaQuantityTakeoffCommand"),
            "The direct LV/AVA workspace button must not be accompanied by separate manager, takeoff, viewer or reference commands.");
        var host = Read("Ava/Revit/AvaQuantityRunWindowHost.cs");
        var workspace = Read("Ava/Revit/AvaTemplateWindowHost.cs");
        Program.Check(host.Contains("new AvaFileViewerSession(owner, Pane.ShowStatus")
            && host.Contains("openX31Viewer: () => fileViewers!.OpenX31()")
            && host.Contains("openX82Viewer: () => fileViewers!.OpenX82()")
            && host.Contains("Pane.CurrentRun?.TemplateJson ?? owner.CaptureTakeoffTemplate().Json")
            && host.Contains("viewers?.Dispose()") && host.Contains("fileViewers.Dispose()")
            && workspace.Contains("finally { session?.Detach(); }") && workspace.Contains("CloseQuantity(oldQuantity)"),
            "The embedded pane must open workspace-owned viewers with current-run metadata (working template when no run) and release them on a failed show or session disposal.");
        var session = Read("Ava/Views/AvaFileViewerSession.cs");
        Program.Check(session.Contains("dialog.ShowDialog(owner)") && session.Contains("LvX82ViewerWindow.Create(path)")
            && session.Contains("X31FileViewerWindow.Create(path, positions)") && !session.Contains("Autodesk.Revit")
            && !session.Contains("ExternalEvent") && !session.Contains("X31ReviewWindow"), "File viewers must use actual WPF owner and existing X82 viewer, without model preflight/transactions/external events.");
        Program.Check(app.Contains("AvaTemplateWindowHost.CloseForShutdown()") && !app.Contains("window is AvaQuantityRunWindow")
            && app.Contains("window is X31FileViewerWindow") && app.Contains("window is LvX82ViewerWindow"),
            "Add-in shutdown must close the workspace through its host, with a fallback sweep for file viewer windows but no separate quantity window.");
        Console.WriteLine("PASS ribbon relocation, host callbacks, current-snapshot source and add-in shutdown wiring (static)");
    }
}