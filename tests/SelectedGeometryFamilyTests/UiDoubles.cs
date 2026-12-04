global using Environment = SelectedGeometryFamilyTests.ScratchEnvironment;

namespace Autodesk.Revit.DB.Structure { internal enum StructuralType { NonStructural } }
namespace Autodesk.Revit.UI
{
    internal sealed record UIApplication(DB.Application Application);
    internal static class TaskDialog { public static void Show(string title, string message) { } }
}
namespace Microsoft.Win32
{
    internal sealed class OpenFileDialog
    {
        public string? Filter { get; init; }
        public int FilterIndex { get; init; }
        public string? DefaultExt { get; init; }
        public bool CheckFileExists { get; init; }
        public string? InitialDirectory { get; init; }
        public string FileName => throw new NotSupportedException();
        public bool? ShowDialog() => throw new NotSupportedException();
    }
}
namespace System.Windows.Controls { }
namespace BIMassist.Properties
{
    internal sealed class Settings
    {
        public static Settings Default { get; } = new();
        public string PfadVorlageAllgemeineFamilie { get; set; } = "unused";
        public void Save() => throw new NotSupportedException();
    }
}

namespace SelectedGeometryFamilyTests
{
    internal static class ScratchEnvironment
    {
        public enum SpecialFolder { LocalApplicationData }
        public static string GetFolderPath(SpecialFolder folder) =>
            System.Environment.GetEnvironmentVariable("BIMASSIST_SELECTED_GEOMETRY_TEST_SCRATCH")
            ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SelectedGeometryFamilyTests");
    }
}
