using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>Lets a custom title area move its containing window with the left mouse button.</summary>
public static class OvlDialogTitleDrag
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(OvlDialogTitleDrag), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not UIElement titleArea) return;
        if ((bool)args.NewValue) titleArea.MouseLeftButtonDown += OnMouseLeftButtonDown;
        else titleArea.MouseLeftButtonDown -= OnMouseLeftButtonDown;
    }

    private static void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs args) =>
        ResolveDragWindow((UIElement)sender, args.ButtonState, args.OriginalSource)?.DragMove();

    internal static Window? ResolveDragWindow(UIElement titleArea, MouseButtonState state, object originalSource) =>
        state == MouseButtonState.Pressed && originalSource is not ButtonBase ? Window.GetWindow(titleArea) : null;
}
