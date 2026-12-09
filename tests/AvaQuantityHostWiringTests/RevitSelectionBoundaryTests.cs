using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

internal static class RevitSelectionBoundaryTests
{
    internal static void Run(string host, string command, string root)
    {
        var handler = CSharpSyntaxTree.ParseText(command).GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Single(type => type.Identifier.ValueText == "X31ReviewExternalEventHandler");
        // Compile the actual handler, including its full Execute and transaction recovery paths.
        // Export/picker methods are outside these tests; replace their bodies with tripwires.
        var exports = handler.Members.OfType<MethodDeclarationSyntax>().Where(method => method.Identifier.ValueText is
            "ExportMeasuredX31" or "ExportMeasuredX82" or "ExportConfiguredExcel" or "CreateExportPicker"
            or "EnsureGaebExtension" or "SourceLv" or "ProtectedExportPaths" or "ChooseExportDestination").ToArray();
        var shell = handler.RemoveNodes(exports, SyntaxRemoveOptions.KeepNoTrivia)!.ToFullString();
        var probe = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Globalization;
            using System.IO;
            using BIMassist.Ava.Core;
            using BIMassist.Ava.Revit;
            """ + TestDoubles + "\n" + shell.Insert(shell.LastIndexOf('}'), """
                private void ExportMeasuredX31(Document d) => throw new Exception("Unexpected export");
                private void ExportMeasuredX82(Document d) => throw new Exception("Unexpected export");
                private void ExportConfiguredExcel(Document d, AvaQuantityTable t) => throw new Exception("Unexpected export");
                public static object Exercise(string action, bool sameDocument, bool closed, bool sourceValid, bool activeValid, bool shuttingDown)
                {
                    var document = new Document(1) { IsValidObject = sourceValid };
                    var active = new Document(sameDocument ? 1 : 2) { IsValidObject = activeValid };
                    var view = new View();
                    var selection = new Selection();
                    var ui = new UIDocument(active, view, selection);
                    var app = new UIApplication(ui);
                    var window = new AvaQuantityRunWindow();
                    var handler = new X31ReviewExternalEventHandler(document, new HashSet<long>());
                    handler.UpdateRun(new AvaQuantityRun(1, Guid.NewGuid(), DateTimeOffset.UtcNow, "", "", "", "{}", []));
                    handler.RunWindow = window;
                    if (action == "read")
                    {
                        var request = handler.GetType().GetMethod("SetReadSelectionRequest");
                        if (request == null) throw new Exception("No queued read-only Revit-selection request");
                        request.Invoke(handler, null);
                        if (selection.Reads != 0) throw new Exception("Cannot access selection before Execute");
                        try { handler.SetRequest(new X31SelectionPlan(["42"], false), false); throw new Exception("Pending read was overwritten"); }
                        catch (InvalidOperationException) { }
                        selection.Ids = [new(9007199254740993L), new(15)];
                    }
                    else handler.SetRequest(new X31SelectionPlan(["42"], false), action == "isolate");
                    if (closed) { handler.RunWindow = null; handler.CancelRequest(); }
                    AvaQuantityRunWindowHost.IsShuttingDown = shuttingDown;
                    app.InCallback = true;
                    handler.Execute(app);
                    handler.Execute(app); // Consumed or cancelled requests may not run a second time.
                    app.InCallback = false;
                    return new object[] { selection.Reads, selection.Writes, selection.Ids.Select(id => id.Value).ToArray(),
                        view.Resets, view.Isolations, Transaction.Commits, window.Marked, window.Status, ui.ViewReads };
                }
            """);
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var paths = new[] { "Ava/Core/AvaQuantityRun.cs", "Ava/Core/AvaQuantityTable.cs", "Ava/Core/X31ElementSelectionPlanner.cs",
            "Ava/Core/X31ReviewReader.cs", "Ava/Core/AvaComputedElementIds.cs", "Ava/Revit/X31ReviewTransactionRecovery.cs" };
        var trees = paths.Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(root, path))))
            .Prepend(CSharpSyntaxTree.ParseText("global using System; global using System.Linq; global using System.Collections.Generic;"))
            .Append(CSharpSyntaxTree.ParseText(probe));
        var compilation = CSharpCompilation.Create("RevitSelectionBoundaryProbe", trees, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var buffer = new MemoryStream();
        var emitted = compilation.Emit(buffer);
        if (!emitted.Success) throw new Exception(string.Join("\n", emitted.Diagnostics));
        var method = Assembly.Load(buffer.ToArray()).GetType("X31ReviewExternalEventHandler")!.GetMethod("Exercise")!;
        object[] Exercise(string action, bool same = true, bool closed = false, bool sourceValid = true, bool activeValid = true, bool shutdown = false)
        {
            // Transaction counters on the isolated doubles are reset for each action.
            method.DeclaringType!.Assembly.GetType("Transaction")!.GetField("Commits")!.SetValue(null, 0);
            try { return (object[])method.Invoke(null, [action, same, closed, sourceValid, activeValid, shutdown])!; }
            catch (TargetInvocationException ex) { throw new Exception(ex.InnerException!.Message, ex.InnerException); }
        }
        static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
        var failed = new List<string>();
        try
        {
            var select = Exercise("select");
            Check((int)select[0] == 0 && (int)select[1] == 1 && ((long[])select[2]).SequenceEqual([42L])
                && (int)select[3] == 0 && (int)select[4] == 0 && (int)select[5] == 0 && (int)select[8] == 0,
                "Table-to-Revit selection must write only the requested selection, without touching or resetting the view.");
        }
        catch (Exception ex) { failed.Add(ex.Message); }
        try
        {
            var read = Exercise("read");
            Check((int)read[0] == 1 && (int)read[1] == 0 && (int)read[3] == 0 && (int)read[4] == 0
                && (int)read[5] == 0 && (int)read[8] == 0 && ((long[])read[6]).SequenceEqual((long[])read[2]),
                "Revit-to-table selection must read the callback-time 64-bit IDs, accept equivalent wrappers, and leave the model, view and selection untouched.");
            foreach (var rejected in new[] { Exercise("read", same: false), Exercise("read", closed: true),
                         Exercise("read", sourceValid: false), Exercise("read", activeValid: false), Exercise("read", shutdown: true) })
                Check((int)rejected[0] == 0 && (int)rejected[1] == 0 && ((long[])rejected[6]).Length == 0,
                    "A mismatched, invalid, closed or shutting-down project/window must not read or deliver IDs.");
            Check(host.Contains("postReadSelection: () => Post(handler.SetReadSelectionRequest)", StringComparison.Ordinal)
                && host.Contains("externalEvent.Raise()", StringComparison.Ordinal), "The modeless button must post through the registered ExternalEvent.");
        }
        catch (Exception ex) { failed.Add(ex.Message); }
        var isolate = Exercise("isolate");
        Check((int)isolate[3] == 1 && (int)isolate[4] == 1 && (int)isolate[5] == 2,
            "Explicit isolation must reset and apply through the existing checked transactions.");
        if (failed.Count > 0) throw new Exception(string.Join("\n", failed));
        Console.WriteLine("PASS actual selection/isolation handler with API doubles: requests, originating project, 64-bit snapshots, no view changes on selection, checked isolate");
    }

    private const string TestDoubles = """
        interface IExternalEventHandler { }
        sealed record ElementId(long Value);
        class Element { }
        sealed class Group : Element { public ElementId[] GetMemberIds() => []; }
        sealed class Document(int identity)
        {
            public bool IsValidObject { get; set; } = true;
            public bool IsReadOnly => false;
            public string Title => IsValidObject ? $"Project {identity}" : throw new Exception("Invalid document title read");
            public Element? GetElement(ElementId id) => id.Value == 42 ? new Element() : null;
            public override bool Equals(object? other) => other is Document document && document.GetHashCode() == identity;
            public override int GetHashCode() => identity;
        }
        sealed class UIApplication(UIDocument ui)
        {
            public bool InCallback { get => ui.Selection.InCallback; set => ui.Selection.InCallback = value; }
            public UIDocument ActiveUIDocument => InCallback ? ui : throw new Exception("Outside callback");
            public event EventHandler<IdlingEventArgs>? Idling { add { } remove { } }
        }
        sealed class UIDocument(Document document, View view, Selection selection)
        {
            public Document Document => document;
            public int ViewReads { get; private set; }
            public View ActiveView { get { ViewReads++; return view; } }
            public Selection Selection => selection;
        }
        sealed class Selection
        {
            public bool InCallback;
            public int Reads;
            public int Writes;
            public ElementId[] Ids = [new(15)];
            public ICollection<ElementId> GetElementIds() { CheckContext(); Reads++; return Ids; }
            public void SetElementIds(IEnumerable<ElementId> ids) { CheckContext(); Writes++; Ids = ids.ToArray(); }
            private void CheckContext() { if (!InCallback) throw new Exception("Outside callback"); }
        }
        sealed class View
        {
            public bool IsTemplate => false;
            public ElementId Id => new(4);
            public int Resets;
            public int Isolations;
            public bool IsInTemporaryViewMode(TemporaryViewMode mode) { return Resets == 0; }
            public void DisableTemporaryViewMode(TemporaryViewMode mode) { RequireTransaction(); Resets++; }
            public void IsolateElementsTemporary(IEnumerable<ElementId> ids) { RequireTransaction(); Isolations++; }
            private static void RequireTransaction() { if (!Transaction.Open) throw new Exception("Missing checked transaction"); }
        }
        enum TemporaryViewMode { TemporaryHideIsolate }
        static class FilteredElementCollector { public static bool IsViewValidForElementIteration(Document d, ElementId id) => true; }
        static class X31ReviewViewCandidates { public static ElementId[] Find(Document d, View v, IEnumerable<long> ids) => []; }
        static class AvaComputedElementStorage
        {
            private static readonly HashSet<long> Ids = [];
            public static IReadOnlySet<long> Load(Document d) => Ids.ToHashSet();
            public static void Save(Document d, IEnumerable<long> ids) { if (!Transaction.Open) throw new Exception("Missing checked transaction"); Ids.Clear(); Ids.UnionWith(ids); }
        }
        sealed class IdlingEventArgs : EventArgs { }
        enum TransactionStatus { Uninitialized, Started, Pending, Committed, RolledBack }
        sealed class Transaction : IDisposable
        {
            public static bool Open;
            public static int Commits;
            public Transaction(Document d, string name) { }
            public TransactionStatus Start() { if (Open) throw new Exception("Nested transaction"); Open = true; return TransactionStatus.Started; }
            public TransactionStatus Commit() { if (!Open) throw new Exception("No open transaction"); Open = false; Commits++; return TransactionStatus.Committed; }
            public TransactionStatus GetStatus() => Open ? TransactionStatus.Started : TransactionStatus.Uninitialized;
            public TransactionStatus RollBack() { Open = false; return TransactionStatus.RolledBack; }
            public Transaction GetFailureHandlingOptions() => this;
            public Transaction SetForcedModalHandling(bool modal) => this;
            public void SetFailureHandlingOptions(Transaction transaction) { }
            public void Dispose() { if (Open) throw new Exception("Unconfirmed transaction"); }
        }
        sealed class X31ReviewWindow { public void ShowStatus(string message) { } }
        sealed class AvaQuantityRunWindow
        {
            public bool IsVisible => true;
            public long[] Marked = [];
            public string Status = "";
            public void MarkRevitSelection(IReadOnlyCollection<long> ids) => Marked = ids.ToArray();
            public void SetComputedElementIds(IReadOnlyCollection<long> ids) => Marked = ids.ToArray();
            public void ShowStatus(string message) => Status = message;
            public void SetRun(AvaQuantityRun run) => throw new Exception("Unexpected run refresh");
        }
        static class AvaQuantityRunWindowHost { public static bool IsShuttingDown { get; set; } }
        static class AvaTemplateCommand { public static void Open(UIApplication app, AvaQuantityRunWindow window) => throw new Exception("Unexpected template"); }
        enum Result { Succeeded, Cancelled, Failed }
        static class AvaQuantityTakeoffCommand
        {
            public static Result Recalculate(UIApplication app, bool visibleOnly, Action<AvaQuantityRun> updated, out string message) => throw new Exception("Unexpected recalc");
        }
        """;
}
