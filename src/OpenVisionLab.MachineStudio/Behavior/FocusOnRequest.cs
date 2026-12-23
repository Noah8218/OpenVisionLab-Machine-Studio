using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace OpenVisionLab.MachineStudio.Behavior;

/// <summary>Move keyboard focus to the requested editor after its containing list has updated.</summary>
public static class FocusOnRequest
{
    public static readonly DependencyProperty RequestedProperty = DependencyProperty.RegisterAttached(
        "Requested", typeof(bool), typeof(FocusOnRequest), new PropertyMetadata(false, OnRequested));

    public static bool GetRequested(DependencyObject element) => (bool)element.GetValue(RequestedProperty);
    public static void SetRequested(DependencyObject element, bool value) => element.SetValue(RequestedProperty, value);

    public static readonly DependencyProperty TargetProperty = DependencyProperty.RegisterAttached(
        "Target", typeof(Control), typeof(FocusOnRequest), new PropertyMetadata(null, OnTargetChanged));

    public static Control? GetTarget(Button button) => (Control?)button.GetValue(TargetProperty);
    public static void SetTarget(Button button, Control? target) => button.SetValue(TargetProperty, target);

    private static void OnTargetChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not Button button) return;
        button.Click -= FocusTarget;
        if (args.NewValue is Control) button.Click += FocusTarget;
    }

    private static void FocusTarget(object sender, RoutedEventArgs args)
    {
        if (sender is Button button && GetTarget(button) is { IsVisible: true, IsEnabled: true } target)
            FocusInput(target);
    }

    private static void FocusInput(Control input)
    {
        input.BringIntoView();
        Keyboard.Focus(input);
        if (input is TextBox text && text.IsKeyboardFocused) text.SelectAll();
    }

    private static void OnRequested(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not Control input || args.NewValue is not true) return;
        input.Dispatcher.InvokeAsync(() =>
        {
            if (!input.IsVisible || !input.IsEnabled || !GetRequested(input)) return;
            FocusInput(input);
        }, DispatcherPriority.Loaded);
    }
}
