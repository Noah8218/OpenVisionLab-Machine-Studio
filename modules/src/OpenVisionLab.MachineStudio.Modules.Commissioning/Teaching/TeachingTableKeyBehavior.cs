using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning.Teaching;

/// <summary>
/// 역할: 위치 티칭 표(시안 teachingInspector)의 키 입력. 이름 칸 Enter → 같은 행 위치 칸, 위치 칸 Enter → 다음 행 이름 칸,
/// 마지막 행에서 [연속 입력]이 켜져 있으면 새 행을 만들어 그 이름 칸으로 간다. Esc는 칸에 들어올 때의 글로 되돌린다.
/// 행 선택 단추(RadioButton, SetsTarget)를 누르면 그 행의 값을 축 목표 칸(같은 셸의 축 시운전 화면 모델)에 넣는다. 축은 움직이지 않는다.
/// 상태: 칸에 들어올 때의 글만 TextBox.Tag가 아닌 별도 attached 값으로 보관한다.
/// </summary>
public static class TeachingTableKeyBehavior
{
    /// <summary>"name" 또는 "value". 설정된 TextBox만 키를 처리한다.</summary>
    public static readonly DependencyProperty FieldProperty =
        DependencyProperty.RegisterAttached("Field", typeof(string), typeof(TeachingTableKeyBehavior), new PropertyMetadata(null, OnFieldChanged));
    /// <summary>행 선택 RadioButton에 붙인다. 참이면 누를 때 행 값을 축 목표 칸에 넣는다.</summary>
    public static readonly DependencyProperty SetsTargetProperty =
        DependencyProperty.RegisterAttached("SetsTarget", typeof(bool), typeof(TeachingTableKeyBehavior), new PropertyMetadata(false, OnSetsTargetChanged));
    public static readonly DependencyProperty RowErrorProperty = DependencyProperty.RegisterAttached(
        "RowError", typeof(string), typeof(TeachingTableKeyBehavior), new PropertyMetadata(string.Empty, OnRowErrorChanged));

    public static string GetRowError(DependencyObject element) => (string)element.GetValue(RowErrorProperty);
    public static void SetRowError(DependencyObject element, string value) => element.SetValue(RowErrorProperty, value);

    private static void OnRowErrorChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not FrameworkElement row || args.NewValue is not string { Length: > 0 }) return;
        row.Dispatcher.InvokeAsync(() =>
        {
            if (row.IsVisible && !string.IsNullOrEmpty(GetRowError(row))) row.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private static readonly DependencyProperty EntryTextProperty =
        DependencyProperty.RegisterAttached("EntryText", typeof(string), typeof(TeachingTableKeyBehavior), new PropertyMetadata(null));

    public static string? GetField(DependencyObject element) => (string?)element.GetValue(FieldProperty);
    public static void SetField(DependencyObject element, string? value) => element.SetValue(FieldProperty, value);
    public static bool GetSetsTarget(DependencyObject element) => (bool)element.GetValue(SetsTargetProperty);
    public static void SetSetsTarget(DependencyObject element, bool value) => element.SetValue(SetsTargetProperty, value);

    public static readonly DependencyProperty ReviewCommandProperty = DependencyProperty.RegisterAttached(
        "ReviewCommand", typeof(ICommand), typeof(TeachingTableKeyBehavior), new PropertyMetadata(null, OnReviewChanged));

    public static ICommand? GetReviewCommand(DependencyObject element) => (ICommand?)element.GetValue(ReviewCommandProperty);
    public static void SetReviewCommand(DependencyObject element, ICommand? value) => element.SetValue(ReviewCommandProperty, value);

    private static void OnReviewChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement row) return;
        row.PreviewKeyDown -= ApplyReview;
        if (e.NewValue is not ICommand command) return;
        row.PreviewKeyDown += ApplyReview;
        row.Dispatcher.InvokeAsync(() =>
        {
            if (row.IsVisible && ReferenceEquals(GetReviewCommand(row), command)) row.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    // A focused button handles Enter before a parent KeyBinding can see it.
    private static void ApplyReview(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control ||
            sender is not FrameworkElement row || GetReviewCommand(row) is not { } command) return;
        e.Handled = true;
        if (!e.IsRepeat && command.CanExecute(null)) command.Execute(null);
    }

    private static void OnFieldChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box) return;
        box.PreviewKeyDown -= OnPreviewKeyDown; box.GotKeyboardFocus -= OnGotFocus;
        box.Loaded -= OnNameLoaded;
        if (e.NewValue is "name") box.Loaded += OnNameLoaded;
        if (e.NewValue is string) { box.PreviewKeyDown += OnPreviewKeyDown; box.GotKeyboardFocus += OnGotFocus; }
    }

    private static void OnNameLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: AxisTeachingRow { FocusNameOnLoad: true } row } box) return;
        row.FocusNameOnLoad = false;
        if (box.IsVisible && box.IsEnabled && !box.IsReadOnly) box.Focus();
    }

    private static void OnSetsTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ToggleButton button) return;
        button.Checked -= OnRowChecked;
        if (e.NewValue is true) button.Checked += OnRowChecked;
    }

    private static void OnRowChecked(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { DataContext: AxisTeachingRow row } button && FindTable(button)?.DataContext is AxisTeachingTableViewModel table)
            table.UseAsAxisTarget(row);
    }

    private static void OnGotFocus(object sender, KeyboardFocusChangedEventArgs e) { if (sender is TextBox box) box.SetValue(EntryTextProperty, box.Text); }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is TextBox { DataContext: AxisTeachingTableViewModel { HasSearchText: true } search } &&
            e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            search.ClearSearchCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (sender is not TextBox { DataContext: AxisTeachingRow row } box || FindTable(box) is not { } host || host.DataContext is not AxisTeachingTableViewModel table) return;
        if (e.Key == Key.Escape && box.GetValue(EntryTextProperty) is string entry)
        {
            box.Text = entry; box.SelectAll(); e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter || Keyboard.Modifiers == ModifierKeys.Control) return;
        e.Handled = true;
        if (GetField(box) == "name") { Focus(host, row, "value"); return; }
        var rows = table.PageRows; var index = rows.ToList().IndexOf(row);
        if (index >= 0 && index < rows.Count - 1) { Focus(host, rows[index + 1], "name"); return; }
        // 쪽의 마지막 행: 다음 쪽이 있으면 넘기고, 연속 입력이면 새 행을 만든다.
        var all = table.Rows; var at = all.IndexOf(row);
        if (at >= 0 && at < all.Count - 1 && table.NextPageCommand.CanExecute(null)) { table.NextPageCommand.Execute(null); Focus(host, all[at + 1], "name"); return; }
        if (table.IsContinuousEntry && table.AddRow() is { } added) Focus(host, added, "name");
    }

    private static ItemsControl? FindTable(DependencyObject start)
    {
        for (var node = VisualTreeHelper.GetParent(start); node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is ItemsControl { DataContext: AxisTeachingTableViewModel } items) return items;
        return null;
    }

    // 새 행 · 다른 쪽의 칸은 다음 배치 뒤에야 생기므로 Loaded 우선순위로 미룬다.
    private static void Focus(ItemsControl host, AxisTeachingRow row, string field) =>
        host.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            var target = Descendants(host).OfType<TextBox>().FirstOrDefault(box => ReferenceEquals(box.DataContext, row) && GetField(box) == field);
            if (target is null) return;
            target.Focus(); target.SelectAll();
        }));

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
}
