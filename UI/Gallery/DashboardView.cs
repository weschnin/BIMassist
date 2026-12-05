using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using BIMassist.UI.Controls;
using BIMassist.UI.Infrastructure;

namespace BIMassist.UI.Gallery;

internal sealed class DashboardView : UserControl
{
    internal DashboardView(GalleryDemo demo, Action export)
    {
        DataContext = demo;
        var title = KitUi.Text("Project overview", "Title");
        var analyze = KitUi.Button("_Run demo analysis", "PrimaryButton"); analyze.Command = demo.AnalyzeCommand;
        var exportButton = KitUi.Button("_Export mock CSV…", "OutlineButton", export);
        var metrics = new UniformGrid { Columns = 4 };
        foreach (var (label, property, detail, icon) in new[] {
            ("Components", nameof(GalleryDemo.ElementCount), "Included mock rows", "Layers"),
            ("Families", nameof(GalleryDemo.FamilyCount), "Distinct mock family names", "Box"),
            ("Needs attention", nameof(GalleryDemo.WarningCount), "Missing material or zero volume", "Warning"),
            ("Model quality", nameof(GalleryDemo.ReadinessText), "Ready / included mock components", "Check") })
        {
            var card = new MetricCard { Title = label, IconKey = icon, Detail = detail, Margin = new Thickness(0, 0, 12, 0) };
            card.SetBinding(MetricCard.ValueProperty, new Binding(property)); metrics.Children.Add(card);
        }
        metrics.SizeChanged += (_, e) => metrics.Columns = e.NewSize.Width < 790 ? 2 : 4;
        var progress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, Margin = new Thickness(0, 4, 0, 12) };
        progress.SetBinding(RangeBase.ValueProperty, new Binding(nameof(GalleryDemo.Readiness)) { Mode = BindingMode.OneWay });
        AutomationProperties.SetName(progress, "Mock component readiness percentage");
        var result = KitUi.Text(""); result.SetBinding(TextBlock.TextProperty, new Binding(nameof(GalleryDemo.StatusText)));
        var coverage = new StackPanel();
        foreach (var (label, property) in new[] {
            ("Parameters", nameof(GalleryDemo.ParameterCoverage)),
            ("Geometry", nameof(GalleryDemo.GeometryCoverage)),
            ("Classification", nameof(GalleryDemo.ClassificationCoverage)) })
        {
            var caption = KitUi.Text("", "Small", "TextSecondary");
            caption.SetBinding(TextBlock.TextProperty, new Binding(property) { StringFormat = label + " · {0:N0}% (mock data)" });
            var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, Margin = new Thickness(0, 4, 0, 12) };
            bar.SetBinding(RangeBase.ValueProperty, new Binding(property) { Mode = BindingMode.OneWay });
            AutomationProperties.SetName(bar, label + " coverage of included mock rows");
            coverage.Children.Add(caption); coverage.Children.Add(bar);
        }
        var project = KitUi.Card(KitUi.Stack(KitUi.Heading("Coordination snapshot"), KitUi.Text("DEMO-042 · Riverside Learning Centre", "Subtitle"),
            KitUi.Text("Design development · Architecture + Structure · Fictional project", "Small", "TextSecondary"),
            KitUi.Text("No model connected", "Small", "Warning")));
        var body = KitUi.Stack(title, KitUi.Text("A native BIM workspace example. All quantities, names and milestones below are fictional.", "Body", "TextSecondary"),
            new InformationBanner { Severity = BannerSeverity.Information, Message = "MOCK DATA ONLY — this gallery never opens or changes a model, AVA file or project settings." },
            KitUi.Row(analyze, exportButton), metrics, project,
            KitUi.Card(KitUi.Stack(KitUi.Heading("Quality & progress"), KitUi.Text("Analysis readiness"), progress, result,
                coverage)),
            KitUi.Heading("Component review"), KitUi.Text("Edit names, materials and volumes; choose included rows. Run analysis again after changes.", "Small", "TextSecondary"),
            DemoTable.Create(demo), KitUi.Text("No Revit selection, transaction, ExternalEvent or file access is used by this demo.", "Caption", "TextMuted"));
        Content = KitUi.Scroll(body);
    }
}
