using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BIMassist.UI.Services;

internal static class ThemeScopeSpecs
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static Color ColorOf(Brush brush) => ((SolidColorBrush)brush).Color;

    public static void Run(Window themedWindow)
    {
        var originalTheme = ThemeService.Current;
        int saves = 0;
        ThemeService.Configure(() => originalTheme, _ => { saves++; throw new InvalidOperationException("Injected settings write failure"); });
        Check(!ThemeService.TrySetTheme(UiTheme.Light, out var error) && error?.Contains("gespeichert") == true,
            "Preference failure must be returned to the UI, not escape its event handler.");
        Check(ThemeService.Current == UiTheme.Light && saves == 1, "A preference failure retains the applied appearance.");
        ThemeService.Configure(() => originalTheme, _ => { });
        Check(saves == 1, "Configuring preferences must not write through the previous adapter.");

        var hostMenu = new ContextMenu(); hostMenu.Items.Add(new MenuItem { Header = "Host action" });
        hostMenu.Resources["HostSentinel"] = "untouched";
        var hostPanel = new Grid { ContextMenu = hostMenu };
        var button = new Button { Content = "Own embedded content" };
        var ownRoot = new UserControl { Content = button };
        ThemeService.Apply(ownRoot);
        hostPanel.Children.Add(ownRoot);
        var host = new Window { Width = 400, Height = 220, Content = hostPanel, ShowInTaskbar = false };
        try
        {
            host.Show(); Pump();
            button.Focus(); Pump();
            Apps(button);
            Check(hostMenu.IsOpen, "Native Apps-key route must open the inherited host menu.");
            Check(hostMenu.Resources.MergedDictionaries.Count == 0 && Equals(hostMenu.Resources["HostSentinel"], "untouched"),
                "A local scope must never theme a menu above its own root.");
            hostMenu.IsOpen = false;
            var menu = new ContextMenu(); menu.Items.Add(new MenuItem { Header = "Own action" }); button.ContextMenu = menu;
            Apps(button);
            Check(menu.IsOpen && ReferenceEquals(menu.PlacementTarget, button), "Native Apps-key route opens the actual own menu.");
            foreach (var theme in new[] { UiTheme.Dark, UiTheme.Light })
            {
                ThemeService.SetTheme(theme); Pump();
                Check(ColorOf(menu.Background) == ColorOf((Brush)ownRoot.FindResource("Brush.SurfaceElevated")),
                    "Opened menu follows the live theme without manual Apply.");
                Check(hostMenu.Resources.MergedDictionaries.Count == 0, "Theme switch must leave the host menu unchanged.");
            }
            menu.IsOpen = false;
        }
        finally { host.Close(); }

        // Invoke the framework's actual popup service rather than constructing its generated wrapper.
        // Reflection is confined to this test; production uses native Opening/Opened events.
        var tipTarget = new Button { Content = "Tooltip target" };
        themedWindow.Content = tipTarget; Pump();
        Type popupService = typeof(ToolTip).Assembly.GetType("System.Windows.Controls.PopupControlService", true)!;
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        object service = popupService.GetProperty("Current", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        MethodInfo show = popupService.GetMethod("ShowToolTip", instance)!;
        MethodInfo dismiss = popupService.GetMethod("DismissToolTips", instance)!;
        foreach (object tooltip in new object[] { "Automatically generated tooltip", new ToolTip { Content = "Explicit tooltip" } })
        {
            tipTarget.ToolTip = tooltip;
            show.Invoke(service, [tipTarget, true]); Pump();
            var actual = (ToolTip)popupService.GetField("_currentToolTip", instance)!.GetValue(service)!;
            Check(actual.IsOpen && PopupTheme.GetIsEnabled(actual), "The actual string/explicit popup receives the local style.");
            foreach (var theme in new[] { UiTheme.Dark, UiTheme.Light })
            {
                ThemeService.SetTheme(theme); Pump();
                Check(ColorOf(actual.Background) == ColorOf((Brush)themedWindow.FindResource("Brush.SurfaceElevated")),
                    "Actual tooltip tracks the theme while open, without manual Apply.");
            }
            dismiss.Invoke(service, null);
            popupService.GetMethod("OnForceClose", instance)!.Invoke(service, [null, EventArgs.Empty]);
            Pump();
        }
        ThemeService.SetTheme(originalTheme);
        Console.WriteLine("PASS theme persistence failures, host-boundary isolation, Apps-key menu and actual string/explicit tooltip lifecycle");
    }

    private static void Apps(UIElement target)
    {
        var source = PresentationSource.FromVisual(target) ?? throw new Exception("A realized HWND is required.");
        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Apps)
        { RoutedEvent = Keyboard.KeyUpEvent, Source = target });
        Pump();
    }
}
