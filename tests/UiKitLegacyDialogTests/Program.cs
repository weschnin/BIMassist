using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BIMassist;
using BIMassist.UI.LegacyDialogs;
using BIMassist.UI.Services;

internal static class Program
{
    private static int assertions;
    private static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
    [STAThread]
    private static void Main()
    {
        var name = new StringBuilder(256);
        Check(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, name, name.Capacity * 2, out _), "Cannot verify desktop");
        Check(name.ToString().StartsWith("BIMassistQA_", StringComparison.Ordinal), "Run only on the runner's isolated desktop");
        Console.WriteLine("Verified test desktop=" + name);
        SourceContracts();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            foreach (string culture in new[] { "de-DE", "en-US" })
            foreach (UiTheme theme in new[] { UiTheme.Dark, UiTheme.Light })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                ThemeService.SetTheme(theme);
                PromptContracts(); PipeContracts(); InfoContract();
                Console.WriteLine($"PASS: {culture}/{theme}: prompt accept/cancel/close/Escape, pipe defaults/choices/validation/spinners/cancel, modeless Info.");
            }
            Console.WriteLine($"PASS: {assertions} assertions; real source-linked WPF windows; no Revit API references.");
        }
        finally { app.Shutdown(); }
    }
    private static void SourceContracts()
    {
        string[] commands = ["CreateExtrusionCommand", "ShellOffsetCommand", "SolidsIntersectionToNewFamilyCommand", "SolidsToNewFamilyCommand", "SolidsToVoidFamilyCommand", "SurfaceEnclosureFamilyCommand"];
        int prompts = 0;
        foreach (string command in commands)
        {
            string text = File.ReadAllText(Path.Combine(Root, "Commands", command + ".cs"));
            Check(!text.Contains("Microsoft.VisualBasic.Interaction.InputBox("), command + " still uses unthemed VisualBasic");
            int count = text.Split("LegacyPrompt.Show(").Length - 1;
            Check(count == text.Split("uiapp.MainWindowHandle").Length - 1, command + ": all prompt owners must be Revit's HWND");
            prompts += count;
        }
        Check(prompts == 9, "All nine prompts must migrate");
        string pipe = File.ReadAllText(Path.Combine(Root, "Commands/CreatePipePlaceholdersFromLinesCommand.cs"));
        Check(!pipe.Contains("WF.Form") && !pipe.Contains("System.Windows.Forms"), "Pipe options still use WinForms");
        Check(pipe.Contains("PipePlaceholderOptionsDialog.Ask(doc, uiapp)"), "Pipe UI owner adapter is missing");
        Check(pipe.Contains("values.DiameterMillimeters, UnitTypeId.Millimeters") && pipe.Contains("values.MaxBridgeGapCentimeters, UnitTypeId.Centimeters"), "Unit conversion must remain in command");
        Check(pipe.Contains("values.MaxBridgeGapCentimeters <= 0") && pipe.Contains("values.ConvertPlaceholdersToPipes"), "Zero-gap sentinel and conversion flag");
        Check(!File.Exists(Path.Combine(Root, "Info.Designer.cs")), "Obsolete designer still exists");
        foreach (string file in Directory.GetFiles(Path.Combine(Root, "UI/LegacyDialogs"), "*.cs"))
        {
            string text = File.ReadAllText(file);
            Check(!text.Contains("Autodesk.") && !text.Contains("System.Windows.Forms"), "Pure UI boundary: " + file);
        }
        Console.WriteLine("PASS: nine prompt HWNDs, no owned legacy forms, command-only unit conversion.");
    }
    private static void PromptContracts()
    {
        var owner = new Window { Width = 100, Height = 100, ShowInTaskbar = false }; owner.Show();
        nint handle = new WindowInteropHelper(owner).Handle;
        try
        {
            string text = Prompt(() => LegacyPrompt.Show("Frage\nZeile 2", "Titel", "0,5", handle), window =>
            {
                Check(new WindowInteropHelper(window).Owner == handle, "Prompt native owner");
                Check(window.Input.Text == "0,5", "Default must not normalize culture");
                Check(window.Input.SelectionLength == window.Input.Text.Length, "Default must be selected");
                Check(window.AcceptButton.IsDefault && window.CancelButton.IsCancel, "Default/cancel keyboard contract");
                AssertTheme(window); window.Input.Text = "  Familie, ä  "; Click(window.AcceptButton);
            });
            Check(text == "  Familie, ä  ", "Input must return verbatim; caller owns trimming/validation");
            Check(Prompt(() => LegacyPrompt.Show("Frage", "Titel", "Default"), w => Click(w.CancelButton)) == "", "Cancel returns empty");
            Check(Prompt(() => LegacyPrompt.Show("Frage", "Titel", "Default"), w => w.Close()) == "", "Title-bar close returns empty");
            Check(Prompt(() => LegacyPrompt.Show("Frage", "Titel", "Default"), w => { w.Input.Focus(); SendKey(w, Key.Escape); }) == "", "Escape returns empty");
            Check(Prompt(() => LegacyPrompt.Show("Frage", "Titel", ""), w => Click(w.AcceptButton)) == "", "Empty accept stays empty");
        }
        finally { owner.Close(); }
    }
    private static string Prompt(Func<string> show, Action<LegacyPromptWindow> action)
    {
        Exception? error = null; bool driven = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            if (Application.Current.Windows.OfType<LegacyPromptWindow>().FirstOrDefault(w => w.IsVisible) is not { } window) return;
            timer.Stop(); driven = true;
            try { action(window); Check(!window.IsVisible, "Prompt action did not close modal"); }
            catch (Exception ex) { error = ex; }
            finally { if (window.IsVisible) window.Close(); }
        };
        timer.Start(); string value;
        try { value = show(); } finally { timer.Stop(); }
        if (error != null) throw new Exception("Prompt driver failed", error);
        Check(driven, "Prompt was never displayed"); return value;
    }
    private static PipePlaceholderOptionsWindow Pipe(nint owner = default) => new(
        [new(5000000001, "System A"), new(5000000002, "System B")],
        [new(6000000001, "Rohr A"), new(6000000002, "Rohr B")],
        [new(7000000001, "Ebene A"), new(7000000002, "Ebene B")], owner);
    private static void PipeContracts()
    {
        var owner = new Window { Width = 100, Height = 100, ShowInTaskbar = false }; owner.Show();
        try
        {
            nint handle = new WindowInteropHelper(owner).Handle;
            var defaults = Pipe(handle);
            Check(Drive(defaults, () =>
            {
                Check(new WindowInteropHelper(defaults).Owner == handle, "Pipe native owner"); AssertTheme(defaults);
                Check(defaults.SystemCombo.SelectedIndex == 0 && defaults.PipeTypeCombo.SelectedIndex == 0 && defaults.LevelCombo.SelectedIndex == 0, "First sorted choices selected");
                Check(!defaults.SystemCombo.IsEditable, "Choices must not accept arbitrary text");
                Check(defaults.DiameterInput.Editor.Text == 100m.ToString("F1") && defaults.BridgeGapInput.Editor.Text == 0m.ToString("F1"), "Defaults and one-decimal precision");
                Click(defaults.AcceptButton);
            }) == true, "Default accept closes successfully");
            Check(defaults.Values == new PipePlaceholderValues(5000000001, 6000000001, 7000000001, 100, 0, true), "Defaults/64-bit IDs/zero-gap/conversion");
            var chosen = Pipe();
            Check(Drive(chosen, () =>
            {
                chosen.SystemCombo.SelectedIndex = chosen.PipeTypeCombo.SelectedIndex = chosen.LevelCombo.SelectedIndex = 1;
                chosen.DiameterInput.Editor.Text = 125.5m.ToString(); chosen.BridgeGapInput.Editor.Text = 42.5m.ToString();
                chosen.ConvertCheckBox.IsChecked = false; Click(chosen.AcceptButton);
            }) == true, "Custom pipe accept");
            Check(chosen.Values == new PipePlaceholderValues(5000000002, 6000000002, 7000000002, 125.5m, 42.5m, false), "Selected stable IDs and culture-aware unit values");
            foreach (string bad in new[] { "", "not a number", "NaN", "0", "10001", "-1" })
            {
                var invalid = Pipe();
                Check(Drive(invalid, () =>
                {
                    invalid.DiameterInput.Editor.Text = bad; Click(invalid.AcceptButton); Rejected(invalid);
                    invalid.DiameterInput.Editor.Text = "100"; Click(invalid.AcceptButton);
                }) == true, "Correct invalid diameter then accept");
            }
            foreach (string bad in new[] { "-1", "100001", "garbage" })
            {
                var invalid = Pipe();
                Check(Drive(invalid, () =>
                {
                    invalid.BridgeGapInput.Editor.Text = bad; Click(invalid.AcceptButton); Rejected(invalid); Click(invalid.CancelButton);
                }) == false && invalid.Values == null, "Invalid gap then cancel leaves no result");
            }
            var missing = new PipePlaceholderOptionsWindow([], [new(1, "Rohr")], [new(2, "Ebene")]);
            Check(Drive(missing, () => { Click(missing.AcceptButton); Rejected(missing); Click(missing.CancelButton); }) == false, "Missing choices reject submission");
            var bounds = Pipe();
            Check(Drive(bounds, () =>
            {
                bounds.DiameterInput.Editor.Text = "1"; bounds.BridgeGapInput.Editor.Text = "100000";
                Click(bounds.DiameterInput.DecreaseButton); Click(bounds.BridgeGapInput.IncreaseButton);
                Check(bounds.DiameterInput.TryRead(out var min) && min == 1, "Spinner clamps minimum");
                Check(bounds.BridgeGapInput.TryRead(out var max) && max == 100000, "Spinner clamps maximum");
                bounds.DiameterInput.Editor.Text = "100"; bounds.BridgeGapInput.Editor.Text = "0";
                Click(bounds.DiameterInput.IncreaseButton); Click(bounds.BridgeGapInput.IncreaseButton); Click(bounds.AcceptButton);
            }) == true, "Spinner accept");
            Check(bounds.Values?.DiameterMillimeters == 101 && bounds.Values.MaxBridgeGapCentimeters == 10, "Old 1mm/10cm increments");
            var maximum = Pipe();
            Drive(maximum, () => { maximum.DiameterInput.Editor.Text = "10000"; maximum.BridgeGapInput.Editor.Text = "100000"; Click(maximum.AcceptButton); });
            Check(maximum.Values?.DiameterMillimeters == 10000 && maximum.Values.MaxBridgeGapCentimeters == 100000, "Inclusive maxima accepted");
            var cancel = Pipe(); Check(Drive(cancel, () => Click(cancel.CancelButton)) == false && cancel.Values == null, "Pipe cancel contract");
            var close = Pipe(); Check(Drive(close, close.Close) == false && close.Values == null, "Pipe close contract");
            var escape = Pipe(); Check(Drive(escape, () => { escape.SystemCombo.Focus(); SendKey(escape, Key.Escape); }) == false && escape.Values == null, "Pipe Escape contract");
            var source = new List<PipePlaceholderChoice> { new(1, "Original") };
            var snapshot = new PipePlaceholderOptionsWindow(source, source, source); source.Clear();
            Check(snapshot.SystemCombo.Items.Count == 1, "Caller edits cannot change offered snapshot"); Drive(snapshot, () => Click(snapshot.CancelButton));
        }
        finally { owner.Close(); }
    }
    private static void InfoContract()
    {
        var info = new Info(); info.Show(); info.UpdateLayout();
        try
        {
            Check(info.IsVisible, "Info.Show remains modeless"); AssertTheme(info);
            string text = string.Join("\n", Descendants(info).OfType<TextBlock>().Select(block => block.Text));
            Check(text.Contains("AWESBox 2022") && text.Contains("Autor: Alexander Weschnin") && text.Contains("E-Mail: weschnin@gmail.com"), "Info identity/contact");
            Check(text.Contains(typeof(Info).Assembly.GetName().Version!.ToString()), "Info executing assembly version");
            Click(Descendants(info).OfType<Button>().Single()); Check(!info.IsVisible, "Modeless close must not set DialogResult");
        }
        finally { if (info.IsVisible) info.Close(); }
    }
    private static bool? Drive(Window window, Action action)
    {
        Exception? error = null; bool driven = false;
        window.Loaded += (_, _) => window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            driven = true;
            try { action(); Check(!window.IsVisible, "Expected modal close was rejected"); }
            catch (Exception ex) { error = ex; }
            finally { if (window.IsVisible) window.Close(); }
        }));
        bool? result = window.ShowDialog();
        if (error != null) throw new Exception("Modal driver failed", error);
        Check(driven, "Loaded action never ran"); return result;
    }
    private static void Rejected(PipePlaceholderOptionsWindow w) => Check(w.IsVisible && w.Values == null && w.Error.Visibility == Visibility.Visible, "Invalid acceptance must keep modal open, report error and leave no result");
    private static void AssertTheme(Window window)
    {
        Check(window.Background is SolidColorBrush brush && brush.Color == ((SolidColorBrush)window.FindResource("Brush.Background")).Color, "Active theme background");
        foreach (var button in Descendants(window).OfType<Button>())
            Check(DependencyPropertyHelper.GetValueSource(button, FrameworkElement.StyleProperty).IsExpression || button.Style != null, "Native action must reference a kit style");
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i); yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
    private static void SendKey(Window window, Key key)
    {
        var source = PresentationSource.FromVisual(window)!;
        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent });
        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyUpEvent });
    }
    private static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    private static void Check(bool valid, string message) { assertions++; if (!valid) throw new Exception(message); }
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint threadId);
    [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetUserObjectInformation(nint handle, int index, StringBuilder name, int length, out int needed);
}
