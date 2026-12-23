using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Revit;
using BIMassist.Core;

internal static class ReportWindowTests
{
    internal static void Run()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { Exercise(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure != null) throw new Exception("BGK outcome report WPF test failed", failure);
        Console.WriteLine("PASS BGK outcome report opens modelessly, saves the displayed snapshot and retires with its owner");
    }

    private static void Exercise()
    {
        var owner = new Window { Content = new TextBox { Text = "ungespeicherter Entwurf" } };
        owner.Show();
        var scratch = Directory.CreateTempSubdirectory("bimassist-bgk-window-");
        try
        {
            var target = new Document(); target.Symbols.Add(new FamilySymbol()); target.PlaceTypes();
            var source = new Document(); source.Symbols.Add(new FamilySymbol()); source.PlaceTypes();
            source.Symbols[0].Bgk!.Value = "new";
            var app = new UIApplication { ActiveUIDocument = new(target) };
            app.Application.Documents.AddRange([target, source]);
            TaskDialog.Reset();
            BgkReferenceTransferReportWindow? panel = null;
            using var guard = new SessionGuard(new BgkReferenceImportSession(app, _ => { }, ownExternalEvent: false,
                presentOutcome: outcome =>
                {
                    if (panel == null) { panel = new(outcome) { Owner = owner }; panel.Show(); }
                    else panel.SetOutcome(outcome);
                }));
            Result Run() => guard.Session.RunInContext(app, target, out _, (_, _) => source);
            if (Run() != Result.Succeeded || panel is not { IsVisible: true } || !owner.IsEnabled
                || ((TextBox)owner.Content).Text != "ungespeicherter Entwurf")
                throw new Exception("The committed report must be shown without closing, changing or disabling its editable owner.");
            var details = ((Grid)panel.Content).Children.OfType<TextBox>().Single();
            if (!details.IsReadOnly || !details.Text.Contains("Baugruppencode: \"old\" → \"new\""))
                throw new Exception("The actual report panel must show verified per-field details.");
            var path = Path.Combine(scratch.FullName, "result.txt");
            ApiContext.Allowed = false;
            try
            {
                panel.Save((actualOwner, picker) =>
                {
                    if (!ReferenceEquals(actualOwner, panel) || picker.CreateTestFile || picker.OverwritePrompt
                        || picker.CheckFileExists || picker.CreatePrompt) throw new Exception("The report picker must be owned and noncreating.");
                    picker.FileName = path;
                    return true;
                });
            }
            finally { ApiContext.Allowed = true; }
            var saved = File.ReadAllText(path);
            if (saved != details.Text || !panel.IsVisible)
                throw new Exception("Optional save must export the same full report without closing the report or accessing Revit.");
            if (Run() != Result.Succeeded || !details.Text.Contains("Bereits identisch (1)"))
                throw new Exception("A repeated no-op must refresh the visible report.");
            panel.Save((_, picker) => { picker.FileName = path; return true; }, (_, exactPath) =>
            {
                if (exactPath != path) throw new Exception("Overwrite confirmation must identify the selected path.");
                return false;
            });
            if (File.ReadAllText(path) != saved) throw new Exception("Declining replacement must leave the saved report unchanged.");
            panel.Save((_, picker) => { picker.FileName = path; return true; }, (_, _) => true);
            if (File.ReadAllText(path) != details.Text) throw new Exception("Explicitly confirmed replacement must save the refreshed report.");
            owner.Close();
            if (panel.IsVisible) throw new Exception("The result report must close with the editor.");
        }
        finally { if (owner.IsVisible) owner.Close(); scratch.Delete(recursive: true); }
    }

    private sealed class SessionGuard(BgkReferenceImportSession session) : IDisposable
    {
        internal BgkReferenceImportSession Session => session;
        public void Dispose() => session.Close(inApiContext: true);
    }
}
