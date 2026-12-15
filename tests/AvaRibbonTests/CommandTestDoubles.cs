// Minimal test doubles for the command boundary only. These do not test the Revit API or WPF.
namespace Autodesk.Revit.DB
{
    public sealed class ElementSet { }
    public sealed class Document(int identity)
    {
        public bool IsValidObject { get; set; } = true;
        public bool IsFamilyDocument { get; init; }
        public bool IsLinked { get; init; }
        public string PathName { get; } = Path.Combine(Path.GetTempPath(), $"BIMassist-project-{identity}.rvt");
        private int Identity { get; } = identity;
        public override bool Equals(object? other) => other is Document document && Identity == document.Identity;
        public override int GetHashCode() => Identity;
    }
}
namespace Autodesk.Revit.Attributes
{
    public enum TransactionMode { Manual, ReadOnly }
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class TransactionAttribute(TransactionMode mode) : Attribute
    {
        public TransactionMode Mode { get; } = mode;
    }
}
namespace Autodesk.Revit.UI
{
    public enum Result { Succeeded, Failed, Cancelled }
    public sealed class UIApplication
    {
        private UIDocument? activeUIDocument;
        public bool AllowDocumentRead { get; set; } = true;
        public UIDocument? ActiveUIDocument
        {
            get => AllowDocumentRead ? activeUIDocument : throw new InvalidOperationException("Revit document read from WPF.");
            set => activeUIDocument = value;
        }
        public IntPtr MainWindowHandle { get; set; } = new(101);
    }
    public sealed record UIDocument(Autodesk.Revit.DB.Document Document);
    public static class TaskDialog
    {
        public static string? LastWarning { get; private set; }
        public static void Show(string title, string message) => LastWarning = message;
    }
    public sealed class ExternalCommandData
    {
        public UIApplication Application { get; set; } = new();
    }
    public interface IExternalCommand
    {
        Result Execute(ExternalCommandData data, ref string message, Autodesk.Revit.DB.ElementSet elements);
    }
    public enum ExternalEventRequest { Accepted, Pending, Denied, TimedOut }
    public interface IExternalEventHandler
    {
        void Execute(UIApplication application);
        string GetName();
    }
    public sealed class ExternalEvent(IExternalEventHandler handler) : IDisposable
    {
        public static ExternalEvent? LastCreated { get; private set; }
        public static bool InCallback { get; private set; }
        public static ExternalEvent Create(IExternalEventHandler handler) => LastCreated = new(handler);
        public ExternalEventRequest NextRaise { get; set; } = ExternalEventRequest.Accepted;
        public int RaiseCalls { get; private set; }
        public int DisposeCalls { get; private set; }
        public ExternalEventRequest Raise()
        {
            if (DisposeCalls != 0) throw new InvalidOperationException("Raised a disposed event.");
            RaiseCalls++;
            var result = NextRaise;
            NextRaise = ExternalEventRequest.Accepted;
            return result;
        }
        // May deliberately invoke a stale callback to prove the production handler is inert.
        public void Dispatch(UIApplication application)
        {
            InCallback = true;
            try { handler.Execute(application); }
            finally { InCallback = false; }
        }
        public void Dispose()
        {
            if (InCallback) throw new InvalidOperationException("Disposed the event during its callback.");
            DisposeCalls++;
        }
    }
}
namespace System.Windows
{
    public enum WindowState { Normal, Minimized, Maximized }
}
namespace BIMassist.Ava.Views
{
    internal sealed class AvaQuantityRunWindow
    {
        internal bool IsVisible { get; set; } = true;
        internal string? Status { get; private set; }
        internal void ShowStatus(string message) => Status = message;
    }
    public sealed class AvaTemplateWindow
    {
        public AvaTemplateWindow() { }
        public AvaTemplateWindow(IReadOnlyList<string> manualUnitChoices) { }
        internal bool BgkRevitActionsEnabled { get; set; }
        internal bool BgkAssignmentActionsEnabled { get; set; }
        internal string? LvExportProjectPath { get; set; }
        internal Action<BgkRevitRequest>? PostBgkRevitAction { get; set; }
        internal string? BgkStatus { get; private set; }
        internal void ShowBgkStatus(string message) => BgkStatus = message;
        internal bool TakeoffNavigationEnabled { get; set; }
        internal Action? PostTakeoffNavigation { get; set; }
        internal bool IsVisible { get; set; }
        internal bool IsStopping { get; private set; }
        internal System.Windows.WindowState WindowState { get; set; }
        internal string? Status { get; private set; }
        internal int Activations { get; private set; }
        internal int ClosePrompts { get; private set; }
        internal bool CancelClose { get; set; }
        internal Action? OnGuardedClose { get; set; }
        internal event EventHandler? Closed;
        internal TestDispatcher Dispatcher { get; } = new();
        internal void Activate() => Activations++;
        internal void ShowStatus(string message) => Status = message;
        internal bool TryCloseForTakeoff()
        {
            ClosePrompts++;
            OnGuardedClose?.Invoke();
            if (CancelClose) return false;
            Close();
            return true;
        }
        internal void Close() { IsVisible = false; Closed?.Invoke(this, EventArgs.Empty); }
        internal void CloseForShutdown() { IsStopping = true; Close(); }
    }
    internal sealed class TestDispatcher
    {
        private readonly Queue<Action> work = new();
        public void BeginInvoke(Action action) => work.Enqueue(action);
        public void Drain() { while (work.TryDequeue(out var action)) action(); }
    }
}
namespace BIMassist.Properties
{
    public sealed class Settings
    {
        public static Settings Default { get; } = new();
        public string PfadBGKDatei { get; set; } = string.Empty;
    }
}
namespace BIMassist.Ava.Revit
{
    internal sealed class AvaBgkRevitActions(BIMassist.Ava.Views.AvaTemplateWindow editor)
    {
        internal static List<BIMassist.Ava.Views.BgkRevitRequest> Executed { get; } = [];
        internal static Action<BIMassist.Ava.Views.BgkRevitRequest>? EnqueueResult { get; private set; }
        internal static int CloseCalls { get; private set; }
        internal void Execute(Autodesk.Revit.UI.UIApplication application, BIMassist.Ava.Views.BgkRevitRequest request,
            Func<bool> isCurrent, Action<BIMassist.Ava.Views.BgkRevitRequest> enqueue)
        {
            if (!Autodesk.Revit.UI.ExternalEvent.InCallback || !isCurrent())
                throw new InvalidOperationException("BGK action ran outside the original Revit context.");
            Executed.Add(request);
            EnqueueResult = enqueue;
            editor.ShowBgkStatus("BGK-Modellaktion geprüft");
        }

        internal void Close(bool inApiContext) => CloseCalls++;
    }
    internal static class AvaQuantityRunWindowHost
    {
        internal static bool IsShuttingDown { get; set; }
    }
    public static class RevitUnitCatalog
    {
        public static IReadOnlyList<string> GetManualUnitChoices() => ["m"];
    }
}
namespace BIMassist.Commands
{
    internal static class AvaQuantityTakeoffCommand
    {
        internal static int OpenCalls { get; private set; }
        internal static Autodesk.Revit.UI.Result Open(Autodesk.Revit.UI.UIApplication application)
        {
            if (!Autodesk.Revit.UI.ExternalEvent.InCallback)
                throw new InvalidOperationException("Takeoff ran outside the Revit callback.");
            OpenCalls++;
            return Autodesk.Revit.UI.Result.Succeeded;
        }
    }
}
namespace BIMassist.Views
{
    public static class WpfOwner
    {
        public static bool ThrowOnShow { get; set; }
        public static int ShowCalls { get; private set; }
        public static BIMassist.Ava.Views.AvaTemplateWindow? LastWindow { get; private set; }
        public static Autodesk.Revit.UI.UIApplication? LastOwner { get; private set; }
        public static bool ShownModeless { get; private set; }
        public static void ShowModeless(BIMassist.Ava.Views.AvaTemplateWindow window, Autodesk.Revit.UI.UIApplication owner)
        {
            if (ThrowOnShow) throw new InvalidOperationException("test window failure");
            LastWindow = window;
            LastOwner = owner;
            ShownModeless = true;
            ShowCalls++;
            window.IsVisible = true;
        }
    }
}
