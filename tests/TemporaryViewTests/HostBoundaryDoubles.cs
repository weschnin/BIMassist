using BIMassist.Core;
using BIMassist.Services;
namespace Autodesk.Revit.Attributes { public enum TransactionMode { Manual } public sealed class TransactionAttribute(TransactionMode mode) : Attribute { public TransactionMode Mode = mode; } }
namespace Autodesk.Revit.DB { public sealed class ElementSet { } }
namespace Autodesk.Revit.UI
{
    public enum Result { Succeeded, Failed, Cancelled }
    public interface IExternalCommand { Result Execute(ExternalCommandData commandData, ref string message, Autodesk.Revit.DB.ElementSet elements); }
    public sealed class ExternalCommandData { public UIApplication Application { get; set; } = null!; }
}
namespace BIMassist.Views
{
    public sealed class TemporaryViewManagerWindow
    {
        public static TemporaryViewManagerWindow? Last;
        public static bool ThrowClose;
        private readonly Action closed;
        public bool IsVisible, Closed;
        public TemporaryViewManagerWindow(bool saving, Action<TemporaryViewRequest> queue, Action closed) { this.closed = closed; Last = this; }
        public void Update(IReadOnlyList<TemporaryViewSnapshot>? rows, string message, bool busy) { }
        public void Close() { if (!TemporaryViewHost.IsShuttingDown && ThrowClose) throw new Exception("test close"); Closed = true; closed(); if (ThrowClose) throw new Exception("test close"); }
    }
    public static class WpfOwner { public static void ShowModeless(TemporaryViewManagerWindow window, Autodesk.Revit.UI.UIApplication app) { window.IsVisible = true; } }
}
