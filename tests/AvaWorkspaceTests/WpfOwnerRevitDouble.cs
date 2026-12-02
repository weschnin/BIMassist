namespace Autodesk.Revit.UI;

// The real WPF owner helper only needs Revit's host HWND.
public sealed class UIApplication
{
    public IntPtr MainWindowHandle { get; init; }
}
