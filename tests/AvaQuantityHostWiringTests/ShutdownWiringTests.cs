using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

internal static class ShutdownWiringTests
{
    internal static void Run(string appSource, string hostSource)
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
            internal static class BGKManagerPaneProvider
            {
                internal static MainViewModel BGKManagerCtrlInstance { get; } = new();
            }
            internal sealed class MainViewModel
            {
                internal object DataContext => this;
                internal bool changed;
                internal void TrySaveDataSilently(string path) { }
                internal void DisposeEvents() => App.Steps.Add("BGK events");
            }
            internal static class Properties
            {
                internal static class Settings
                {
                    internal static SettingsData Default { get; } = new();
                    internal sealed class SettingsData { internal string PfadBGKDatei => ""; }
                }
            }
            internal sealed class AvaQuantityRunWindow(Action close)
            {
                internal void Close() => close();
            }
            internal static class AvaTemplateWindowHost
            {
                internal static void CloseForShutdown() { }
            }
            internal static class AvaQuantityRunWindowHost
            {
                private static AvaQuantityRunWindow? currentWindow;
                internal static bool IsShuttingDown { get; private set; }
                internal static void Attach(AvaQuantityRunWindow window)
                {
                    IsShuttingDown = false;
                    currentWindow = window;
                }
                {{Method(hostSource, "AvaQuantityRunWindowHost", "CloseForShutdown")}}
            }
            public sealed class App
            {
                private bool _isShuttingDown;
                internal static List<string> Steps { get; } = new();
                private void viewActivated(object? sender, ViewActivatedEventArgs args) { }
                private static void DisposeMetadataViewModel() { }
                private static void CloseModelessWindows() => Steps.Add("generic windows");
                {{Method(appSource, "App", "OnShutdown")}}

                public static string Exercise(bool throwOnClose)
                {
                    Steps.Clear();
                    var app = new App();
                    AvaQuantityRunWindowHost.Attach(new AvaQuantityRunWindow(() =>
                    {
                        Steps.Add(app._isShuttingDown && AvaQuantityRunWindowHost.IsShuttingDown
                            ? "AVA after shutdown guards" : "AVA before shutdown guards");
                        if (throwOnClose) throw new InvalidOperationException("Window close failed.");
                    }));
                    Steps.Add(app.OnShutdown(new UIControlledApplication()).ToString());
                    return string.Join(", ", Steps);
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
            if (actual != "AVA after shutdown guards, generic windows, BGK events, Succeeded")
                throw new Exception($"App.OnShutdown must close the AVA host after setting the shutdown guards and continue other cleanup (AVA close throws: {throwOnClose}). Got: {actual}");
        }
        Console.WriteLine("PASS extracted production shutdown route sets both guards before AVA close and continues cleanup on close failure (no Revit runtime)");
    }
}
