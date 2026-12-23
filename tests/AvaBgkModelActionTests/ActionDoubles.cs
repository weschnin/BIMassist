using System.Windows;
using W = System.Windows.Controls;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Views;

namespace Autodesk.Revit.DB
{
    public sealed partial class Document { public View ActiveView { get; set; } = null!; }
}
namespace Autodesk.Revit.UI
{
    [Flags] public enum TaskDialogCommonButtons { Yes = 1, No = 2 }
    public enum TaskDialogResult { Yes, No }
    public sealed class TaskDialog(string title)
    {
        public static TaskDialogResult Answer;
        public static Action? DuringShow;
        public static int Shown;
        public string MainInstruction { get; set; } = "";
        public string MainContent { get; set; } = "";
        public TaskDialogCommonButtons CommonButtons { get; set; }
        public TaskDialogResult DefaultButton { get; set; }
        public TaskDialogResult Show()
        {
            Program.Check(DefaultButton == TaskDialogResult.No, "BGK exclusion must default to No");
            Shown++; DuringShow?.Invoke(); return Answer;
        }
    }
    public sealed class UIApplication
    {
        public UIDocument? ActiveUIDocument { get; set; }
        public event EventHandler<Events.IdlingEventArgs>? Idling;
        public void Idle() => Idling?.Invoke(this, new());
        public int Subscriptions => Idling?.GetInvocationList().Length ?? 0;
    }
    public sealed class UIDocument(Document document)
    {
        public Document Document { get; } = document;
        public SelectionData Selection { get; } = new();
    }
    public sealed class SelectionData
    {
        public List<ElementId> Ids { get; private set; } = [];
        public ICollection<ElementId> GetElementIds() => Ids;
        public void SetElementIds(ICollection<ElementId> ids) => Ids = ids.ToList();
    }
}
namespace Autodesk.Revit.UI.Events { public sealed class IdlingEventArgs : EventArgs { } }
namespace Autodesk.Revit.DB.Mechanical { public sealed class Zone : Element { } }
namespace BIMassist.Properties
{
    internal sealed class Settings
    {
        internal static Settings Default { get; } = new();
        internal bool FamilyAutoSave => false;
        internal string Bgk3DTextHeightMm => "120";
        internal string Bgk3DTextDepthMm => "6";
    }
}
namespace BIMassist.UI.Services { internal static class ThemeService { internal static void Apply(Window window) { } } }
namespace BIMassist.Ava.Views
{
    public sealed class AvaTemplateWindow : Window
    {
        internal bool IsStopping { get; set; }
        internal string? BgkRevitCatalogIdentity { get; set; }
        internal string Status { get; private set; } = "";
        internal void ShowBgkStatus(string value) => Status = value;
    }
    internal static class EditorUi
    {
        internal static W.TextBox Input() => new();
        internal static W.TextBlock Text(string text) => new() { Text = text };
        internal static void Field(W.StackPanel panel, string label, FrameworkElement control) { panel.Children.Add(Text(label)); panel.Children.Add(control); }
        internal static W.Button Button(string text, Action action)
        {
            var button = new W.Button { Content = text };
            button.Click += (_, _) => action(); return button;
        }
    }
}
namespace BIMassist.Commands
{
    internal enum AssignMode { ProjectSelection }
    internal sealed class BgkAssignRequest
    {
        internal AssignMode Mode { get; set; }
        internal Document TargetDocument { get; set; } = null!;
        internal List<ElementId> ElementIds { get; set; } = [];
        internal string BgkKey { get; set; } = "";
        internal string BgkDescription { get; set; } = "";
        internal string TypNummer { get; set; } = "";
        internal string Typbeschreibung { get; set; } = "";
        internal bool FamilyAutoSave { get; set; }
        internal bool AvaProjectTypeOnly { get; set; }
    }
    internal sealed class BgkAssignExternalEventHandler
    {
        internal Action<string>? Report { get; set; }
        internal Func<bool>? CanContinue { get; set; }
        internal bool HasPendingProjectWrite => false;
        internal bool TrySetRequest(BgkAssignRequest request) => true;
        internal void Execute(UIApplication application) { }
    }
}
namespace BIMassist.Core
{
    internal sealed class BgkClearSelectionSession(UIApplication application, Action<string> report, bool ownExternalEvent)
    {
        internal bool IsBusy => false;
        internal void RunInContext(UIApplication app, Document document, IEnumerable<ElementId> ids) { }
        internal void Close(bool inApiContext) { }
    }
    internal sealed class BgkReferenceTransferReport { }
    internal sealed class BgkReferenceImportSession(UIApplication application, Action<string> report, bool ownExternalEvent,
        Action<BgkReferenceTransferReport> presentOutcome)
    {
        internal bool IsBusy => false;
        internal void RunInContext(UIApplication app, Document document, out object? result, Func<Document, Document[], Document> choose, Func<bool> isCurrent) => result = null;
        internal void Close(bool inApiContext) { }
    }
    internal static class BgkReferenceImportWorkflow
    {
        internal static Document[] References(UIApplication app, Document document) => [];
        internal static string DocumentLabel(Document document) => document.Title;
    }
    internal sealed class Bgk3DTextExternalEventHandler
    {
        internal static Bgk3DTextBatch? LastBatch;
        internal Document? TargetDocument { get; set; }
        internal Bgk3DTextBatch? Request { get; set; }
        internal double HeightMm { get; set; }
        internal double DepthMm { get; set; }
        internal Action<string>? Report { get; set; }
        internal Func<bool>? CanContinue { get; set; }
        internal void Execute(UIApplication application) => LastBatch = Request;
    }
}
namespace BIMassist.Ava.Revit
{
    internal sealed class BgkReferenceTransferReportWindow(BIMassist.Core.BgkReferenceTransferReport outcome) : Window
    {
        internal void SetOutcome(BIMassist.Core.BgkReferenceTransferReport next) { }
    }
}
