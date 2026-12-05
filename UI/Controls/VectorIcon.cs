using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BIMassist.UI.Controls;

/// <summary>Original 24x24 line icon. Inherits Foreground; decorative and unfocusable by default.
/// Give the owning button an AutomationProperties.Name when its content is icon-only.</summary>
public sealed class VectorIcon : Control
{
    public static readonly DependencyProperty GeometryProperty = DependencyProperty.Register(
        nameof(Geometry), typeof(Geometry), typeof(VectorIcon), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness), typeof(double), typeof(VectorIcon), new FrameworkPropertyMetadata(1.7, FrameworkPropertyMetadataOptions.AffectsRender),
        value => value is double d && double.IsFinite(d) && d > 0);
    public Geometry? Geometry { get => (Geometry?)GetValue(GeometryProperty); set => SetValue(GeometryProperty, value); }
    public double StrokeThickness { get => (double)GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }

    static VectorIcon()
    {
        FocusableProperty.OverrideMetadata(typeof(VectorIcon), new FrameworkPropertyMetadata(false));
        IsHitTestVisibleProperty.OverrideMetadata(typeof(VectorIcon), new FrameworkPropertyMetadata(false));
        WidthProperty.OverrideMetadata(typeof(VectorIcon), new FrameworkPropertyMetadata(20d));
        HeightProperty.OverrideMetadata(typeof(VectorIcon), new FrameworkPropertyMetadata(20d));
        ForegroundProperty.OverrideMetadata(typeof(VectorIcon), new FrameworkPropertyMetadata(System.Windows.SystemColors.ControlTextBrush, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (Geometry is null || ActualWidth <= 0 || ActualHeight <= 0) return;
        double scale = Math.Min(ActualWidth, ActualHeight) / 24d;
        var pen = new System.Windows.Media.Pen(Foreground, StrokeThickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        drawingContext.PushTransform(new TranslateTransform((ActualWidth - 24 * scale) / 2, (ActualHeight - 24 * scale) / 2));
        drawingContext.PushTransform(new ScaleTransform(scale, scale));
        drawingContext.DrawGeometry(null, pen, Geometry);
        drawingContext.Pop(); drawingContext.Pop();
    }
}
