using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>대화 창을 소유 창이 있는 모니터의 작업 영역 안에 맞춘다. 셸 창과 모듈 창이 함께 쓴다.</summary>
public static class WindowWorkArea
{
    public static Rect MonitorPixels(nint windowHandle)
    {
        var area = Forms.Screen.FromHandle(windowHandle).WorkingArea;
        return new Rect(area.Left, area.Top, area.Width, area.Height);
    }

    public static Size LogicalSize(Rect pixelBounds, DpiScale dpi) =>
        new(pixelBounds.Width / dpi.DpiScaleX, pixelBounds.Height / dpi.DpiScaleY);

    private static Rect GetAvailablePixels(Window dialog, bool constrainWidth)
    {
        var owner = dialog.Owner;
        var ownerHandle = owner is null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle;
        var handle = ownerHandle != IntPtr.Zero ? ownerHandle : new WindowInteropHelper(dialog).Handle;
        var available = MonitorPixels(handle);
        if (owner is not { ActualWidth: > 0, ActualHeight: > 0 } ||
            PresentationSource.FromVisual(owner) is null)
            return available;

        var ownerBounds = new Rect(owner.PointToScreen(new Point()),
            owner.PointToScreen(new Point(owner.ActualWidth, owner.ActualHeight)));
        if (!constrainWidth) ownerBounds = new Rect(available.Left, ownerBounds.Top, available.Width, ownerBounds.Height);
        ownerBounds.Intersect(available);
        return ownerBounds.IsEmpty || ownerBounds.Width < 1 || ownerBounds.Height < 1 ? available : ownerBounds;
    }

    public static void Fit(Window dialog, Rect pixelBounds, bool constrainWidth = true)
    {
        var dpi = VisualTreeHelper.GetDpi(dialog);
        var available = LogicalSize(pixelBounds, dpi);
        if (constrainWidth) dialog.MaxWidth = available.Width;
        dialog.MaxHeight = available.Height;
        if (!dialog.IsLoaded || !double.IsFinite(dialog.Left) || !double.IsFinite(dialog.Top)) return;

        var origin = dialog.PointToScreen(new Point());
        double left = Math.Clamp(origin.X, pixelBounds.Left,
            Math.Max(pixelBounds.Left, pixelBounds.Right - dialog.ActualWidth * dpi.DpiScaleX));
        double top = Math.Clamp(origin.Y, pixelBounds.Top,
            Math.Max(pixelBounds.Top, pixelBounds.Bottom - dialog.ActualHeight * dpi.DpiScaleY));
        if (constrainWidth && Math.Abs(left - origin.X) > .5) dialog.Left += (left - origin.X) / dpi.DpiScaleX;
        if (Math.Abs(top - origin.Y) > .5) dialog.Top += (top - origin.Y) / dpi.DpiScaleY;
    }

    public static void Track(Window dialog, bool constrainWidth = true, Action? onFit = null)
    {
        void FitCurrentArea()
        {
            Fit(dialog, GetAvailablePixels(dialog, constrainWidth), constrainWidth);
            onFit?.Invoke();
        }
        void OwnerChanged(object? sender, EventArgs args) => FitCurrentArea();
        dialog.SourceInitialized += (_, _) =>
        {
            FitCurrentArea();
            if (dialog.Owner is not { } owner) return;
            owner.SizeChanged += OwnerChanged;
            owner.LocationChanged += OwnerChanged;
            dialog.Closed += (_, _) =>
            {
                owner.SizeChanged -= OwnerChanged;
                owner.LocationChanged -= OwnerChanged;
            };
        };
        dialog.ContentRendered += (_, _) => FitCurrentArea();
        dialog.SizeChanged += (_, _) =>
        {
            if (PresentationSource.FromVisual(dialog) is not null) FitCurrentArea();
        };
        dialog.DpiChanged += (_, _) => FitCurrentArea();
    }
}
