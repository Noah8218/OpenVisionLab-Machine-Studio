using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenVisionLab.Wpf.Charts;

/// <summary>A signal lane with two pinned cursors and a pointer-controlled scrub position.</summary>
public sealed class SignalTracePlot : Control
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points), typeof(PointCollection), typeof(SignalTracePlot));
    public static readonly DependencyProperty FirstCursorXProperty = RegisterCursorCoordinate(nameof(FirstCursorX));
    public static readonly DependencyProperty SecondCursorXProperty = RegisterCursorCoordinate(nameof(SecondCursorX));
    public static readonly DependencyProperty ScrubLineXProperty = RegisterCursorCoordinate(nameof(ScrubLineX));
    public static readonly DependencyProperty ScrubFractionProperty = DependencyProperty.Register(
        nameof(ScrubFraction), typeof(double), typeof(SignalTracePlot),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    static SignalTracePlot() => DefaultStyleKeyProperty.OverrideMetadata(typeof(SignalTracePlot), new FrameworkPropertyMetadata(typeof(SignalTracePlot)));

    private static DependencyProperty RegisterCursorCoordinate(string name) =>
        DependencyProperty.Register(name, typeof(double), typeof(SignalTracePlot), new FrameworkPropertyMetadata(-100d));

    public PointCollection? Points { get => (PointCollection?)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
    /// <summary>Cursor coordinates use the 0–1000 horizontal plot scale. A negative coordinate hides a cursor.</summary>
    public double FirstCursorX { get => (double)GetValue(FirstCursorXProperty); set => SetValue(FirstCursorXProperty, value); }
    public double SecondCursorX { get => (double)GetValue(SecondCursorXProperty); set => SetValue(SecondCursorXProperty, value); }
    public double ScrubLineX { get => (double)GetValue(ScrubLineXProperty); set => SetValue(ScrubLineXProperty, value); }
    public double ScrubFraction { get => (double)GetValue(ScrubFractionProperty); set => SetValue(ScrubFractionProperty, value); }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        CaptureMouse();
        Seek(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) Seek(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured) return;
        Seek(e);
        ReleaseMouseCapture();
    }

    private void Seek(MouseEventArgs e)
    {
        if (ActualWidth <= 0) return;
        SetCurrentValue(ScrubFractionProperty, Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1));
        e.Handled = true;
    }
}
