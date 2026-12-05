using System.Windows;
using BIMassist.UI.Services;

namespace BIMassist
{
    /// <summary>
    /// Interaktionslogik für Einstellungen.xaml
    /// </summary>
    public partial class Einstellungen : Window
    {
        public Einstellungen(MainViewModel datacntx)
        {
            InitializeComponent();
            BIMassist.UI.Services.ThemeService.Apply(this);
            DataContext = datacntx;
            ThemeSelector.ItemsSource = new[] { UiTheme.Dark, UiTheme.Light };
            ThemeSelector.SelectedItem = ThemeService.Current;
            ThemeSelector.SelectionChanged += (_, _) =>
            {
                if (ThemeSelector.SelectedItem is UiTheme theme && theme != ThemeService.Current)
                {
                    bool saved = ThemeService.TrySetTheme(theme, out string? error);
                    ThemeStatus.Text = error ?? "";
                    ThemeStatus.Visibility = saved ? Visibility.Collapsed : Visibility.Visible;
                }
            };
            // Refresh on activation without a static event subscription retaining this window.
            Activated += (_, _) => ThemeSelector.SelectedItem = ThemeService.Current;
        }
    }
}
