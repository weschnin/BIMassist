using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

internal static class ShutdownWiringTests
{
    internal static void Run(string appSource, string workspaceSource)
    {
        // Execute the two production methods unchanged. Stand-ins represent only the
        // Revit/WPF boundaries and other cleanup, so this never opens a window.
        static string Method(string source, string type, string name) => CSharpSyntaxTree.ParseText(source)
            .GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().Single(c => c.Identifier.ValueText == type)
            .Members.OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.ValueText == name).ToFullString();

        var source = $$"""
            using System;
            using System.Collections.Generic;

            public enum Result { Succeeded }
            public sealed class ViewActivatedEventArgs : EventArgs { }
            public sealed class UIControlledApplication
            {
                public event EventHandler<ViewActivatedEventArgs> ViewActivated { add { } remove { } }
            }

            internal static class AvaTemplateWindowHost
            {
                private static Session? current;
                private static bool shuttingDown;
                internal static bool IsShuttingDown => shuttingDown;
                internal static void ClearWorkspace() => current = null;
                internal static void Attach(Action close)
                {
                    shuttingDown = false;
                    current = new Session(close);
                }
                private sealed class Session(Action close)
                {
                    internal void CloseForShutdown() => close();
                    internal void Detach() => App.Steps.Add("detach workspace and pane");
                }
                {{Method(workspaceSource, "AvaTemplateWindowHost", "CloseForShutdown")}}
            }
            internal static class AvaIdlingSubscription
            {
                internal static void ShutdownAll() => App.Steps.Add(AvaTemplateWindowHost.IsShuttingDown
                    ? "transaction callbacks shutdown" : "callbacks before shutdown guard");
            }
            internal static class AvaQuantityViewSettingsSession
            {
                internal static void ShutdownAll() => App.Steps.Add(AvaTemplateWindowHost.IsShuttingDown
                    ? "settings shutdown" : "settings before shutdown guard");
            }
            namespace BIMassist.Services
            {
                internal static class TemporaryViewHost
                {
                    internal static void Shutdown() => global::App.Steps.Add("temporary views");
                }
            }
            public sealed class App
            {
                private bool _isShuttingDown;
                internal static List<string> Steps { get; } = new();
                private void viewActivated(object? sender, ViewActivatedEventArgs args) { }
                private static void DisposeMetadataViewModel() => Steps.Add("metadata");
                private static void CloseModelessWindows() => Steps.Add("generic windows");
                {{Method(appSource, "App", "OnShutdown")}}

                public static string Exercise(bool throwOnClose)
                {
                    Steps.Clear();
                    var app = new App();
                    AvaTemplateWindowHost.Attach(() =>
                    {
                        Steps.Add(app._isShuttingDown && AvaTemplateWindowHost.IsShuttingDown
                            ? "AVA after shutdown guards" : "AVA before shutdown guards");
                        if (throwOnClose) throw new InvalidOperationException("Window close failed.");
                    });
                    Steps.Add(app.OnShutdown(new UIControlledApplication()).ToString());
                    return string.Join(", ", Steps);
                }
                public static bool ExerciseNoWorkspace()
                {
                    Steps.Clear();
                    AvaTemplateWindowHost.ClearWorkspace();
                    new App().OnShutdown(new UIControlledApplication());
                    return Steps.Contains("settings shutdown") && Steps.Contains("transaction callbacks shutdown");
                }
            }
            """;
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("ShutdownWiringProbe", [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var bytes = new MemoryStream();
        var emitted = compilation.Emit(bytes);
        if (!emitted.Success)
            throw new Exception("Could not compile the production shutdown methods: " + string.Join("\n", emitted.Diagnostics));
        var exercise = Assembly.Load(bytes.ToArray()).GetType("App")!.GetMethod("Exercise")!.CreateDelegate<Func<bool, string>>();
        foreach (var throwOnClose in new[] { false, true })
        {
            var actual = exercise(throwOnClose);
            if (actual != "metadata, transaction callbacks shutdown, settings shutdown, AVA after shutdown guards, detach workspace and pane, temporary views, generic windows, Succeeded")
                throw new Exception($"App.OnShutdown must close the AVA host after setting the shutdown guards and continue other cleanup (AVA close throws: {throwOnClose}). Got: {actual}");
        }
        if (!(bool)exercise.Method.DeclaringType!.GetMethod("ExerciseNoWorkspace")!.Invoke(null, null)!)
            throw new Exception("App shutdown must stop closed/draining settings even if no workspace is open.");
        Console.WriteLine("PASS extracted production shutdown route stops settings, guards AVA close and continues cleanup on close failure (no Revit runtime)");
    }
}
