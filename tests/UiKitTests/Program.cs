using System.IO;
using System.Reflection;
using System.Resources;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        try
        {
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            application.Resources["HostSentinel"] = "untouched";
            int hostCount = application.Resources.Count;
            int hostMerges = application.Resources.MergedDictionaries.Count;
            string assemblyPath = Path.Combine(AppContext.BaseDirectory, "BIMassist.dll");
            Assembly assembly = File.Exists(assemblyPath) ? Assembly.LoadFrom(assemblyPath) : Assembly.Load("BIMassist");
            using (var stream = assembly.GetManifestResourceStream("BIMassist.g.resources")
                ?? throw new Exception("Compiled WPF resources are missing from the add-in assembly."))
            using (var reader = new ResourceReader(stream))
            {
                var keys = reader.Cast<System.Collections.DictionaryEntry>().Select(item => (string)item.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (string key in new[] { "ui/designsystem/designsystem.baml", "ui/designsystem/themes/dark.baml", "ui/designsystem/themes/light.baml" })
                    Require(keys.Contains(key), "Missing compiled resource: " + key);
            }
            Require(!assembly.GetReferencedAssemblies().Any(reference =>
                new[] { "MahApps", "MaterialDesign", "Wpf.Ui", "Lucide", "WebView", "BIMassist.UI" }
                    .Any(forbidden => reference.Name?.Contains(forbidden, StringComparison.OrdinalIgnoreCase) == true)),
                "UI kit introduced a forbidden external UI assembly.");
            Console.WriteLine("PASS Themes are compiled into BIMassist.dll without an external UI assembly");
            Type service = assembly.GetType("BIMassist.UI.Services.ThemeService")
                ?? throw new Exception("ThemeService is missing from BIMassist.dll.");
            Type themeType = assembly.GetType("BIMassist.UI.Services.UiTheme")
                ?? throw new Exception("UiTheme is missing from BIMassist.dll.");
            MethodInfo apply = service.GetMethod("Apply", [typeof(FrameworkElement)])
                ?? throw new Exception("ThemeService.Apply(FrameworkElement) is missing.");
            MethodInfo change = service.GetMethod("SetTheme", [themeType])
                ?? throw new Exception("ThemeService.SetTheme(UiTheme) is missing.");
            var input = new TextBox { Text = "Gebäudeklassifizierung", MinWidth = 240 };
            var root = new Window { Content = input, Width = 600, Height = 300 };
            apply.Invoke(null, [root]);
            root.Show();
            Pump();
            Require(((SolidColorBrush)root.FindResource("Brush.Background")).Color == (Color)ColorConverter.ConvertFromString("#F5F6F8"),
                "Initial theme must be Light.");
            int merges = root.Resources.MergedDictionaries.Count;
            apply.Invoke(null, [root]);
            Require(root.Resources.MergedDictionaries.Count == merges, "Repeated Apply duplicates resource dictionaries.");
            change.Invoke(null, [Enum.Parse(themeType, "Light")]);
            Pump();
            Require(((SolidColorBrush)root.Background).Color == (Color)ColorConverter.ConvertFromString("#F5F6F8"),
                "Existing window did not switch to Light without recreation.");
            Require(((SolidColorBrush)input.Foreground).Color == (Color)ColorConverter.ConvertFromString("#181A1F"),
                "TextBox foreground did not update on runtime theme change.");
            change.Invoke(null, [Enum.Parse(themeType, "Dark")]);
            Pump();
            Require(((SolidColorBrush)input.Foreground).Color == (Color)ColorConverter.ConvertFromString("#F5F6F8"),
                "TextBox foreground did not switch back to Dark.");
            Require(application.Resources.Count == hostCount && application.Resources.MergedDictionaries.Count == hostMerges
                && Equals(application.Resources["HostSentinel"], "untouched"), "Theme service changed host application resources.");
            root.Close();
            Console.WriteLine("PASS Local Dark/Light runtime resources, live controls, idempotency and host isolation");
            var preloaded = new Window();
            preloaded.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/BIMassist;component/UI/DesignSystem/DesignSystem.xaml", UriKind.Relative)
            });
            apply.Invoke(null, [preloaded]);
            int DesignCount(ResourceDictionary dictionary) =>
                (dictionary.Source?.OriginalString.EndsWith("/DesignSystem.xaml", StringComparison.Ordinal) == true ? 1 : 0)
                + dictionary.MergedDictionaries.Sum(DesignCount);
            string DesignSources(ResourceDictionary dictionary) => string.Join(" | ",
                new[] { dictionary.Source?.OriginalString }.Where(source => source != null)
                    .Concat(dictionary.MergedDictionaries.Select(DesignSources)));
            int designCount = DesignCount(preloaded.Resources);
            Require(designCount == 1, $"XAML-preloaded design system was loaded a second time (count={designCount}; {DesignSources(preloaded.Resources)}).");
            preloaded.Close();
            Console.WriteLine("PASS XAML-local resource composition without duplicate design systems");
            foreach (string name in new[] { "Dark", "Light" })
            {
                var colors = new ResourceDictionary { Source = new Uri($"/BIMassist;component/UI/DesignSystem/Themes/{name}.xaml", UriKind.Relative) };
                Color C(string key) => (Color)colors["Color." + key];
                foreach (string key in new[] { "TextPrimary", "TextSecondary", "TextMuted", "TextDisabled", "Success", "Warning", "Error", "Information" })
                    Require(Contrast(C(key), C("Surface")) >= 4.5, $"{name} {key} text contrast on Surface is below 4.5:1.");
                foreach (string key in new[] { "Accent", "AccentHover", "AccentPressed" })
                    Require(Contrast(Colors.White, C(key)) >= 4.5, $"{name} white text contrast on {key} is below 4.5:1.");
                var readablePairs = new[]
                {
                    ("TextPrimary", "Background"), ("TextPrimary", "SurfaceElevated"),
                    ("TextPrimary", "SurfaceHover"), ("TextPrimary", "SurfacePressed"),
                    ("TextPrimary", "AccentSubtle"), ("TextSecondary", "SurfaceElevated"),
                    ("TextSecondary", "SurfaceHover"), ("TextMuted", "Background"),
                    ("TextMuted", "Surface"), ("TextMuted", "SurfaceElevated"),
                    ("TextMuted", "SurfaceHover"), ("TextMuted", "SurfacePressed"),
                    ("Success", "SurfaceElevated"), ("Warning", "SurfaceElevated"),
                    ("Error", "SurfaceElevated"), ("Information", "SurfaceElevated"),
                    ("TextAccent", "Background"), ("TextAccent", "Surface"),
                    ("TextAccent", "SurfaceElevated"), ("TextAccent", "SurfaceHover"),
                    ("TextAccent", "SurfacePressed"), ("TextAccent", "AccentSubtle")
                };
                foreach (var (foreground, background) in readablePairs)
                    Require(Contrast(C(foreground), C(background)) >= 4.5,
                        $"{name} {foreground} on {background} is below 4.5:1.");
            }
            Console.WriteLine("PASS Readable text and accent-button contrast in both themes");
            UiLifetimeChecks(service, apply, change, themeType);
            application.Shutdown();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL " + (ex is TargetInvocationException ? ex.InnerException : ex));
            return 1;
        }
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ClosedRoot(MethodInfo apply)
    {
        var root = new Window { Content = new TextBox(), Width = 320, Height = 180 };
        apply.Invoke(null, [root]);
        root.Show();
        Pump();
        root.Close();
        return new WeakReference(root);
    }
    private static void UiLifetimeChecks(Type service, MethodInfo apply, MethodInfo change, Type themeType)
    {
        WeakReference closed = ClosedRoot(apply);
        for (int attempt = 0; attempt < 4 && closed.IsAlive; attempt++)
        {
            Pump();
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        }
        Require(!closed.IsAlive, "ThemeService retains a closed window.");
        change.Invoke(null, [Enum.Parse(themeType, "Light")]);
        var later = new Window();
        apply.Invoke(null, [later]);
        Require(((SolidColorBrush)later.Background).Color == (Color)ColorConverter.ConvertFromString("#F5F6F8"),
            "A newly opened window did not inherit the selected theme.");
        later.Close();
        change.Invoke(null, [Enum.Parse(themeType, "Dark")]);
        Console.WriteLine("PASS Closed-window collection and theme selection for later roots");
    }
    private static double Contrast(Color a, Color b)
    {
        static double L(Color color)
        {
            static double Linear(byte value) { double c = value / 255.0; return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4); }
            return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        }
        return (Math.Max(L(a), L(b)) + .05) / (Math.Min(L(a), L(b)) + .05);
    }
}
