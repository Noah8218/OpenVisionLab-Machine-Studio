using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>Keeps an interactive popup aligned with its placement target while it is open.</summary>
public static class OvlAnchoredPopup
{
    public static void Attach(Popup popup, FrameworkElement? focusTarget = null, bool restoreFocusOnClose = false)
    {
        var tracking = new Tracking(popup, focusTarget, restoreFocusOnClose);
        popup.Opened += tracking.OnOpened;
        popup.Closed += tracking.OnClosed;
    }

    private sealed class Tracking(Popup popup, FrameworkElement? focusTarget, bool restoreFocusOnClose)
    {
        private FrameworkElement? _target;
        private Window? _window;
        private Rect _lastBounds = Rect.Empty;
        private DispatcherOperation? _pendingClose;
        private bool _closedByEscape;

        private FrameworkElement? FocusTarget => focusTarget ?? _target;

        public void OnOpened(object? sender, EventArgs e)
        {
            _target = popup.PlacementTarget as FrameworkElement;
            if (_target is not null)
            {
                _target.LayoutUpdated += OnGeometryChanged;
                _target.IsVisibleChanged += OnVisibilityChanged;
                _target.Unloaded += OnGeometryChanged;
                _window = Window.GetWindow(_target);
            }

            if (_window is not null)
            {
                _window.LocationChanged += OnGeometryChanged;
                _window.StateChanged += OnGeometryChanged;
            }

            if (FocusTarget is { } button) button.PreviewKeyDown += OnPreviewKeyDown;
            if (popup.Child is { } child)
            {
                child.PreviewKeyDown += OnPreviewKeyDown;
                child.Focus();
            }

            OnGeometryChanged(sender, e);
        }

        public void OnClosed(object? sender, EventArgs e)
        {
            var button = FocusTarget;
            if (button is not null) button.PreviewKeyDown -= OnPreviewKeyDown;
            if (popup.Child is { } child) child.PreviewKeyDown -= OnPreviewKeyDown;
            if (_target is not null)
            {
                _target.LayoutUpdated -= OnGeometryChanged;
                _target.IsVisibleChanged -= OnVisibilityChanged;
                _target.Unloaded -= OnGeometryChanged;
            }

            if (_window is not null)
            {
                _window.LocationChanged -= OnGeometryChanged;
                _window.StateChanged -= OnGeometryChanged;
            }

            _pendingClose?.Abort();
            _pendingClose = null;
            _target = null;
            _window = null;
            _lastBounds = Rect.Empty;

            bool restoreFocus = restoreFocusOnClose || _closedByEscape;
            _closedByEscape = false;
            if (restoreFocus && button is { IsLoaded: true, IsVisible: true, IsEnabled: true }) button.Focus();
        }

        private bool HasVisibleTarget() => _target is { IsVisible: true, IsLoaded: true } target
            && _window is { WindowState: not WindowState.Minimized }
            && PresentationSource.FromVisual(target) is not null;

        private void OnGeometryChanged(object? sender, EventArgs e)
        {
            if (!popup.IsOpen) return;
            if (!HasVisibleTarget())
            {
                // Closing changes the visual tree, so let visibility and unload notifications finish first.
                _pendingClose ??= popup.Dispatcher.InvokeAsync(() =>
                {
                    _pendingClose = null;
                    if (popup.IsOpen && !HasVisibleTarget()) popup.SetCurrentValue(Popup.IsOpenProperty, false);
                }, DispatcherPriority.Loaded);
                return;
            }

            var target = _target!;
            var bounds = new Rect(target.PointToScreen(new Point()), target.PointToScreen(new Point(target.ActualWidth, target.ActualHeight)));
            if (bounds == _lastBounds) return;
            _lastBounds = bounds;

            // Updating an offset makes WPF recalculate placement in the existing popup window.
            var offset = popup.HorizontalOffset;
            popup.SetCurrentValue(Popup.HorizontalOffsetProperty, offset + 1);
            popup.SetCurrentValue(Popup.HorizontalOffsetProperty, offset);
        }

        private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => OnGeometryChanged(sender, EventArgs.Empty);

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!popup.IsOpen || e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None) return;
            _closedByEscape = true;
            e.Handled = true;
            popup.SetCurrentValue(Popup.IsOpenProperty, false);
        }
    }
}
