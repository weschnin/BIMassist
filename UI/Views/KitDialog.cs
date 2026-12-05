using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using BIMassist.UI.Infrastructure;
using BIMassist.UI.Services;

namespace BIMassist.UI.Views;

/// <summary>Owned native modal message/confirmation. Escape always cancels a confirmation.</summary>
internal sealed class KitDialog : Window
{
    internal Button AcceptButton { get; }
    internal Button CancelButton { get; }
    internal KitDialog(string title, string message, bool confirmation = false, UIElement? details = null)
    {
        Title = title; Width = 560; MinWidth = 360; MaxHeight = 740; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        ThemeService.Apply(this);
        var body = KitUi.Stack(KitUi.Heading(title), KitUi.Text(message));
        if (details != null) body.Children.Add(details);
        AcceptButton = KitUi.Button(confirmation ? "_Confirm" : "_Close", "PrimaryButton");
        AcceptButton.IsDefault = !confirmation;
        AcceptButton.IsCancel = !confirmation;
        AcceptButton.Click += (_, _) => DialogResult = true;
        CancelButton = KitUi.Button("_Cancel", "SecondaryButton"); CancelButton.IsCancel = true;
        CancelButton.Visibility = confirmation ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Click += (_, _) => DialogResult = false;
        var actions = KitUi.Row(CancelButton, AcceptButton); actions.HorizontalAlignment = HorizontalAlignment.Right;
        body.Children.Add(actions); Content = new Border { Padding = new Thickness(24), Child = body };
        AutomationProperties.SetName(this, title);
        Loaded += (_, _) => { if (confirmation) CancelButton.Focus(); else AcceptButton.Focus(); };
    }
    internal static bool Confirm(Window owner, string title, string message) => new KitDialog(title, message, true) { Owner = owner }.ShowDialog() == true;
    internal static void Message(Window owner, string title, string message) => new KitDialog(title, message) { Owner = owner }.ShowDialog();
}
