using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace BIMassist.UI.Services;

public enum UiTheme { Dark, Light }

/// <summary>Scopes compiled resources to BIMassist roots, never to the host application.</summary>
public static class ThemeService
{
    public static readonly RoutedEvent ThemeChangedEvent = EventManager.RegisterRoutedEvent(
        "ThemeChanged", RoutingStrategy.Direct, typeof(RoutedEventHandler), typeof(ThemeService));
    private static readonly ConditionalWeakTable<FrameworkElement, ThemeScope> Scopes = new();
    private static readonly ConditionalWeakTable<Dispatcher, ResourceDictionary> DesignSystems = new();
    private static readonly List<WeakReference<ThemeScope>> LiveScopes = [];
    private static readonly object Sync = new();
    private static UiTheme current = UiTheme.Light;
    private static Action<UiTheme>? savePreference;

    public static UiTheme Current { get { lock (Sync) return current; } }

    /// <summary>Optional existing-settings adapter. Pure UI tests need no user configuration.</summary>
    public static void Configure(Func<UiTheme> readPreference, Action<UiTheme> writePreference)
    {
        ArgumentNullException.ThrowIfNull(readPreference);
        ArgumentNullException.ThrowIfNull(writePreference);
        UiTheme value = readPreference();
        ChangeTheme(value, persist: false);
        lock (Sync) savePreference = writePreference;
    }

    public static void Apply(FrameworkElement root)
    {
        ArgumentNullException.ThrowIfNull(root);
        root.Dispatcher.VerifyAccess();
        _ = Scopes.GetValue(root, element =>
        {
            var scope = new ThemeScope(element);
            lock (Sync)
            {
                LiveScopes.RemoveAll(reference => !reference.TryGetTarget(out _));
                LiveScopes.Add(new(scope));
            }
            return scope;
        });
    }

    public static void SetTheme(UiTheme theme) => ChangeTheme(theme, persist: true);

    /// <summary>A failed preference write does not undo the already applied appearance.</summary>
    public static bool TrySetTheme(UiTheme theme, out string? error)
    {
        try
        {
            SetTheme(theme);
            error = null;
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
        {
            error = "Das Design wurde angewendet, konnte aber nicht als Benutzereinstellung gespeichert werden. " + exception.Message;
            return false;
        }
    }

    private static void ChangeTheme(UiTheme theme, bool persist)
    {
        if (!Enum.IsDefined(theme)) throw new ArgumentOutOfRangeException(nameof(theme));
        ThemeScope[] scopes;
        Action<UiTheme>? save;
        lock (Sync)
        {
            current = theme;
            scopes = LiveScopes.Select(reference => reference.TryGetTarget(out var scope) ? scope : null)
                .OfType<ThemeScope>().ToArray();
            LiveScopes.RemoveAll(reference => !reference.TryGetTarget(out _));
            save = persist ? savePreference : null;
        }
        foreach (var scope in scopes) scope.Update(theme);
        save?.Invoke(theme);
    }

    private static ResourceDictionary Load(string path) => new()
    {
        Source = new Uri($"/{typeof(ThemeService).Assembly.GetName().Name};component/UI/DesignSystem/{path}", UriKind.Relative)
    };

    private sealed class ThemeScope
    {
        private readonly WeakReference<FrameworkElement> root;
        private readonly ResourceDictionary resources = new();
        private readonly int themeIndex;
        private bool detached;

        internal ThemeScope(FrameworkElement element)
        {
            root = new(element);
            bool preloaded = element.Resources.MergedDictionaries.Any(ContainsDesignSystem);
            if (!preloaded)
                resources.MergedDictionaries.Add(DesignSystems.GetValue(element.Dispatcher, _ => Load("DesignSystem.xaml")));
            themeIndex = resources.MergedDictionaries.Count;
            resources.MergedDictionaries.Add(Load($"Themes/{Current}.xaml"));
            element.Resources.MergedDictionaries.Insert(0, resources);
            switch (element)
            {
                case Control control:
                    control.SetResourceReference(Control.BackgroundProperty,
                        element is ToolTip or ContextMenu ? "Brush.SurfaceElevated" : "Brush.Background");
                    control.SetResourceReference(Control.ForegroundProperty, "Brush.TextPrimary");
                    control.SetResourceReference(Control.FontFamilyProperty, "Font.Family");
                    control.SetResourceReference(Control.FontSizeProperty, "FontSize.Body");
                    break;
                case Page page:
                    page.SetResourceReference(Page.BackgroundProperty, "Brush.Background");
                    page.SetResourceReference(Page.ForegroundProperty, "Brush.TextPrimary");
                    page.SetResourceReference(Page.FontFamilyProperty, "Font.Family");
                    page.SetResourceReference(Page.FontSizeProperty, "FontSize.Body");
                    break;
            }
            element.UseLayoutRounding = true;
            element.SnapsToDevicePixels = true;
            element.AddHandler(ContextMenuService.ContextMenuOpeningEvent,
                new ContextMenuEventHandler(ContextMenuOpening), true);
            element.AddHandler(ToolTipService.ToolTipOpeningEvent,
                new ToolTipEventHandler(ToolTipOpening), true);
            if (element is Window window) window.Closed += Closed;
        }

        private static void ContextMenuOpening(object sender, ContextMenuEventArgs args)
        {
            if (args.OriginalSource is not DependencyObject source) return;
            for (DependencyObject? item = source; item is not null; item = Parent(item))
                if (item is FrameworkElement element && element.ContextMenu is { } menu)
                {
                    Apply(menu);
                    return;
                }
                else if (ReferenceEquals(item, sender)) return;
        }

        private static bool ContainsDesignSystem(ResourceDictionary dictionary)
        {
            string source = dictionary.Source?.OriginalString.Replace('\\', '/') ?? "";
            return source.EndsWith("/UI/DesignSystem/DesignSystem.xaml", StringComparison.OrdinalIgnoreCase)
                || dictionary.MergedDictionaries.Any(ContainsDesignSystem);
        }

        private static DependencyObject? Parent(DependencyObject item) => item is Visual
            ? VisualTreeHelper.GetParent(item) : LogicalTreeHelper.GetParent(item);

        private static void ToolTipOpening(object sender, ToolTipEventArgs args)
        {
            if (args.OriginalSource is FrameworkElement element && element.ToolTip is ToolTip tooltip)
                Apply(tooltip);
        }

        private void Closed(object? sender, EventArgs args)
        {
            detached = true;
            if (sender is Window window) window.Closed -= Closed;
            lock (Sync) LiveScopes.RemoveAll(reference => !reference.TryGetTarget(out var scope) || ReferenceEquals(scope, this));
        }

        internal void Update(UiTheme theme)
        {
            if (detached || !root.TryGetTarget(out var element) || element.Dispatcher.HasShutdownStarted) return;
            if (!element.Dispatcher.CheckAccess())
            {
                _ = element.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => Update(Current)));
                return;
            }
            resources.MergedDictionaries[themeIndex] = Load($"Themes/{theme}.xaml");
            if (element is UIElement target) target.RaiseEvent(new RoutedEventArgs(ThemeChangedEvent, target));
        }
    }
}
