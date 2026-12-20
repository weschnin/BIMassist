using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

internal static class ExportProtectionBoundaryTests
{
    internal static void Run(string command, string root)
    {
        var handler = CSharpSyntaxTree.ParseText(command).GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Single(type => type.Identifier.ValueText == "X31ReviewExternalEventHandler");
        var policy = handler.Members.OfType<MethodDeclarationSyntax>().Where(method => method.Identifier.ValueText is
            "SourceLv" or "ProtectedExportPaths" or "ChooseExportDestination");
        var probe = """
            using System;
            using System.IO;
            using System.Linq;
            using System.Collections.Generic;
            using System.Security.Cryptography;
            using BIMassist.Ava.Core;

            namespace BIMassist.Ava.Core
            {
                public sealed record SourceStamp(string FileName, string Format, string Sha256, string? X82SnapshotBase64 = null);
            }
            sealed class Document { public string? PathName => null; }
            sealed class AvaWorkspace { public string? LastTemplatePath => null; public static string? DefaultSettingsPath => null; }
            sealed class TaskDialog(string title)
            {
                public static Func<TaskDialogResult> Confirm = () => throw new Exception("A source path or source bytes were offered for overwrite.");
                public string? MainInstruction, MainContent;
                public TaskDialogCommonButtons CommonButtons;
                public TaskDialogResult DefaultButton;
                public TaskDialogResult Show() => Confirm();
            }
            [Flags] enum TaskDialogCommonButtons { Yes = 1, No = 2 }
            enum TaskDialogResult { Yes, No }
            static class TemplateJson
            {
                internal static SourceStamp RunSource = null!;
                public static (SourceStamp Source, bool Unused) Catalog => (RunSource, false);
                public static ( (SourceStamp Source, bool Unused) LvCatalog, bool Unused) Deserialize(string _) => (Catalog, false);
            }
            public sealed class Probe
            {
                private readonly (string TemplateJson, string? ProjectPath)? run = ("test", null);
                private RunSnapshot? quantityRun => run is { } value ? new(value.TemplateJson, value.ProjectPath) : null;
                private sealed record RunSnapshot(string TemplateJson, string? ProjectPath);
                internal Func<(SourceStamp Stamp, string? KnownPath, string? TemplatePath, string? ImportedTemplatePath)>? CaptureEditorExportSource { get; set; }
                public static void Exercise(string directory)
                {
                    var probe = new Probe();
                    var document = new Document();
                    string PathInTest(string name) => Path.Combine(directory, name);
                    SourceStamp Stamp(string fileName, string contents) => new(fileName, "GAEB", Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(contents))));
                    TemplateJson.RunSource = Stamp("original-a.x82", "run-source bytes");
                    var b = (Stamp: Stamp("original-b.x82", "editor-source bytes"), KnownPath: (string?)null,
                        TemplatePath: (string?)null, ImportedTemplatePath: (string?)null);
                    var editor = b;
                    probe.CaptureEditorExportSource = () => editor;
                    void Reject(Action action, string reason)
                    {
                        try { action(); }
                        catch (InvalidDataException) { return; }
                        throw new Exception(reason);
                    }
                    void Unchanged(string path, string value)
                    {
                        if (File.ReadAllText(path) != value || Directory.GetFiles(directory, ".ava-*").Length != 0)
                            throw new Exception("Rejected export damaged a file or left a staging sibling.");
                    }
                    foreach (var extension in new[] { ".x31", ".x82", ".xlsx" })
                    {
                        var copiedEditor = PathInTest("renamed-editor" + extension);
                        File.WriteAllText(copiedEditor, "editor-source bytes");
                        Reject(() => probe.ChooseExportDestination(document, copiedEditor), "Copied editor-source bytes reached consent.");
                        Unchanged(copiedEditor, "editor-source bytes");
                        var copiedRun = PathInTest("renamed-run" + extension);
                        File.WriteAllText(copiedRun, "run-source bytes");
                        Reject(() => probe.ChooseExportDestination(document, copiedRun), "Copied saved-run source bytes reached consent.");
                        Unchanged(copiedRun, "run-source bytes");
                    }
                    var basename = PathInTest(b.Stamp.FileName);
                    File.WriteAllText(basename, "modified bytes");
                    Reject(() => probe.ChooseExportDestination(document, basename), "Portable editor basename reached consent.");
                    Unchanged(basename, "modified bytes");
                    var known = PathInTest("loaded-from-this-path.x82");
                    editor = b with { KnownPath = known };
                    Reject(() => probe.ChooseExportDestination(document, known), "An absent, known editor-source path was offered as a new export.");
                    File.WriteAllText(known, "different bytes and name");
                    Reject(() => probe.ChooseExportDestination(document, known), "Known editor-source path with changed bytes reached consent.");
                    Unchanged(known, "different bytes and name");

                    var unrelated = PathInTest("ordinary-export.x82");
                    File.WriteAllText(unrelated, "old export");
                    probe.CaptureEditorExportSource = null; // workspace detached while picker was open
                    Reject(() => probe.ChooseExportDestination(document, unrelated), "Detached workspace reached replacement consent after picker.");
                    var detachedNew = PathInTest("detached-new.x82");
                    Reject(() => probe.ChooseExportDestination(document, detachedNew), "Detached workspace approved a new export after picker.");
                    Unchanged(unrelated, "old export");
                    if (File.Exists(detachedNew)) throw new Exception("A detached workspace created a file.");
                    probe.CaptureEditorExportSource = () => editor;
                    TaskDialog.Confirm = () => { probe.CaptureEditorExportSource = null; return TaskDialogResult.Yes; };
                    Reject(() => probe.ChooseExportDestination(document, unrelated), "Detaching during consent must cancel replacement.");
                    Unchanged(unrelated, "old export");
                    probe.CaptureEditorExportSource = () => editor;
                    TaskDialog.Confirm = () => TaskDialogResult.Yes;
                    var detachedChoice = probe.ChooseExportDestination(document, unrelated)!;
                    Reject(() => detachedChoice.SavePrepared(unrelated, output =>
                    {
                        output.WriteByte(42);
                        probe.CaptureEditorExportSource = null;
                    }), "Detaching during preparation must prevent publication.");
                    Unchanged(unrelated, "old export");
                    probe.CaptureEditorExportSource = () => editor;
                    editor = b;
                    TaskDialog.Confirm = () => { editor = b with { Stamp = Stamp("same-name-new-source.x82", "new unrelated source") }; return TaskDialogResult.Yes; };
                    Reject(() => probe.ChooseExportDestination(document, unrelated), "Even a safe source change during the consent dialog must require a new confirmation.");
                    Unchanged(unrelated, "old export");
                    editor = b;
                    TaskDialog.Confirm = () => TaskDialogResult.Yes;
                    var choice = probe.ChooseExportDestination(document, unrelated)!;
                    void Write(FileStream output) => output.Write(System.Text.Encoding.UTF8.GetBytes("verified output"));
                    Reject(() => choice.SavePrepared(unrelated, output =>
                    {
                        Write(output);
                        editor = b with { KnownPath = unrelated };
                    }), "Changing the known source path after consent must prevent publication.");
                    Unchanged(unrelated, "old export");
                    editor = b;
                    var create = PathInTest("brand-new.x82");
                    choice = probe.ChooseExportDestination(document, create)!;
                    Reject(() => choice.SavePrepared(create, output => { Write(output); editor = b with { KnownPath = known }; }),
                        "A new file must not publish after the checked editor context changes.");
                    if (File.Exists(create)) throw new Exception("The stale new-file choice created a file.");
                    editor = b;
                    probe.ChooseExportDestination(document, unrelated)!.SavePrepared(unrelated, Write);
                    Unchanged(unrelated, "verified output");
                }
            """ + string.Concat(policy.Select(method => method.ToFullString())) + "\n}";
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var trees = new[] { "Ava/Core/AvaExportDestination.cs", "Ava/Core/AvaExportWindows.cs" }
            .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(root, path))))
            .Prepend(CSharpSyntaxTree.ParseText("global using System; global using System.Linq; global using System.Collections.Generic; global using System.Threading;"))
            .Append(CSharpSyntaxTree.ParseText(probe));
        var compilation = CSharpCompilation.Create("ExportProtectionBoundaryProbe", trees, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var buffer = new MemoryStream();
        var emitted = compilation.Emit(buffer);
        if (!emitted.Success) throw new Exception(string.Join("\n", emitted.Diagnostics));
        var exercise = Assembly.Load(buffer.ToArray()).GetType("Probe")!.GetMethod("Exercise")!.CreateDelegate<Action<string>>();
        var directory = Directory.CreateTempSubdirectory("ava-export-boundary-");
        try { exercise(directory.FullName); }
        finally { directory.Delete(recursive: true); }
        Console.WriteLine("PASS shared export consent/publication protects saved run and active editor sources (real checked file publication, Revit dialog double)");
    }
}
