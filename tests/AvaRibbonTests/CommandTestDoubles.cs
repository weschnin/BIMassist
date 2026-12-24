// Revit/WPF boundaries for the source-linked workspace and quantity hosts.
using BIMassist.Ava.Core;
using BIMassist.Ava.Views;
#pragma warning disable CS9113 // Thin boundary doubles mirror unused production constructor options.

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
        public static ExternalEvent? LastBgkEvent { get; private set; }
        internal static ExternalEvent? LastQuantityEvent { get; private set; }
        public static bool InCallback { get; private set; }
        public static ExternalEvent Create(IExternalEventHandler handler)
            => handler is BIMassist.Commands.AvaX31ReviewCommand.X31ReviewExternalEventHandler
                ? (LastQuantityEvent = new(handler)) : (LastBgkEvent = new(handler));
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
namespace Autodesk.Revit.Exceptions
{
    // Same inheritance as RevitAPI.dll, not the similarly named System exceptions.
    internal class ApplicationException(string message) : System.Exception(message);
    internal class ArgumentException(string message) : ApplicationException(message);
    internal sealed class ArgumentNullException(string message) : ArgumentException(message);
    internal class InvalidOperationException(string message) : ApplicationException(message);
    internal sealed class InvalidObjectException(string message) : InvalidOperationException(message);
    internal sealed class SchemaException(string message) : InvalidOperationException(message);
}
namespace System.Windows
{
    public enum WindowState { Normal, Minimized, Maximized }
}
namespace BIMassist.Ava.Views
{
    internal sealed class AvaQuantityRunWindow(AvaQuantityRun? run, IReadOnlyList<GroupingParameterOption> groupingOptions,
        Action<IReadOnlyList<string>, bool> postSelection, Action postX31, Action postX82,
        Action<GroupingParameterOption?> postGrouping, Action<bool> postRecalculate, bool actionsEnabled,
        bool selectionActionsEnabled, bool x31ExportEnabled, bool x82ExportEnabled,
        AvaQuantityViewSettings? settings, Action<AvaQuantityViewSettings>? postSettings, Action<bool>? postMissing,
        Action<AvaQuantityTable>? postExcel, Action? openX31Viewer, Action? openX82Viewer, Action? postReadSelection,
        Action<IReadOnlyList<string>, bool, bool>? postSetComputed, IReadOnlySet<long>? initiallyComputedElementIds,
        Action<bool>? postUncomputedIsolation, Action? postResetIsolation, Action<bool>? postUpdate = null, Action<bool>? postExcluded = null)
    {
        internal AvaQuantityRun? CurrentRun { get; private set; } = run;
        internal IReadOnlySet<long>? ComputedIds { get; private set; } = initiallyComputedElementIds;
        internal IReadOnlySet<long>? ComputedElementIds => ComputedIds;
        internal List<string> RefreshSteps { get; } = [];
        internal bool ActionsEnabled => actionsEnabled;
        internal Action<bool> Recalculate => postRecalculate;
        internal Action<AvaQuantityViewSettings>? QueueSettings => postSettings;
        internal Action<IReadOnlyList<string>, bool, bool>? SetComputed => postSetComputed;
        internal Action<bool>? ReviewUncomputed => postUncomputedIsolation;
        internal Action OpenX31 => openX31Viewer!;
        internal Action OpenX82 => openX82Viewer!;
        internal bool PresentationClosed { get; private set; }
        internal string? Status { get; private set; }
        internal string? Attempt { get; private set; }
        internal Func<string, Func<string, bool>, bool>? SaveAttempt { get; private set; }
        internal void ShowStatus(string message) => Status = message;
        internal void SetRun(AvaQuantityRun? next) { CurrentRun = next; RefreshSteps.Add("run"); }
        internal void SetComputedElementIds(IReadOnlySet<long> ids) { ComputedIds = ids; RefreshSteps.Add("computed"); }
        internal Func<AvaQuantityViewSettings>? SettledOnClose { get; set; }
        internal void ClosePresentation()
        {
            if (PresentationClosed) return;
            if (SettledOnClose is { } settle) postSettings?.Invoke(settle());
            PresentationClosed = true;
        }
        internal void SetAttemptReport(string summary, string text, Func<string, Func<string, bool>, bool> save) { Attempt = summary; SaveAttempt = save; }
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
        internal AvaQuantityRunWindow? QuantityPane { get; private set; }
        internal AvaTakeoffTemplateSnapshot Template { get; set; } = new("{}", null, false);
        internal (SourceStamp Stamp, string? KnownPath, string? TemplatePath, string? ImportedTemplatePath) ExportSource { get; set; }
            = (new("default.x82"), null, null, null);
        internal int QuantityTabSelections { get; private set; }
        internal bool IsVisible { get; set; }
        internal bool IsStopping { get; private set; }
        internal System.Windows.WindowState WindowState { get; set; }
        internal int Activations { get; private set; }
        internal int ClosePrompts { get; private set; }
        internal bool ThrowOnShutdown { get; set; }
        internal event EventHandler? Closed;
        internal TestDispatcher Dispatcher { get; } = new();
        internal void Activate() => Activations++;
        internal void SetQuantityContent(AvaQuantityRunWindow? pane) => QuantityPane = pane;
        internal void ShowQuantityTab() => QuantityTabSelections++;
        internal AvaTakeoffTemplateSnapshot CaptureTakeoffTemplate() => Template;
        internal (SourceStamp Stamp, string? KnownPath, string? TemplatePath, string? ImportedTemplatePath) CaptureQuantityExportSource() => ExportSource;
        internal void Close() { if (!IsStopping) ClosePrompts++; IsVisible = false; Closed?.Invoke(this, EventArgs.Empty); }
        internal void CloseForShutdown()
        {
            if (!BIMassist.Ava.Revit.AvaTemplateWindowHost.IsShuttingDown && ThrowOnShutdown)
                throw new InvalidOperationException("The workspace shutdown guard must precede its close.");
            IsStopping = true;
            if (ThrowOnShutdown) throw new InvalidOperationException("test close failure");
            Close();
        }
    }
    internal sealed class AvaFileViewerSession(AvaTemplateWindow owner, Action<string> showStatus, Func<string> templateSnapshot) : IDisposable
    {
        internal static AvaFileViewerSession? Latest { get; private set; }
        internal static (AvaTemplateWindow Owner, string Json)? LastX31 { get; private set; }
        internal static AvaTemplateWindow? LastX82 { get; private set; }
        internal bool Disposed { get; private set; }
        internal void OpenX31() { Latest = this; LastX31 = (owner, templateSnapshot()); }
        internal void OpenX82() { Latest = this; LastX82 = owner; }
        public void Dispose() => Disposed = true;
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
        internal static bool LastCloseMayAccessModel { get; private set; }
        internal void Execute(Autodesk.Revit.UI.UIApplication application, BIMassist.Ava.Views.BgkRevitRequest request,
            Func<bool> isCurrent, Action<BIMassist.Ava.Views.BgkRevitRequest> enqueue)
        {
            if (!Autodesk.Revit.UI.ExternalEvent.InCallback || !isCurrent())
                throw new InvalidOperationException("BGK action ran outside the original Revit context.");
            Executed.Add(request);
            EnqueueResult = enqueue;
            editor.ShowBgkStatus("BGK-Modellaktion geprüft");
        }

        internal void Close(bool inApiContext) { CloseCalls++; LastCloseMayAccessModel = inApiContext; }
    }
    internal static class AvaIdlingSubscription { internal static void ShutdownAll() { } }
    internal static class AvaQuantityRunStorage
    {
        internal static Dictionary<Autodesk.Revit.DB.Document, AvaQuantityRun> Runs { get; } = [];
        internal static bool FailLoad { get; set; }
        internal static AvaQuantityRun? Load(Autodesk.Revit.DB.Document document) => FailLoad
            ? throw new System.IO.InvalidDataException("Invalid persisted run") : Runs.GetValueOrDefault(document);
    }
    internal static class AvaComputedElementStorage
    {
        internal static Dictionary<Autodesk.Revit.DB.Document, IReadOnlySet<long>> Ids { get; } = [];
        internal static Exception? LoadError { get; set; }
        internal static IReadOnlySet<long> Load(Autodesk.Revit.DB.Document document) => LoadError is { } error
            ? throw error : Ids.GetValueOrDefault(document) ?? new HashSet<long>();
    }
    internal static class AvaQuantityViewSettingsStorage
    {
        internal static Exception? LoadError { get; set; }
        internal static AvaQuantityViewSettings Load(Autodesk.Revit.DB.Document document) => LoadError is { } error
            ? throw error : new();
    }
    internal sealed class AvaQuantityViewSettingsSession(Autodesk.Revit.DB.Document document, Action<string> status)
    {
        internal static AvaQuantityViewSettingsSession Attach(Autodesk.Revit.DB.Document document, Action<string> status,
            out AvaQuantityViewSettings? settings)
        {
            settings = AvaQuantityViewSettingsStorage.Load(document);
            return new(document, status);
        }
        internal static void ShutdownAll() { }
        internal const string SavedMessage = "Saved";
        internal static List<AvaQuantityViewSettingsSession> Closed { get; } = [];
        internal static List<AvaQuantityViewSettingsSession> Queued { get; } = [];
        internal Autodesk.Revit.DB.Document Document => document;
        internal void Queue(AvaQuantityViewSettings _) => Queued.Add(this);
        internal void Notify(string message) => status(message);
        internal void Close() => Closed.Add(this);
    }
    public static class RevitUnitCatalog
    {
        public static IReadOnlyList<string> GetManualUnitChoices() => ["m"];
    }
}
namespace BIMassist.Commands
{
    internal static class AvaX31ReviewCommand
    {
        internal sealed class X31ReviewExternalEventHandler(Autodesk.Revit.DB.Document document, HashSet<long> ids) : Autodesk.Revit.UI.IExternalEventHandler
        {
            internal static X31ReviewExternalEventHandler? Last { get; private set; }
            internal bool IsExecuting => false;
            internal AvaQuantityRunWindow? RunWindow { get; set; }
            internal Func<(SourceStamp Stamp, string? KnownPath, string? TemplatePath, string? ImportedTemplatePath)>? CaptureEditorExportSource { get; set; }
            internal Action? AfterExecute { get; set; }
            internal AvaQuantityRun? Run { get; private set; }
            internal AvaTakeoffTemplateSnapshot? QueuedTemplate { get; private set; }
            internal int Executions { get; private set; }
            internal bool IsForDocument(Autodesk.Revit.DB.Document other) => document.IsValidObject && document.Equals(other);
            internal const string StaleRunAction = "Retry";
            internal bool HasStagedRunAction { get; set; }
            internal bool UpdateRun(AvaQuantityRun? next)
            {
                var invalidated = HasStagedRunAction && next != Run;
                if (invalidated) HasStagedRunAction = false;
                Run = next; Last = this;
                return invalidated;
            }
            internal void SetRecalculateRequest(bool visibleOnly, AvaTakeoffTemplateSnapshot? snapshot = null) => QueuedTemplate = snapshot;
            internal void SetUpdateRequest(AvaTakeoffTemplateSnapshot snapshot, bool visibleOnly = false) => QueuedTemplate = snapshot;
            internal void SetExcludedRequest(bool isolate) { }
            internal void CancelRequest() => QueuedTemplate = null;
            public string GetName() => "Quantity";
            public void Execute(Autodesk.Revit.UI.UIApplication app) { if (QueuedTemplate != null) Executions++; }
            internal void SetRequest(X31SelectionPlan plan, bool isolate) { }
            internal void SetX31Request() { }
            internal void SetX82Request() { }
            internal void SetMissingRequest(bool isolate) { }
            internal void SetReadSelectionRequest() { }
            internal void SetExcelRequest(AvaQuantityTable table) { }
            internal List<(string[] Ids, bool Computed, bool FromCheckbox)> ComputedRequests { get; } = [];
            internal void SetComputedRequest(IReadOnlyList<string> ids, bool computed, bool fromCheckbox)
                => ComputedRequests.Add((ids.ToArray(), computed, fromCheckbox));
            internal void SetUncomputedIsolationRequest() { }
            internal void SetUncomputedRequest(bool isolate) { }
            internal void SetResetIsolationRequest() { }
        }
    }
}
namespace BIMassist.Ava.Core
{
    internal sealed record SourceStamp(string FileName);
    internal sealed class GroupingParameterOption;
    internal sealed class AvaQuantityViewSettings;
    internal sealed class AvaQuantityTable;
    internal sealed record X31SelectionPlan(IReadOnlyList<string> Ids, bool SelectionIncomplete);
    internal sealed record AvaQuantityAttemptReport(string Summary)
    {
        internal string Text => Summary;
        internal static AvaQuantityAttemptReport NotStarted(AvaQuantityRun? run, bool visibleOnly, string reason) => new(reason);
        internal void Save(string path) => throw new InvalidOperationException("Unexpected report save");
        internal bool Save(string path, Func<string, bool> confirmOverwrite) => throw new InvalidOperationException("Unexpected report save");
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
