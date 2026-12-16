using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.Xaml.Behaviors;

namespace OpenVisionLab.MachineStudio.Behavior;

/// <summary>Keep the same help available on hover, keyboard focus and explicit activation.</summary>
public sealed class ContextHelpBehavior : Behavior<ButtonBase>
{
    private static readonly DependencyProperty ActiveProperty = DependencyProperty.RegisterAttached(
        "Active", typeof(ContextHelpBehavior), typeof(ContextHelpBehavior));
    private Window? _owner;

    internal static bool Dismiss(Window window)
    {
        if (window.GetValue(ActiveProperty) is not ContextHelpBehavior active) return false;
        active.Close();
        return true;
    }

    protected override void OnAttached()
    {
        base.OnAttached();
        AssociatedObject.MouseEnter += Show;
        AssociatedObject.GotKeyboardFocus += Show;
        AssociatedObject.Click += Show;
        AssociatedObject.LostKeyboardFocus += Hide;
        AssociatedObject.MouseLeave += OnLeave;
        AssociatedObject.Unloaded += Hide;
        AssociatedObject.IsVisibleChanged += OnVisibilityChanged;
    }

    protected override void OnDetaching()
    {
        Close();
        AssociatedObject.MouseEnter -= Show;
        AssociatedObject.GotKeyboardFocus -= Show;
        AssociatedObject.Click -= Show;
        AssociatedObject.LostKeyboardFocus -= Hide;
        AssociatedObject.MouseLeave -= OnLeave;
        AssociatedObject.Unloaded -= Hide;
        AssociatedObject.IsVisibleChanged -= OnVisibilityChanged;
        base.OnDetaching();
    }

    private void Show(object sender, RoutedEventArgs e)
    {
        if (!AssociatedObject.IsVisible || AssociatedObject.ToolTip is not ToolTip tip || tip.IsOpen) return;
        _owner = Window.GetWindow(AssociatedObject);
        if (_owner is not null)
        {
            Dismiss(_owner);
            _owner.SetValue(ActiveProperty, this);
            _owner.Deactivated += Hide;
            _owner.PreviewKeyDown += OnOwnerKeyDown;
        }
        tip.PlacementTarget = AssociatedObject;
        tip.IsOpen = true;
    }

    private void OnOwnerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.Handled) return;
        Close();
        e.Handled = true;
    }

    private void OnLeave(object sender, MouseEventArgs e)
    {
        if (!AssociatedObject.IsKeyboardFocusWithin) Close();
    }

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!AssociatedObject.IsVisible) Close();
    }

    private void Hide(object? sender, EventArgs e) => Close();

    private void Close()
    {
        if (_owner is not null)
        {
            _owner.ClearValue(ActiveProperty);
            _owner.Deactivated -= Hide;
            _owner.PreviewKeyDown -= OnOwnerKeyDown;
            _owner = null;
        }
        if (AssociatedObject.ToolTip is ToolTip tip) tip.IsOpen = false;
    }
}
