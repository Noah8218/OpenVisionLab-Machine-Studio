using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>대화 창을 소유 창이 있는 모니터의 작업 영역 안에 맞춘다. 셸 창과 모듈 창이 함께 쓴다.</summary>
public static class WindowWorkArea
{
    private const uint KeepSize = 0x0001, KeepZOrder = 0x0004, DoNotActivate = 0x0010;

    public static Rect MonitorPixels(nint windowHandle)
    {
        var area = Forms.Screen.FromHandle(windowHandle).WorkingArea;
        return new Rect(area.Left, area.Top, area.Width, area.Height);
    }

    public static Size LogicalSize(Rect pixelBounds, DpiScale dpi) =>
        new(pixelBounds.Width / dpi.DpiScaleX, pixelBounds.Height / dpi.DpiScaleY);

    public static Point ClampOrigin(Point origin, Size pixelSize, Rect area) => new(
        Math.Clamp(origin.X, area.Left, Math.Max(area.Left, area.Right - pixelSize.Width)),
        Math.Clamp(origin.Y, area.Top, Math.Max(area.Top, area.Bottom - pixelSize.Height)));

    public static void CenterOnOwnerAfterLayout(Window dialog)
    {
        if (dialog.WindowStartupLocation != WindowStartupLocation.CenterOwner || dialog.Owner is null) return;

        dialog.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!dialog.IsVisible || dialog.WindowState != WindowState.Normal ||
                dialog.WindowStartupLocation != WindowStartupLocation.CenterOwner ||
                dialog.Owner is not { IsVisible: true, WindowState: not WindowState.Minimized } owner) return;

            var ownerHandle = new WindowInteropHelper(owner).Handle;
            var dialogHandle = new WindowInteropHelper(dialog).Handle;
            if (ownerHandle == IntPtr.Zero || dialogHandle == IntPtr.Zero || !GetWindowRect(ownerHandle, out var ownerRect)) return;

            var workArea = MonitorPixels(ownerHandle);
            var available = LogicalSize(workArea, VisualTreeHelper.GetDpi(owner));
            if (dialog.ActualWidth > available.Width)
            {
                dialog.MinWidth = Math.Min(dialog.MinWidth, available.Width);
                dialog.MaxWidth = Math.Min(dialog.MaxWidth, available.Width);
            }
            if (dialog.ActualHeight > available.Height)
            {
                dialog.MinHeight = Math.Min(dialog.MinHeight, available.Height);
                dialog.MaxHeight = Math.Min(dialog.MaxHeight, available.Height);
            }
            dialog.UpdateLayout();
            if (!GetWindowRect(dialogHandle, out var dialogRect)) return;

            // Use actual window bounds, including when the owner is maximized. Both origins are desktop pixels.
            double width = dialogRect.Right - dialogRect.Left;
            double height = dialogRect.Bottom - dialogRect.Top;
            double left = ownerRect.Left + (ownerRect.Right - ownerRect.Left - width) / 2;
            double top = ownerRect.Top + (ownerRect.Bottom - ownerRect.Top - height) / 2;
            var position = ClampOrigin(new Point(left, top), new Size(width, height), workArea);
            int x = (int)Math.Round(position.X);
            int y = (int)Math.Round(position.Y);
            if (x != dialogRect.Left || y != dialogRect.Top)
                SetWindowPos(dialogHandle, IntPtr.Zero, x, y, 0, 0, KeepSize | KeepZOrder | DoNotActivate);
        });
    }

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
        var size = new Size(dialog.ActualWidth * dpi.DpiScaleX, dialog.ActualHeight * dpi.DpiScaleY);
        var position = ClampOrigin(origin, size, pixelBounds);
        if (constrainWidth && Math.Abs(position.X - origin.X) > .5) dialog.Left += (position.X - origin.X) / dpi.DpiScaleX;
        if (Math.Abs(position.Y - origin.Y) > .5) dialog.Top += (position.Y - origin.Y) / dpi.DpiScaleY;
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
        dialog.DpiChanged += (_, _) => dialog.Dispatcher.InvokeAsync(() =>
        {
            if (dialog.IsLoaded && PresentationSource.FromVisual(dialog) is not null) FitCurrentArea();
        }, DispatcherPriority.Loaded);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRect bounds);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
