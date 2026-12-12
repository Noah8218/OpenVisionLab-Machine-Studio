using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Mmi;

/// <summary>Pointer and drawing over a sibling Image. Desired size stays zero so the viewer owns the fit.</summary>
public sealed class CameraRoiOverlay : FrameworkElement
{
    public static readonly DependencyProperty SourceViewerProperty = DependencyProperty.Register(nameof(SourceViewer), typeof(Image),
        typeof(CameraRoiOverlay), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PreviewProperty = DependencyProperty.Register(nameof(Preview), typeof(CameraRoiPreviewViewModel),
        typeof(CameraRoiOverlay), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnPreviewChanged));

    public CameraRoiOverlay()
    {
        Focusable = true;
        Unloaded += (_, _) => Preview?.CancelInteraction();
        IsVisibleChanged += (_, e) => { if (e.NewValue is false) Preview?.CancelInteraction(); };
        // ROI 선(Ovl.cta-bg)을 OnRender에서 읽으므로 테마 모드 · 색상 팔레트가 바뀌면 다시 그린다.
        Common.AppearanceRedraw.Attach(this);
    }

    public Image? SourceViewer { get => (Image?)GetValue(SourceViewerProperty); set => SetValue(SourceViewerProperty, value); }
    public CameraRoiPreviewViewModel? Preview
    {
        get => (CameraRoiPreviewViewModel?)GetValue(PreviewProperty);
        set => SetValue(PreviewProperty, value);
    }

    private static void OnPreviewChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var overlay = (CameraRoiOverlay)sender;
        if (e.OldValue is CameraRoiPreviewViewModel old)
        {
            PropertyChangedEventManager.RemoveHandler(old, overlay.OnPreviewState, string.Empty);
            old.CancelInteraction();
        }
        if (e.NewValue is CameraRoiPreviewViewModel current)
            PropertyChangedEventManager.AddHandler(current, overlay.OnPreviewState, string.Empty);
        overlay.OnPreviewState(sender, new PropertyChangedEventArgs(string.Empty));
    }

    private void OnPreviewState(object? sender, PropertyChangedEventArgs e)
    {
        InvalidateVisual();
        if (Preview?.IsDragMode != true)
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
            return;
        }
        if (string.IsNullOrEmpty(e.PropertyName) && IsVisible && !IsKeyboardFocusWithin)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (IsVisible && Preview?.IsDragMode == true) Focus();
            });
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var bounds = FittedBounds();
        if (bounds.IsEmpty || Preview is not { CanEdit: true } preview) return;
        if (preview.IsDragMode) dc.DrawRectangle(Brushes.Transparent, null, bounds);
        var roi = preview.DragRoi ?? preview.Roi;
        if (roi is not { } selection || TryFindResource("Ovl.cta-bg") is not Brush stroke) return;
        double sx = bounds.Width / preview.SourceWidth, sy = bounds.Height / preview.SourceHeight;
        var target = new Rect(bounds.X + selection.X * sx, bounds.Y + selection.Y * sy,
            selection.Width * sx, selection.Height * sy);
        dc.PushClip(new RectangleGeometry(bounds));
        dc.DrawRectangle(null, new Pen(stroke, preview.DragRoi is not null ? 2 : 1.5), target);
        dc.Pop();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Preview?.IsDragMode != true || !TryPoint(e.GetPosition(this), clamp: false, out var point)) return;
        Focus();
        if (CaptureMouse() && Preview.BeginDrag(point)) e.Handled = true;
        else if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured && TryPoint(e.GetPosition(this), clamp: true, out var point)) Preview?.MoveDrag(point);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        if (TryPoint(e.GetPosition(this), clamp: true, out var point)) Preview?.EndDrag(point);
        else Preview?.CancelInteraction();
        if (IsMouseCaptured) ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (Preview?.IsDragMode == true) Preview.CancelInteraction();
        base.OnLostMouseCapture(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key != Key.Escape || Preview?.IsDragMode != true) return;
        Preview.CancelInteraction();
        e.Handled = true;
    }

    internal Rect FittedBounds()
    {
        if (SourceViewer is not { IsVisible: true, Source: BitmapSource source } image ||
            Preview is not { CanEdit: true } preview ||
            (source.PixelWidth, source.PixelHeight) != (preview.SourceWidth, preview.SourceHeight))
            return Rect.Empty;

        var layoutSlot = image.RenderSize;
        if (layoutSlot.Width <= 0 || layoutSlot.Height <= 0) return Rect.Empty;
        var origin = image.TranslatePoint(new Point(), this);
        return FitUniform(new Rect(origin, layoutSlot), new Size(source.Width, source.Height));
    }

    internal static Rect FitUniform(Rect slot, Size naturalSize)
    {
        if (slot.IsEmpty || slot.Width <= 0 || slot.Height <= 0 || naturalSize.Width <= 0 || naturalSize.Height <= 0)
            return Rect.Empty;
        double scale = Math.Min(slot.Width / naturalSize.Width, slot.Height / naturalSize.Height);
        var width = naturalSize.Width * scale;
        var height = naturalSize.Height * scale;
        return new Rect(slot.X + (slot.Width - width) / 2, slot.Y + (slot.Height - height) / 2, width, height);
    }

    private bool TryPoint(Point point, bool clamp, out CameraRoiPixelPoint pixel)
    {
        var bounds = FittedBounds();
        if (Preview is null || bounds.IsEmpty || (!clamp && !bounds.Contains(point)))
        {
            pixel = default;
            return false;
        }
        pixel = MapPoint(bounds, point, Preview.SourceWidth, Preview.SourceHeight);
        return true;
    }

    internal static CameraRoiPixelPoint MapPoint(Rect bounds, Point point, int width, int height) =>
        new(Math.Clamp((point.X - bounds.X) / bounds.Width * width, 0, width),
            Math.Clamp((point.Y - bounds.Y) / bounds.Height * height, 0, height));
}
