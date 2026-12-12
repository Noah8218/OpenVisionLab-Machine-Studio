using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 목록 · 트리 줄 안의 행 동작(▷ 실행, [⋯] 더보기 등)을 줄에 마우스를 올렸거나, 줄을 골랐거나, 키보드 초점이 줄 안에 있을 때만 보이게 하는 첨부 속성.
///   시안 C의 `.row .act { opacity: 0 }` · `.row:hover .act, .row.sel .act { opacity: 1 }`이고, 키보드로 줄에 들어왔을 때도 보인다(포커스가 보이지 않는 곳에 가지 않게).
/// 쓰는 법: 동작 요소에 ovl:OvlRowActions.RevealOnHoverOrSelected="True". 요소가 화면에 붙을 때 가장 가까운 담는 칸(ListBoxItem · ListViewItem · TreeViewItem)을 찾아
///   그 칸의 IsMouseOver · IsSelected · IsKeyboardFocusWithin 중 하나라도 참이면 Visible, 아니면 Hidden(자리는 유지해 줄 글이 움직이지 않는다)으로 묶는다.
///   Hidden인 동안은 클릭 · 탭 이동을 받지 않는다. 담는 칸이 없으면(목록 밖) 늘 보인다. 끄면(false) 묶음을 풀고 Visible로 돌린다.
/// 연관: OvlItemRow(줄 내용), Controls.Containers.xaml(줄 템플릿).
/// </summary>
public static class OvlRowActions
{
    public static readonly DependencyProperty RevealOnHoverOrSelectedProperty = DependencyProperty.RegisterAttached(
        "RevealOnHoverOrSelected", typeof(bool), typeof(OvlRowActions), new FrameworkPropertyMetadata(false, OnRevealChanged));

    public static bool GetRevealOnHoverOrSelected(DependencyObject element) => (bool)element.GetValue(RevealOnHoverOrSelectedProperty);

    public static void SetRevealOnHoverOrSelected(DependencyObject element, bool value) => element.SetValue(RevealOnHoverOrSelectedProperty, value);

    private static readonly IMultiValueConverter AnyTrue = new AnyTrueToVisibility();

    private static void OnRevealChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        element.Loaded -= OnLoaded;
        if (e.NewValue is true)
        {
            element.Loaded += OnLoaded;
            if (element.IsLoaded) Link(element);
        }
        else
        {
            BindingOperations.ClearBinding(element, UIElement.VisibilityProperty);
            element.Visibility = Visibility.Visible;
        }
    }

    // 가상화 목록은 같은 요소를 다른 칸에 다시 붙이므로 붙을 때마다 다시 묶는다.
    private static void OnLoaded(object sender, RoutedEventArgs e) => Link((FrameworkElement)sender);

    private static void Link(FrameworkElement element)
    {
        var container = FindContainer(element);
        if (container is null)
        {
            BindingOperations.ClearBinding(element, UIElement.VisibilityProperty);
            return;
        }

        var selected = container is TreeViewItem ? TreeViewItem.IsSelectedProperty : ListBoxItem.IsSelectedProperty;
        var binding = new MultiBinding { Converter = AnyTrue };
        binding.Bindings.Add(new Binding { Source = container, Path = new PropertyPath(UIElement.IsMouseOverProperty) });
        binding.Bindings.Add(new Binding { Source = container, Path = new PropertyPath(selected) });
        binding.Bindings.Add(new Binding { Source = container, Path = new PropertyPath(UIElement.IsKeyboardFocusWithinProperty) });
        element.SetBinding(UIElement.VisibilityProperty, binding);
    }

    private static FrameworkElement? FindContainer(DependencyObject element)
    {
        for (var node = VisualTreeHelper.GetParent(element); node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ListBoxItem or TreeViewItem) return (FrameworkElement)node;
        }

        return null;
    }

    private sealed class AnyTrueToVisibility : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
            values.Any(value => value is true) ? Visibility.Visible : Visibility.Hidden;

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
