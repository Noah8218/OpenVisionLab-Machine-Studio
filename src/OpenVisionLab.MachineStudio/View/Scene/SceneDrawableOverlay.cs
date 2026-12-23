using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>Keeps the simulation's WPF viewport and HUD together above its native drawable.</summary>
internal sealed class SceneDrawableOverlay
{
    private static readonly DependencyPropertyDescriptor SimulationStyle = DependencyPropertyDescriptor.FromProperty(
        MachineScene3DViewport.UsesSimulationSelectionStyleProperty, typeof(MachineScene3DViewport));
    private readonly Grid _anchor, _content;
    private readonly Border _background;
    private readonly MachineScene3DViewport _viewport;
    private readonly int _index;
    private readonly int _backgroundIndex;
    private Popup? _popup;
    private Canvas? _drawableLayer;
    private SceneNativeDrawable? _drawable;
    private Window? _owner;
    private DispatcherOperation? _pending;
    private bool _nativeFailed;

    public SceneDrawableOverlay(Grid content, Border background, MachineScene3DViewport viewport)
    {
        _anchor = (Grid)content.Parent;
        _content = content;
        _background = background;
        _viewport = viewport;
        _index = _anchor.Children.IndexOf(content);
        _backgroundIndex = _content.Children.IndexOf(background);
        _anchor.Loaded += OnLoaded;
        _anchor.Unloaded += OnUnloaded;
        _anchor.IsVisibleChanged += (_, args) =>
        {
            if (args.NewValue is true) QueueUpdate();
            else Close();
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _anchor.LayoutUpdated += OnLayoutUpdated;
        SimulationStyle.AddValueChanged(_viewport, OnModeChanged);
        _viewport.NativeDrawableFailed += OnNativeDrawableFailed;
        _owner = Window.GetWindow(_anchor);
        if (_owner is not null)
        {
            _owner.LocationChanged += OnLayoutUpdated;
            _owner.StateChanged += OnModeChanged;
        }
        QueueUpdate();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _pending?.Abort();
        _pending = null;
        _anchor.LayoutUpdated -= OnLayoutUpdated;
        SimulationStyle.RemoveValueChanged(_viewport, OnModeChanged);
        _viewport.NativeDrawableFailed -= OnNativeDrawableFailed;
        if (_owner is not null)
        {
            _owner.LocationChanged -= OnLayoutUpdated;
            _owner.StateChanged -= OnModeChanged;
        }
        Close();
        _owner = null;
    }

    private void OnModeChanged(object? sender, EventArgs args)
    {
        if (ReferenceEquals(sender, _owner) && _owner?.WindowState == WindowState.Minimized) Close();
        else QueueUpdate();
    }

    private void OnNativeDrawableFailed(object? sender, EventArgs args)
    {
        _nativeFailed = true;
        QueueUpdate();
    }

    private void QueueUpdate()
    {
        if (!_anchor.IsLoaded || _pending is not null) return;
        _pending = _anchor.Dispatcher.InvokeAsync(() =>
        {
            _pending = null;
            bool enabled = !_nativeFailed && _anchor.IsVisible && _owner?.WindowState != WindowState.Minimized
                && _viewport.UsesSimulationSelectionStyle;
            if (enabled && _popup is null && _anchor.ActualWidth > 2 && _anchor.ActualHeight > 2) Open();
            else if (!enabled) Close();
        }, DispatcherPriority.Loaded);
    }

    private void Open()
    {
        _drawable = new SceneNativeDrawable();
        _drawableLayer = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        _drawableLayer.Children.Add(_drawable);
        _popup = new Popup { AllowsTransparency = true, StaysOpen = true, Placement = PlacementMode.Relative,
            PlacementTarget = _anchor, PopupAnimation = PopupAnimation.None };
        _popup.SetBinding(FrameworkElement.DataContextProperty, new Binding(nameof(FrameworkElement.DataContext)) { Source = _anchor });
        _popup.Opened += OnPopupOpened;
        _anchor.Children.Remove(_content);
        _anchor.Children.Insert(_index, _drawableLayer);
        // The 2D backdrop owns the opaque scene gradient. Keep it out of the overlay.
        _content.Children.Remove(_background);
        _content.Background = Brushes.Transparent;
        // A resized popup root can still have its previous arrange size for a layout pass.
        // Anchor the fixed-size layer at the origin instead of centering it in the old slot.
        _content.HorizontalAlignment = HorizontalAlignment.Left;
        _content.VerticalAlignment = VerticalAlignment.Top;
        _content.Width = _anchor.ActualWidth;
        _content.Height = _anchor.ActualHeight;
        for (DependencyObject? element = _anchor; element is not null; element = LogicalTreeHelper.GetParent(element))
        {
            if (NameScope.GetNameScope(element) is not { } names) continue;
            NameScope.SetNameScope(_popup, names);
            break;
        }
        _viewport.SetNativeDrawable(_drawable);
        _popup.Child = _content;
        _popup.IsOpen = true;
    }

    private void OnPopupOpened(object? sender, EventArgs args)
    {
        if (_owner is null || PresentationSource.FromVisual(_content) is not HwndSource source) return;
        var ownerHandle = new WindowInteropHelper(_owner).Handle;
        // An owned scene layer must stay with the shell in the normal desktop z-order.
        if (GetWindow(source.Handle, 4) != ownerHandle)
            SetWindowLongPtrW(source.Handle, -8, ownerHandle);
        source.SizeToContent = SizeToContent.Manual;
        UpdateContentScale(source);
        PositionPopup(source, demote: true);
    }

    private void OnLayoutUpdated(object? sender, EventArgs args)
    {
        if (_popup?.IsOpen != true || _drawable is null)
        {
            if (_viewport.UsesSimulationSelectionStyle && !_nativeFailed) QueueUpdate();
            return;
        }
        if (_content.Width != _anchor.ActualWidth) _content.Width = _anchor.ActualWidth;
        if (_content.Height != _anchor.ActualHeight) _content.Height = _anchor.ActualHeight;
        if (PresentationSource.FromVisual(_content) is not HwndSource source) return;
        UpdateContentScale(source);
        PositionPopup(source, demote: false);
        if (!_viewport.IsVisible || _viewport.ActualWidth <= 0 || _viewport.ActualHeight <= 0) return;
        // The content keeps the anchor's DIP geometry. Inter-window screen transforms
        // would include the popup transform a second time when the shell is scaled.
        var bounds = _viewport.TransformToVisual(_content).TransformBounds(new Rect(_viewport.RenderSize));
        Canvas.SetLeft(_drawable, bounds.X);
        Canvas.SetTop(_drawable, bounds.Y);
        _drawable.Width = bounds.Width;
        _drawable.Height = bounds.Height;
    }

    private void UpdateContentScale(HwndSource popup)
    {
        if (PresentationSource.FromVisual(_anchor) is not HwndSource shell || shell.RootVisual is not Visual shellRoot
            || popup.RootVisual is not FrameworkElement popupRoot) return;

        // WPF and ShellScale can update the detached root's scaling independently of the shell.
        // Match the physical size of a scene DIP using the residual scale on the content.
        var toRoot = _anchor.TransformToVisual(shellRoot);
        var origin = toRoot.Transform(new Point());
        var toShellPixels = shell.CompositionTarget.TransformToDevice;
        var toPopupPixels = popupRoot.LayoutTransform.Value * popup.CompositionTarget.TransformToDevice;
        var scaleX = toShellPixels.Transform(toRoot.Transform(new Point(1, 0)) - origin).Length / toPopupPixels.M11;
        var scaleY = toShellPixels.Transform(toRoot.Transform(new Point(0, 1)) - origin).Length / toPopupPixels.M22;
        var current = _content.LayoutTransform.Value;
        if (Math.Abs(scaleX - current.M11) > 0.0001 || Math.Abs(scaleY - current.M22) > 0.0001)
            _content.LayoutTransform = new ScaleTransform(scaleX, scaleY);
    }

    private void PositionPopup(HwndSource source, bool demote)
    {
        var origin = _anchor.PointToScreen(new Point());
        var end = _anchor.PointToScreen(new Point(_anchor.ActualWidth, _anchor.ActualHeight));
        var bounds = new NativeRect((int)Math.Round(origin.X), (int)Math.Round(origin.Y), (int)Math.Round(end.X), (int)Math.Round(end.Y));
        // Popup may resize or reposition its HWND after WPF lays out a new root scale.
        if (!demote && GetWindowRect(source.Handle, out var current) && current == bounds) return;
        const uint flags = 0x0010 | 0x0200;
        SetWindowPos(source.Handle, demote ? -2 : 0, bounds.Left, bounds.Top, bounds.Right - bounds.Left,
            bounds.Bottom - bounds.Top, flags | (demote ? 0u : 0x0004u));
    }

    private void Close()
    {
        if (_popup is not { } popup) return;
        _popup = null;
        popup.Opened -= OnPopupOpened;
        popup.IsOpen = false;
        popup.Child = null;
        _viewport.SetNativeDrawable(null);
        _anchor.Children.Remove(_drawableLayer);
        _drawable?.Dispose();
        _drawable = null;
        _drawableLayer = null;
        _content.ClearValue(FrameworkElement.HorizontalAlignmentProperty);
        _content.ClearValue(FrameworkElement.VerticalAlignmentProperty);
        _content.ClearValue(FrameworkElement.WidthProperty);
        _content.ClearValue(FrameworkElement.HeightProperty);
        _content.ClearValue(FrameworkElement.LayoutTransformProperty);
        _content.ClearValue(Panel.BackgroundProperty);
        _content.Children.Insert(_backgroundIndex, _background);
        _anchor.Children.Insert(_index, _content);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeRect(int Left, int Top, int Right, int Bottom);

    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool GetWindowRect(nint window, out NativeRect bounds);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint SetWindowLongPtrW(nint window, int index, nint value);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
