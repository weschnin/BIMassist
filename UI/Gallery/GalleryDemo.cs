using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using BIMassist.Helpers;

namespace BIMassist.UI.Gallery;

internal sealed class DemoElement : INotifyPropertyChanged, IDataErrorInfo
{
    private string name = "", material = "", status = "Not analyzed";
    private double volume;
    private bool included = true;
    public string Category { get; init; } = "";
    public string Family { get; init; } = "";
    public string Level { get; init; } = "";
    public string Name { get => name; set { name = value; Notify(); } }
    public string Material { get => material; set { material = value; Notify(); } }
    public double Volume { get => volume; set { volume = value; Notify(); } }
    public bool Included { get => included; set { included = value; Notify(); } }
    public string Status { get => status; internal set { status = value; Notify(); } }
    public string Error => string.Join(" ", new[] { this[nameof(Name)], this[nameof(Volume)] }.Where(s => s.Length > 0));
    public string this[string column] => column switch
    {
        nameof(Name) when string.IsNullOrWhiteSpace(Name) => "A component name is required.",
        nameof(Volume) when !double.IsFinite(Volume) || Volume < 0 => "Volume must be finite and at least zero.",
        _ => ""
    };
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

/// <summary>Disposable gallery session; never reads a Revit document or application settings.</summary>
internal sealed class GalleryDemo : INotifyPropertyChanged
{
    public ObservableCollection<DemoElement> Rows { get; } =
    [
        new() { Category = "Walls", Family = "Basic wall", Name = "External wall · 300 mm", Material = "Concrete C30/37", Level = "00 Ground", Volume = 42.8 },
        new() { Category = "Floors", Family = "Floor", Name = "Ground floor slab", Material = "Concrete C25/30", Level = "00 Ground", Volume = 68.4 },
        new() { Category = "Columns", Family = "Rectangular column", Name = "Rectangular column · 400 mm", Material = "Concrete C30/37", Level = "01 First", Volume = 8.6 },
        new() { Category = "Beams", Family = "Rectangular beam", Name = "Main beam · B-12", Material = "", Level = "01 First", Volume = 4.2 },
        new() { Category = "Walls", Family = "Basic wall", Name = "Interior partition", Material = "Masonry", Level = "01 First", Volume = 16.5 },
        new() { Category = "Floors", Family = "Floor", Name = "Roof deck", Material = "Concrete C25/30", Level = "02 Roof", Volume = 0 },
        new() { Category = "Foundations", Family = "Strip footing", Name = "Strip foundation", Material = "Concrete C30/37", Level = "-01 Base", Volume = 32.7 },
        new() { Category = "Stairs", Family = "Precast stair", Name = "Core stair", Material = "Precast concrete", Level = "00 Ground", Volume = 5.9 }
    ];
    public RelayCommand AnalyzeCommand { get; }
    public bool AnalysisCompleted { get; private set; }
    public string StatusText { get; private set; } = "Ready for a demo analysis. No active model is connected.";
    public string ElementCount => Rows.Count(r => r.Included).ToString(CultureInfo.CurrentCulture);
    public string TotalVolume => Rows.Where(r => r.Included && double.IsFinite(r.Volume) && r.Volume >= 0).Sum(r => r.Volume).ToString("N1", CultureInfo.CurrentCulture);
    public string FamilyCount => Rows.Where(r => r.Included).Select(r => r.Family).Distinct(StringComparer.Ordinal).Count().ToString(CultureInfo.CurrentCulture);
    public double ParameterCoverage => Coverage(row => !string.IsNullOrWhiteSpace(row.Name) && !string.IsNullOrWhiteSpace(row.Material));
    public double GeometryCoverage => Coverage(row => double.IsFinite(row.Volume) && row.Volume > 0);
    public double ClassificationCoverage => Coverage(row => !string.IsNullOrWhiteSpace(row.Category) && !string.IsNullOrWhiteSpace(row.Family));
    private double Coverage(Func<DemoElement, bool> predicate) => Rows.Any(row => row.Included)
        ? 100d * Rows.Count(row => row.Included && predicate(row)) / Rows.Count(row => row.Included) : 0;
    public string WarningCount => AnalysisCompleted ? Rows.Count(r => r.Included && r.Status != "Ready").ToString(CultureInfo.CurrentCulture) : "—";
    public double Readiness => AnalysisCompleted && Rows.Any(r => r.Included) ? 100d * Rows.Count(r => r.Included && r.Status == "Ready") / Rows.Count(r => r.Included) : 0;
    public string ReadinessText => AnalysisCompleted ? Readiness.ToString("N0", CultureInfo.CurrentCulture) + "%" : "Not run";
    public GalleryDemo()
    {
        AnalyzeCommand = new RelayCommand(Analyze);
        foreach (var row in Rows) row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DemoElement.Status)) return;
            AnalysisCompleted = false; StatusText = "Mock inputs changed. Run demo analysis again."; NotifyAll();
        };
    }
    private void Analyze()
    {
        foreach (var row in Rows)
            row.Status = !row.Included ? "Excluded" : row.Error.Length > 0 || row.Volume == 0 ? "Incomplete" : string.IsNullOrWhiteSpace(row.Material) ? "Review" : "Ready";
        AnalysisCompleted = true;
        StatusText = $"Demo analysis complete: {Rows.Count(r => r.Included && r.Status == "Ready")} ready; {Rows.Count(r => r.Included && r.Status != "Ready")} need attention. Only in-memory mock rows were evaluated.";
        NotifyAll();
    }
    public string CreateCsv()
    {
        if (Rows.Any(r => r.Included && r.Error.Length > 0)) throw new InvalidOperationException("Correct invalid mock rows before exporting.");
        static string Escape(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        var csv = new StringBuilder("# BIMassist UI gallery — MOCK DATA ONLY; not a model quantity takeoff\r\nCategory,Name,Level,Material,Volume_m3,Status\r\n");
        foreach (var row in Rows.Where(r => r.Included))
            csv.AppendLine(string.Join(",", Escape(row.Category), Escape(row.Name), Escape(row.Level), Escape(row.Material), row.Volume.ToString("G17", CultureInfo.InvariantCulture), Escape(AnalysisCompleted ? row.Status : "Not analyzed")));
        return csv.ToString();
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void NotifyAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
