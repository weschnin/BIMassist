using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace BIMassist.UI.LegacyDialogs;

/// <summary>InputBox-compatible text result: Cancel, Escape and the title-bar close return empty.</summary>
public static class LegacyPrompt
{
    public static string Show(string prompt, string title, string defaultValue) => Show(prompt, title, defaultValue, 0);

    public static string Show(string prompt, string title, string defaultValue, nint ownerHandle)
    {
        var dialog = new LegacyPromptWindow(prompt, title, defaultValue, ownerHandle);
        return dialog.ShowDialog() == true ? dialog.Input.Text : string.Empty;
    }
}

internal sealed class LegacyPromptWindow : Window
{
    internal TextBox Input { get; } = new();
    internal Button AcceptButton { get; }
    internal Button CancelButton { get; }

    internal LegacyPromptWindow(string prompt, string title, string defaultValue, nint ownerHandle = default)
    {
        LegacyDialogLayout.Initialize(this, title, 560, ownerHandle);
        var panel = new StackPanel();
        panel.Children.Add(LegacyDialogLayout.Text(prompt));
        Input.Text = defaultValue ?? string.Empty;
        AutomationProperties.SetName(Input, prompt);
        panel.Children.Add(Input);
        AcceptButton = LegacyDialogLayout.Button("_OK", "PrimaryButton");
        AcceptButton.IsDefault = true;
        AcceptButton.Click += (_, _) => DialogResult = true;
        CancelButton = LegacyDialogLayout.Button("_Abbrechen", "SecondaryButton");
        CancelButton.IsCancel = true;
        CancelButton.Click += (_, _) => DialogResult = false;
        panel.Children.Add(LegacyDialogLayout.Actions(CancelButton, AcceptButton));
        Content = LegacyDialogLayout.Body(panel);
        Loaded += (_, _) => { Input.Focus(); Input.SelectAll(); };
    }
}
