// Only the unavailable Revit/desktop boundary is doubled. Core, adapter, command and writer are linked production source.
namespace Autodesk.Revit.Attributes
{
    public enum TransactionMode { ReadOnly, Manual }
    [AttributeUsage(AttributeTargets.Class)] public sealed class TransactionAttribute(TransactionMode mode) : Attribute
    { public TransactionMode Mode { get; } = mode; }
}
namespace Autodesk.Revit.DB
{
    public sealed class ElementSet { }
    public enum TransactionStatus { Started, Committed, RolledBack }
    public sealed class FailureHandlingOptions
    {
        public bool ForcedModalHandling { get; private set; }
        public FailureHandlingOptions SetForcedModalHandling(bool value) { ForcedModalHandling = value; return this; }
    }
    public sealed class Transaction(Autodesk.Revit.DB.Document document, string name) : IDisposable
    {
        public static int StartCount { get; private set; }
        public static bool LastCommitForcedModal { get; private set; }
        public static TransactionStatus NextCommitStatus { get; set; } = TransactionStatus.Committed;
        internal static Transaction? Current { get; private set; }
        private FailureHandlingOptions options = new();
        private Action? rollback;
        public string Name { get; } = name;
        public FailureHandlingOptions GetFailureHandlingOptions() => options;
        public void SetFailureHandlingOptions(FailureHandlingOptions value) { options = value; }
        internal void OnRollback(Action restore) { rollback += restore; }
        public TransactionStatus Start()
        {
            if (document.IsModifiable) throw new InvalidOperationException("Nested storage transaction");
            StartCount++;
            document.IsModifiable = true;
            Current = this;
            return TransactionStatus.Started;
        }
        public TransactionStatus Commit()
        {
            LastCommitForcedModal = options.ForcedModalHandling;
            var status = NextCommitStatus;
            if (status != TransactionStatus.Committed) rollback?.Invoke();
            rollback = null;
            document.IsModifiable = false;
            Current = null;
            return status;
        }
        public void Dispose()
        {
            rollback?.Invoke();
            rollback = null;
            document.IsModifiable = false;
            Current = null;
        }
        public static void Reset() { StartCount = 0; LastCommitForcedModal = false; NextCommitStatus = TransactionStatus.Committed; Current = null; }
    }
}
namespace Autodesk.Revit.UI
{
    public enum Result { Succeeded, Cancelled, Failed }
    [Flags] public enum TaskDialogCommonButtons { Yes = 1, No = 2, Close = 4 }
    public enum TaskDialogCommandLinkId { CommandLink1 }
    public enum TaskDialogResult { Yes, No, Cancel, Ok, CommandLink1 }
    public enum ItemSelectionDialogResult { Confirmed, Canceled }
    public sealed class UIDocument(Autodesk.Revit.DB.Document document) { public Autodesk.Revit.DB.Document Document { get; } = document; public Autodesk.Revit.DB.View ActiveView { get; set; } = new(); }
    public sealed class UIApplication { public UIDocument? ActiveUIDocument { get; set; } public IntPtr MainWindowHandle { get; set; } = new(1234); }
    public sealed class ExternalCommandData { public UIApplication Application { get; set; } = new(); }
    public interface IExternalCommand { Result Execute(ExternalCommandData data, ref string message, Autodesk.Revit.DB.ElementSet elements); }
    public sealed class TaskDialog(string title)
    {
        public string Title { get; } = title;
        public string MainInstruction { get; set; } = "";
        public string MainContent { get; set; } = "";
        public string ExpandedContent { get; set; } = "";
        public TaskDialogCommonButtons CommonButtons { get; set; }
        public TaskDialogResult DefaultButton { get; set; }
        public static readonly List<TaskDialog> Confirmations = [];
        public static readonly List<TaskDialog> ShownDialogs = [];
        public static readonly List<string> Notices = [];
        public static readonly Queue<TaskDialogResult> Answers = new();
        public static readonly Queue<TaskDialogResult> CommandAnswers = new();
        public Dictionary<TaskDialogCommandLinkId, string> CommandLinks { get; } = [];
        public void AddCommandLink(TaskDialogCommandLinkId id, string label) => CommandLinks.Add(id, label);
        public static TaskDialogResult Show(string title, string content) { Notices.Add(content); return TaskDialogResult.Ok; }
        public TaskDialogResult Show()
        {
            ShownDialogs.Add(this);
            if (CommandLinks.Count > 0) return CommandAnswers.Count > 0 ? CommandAnswers.Dequeue() : TaskDialogResult.Ok;
            if ((CommonButtons & (TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No)) == 0) return TaskDialogResult.Ok;
            Confirmations.Add(this);
            return Answers.Count > 0 ? Answers.Dequeue() : TaskDialogResult.No;
        }
        public static void Reset() { Confirmations.Clear(); ShownDialogs.Clear(); Notices.Clear(); Answers.Clear(); CommandAnswers.Clear(); }
    }
    public sealed class FileSaveDialog(string filter) : IDisposable
    {
        public string Filter { get; } = filter;
        public string Title { get; set; } = "";
        public string InitialFileName { get; set; } = "";
        public string DefaultFilterEntry { get; set; } = "";
        private Autodesk.Revit.DB.ModelPath? selected;
        public ItemSelectionDialogResult Show()
        {
            selected = Microsoft.Win32.CommonDialog.ChooseNativeSave(this);
            return selected == null ? ItemSelectionDialogResult.Canceled : ItemSelectionDialogResult.Confirmed;
        }
        public Autodesk.Revit.DB.ModelPath? GetSelectedModelPath() => selected;
        public void Dispose() { }
    }
}
namespace System.Windows
{
    public class Window
    {
        public IntPtr NativeOwner { get; set; }
        public IntPtr Handle { get; set; }
        public static int Created, Closed;
        public Window() { Created++; }
        public void Close() { Closed++; }
    }
}
namespace System.Windows.Interop
{
    public sealed class WindowInteropHelper(System.Windows.Window window)
    {
        public IntPtr Owner { get => window.NativeOwner; set => window.NativeOwner = value; }
        public IntPtr EnsureHandle() => window.Handle = new IntPtr(8877);
    }
}
namespace BIMassist.Ava.Views
{
    internal sealed class ParameterChoiceWindow : System.Windows.Window
    {
        public static string? NextIdentity;
        public static bool RememberNext;
        public static int Shown;
        public string? SelectedIdentity { get; private set; }
        public bool RememberSelection { get; private set; }
        public ParameterChoiceWindow(string parameterName, IReadOnlyList<BIMassist.Ava.Core.AvaParameterCandidate> candidates)
        { _ = parameterName; _ = candidates; }
        public bool? ShowDialog()
        {
            Shown++;
            SelectedIdentity = NextIdentity;
            RememberSelection = RememberNext;
            return SelectedIdentity != null;
        }
        public static void Reset() { NextIdentity = null; RememberNext = false; Shown = 0; }
    }
}
namespace BIMassist.Ava.Revit
{
    internal static class AvaQuantityViewSettingsStorage
    {
        public static BIMassist.Ava.Core.AvaQuantityViewSettings? Settings { get; set; }
        public static int ReadCount { get; private set; }
        public static BIMassist.Ava.Core.AvaQuantityViewSettings? Load(Autodesk.Revit.DB.Document document)
        {
            ReadCount++;
            return Settings;
        }
        public static void Reset() { Settings = null; ReadCount = 0; }
    }

    internal static class AvaQuantityRunWindowHost
    {
        public static BIMassist.Ava.Core.AvaQuantityRun? LastRun { get; private set; }
        public static int ShowCount { get; private set; }
        public static void Show(Autodesk.Revit.UI.UIApplication application, Autodesk.Revit.DB.Document document,
            BIMassist.Ava.Core.AvaQuantityRun run)
        {
            _ = application;
            _ = document;
            LastRun = run;
            ShowCount++;
        }
        public static void Reset() { LastRun = null; ShowCount = 0; }
    }

    internal static class AvaQuantityRunStorage
    {
        public static BIMassist.Ava.Core.AvaQuantityRun? LastRun { get; private set; }
        public static int SaveCount { get; private set; }
        public static Func<BIMassist.Ava.Core.AvaQuantityRun?, BIMassist.Ava.Core.AvaQuantityRun?>? OnLoad { get; set; }
        private static Autodesk.Revit.DB.Document? savedDocument;
        public static BIMassist.Ava.Core.AvaQuantityRun? Load(Autodesk.Revit.DB.Document document)
        {
            var run = ReferenceEquals(savedDocument, document) ? LastRun : null;
            return OnLoad == null ? run : OnLoad(run);
        }
        public static void Save(Autodesk.Revit.DB.Document document, BIMassist.Ava.Core.AvaQuantityRun run)
        {
            if (!document.IsModifiable) throw new InvalidOperationException("Storage write outside a transaction");
            var previousDocument = savedDocument;
            var previousRun = LastRun;
            Autodesk.Revit.DB.Transaction.Current!.OnRollback(() => { savedDocument = previousDocument; LastRun = previousRun; });
            savedDocument = document;
            LastRun = run;
            SaveCount++;
        }
        public static void Reset() { LastRun = null; savedDocument = null; SaveCount = 0; OnLoad = null; }
    }
}
namespace Microsoft.Win32
{
    public abstract class CommonDialog
    {
        public string Title { get; set; } = "";
        public string Filter { get; set; } = "";
        public string DefaultExt { get; set; } = "";
        public int FilterIndex { get; set; }
        public string FileName { get; set; } = "";
        public static readonly Queue<string?> OpenChoices = new(), SaveChoices = new();
        public static readonly List<(object Dialog, IntPtr Owner)> Shown = [];
        public bool? ShowDialog() => Choose(IntPtr.Zero);
        public bool? ShowDialog(System.Windows.Window owner) => Choose(owner.Handle != IntPtr.Zero ? owner.NativeOwner : IntPtr.Zero);
        public static Autodesk.Revit.DB.ModelPath? ChooseNativeSave(object dialog)
        {
            Shown.Add((dialog, IntPtr.Zero));
            return SaveChoices.Count == 0 || SaveChoices.Dequeue() is not { } path ? null : new Autodesk.Revit.DB.ModelPath(path);
        }
        private bool? Choose(IntPtr owner)
        {
            Shown.Add((this, owner));
            var queue = this is OpenFileDialog ? OpenChoices : SaveChoices;
            if (queue.Count == 0) return false;
            var path = queue.Dequeue();
            if (path == null) return false;
            FileName = path;
            return true;
        }
        public static void Reset() { OpenChoices.Clear(); SaveChoices.Clear(); Shown.Clear(); }
    }
    public sealed class OpenFileDialog : CommonDialog { public bool CheckFileExists { get; set; } public bool Multiselect { get; set; } }
    public sealed class SaveFileDialog : CommonDialog
    {
        public bool AddExtension { get; set; }
        public bool CheckPathExists { get; set; }
        public bool CreateTestFile { get; set; } = true;
        public bool OverwritePrompt { get; set; } = true;
    }
}
