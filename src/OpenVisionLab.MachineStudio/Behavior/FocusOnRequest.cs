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

    private static void OnRequested(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not Control input || args.NewValue is not true) return;
        input.Dispatcher.InvokeAsync(() =>
        {
            if (!input.IsVisible || !input.IsEnabled || !GetRequested(input)) return;
            input.BringIntoView();
            Keyboard.Focus(input);
            if (input is TextBox text) text.SelectAll();
        }, DispatcherPriority.Loaded);
    }
}
