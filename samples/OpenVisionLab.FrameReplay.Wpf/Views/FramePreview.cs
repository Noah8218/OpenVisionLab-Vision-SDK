using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab.FirstInspection;
using OpenVisionLab.Vision2D.Tool;

namespace OpenVisionLab.FrameReplay.Views;

public sealed class FramePreview : FrameworkElement
{
    public static readonly DependencyProperty FrameProperty = DependencyProperty.Register(nameof(Frame), typeof(object), typeof(FramePreview), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, FrameChanged));
    private BitmapSource? bitmap;
    public object? Frame { get => GetValue(FrameProperty); set => SetValue(FrameProperty, value); }
    public FramePreview() { RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor); }
    private static void FrameChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        FramePreview view = (FramePreview)target; view.bitmap = null;
        if (e.NewValue is not ReplayFrame frame) return;
        int width = frame.Snapshot.Context.Width, height = frame.Snapshot.Context.Height;
        byte[] rgba = frame.PreviewRgba, bgra = new byte[rgba.Length];
        for (int offset = 0; offset < rgba.Length; offset += 4) { bgra[offset] = rgba[offset + 2]; bgra[offset + 1] = rgba[offset + 1]; bgra[offset + 2] = rgba[offset]; bgra[offset + 3] = rgba[offset + 3]; }
        view.bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, width * 4); view.bitmap.Freeze();
    }
    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        drawing.DrawRectangle((Brush)FindResource("SurfaceBrush"), null, new Rect(RenderSize));
        if (Frame is not ReplayFrame frame || bitmap == null)
        {
            FormattedText text = new FormattedText("재생 또는 프레임 선택 전", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 14, (Brush)FindResource("MutedBrush"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            drawing.DrawText(text, new Point(12, 12)); return;
        }
        double scale = Math.Min(ActualWidth / bitmap.PixelWidth, ActualHeight / bitmap.PixelHeight);
        if (scale <= 0) return;
        drawing.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        drawing.PushTransform(new TranslateTransform((ActualWidth - bitmap.PixelWidth * scale) / 2, (ActualHeight - bitmap.PixelHeight * scale) / 2));
        drawing.PushTransform(new ScaleTransform(scale, scale));
        drawing.DrawImage(bitmap, new Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight));
        foreach (VisionToolOverlay overlay in frame.Evidence.Overlays)
        {
            Brush brush = (Brush)FindResource(overlay.Label.Contains(": excluded /", StringComparison.Ordinal) ? "ExcludedBrush" : overlay.Label.Contains(": used /", StringComparison.Ordinal) ? "UsedBrush" : overlay.Label.StartsWith("Caliper station ", StringComparison.Ordinal) ? "FaultBrush" : "FitBrush");
            Pen pen = new Pen(brush, 1.5 / scale);
            if (overlay.Kind == VisionToolOverlayKind.Line) drawing.DrawLine(pen, new Point(overlay.Start.X, overlay.Start.Y), new Point(overlay.End.X, overlay.End.Y));
            else if (overlay.Kind == VisionToolOverlayKind.Point)
            {
                Point center = new Point(overlay.Center.X, overlay.Center.Y);
                if (overlay.Label.Contains(": used /", StringComparison.Ordinal)) drawing.DrawEllipse(null, pen, center, 2.5 / scale, 2.5 / scale);
                else { double radius = 3 / scale; drawing.DrawLine(pen, center + new Vector(-radius, -radius), center + new Vector(radius, radius)); drawing.DrawLine(pen, center + new Vector(-radius, radius), center + new Vector(radius, -radius)); }
            }
            else if (overlay.Kind == VisionToolOverlayKind.Points)
                foreach (System.Drawing.PointF point in overlay.Points) drawing.DrawEllipse(brush, null, new Point(point.X, point.Y), 1.5 / scale, 1.5 / scale);
        }
        drawing.Pop(); drawing.Pop(); drawing.Pop();
    }
}
