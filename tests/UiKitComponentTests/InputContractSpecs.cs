using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using BIMassist.UI.Services;

public static class InputContractSpecs
{
    private static int checks;

    public static void Run(Window window)
    {
        object? previousContent = window.Content;
        UiTheme previousTheme = ThemeService.Current;
        checks = 0;
        try
        {
            foreach (UiTheme theme in new[] { UiTheme.Light, UiTheme.Dark })
            {
                ThemeService.SetTheme(theme);
                Flush(window);
                VerifyComboBox(window, theme);
                VerifySlider(window, theme);
                VerifyButtons(window, theme);
                VerifyDisabledInputs(window, theme);
            }
            Console.WriteLine($"PASS InputContractSpecs: {checks} assertions");
        }
        finally
        {
            window.Content = previousContent;
            ThemeService.SetTheme(previousTheme);
            Flush(window);
        }
    }

    private static void VerifyComboBox(Window window, UiTheme theme)
    {
        var formatted = new ComboBox
        {
            ItemsSource = new[] { 12.5m, 27.25m }, SelectedIndex = 0,
            ItemStringFormat = "Amount: {0:0.00}", Language = XmlLanguage.GetLanguage("en-US")
        };
        var label = new Label { Content = "Editable amount" };
        var editable = new ComboBox
        {
            IsEditable = true, ItemsSource = new[] { "Alpha", "Beta" }, SelectedIndex = 1,
            Height = (double)window.FindResource("Size.Compact")
        };
        AutomationProperties.SetName(editable, "Editable amount");
        AutomationProperties.SetHelpText(editable, "Choose or enter an amount");
        AutomationProperties.SetLabeledBy(editable, label);
        var next = new Button { Content = "Next" };
        var panel = new StackPanel();
        foreach (UIElement element in new UIElement[] { label, formatted, editable, next }) panel.Children.Add(element);
        window.Content = panel;
        Flush(window);

        var selection = Part<ContentPresenter>(formatted, "Selection");
        Check(selection.ContentStringFormat == formatted.SelectionBoxItemStringFormat, $"{theme}: selection format forwarded");
        Check(Descendants<TextBlock>(selection).Any(text => text.Text == "Amount: 12.50"), $"{theme}: actual closed selection is formatted");
        formatted.SelectedIndex = 1;
        formatted.ItemStringFormat = "Value: {0:0.0}";
        Flush(window);
        Check(Descendants<TextBlock>(selection).Any(text => text.Text == "Value: 27.3"), $"{theme}: selection/format changes reach rendered text");

        var editor = Part<TextBox>(editable, "PART_EditableTextBox");
        Check(AutomationProperties.GetName(editor) == AutomationProperties.GetName(editable), $"{theme}: editor automation name forwarded");
        Check(ReferenceEquals(AutomationProperties.GetLabeledBy(editor), label), $"{theme}: editor automation label forwarded");
        Check(AutomationProperties.GetHelpText(editor) == AutomationProperties.GetHelpText(editable), $"{theme}: editor automation help forwarded");
        Check(editor.MinHeight == 0 && editor.Padding == new Thickness(0), $"{theme}: editor does not stack input minimum height/padding");
        var host = Part<ScrollViewer>(editor, "PART_ContentHost");
        Check(host.ActualHeight >= editor.FontSize && editor.ActualHeight + editor.Margin.Top + editor.Margin.Bottom <= editable.ActualHeight + 1,
            $"{theme}: compact editor content host is not vertically clipped");
        Check(editor.Text == "Beta", $"{theme}: native selected item reaches editable text");
        Check(editor.Focus(), $"{theme}: editable native text accepts keyboard focus");
        Flush(window);
        Check(editor.IsKeyboardFocused && editable.IsKeyboardFocusWithin, $"{theme}: editable keyboard focus ownership");
        Check(ColorOf(Part<Border>(editable, "Chrome").BorderBrush) == ResourceColor(window, "Brush.Accent"), $"{theme}: editable combo shows focus border");
        editor.SelectAll();
        editor.SelectedText = "Typed";
        Flush(window);
        Check(editable.Text == "Typed", $"{theme}: native text replacement updates ComboBox.Text");
        editable.IsReadOnly = true;
        Flush(window);
        Check(editor.IsReadOnly && editor.IsEnabled, $"{theme}: native read-only editing contract");
        editable.IsReadOnly = false;
        AutomationProperties.SetName(editable, "Updated name");
        AutomationProperties.SetHelpText(editable, "Updated help");
        AutomationProperties.SetLabeledBy(editable, null);
        Flush(window);
        var peer = UIElementAutomationPeer.CreatePeerForElement(editor) ?? new TextBoxAutomationPeer(editor);
        Check(AutomationProperties.GetName(editor) == "Updated name" && peer.GetName() == "Updated name", $"{theme}: live name reaches editor automation peer");
        Check(peer.GetHelpText() == "Updated help" && AutomationProperties.GetLabeledBy(editor) is null, $"{theme}: live help/label changes reach editor");
        Check(editor.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)), $"{theme}: native forward keyboard traversal");
        Flush(window);
        Check(next.IsKeyboardFocused, $"{theme}: Tab traversal leaves editable combo without duplicate tab stop");
        var chrome = Part<Border>(next, "Chrome");
        Check(chrome.BorderThickness == new Thickness(2) && ColorOf(chrome.BorderBrush) == ResourceColor(window, "Brush.Accent"), $"{theme}: button has visible keyboard focus chrome");
        editable.IsDropDownOpen = true;
        Flush(window);
        Check(Part<Popup>(editable, "PART_Popup").IsOpen, $"{theme}: native editable popup still opens");
        editable.IsDropDownOpen = false;
    }

    private static void VerifySlider(Window window, UiTheme theme)
    {
        // An off-center, non-zero-minimum range catches a centered Grid child and
        // reversed offsets that a symmetric 25..75 selection would conceal.
        foreach (Orientation orientation in new[] { Orientation.Horizontal, Orientation.Vertical })
        foreach (bool reversed in new[] { false, true })
        {
            var slider = new Slider
            {
                Minimum = 10, Maximum = 110, SelectionStart = 20, SelectionEnd = 45,
                Value = 35, IsSelectionRangeEnabled = true, Orientation = orientation,
                IsDirectionReversed = reversed, TickPlacement = TickPlacement.Both,
                Width = orientation == Orientation.Horizontal ? 320 : 48,
                Height = orientation == Orientation.Horizontal ? 48 : 320,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
            };
            window.Content = slider;
            Flush(window);
            string context = $"{theme}/{orientation}/reversed={reversed}";
            VerifySelectionGeometry(slider, context);
            slider.SelectionStart = 30;
            slider.SelectionEnd = 65;
            Flush(window);
            VerifySelectionGeometry(slider, context + "/changed");
            slider.IsSelectionRangeEnabled = false;
            Flush(window);
            Check(Part<FrameworkElement>(slider, "PART_SelectionRange").Visibility != Visibility.Visible, context + ": selection hides");
            slider.IsSelectionRangeEnabled = true;
            Check(slider.Focus(), context + ": native slider accepts keyboard focus");
            Flush(window);
            var track = Part<Track>(slider, "PART_Track");
            var thumbSurface = Part<Border>(track.Thumb, "ThumbSurface");
            Check(thumbSurface.BorderThickness == new Thickness(2) && ColorOf(thumbSurface.BorderBrush) == ResourceColor(window, "Brush.TextPrimary"), context + ": slider thumb exposes focus ring");
            double previous = slider.Value;
            Slider.IncreaseSmall.Execute(null, slider);
            Check(slider.Value > previous, context + ": native small-step command retained");
            previous = slider.Value;
            track.Thumb.RaiseEvent(new DragDeltaEventArgs(12, -12));
            Check(slider.Value != previous, context + ": native thumb drag changes value");
        }
    }

    private static void VerifySelectionGeometry(Slider slider, string context)
    {
        var selection = Part<FrameworkElement>(slider, "PART_SelectionRange");
        var track = Part<Track>(slider, "PART_Track");
        Check(VisualTreeHelper.GetParent(selection) is Canvas, context + ": selection is a direct Canvas child");
        Check(selection.IsVisible, context + ": selection is visible");
        Check(track.Orientation == slider.Orientation && track.IsDirectionReversed == slider.IsDirectionReversed, context + ": native track orientation/reversal");
        bool horizontal = slider.Orientation == Orientation.Horizontal;
        double length = horizontal ? track.ActualWidth : track.ActualHeight;
        double thumbLength = horizontal ? track.Thumb.ActualWidth : track.Thumb.ActualHeight;
        double scale = (length - thumbLength) / (slider.Maximum - slider.Minimum);
        double expectedLength = (slider.SelectionEnd - slider.SelectionStart) * scale;
        double expectedOffset = thumbLength / 2 +
            (horizontal != slider.IsDirectionReversed ? slider.SelectionStart - slider.Minimum : slider.Maximum - slider.SelectionEnd) * scale;
        var origin = selection.TranslatePoint(new Point(), track);
        Check(Close(horizontal ? selection.ActualWidth : selection.ActualHeight, expectedLength), context + ": rendered range length follows native values");
        Check(Close(horizontal ? Canvas.GetLeft(selection) : Canvas.GetTop(selection), expectedOffset), context + ": native Canvas offset");
        Check(Close(horizontal ? origin.X : origin.Y, expectedOffset), context + ": actual visual position honors Canvas offset");
        Check(Close(horizontal ? origin.Y + selection.ActualHeight / 2 : origin.X + selection.ActualWidth / 2,
            horizontal ? track.ActualHeight / 2 : track.ActualWidth / 2), context + ": selection centered across track thickness");
    }

    private static void VerifyButtons(Window window, UiTheme theme)
    {
        foreach (string key in new[] { "Ui.Button", "PrimaryButton", "SecondaryButton", "OutlineButton", "GhostButton", "DangerButton", "IconButton", "NavigationButton" })
        {
            var button = new Button { Style = (Style)window.FindResource(key), Content = "Action" };
            window.Content = button;
            Flush(window);
            var chrome = Part<Border>(button, "Chrome");
            if (key == "OutlineButton")
            {
                Check(Equals(button.Background, Brushes.Transparent), $"{theme}: blue outline action is not accent-filled");
                Check(ColorOf(button.BorderBrush) == ResourceColor(window, "Brush.Accent"), $"{theme}: blue outline action uses accent border");
                Check(ColorOf(RenderedText(button).Foreground) == ResourceColor(window, "Brush.TextAccent"), $"{theme}: blue outline action uses accent text");
                Check(Contrast(ColorOf(RenderedText(button).Foreground), ResourceColor(window, "Brush.Surface")) >= 4.5,
                    $"{theme}: blue outline action text is readable on its actual surface");
            }
            if (key == "DangerButton")
            {
                Check(ColorOf(RenderedText(button).Foreground) == ResourceColor(window, "Brush.Error"), $"{theme}: actual danger label uses error color at rest");
                SetHover(button, true);
                Flush(window);
                Check((bool)button.GetValue(UIElement.IsMouseOverProperty), $"{theme}: danger hover trigger activated");
                Check(ColorOf(chrome.Background) == ResourceColor(window, "Brush.SurfaceHover"), $"{theme}: actual danger hover surface");
                Check(ColorOf(RenderedText(button).Foreground) == ResourceColor(window, "Brush.TextPrimary"), $"{theme}: actual danger hover text is readable");
                Check(Contrast(ColorOf(RenderedText(button).Foreground), ColorOf(chrome.Background)) >= 4.5, $"{theme}: danger hover text contrast");
            }
            button.IsEnabled = false;
            Flush(window);
            bool accentAction = key is "PrimaryButton" or "OutlineButton";
            var disabledForeground = ResourceColor(window, accentAction ? "Brush.TextPrimary" : "Brush.TextDisabled");
            Check(ColorOf(button.Foreground) == disabledForeground, $"{theme}/{key}: disabled control foreground");
            Check(ColorOf(RenderedText(button).Foreground) == disabledForeground, $"{theme}/{key}: actual disabled label uses accessible disabled foreground");
            Check(Opaque(EffectiveOpacity(RenderedText(button))), $"{theme}/{key}: disabled label is not opacity-attenuated again");
            if (accentAction)
            {
                Check(ColorOf(chrome.Background) == ResourceColor(window, "Brush.SurfaceElevated"), $"{theme}/{key}: disabled action has neutral rendered surface");
                Check(ColorOf(chrome.BorderBrush) == ResourceColor(window, "Brush.Border"), $"{theme}/{key}: disabled action has neutral border");
                Check(Contrast(ColorOf(RenderedText(button).Foreground), ColorOf(chrome.Background)) >= 4.5,
                    $"{theme}: disabled action text must retain readable contrast on its actual rendered background.");
            }
            if (key == "DangerButton") SetHover(button, false);
        }
    }

    private static void VerifyDisabledInputs(Window window, UiTheme theme)
    {
        var panel = new WrapPanel();
        var controls = new Control[]
        {
            new TextBox { Text = "Disabled" }, new PasswordBox(),
            new ToggleButton { Content = "Toggle" }, new ToggleButton { Content = "Switch", Style = (Style)window.FindResource("ToggleSwitch") },
            new CheckBox { Content = "Check" }, new RadioButton { Content = "Radio" },
            new ComboBox { IsEditable = true, ItemsSource = new[] { "Item" }, SelectedIndex = 0 },
            new ComboBoxItem { Content = "Item" }, new Slider(), new DatePicker { SelectedDate = new DateTime(2026, 12, 5) },
            new CalendarDayButton { Content = "12" }, new CalendarButton { Content = "Month" }, new DatePickerTextBox { Text = "Date" }
        };
        foreach (Control control in controls) { control.IsEnabled = false; panel.Children.Add(control); }
        window.Content = panel;
        Flush(window);
        foreach (Control control in controls)
        {
            string context = $"{theme}/{control.GetType().Name}";
            Check(ColorOf(control.Foreground) == ResourceColor(window, "Brush.TextDisabled"), context + ": disabled foreground");
            Check(Opaque(control.Opacity), context + ": disabled input uses palette without extra opacity");
            foreach (TextBlock text in Descendants<TextBlock>(control).Where(text => text.IsVisible && EffectiveOpacity(text) > 0.000001 && !string.IsNullOrEmpty(text.Text)))
            {
                Check(ColorOf(text.Foreground) == ResourceColor(window, "Brush.TextDisabled"), context + ": rendered disabled text foreground");
                double renderedOpacity = EffectiveOpacity(text);
                Check(Opaque(renderedOpacity), $"{context}: rendered disabled text opacity ({text.GetType().Name} '{text.Text}', effective={renderedOpacity:R}, self={text.Opacity:R}, control={control.Opacity:R})");
            }
        }
        var combo = controls.OfType<ComboBox>().Single();
        var editor = Part<TextBox>(combo, "PART_EditableTextBox");
        Check(ColorOf(editor.Foreground) == ResourceColor(window, "Brush.TextDisabled") && Opaque(EffectiveOpacity(editor)), $"{theme}: nested disabled combo editor is not doubly dimmed");
        var slider = controls.OfType<Slider>().Single();
        var thumb = Part<Border>(Part<Track>(slider, "PART_Track").Thumb, "ThumbSurface");
        Check(ColorOf(thumb.Background) == ResourceColor(window, "Brush.TextDisabled") && Opaque(EffectiveOpacity(thumb)), $"{theme}: disabled slider thumb uses disabled palette instead of opacity");
    }

    private static void SetHover(UIElement element, bool value)
    {
        // Drive WPF's real trigger state deterministically, without moving the
        // user's desktop cursor or substituting a test-only control template.
        var field = typeof(UIElement).GetField("IsMouseOverPropertyKey", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("WPF IsMouseOver key unavailable");
        element.SetValue((DependencyPropertyKey)field.GetValue(null)!, value);
    }

    private static T Part<T>(Control owner, string name) where T : FrameworkElement =>
        owner.Template.FindName(name, owner) as T ?? throw new InvalidOperationException($"Missing {name} on {owner.GetType().Name}");
    private static TextBlock RenderedText(DependencyObject root) => Descendants<TextBlock>(root).First(text => text.Text == "Action");
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (T descendant in Descendants<T>(child)) yield return descendant;
        }
    }
    private static double EffectiveOpacity(DependencyObject element)
    {
        double opacity = 1;
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is UIElement visual) opacity *= visual.Opacity;
        return opacity;
    }
    private static Color ColorOf(Brush brush) => ((SolidColorBrush)brush).Color;
    private static Color ResourceColor(Window window, string key) => ColorOf((Brush)window.FindResource(key));
    private static double Contrast(Color first, Color second)
    {
        static double Channel(byte value) { double s = value / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        static double Luminance(Color color) => 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }
    private static bool Close(double actual, double expected) => Math.Abs(actual - expected) < 1.1;
    private static bool Opaque(double actual) => Math.Abs(actual - 1) < 0.000001;
    private static void Flush(Window window)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        checks++;
    }
}
