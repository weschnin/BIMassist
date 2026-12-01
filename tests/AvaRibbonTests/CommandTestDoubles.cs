// Minimal test doubles for the command boundary only. These do not test the Revit API or WPF.
namespace Autodesk.Revit.DB
{
    public sealed class ElementSet { }
    public sealed class Document(int identity)
    {
        public bool IsValidObject { get; set; } = true;
        public bool IsFamilyDocument { get; init; }
        private int Identity { get; } = identity;
        public override bool Equals(object? other) => other is Document document && Identity == document.Identity;
        public override int GetHashCode() => Identity;
    }
}
namespace Autodesk.Revit.Attributes
{
    public enum TransactionMode { Manual, ReadOnly }
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class TransactionAttribute(TransactionMode mode) : Attribute
    {
        public TransactionMode Mode { get; } = mode;
    }
}
namespace Autodesk.Revit.UI
{
    public enum Result { Succeeded, Failed, Cancelled }
    public sealed class UIApplication
    {
        public UIDocument? ActiveUIDocument { get; set; }
    }
    public sealed record UIDocument(Autodesk.Revit.DB.Document Document);
    public static class TaskDialog
    {
        public static string? LastWarning { get; private set; }
        public static void Show(string title, string message) => LastWarning = message;
    }
    public sealed class ExternalCommandData
    {
        public UIApplication Application { get; set; } = new();
    }
    public interface IExternalCommand
    {
        Result Execute(ExternalCommandData data, ref string message, Autodesk.Revit.DB.ElementSet elements);
    }
}
namespace BIMassist.Ava.Views
{
    internal sealed class AvaQuantityRunWindow
    {
        internal bool IsVisible { get; set; } = true;
        internal string? Status { get; private set; }
        internal Action<AvaTemplateWindow>? ShowEditor { get; set; }
        internal void ShowStatus(string message) => Status = message;
    }
    public sealed class AvaTemplateWindow
    {
        public AvaTemplateWindow() { }
        public AvaTemplateWindow(IReadOnlyList<string> manualUnitChoices) { }
        public Func<string?>? BgkManagerCatalogPathProvider { get; set; }
        internal AvaQuantityRunWindow? Owner { get; set; }
        internal bool TakeoffNavigationEnabled { get; set; }
        internal bool TakeoffNavigationRequested { get; set; }
        internal void ShowDialog() => Owner?.ShowEditor?.Invoke(this);
    }
}
namespace BIMassist.Properties
{
    public sealed class Settings
    {
        public static Settings Default { get; } = new();
        public string PfadBGKDatei { get; set; } = string.Empty;
    }
}
namespace BIMassist.Ava.Revit
{
    internal static class AvaQuantityRunWindowHost
    {
        internal static bool IsShuttingDown { get; set; }
    }
    public static class RevitUnitCatalog
    {
        public static IReadOnlyList<string> GetManualUnitChoices() => ["m"];
    }
}
namespace BIMassist.Commands
{
    internal static class AvaQuantityTakeoffCommand
    {
        internal static int OpenCalls { get; private set; }
        internal static Autodesk.Revit.UI.Result Open(Autodesk.Revit.UI.UIApplication application)
        {
            OpenCalls++;
            return Autodesk.Revit.UI.Result.Succeeded;
        }
    }
}
namespace BIMassist.Views
{
    public static class WpfOwner
    {
        public static bool ThrowOnShow { get; set; }
        public static Action<BIMassist.Ava.Views.AvaTemplateWindow>? ShowEditor { get; set; }
        public static BIMassist.Ava.Views.AvaTemplateWindow? LastWindow { get; private set; }
        public static Autodesk.Revit.UI.UIApplication? LastOwner { get; private set; }
        public static bool? ShowDialog(BIMassist.Ava.Views.AvaTemplateWindow window, Autodesk.Revit.UI.UIApplication owner)
        {
            if (ThrowOnShow) throw new InvalidOperationException("test window failure");
            LastWindow = window;
            LastOwner = owner;
            ShowEditor?.Invoke(window);
            return null;
        }
    }
}
