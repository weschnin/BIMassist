using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using BIMassist.UI.LegacyDialogs;

namespace BIMassist;

/// <summary>Modeless native WPF information window; existing Info.Show callers remain supported.</summary>
public class Info : Window
{
    public Info()
    {
        LegacyDialogLayout.Initialize(this, "Info", 440);
        var panel = new StackPanel();
        var heading = LegacyDialogLayout.Text("AWESBox 2022");
        heading.FontSize = 22;
        heading.FontWeight = FontWeights.SemiBold;
        panel.Children.Add(heading);
        panel.Children.Add(LegacyDialogLayout.Text("Version " + Assembly.GetExecutingAssembly().GetName().Version));
        panel.Children.Add(LegacyDialogLayout.Text("Autor: Alexander Weschnin"));
        panel.Children.Add(LegacyDialogLayout.Text("E-Mail: weschnin@gmail.com", "Brush.TextSecondary"));
        var close = LegacyDialogLayout.Button("_Schließen", "PrimaryButton");
        close.IsDefault = true;
        close.IsCancel = true;
        close.Click += (_, _) => Close();
        panel.Children.Add(LegacyDialogLayout.Actions(close));
        Content = LegacyDialogLayout.Body(panel);
    }
}
