using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Gallery;

internal sealed record ListBoxSelectionChange(string[] Items, string[] AddedItems);

/// <summary>Bridges WPF's read-only SelectedItems property to a selection binding and command.</summary>
public static class ListBoxSelection
{
    public static readonly DependencyProperty ItemsProperty = DependencyProperty.RegisterAttached(
        "Items", typeof(IReadOnlyList<string>), typeof(ListBoxSelection), new PropertyMetadata(null, OnItemsChanged));

    public static readonly DependencyProperty ChangeCommandProperty = DependencyProperty.RegisterAttached(
        "ChangeCommand", typeof(ICommand), typeof(ListBoxSelection), new PropertyMetadata(null, OnChangeCommandChanged));

    private static readonly DependencyProperty IsUpdatingProperty = DependencyProperty.RegisterAttached(
        "IsUpdating", typeof(bool), typeof(ListBoxSelection), new PropertyMetadata(false));

    public static IReadOnlyList<string>? GetItems(DependencyObject target) => (IReadOnlyList<string>?)target.GetValue(ItemsProperty);
    public static void SetItems(DependencyObject target, IReadOnlyList<string>? value) => target.SetValue(ItemsProperty, value);
    public static ICommand? GetChangeCommand(DependencyObject target) => (ICommand?)target.GetValue(ChangeCommandProperty);
    public static void SetChangeCommand(DependencyObject target, ICommand? value) => target.SetValue(ChangeCommandProperty, value);

    private static void OnItemsChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is ListBox list && list.IsLoaded) Synchronize(list);
    }

    private static void OnChangeCommandChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is not ListBox list) return;
        if (e.OldValue is ICommand)
        {
            list.Loaded -= OnLoaded;
            list.SelectionChanged -= OnSelectionChanged;
        }
        if (e.NewValue is ICommand)
        {
            list.Loaded += OnLoaded;
            list.SelectionChanged += OnSelectionChanged;
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs e) => Synchronize((ListBox)sender);

    private static void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var list = (ListBox)sender;
        if (!list.IsLoaded || !ReferenceEquals(e.OriginalSource, list) || (bool)list.GetValue(IsUpdatingProperty)) return;
        var selection = new ListBoxSelectionChange(list.SelectedItems.OfType<string>().ToArray(), e.AddedItems.OfType<string>().ToArray());
        if (GetChangeCommand(list) is { } command && command.CanExecute(selection)) command.Execute(selection);
        Synchronize(list);
    }

    private static void Synchronize(ListBox list)
    {
        if (GetItems(list) is not { } items) return;
        list.SetValue(IsUpdatingProperty, true);
        try
        {
            foreach (var item in list.SelectedItems.OfType<string>().Where(item => !items.Contains(item)).ToArray())
                list.SelectedItems.Remove(item);
            foreach (var item in items)
            {
                if (list.Items.Contains(item) && !list.SelectedItems.Contains(item)) list.SelectedItems.Add(item);
            }
        }
        finally
        {
            list.ClearValue(IsUpdatingProperty);
        }
    }
}
