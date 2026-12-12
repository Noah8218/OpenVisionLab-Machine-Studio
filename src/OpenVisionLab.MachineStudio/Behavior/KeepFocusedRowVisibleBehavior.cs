using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Xaml.Behaviors;

namespace OpenVisionLab.MachineStudio.Behavior;

/// <summary>Includes the field caption when the form brings a keyboard focus target into view.</summary>
public sealed class KeepFocusedRowVisibleBehavior : Behavior<ScrollViewer>
{
    protected override void OnAttached()
    {
        AssociatedObject.GotKeyboardFocus += OnKeyboardFocus;
        AssociatedObject.SizeChanged += OnViewportSizeChanged;
    }

    protected override void OnDetaching()
    {
        AssociatedObject.GotKeyboardFocus -= OnKeyboardFocus;
        AssociatedObject.SizeChanged -= OnViewportSizeChanged;
    }

    private void OnKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => QueueReveal();

    private void OnViewportSizeChanged(object sender, SizeChangedEventArgs e) => QueueReveal();

    private void QueueReveal()
    {
        if (!AssociatedObject.IsKeyboardFocusWithin) return;
        // WPF brings the control into view on focus. Reveal the caption after that request.
        AssociatedObject.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RevealFocusedRow);
    }

    private void RevealFocusedRow()
    {
        if (AssociatedObject?.Content is not FrameworkElement content ||
            Keyboard.FocusedElement is not FrameworkElement { IsVisible: true } field ||
            !content.IsAncestorOf(field))
            return;

        var bounds = field.TransformToAncestor(content).TransformBounds(new Rect(field.RenderSize));
        var caption = AutomationProperties.GetLabeledBy(field) ?? PrecedingCaption(field);
        if (caption is { IsVisible: true } && content.IsAncestorOf(caption))
            bounds.Union(caption.TransformToAncestor(content).TransformBounds(new Rect(caption.RenderSize)));

        double top = Math.Max(0, bounds.Top - 4);
        double bottom = Math.Min(content.ActualHeight, bounds.Bottom + 4);
        if (bottom - top > AssociatedObject.ViewportHeight) return;
        content.BringIntoView(new Rect(bounds.Left, top, bounds.Width, bottom - top));
    }

    private static FrameworkElement? PrecedingCaption(FrameworkElement field)
    {
        if (field.Parent is not Panel panel) return null;
        for (int index = panel.Children.IndexOf(field) - 1; index >= 0; index--)
        {
            var preceding = panel.Children[index];
            if (!preceding.IsVisible) continue;
            return preceding is TextBlock or Label ? (FrameworkElement)preceding : null;
        }
        return null;
    }
}
