using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Xaml.Behaviors;

namespace OpenVisionLab.MachineStudio.Behavior;

public sealed class ListBoxScrollIntoViewBehavior : Behavior<ListBox>
{
    public static readonly DependencyProperty RefreshKeyProperty = DependencyProperty.Register(
        nameof(RefreshKey), typeof(object), typeof(ListBoxScrollIntoViewBehavior), new PropertyMetadata(null, OnRefreshKeyChanged));

    /// <summary>선택은 그대로인데 주변 화면이 다시 배치될 때 선택한 행을 다시 보이게 한다.</summary>
    public object? RefreshKey
    {
        get => GetValue(RefreshKeyProperty);
        set => SetValue(RefreshKeyProperty, value);
    }

    private static void OnRefreshKeyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var behavior = (ListBoxScrollIntoViewBehavior)sender;
        if (behavior.AssociatedObject is not { IsVisible: true, SelectedItem: { } item } list) return;
        list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (behavior.AssociatedObject == list && list.IsVisible && ReferenceEquals(list.SelectedItem, item))
                list.ScrollIntoView(item);
        });
    }

    protected override void OnAttached()
    {
        base.OnAttached();
        AssociatedObject.SelectionChanged += OnSelectionChanged;
    }

    protected override void OnDetaching()
    {
        AssociatedObject.SelectionChanged -= OnSelectionChanged;
        base.OnDetaching();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count == 0 || sender is not ListBox listBox)
        {
            return;
        }

        var item = e.AddedItems[0];
        if (AssociatedObject.Dispatcher is { } dispatcher)
        {
            dispatcher.BeginInvoke(() =>
            {
                listBox.UpdateLayout();
                listBox.ScrollIntoView(item);
            }, DispatcherPriority.Loaded);
        }
    }
}

