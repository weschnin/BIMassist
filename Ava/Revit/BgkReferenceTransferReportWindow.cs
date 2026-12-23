using System.Windows;
using System.Windows.Input;
using BIMassist.Commands;
using BIMassist.Core;
using W = System.Windows.Controls;

namespace BIMassist.Ava.Revit;

/// <summary>Modeless, read-only view over a report snapshot; file actions never enter the Revit API.</summary>
internal sealed class BgkReferenceTransferReportWindow : Window
{
    private readonly W.TextBlock heading = new() { FontSize = 16, FontWeight = FontWeights.SemiBold,
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
    private readonly W.TextBox details = new() { IsReadOnly = true, AcceptsReturn = true,
        VerticalScrollBarVisibility = W.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = W.ScrollBarVisibility.Auto,
        FontFamily = new System.Windows.Media.FontFamily("Consolas"), Padding = new Thickness(8) };
    private readonly W.TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private BgkReferenceTransferReport outcome;

    internal BgkReferenceTransferReportWindow(BgkReferenceTransferReport outcome)
    {
        this.outcome = outcome;
        Title = "BGK – Ergebnisbericht der Referenzübernahme";
        Width = 960; Height = 670; MinWidth = 620; MinHeight = 360;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new W.Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new W.RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new W.RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new W.RowDefinition { Height = GridLength.Auto });
        root.Children.Add(heading);
        W.Grid.SetRow(details, 1);
        root.Children.Add(details);
        var footer = new W.DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var buttons = new W.StackPanel { Orientation = W.Orientation.Horizontal };
        var save = new W.Button { Content = "Bericht als Datei speichern …", MinHeight = 32, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(8, 0, 8, 0) };
        var close = new W.Button { Content = "Schließen", MinWidth = 96, MinHeight = 32 };
        save.Click += (_, _) => Save();
        close.Click += (_, _) => Close();
        buttons.Children.Add(save);
        buttons.Children.Add(close);
        W.DockPanel.SetDock(buttons, W.Dock.Right);
        footer.Children.Add(buttons);
        footer.Children.Add(status);
        W.Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        PreviewKeyDown += (_, args) => { if (args.Key == Key.Escape) { args.Handled = true; Close(); } };
        Content = root;
        SetOutcome(outcome);
    }

    internal void SetOutcome(BgkReferenceTransferReport next)
    {
        outcome = next;
        heading.Text = next.Summary;
        details.Text = next.Text;
        details.ScrollToHome();
        status.Text = "";
    }

    internal void Save(Func<Window, Microsoft.Win32.SaveFileDialog, bool?>? choose = null,
        Func<Window, string, bool>? confirmOverwrite = null)
    {
        if (!IsVisible) return;
        var current = outcome;
        bool IsCurrent() => IsVisible && ReferenceEquals(current, outcome);
        var picker = BgkReferenceImportWorkflow.ReportPicker();
        try
        {
            var accepted = choose != null ? choose(this, picker) : picker.ShowDialog(this);
            if (accepted != true || !IsCurrent()) return;
            var saved = current.Save(picker.FileName, path => confirmOverwrite?.Invoke(this, path)
                ?? System.Windows.MessageBox.Show(this, "Die vorhandene Datei wird durch den BGK-Ergebnisbericht ersetzt.\n\n" + path,
                    "BGK-Ergebnisbericht überschreiben?", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    MessageBoxResult.No) == MessageBoxResult.Yes, IsCurrent);
            if (IsCurrent()) status.Text = saved ? "Bericht gespeichert: " + picker.FileName : "Speichern abgebrochen.";
        }
        catch (Exception ex)
        {
            if (IsCurrent()) status.Text = "Bericht konnte nicht gespeichert werden: " + ex.Message;
        }
    }
}
