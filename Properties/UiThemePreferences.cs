using System.Configuration;
using System.Diagnostics;
using BIMassist.UI.Services;

namespace BIMassist.Properties;

internal static class UiThemePreferences
{
    internal static void Initialize()
    {
        ThemeService.Configure(Read, Save);
    }

    private static UiTheme Read()
    {
        try
        {
            return Enum.TryParse<UiTheme>(Settings.Default.UiThemeName, out var theme) && Enum.IsDefined(theme)
                ? theme : UiTheme.Light;
        }
        catch (ConfigurationErrorsException exception)
        {
            Trace.TraceWarning("BIMassist UI theme preference could not be read: {0}", exception.Message);
            return UiTheme.Light;
        }
    }

    private static void Save(UiTheme theme)
    {
        try
        {
            Settings.Default.UiThemeName = theme.ToString();
            Settings.Default.Save();
        }
        catch (Exception exception) when (exception is ConfigurationErrorsException or System.IO.IOException or UnauthorizedAccessException)
        {
            // Theme is already applied. Let the chooser report failed persistence rather than a false save success.
            throw new InvalidOperationException("Das Design wurde geändert, die Benutzereinstellung konnte jedoch nicht gespeichert werden.", exception);
        }
    }
}
