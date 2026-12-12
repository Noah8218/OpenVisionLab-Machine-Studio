using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>컨트롤 크기 단계. 높이는 Density/OpenVisionLab.Density.Normal.xaml의 Ovl.Size.Control.Small 24 / Medium 28 / Large 32를 따른다.</summary>
public enum OvlControlSize { Medium, Small, Large }

/// <summary>
/// 역할: 테마 스타일이 읽는 첨부 속성 모음. 화면 XAML은 크기 단계만 고르고(ovl:OvlControl.Size="Small"), 높이 · 안쪽 여백 · 글자 크기는 테마 스타일 트리거가 정한다.
/// 종류(주 단추 · 약한 단추 …)는 키 스타일로, 크기는 이 속성으로 고르므로 종류 × 크기 키 조합이 늘어나지 않는다.
/// CornerRadius는 같은 템플릿을 쓰는 변형(입력 칸 채움 6 · 테두리 4)이 반경만 바꿀 때 스타일이 정한다(화면에서 쓰지 않는다).
/// 연관: Density/OpenVisionLab.Density.Normal.xaml, OpenVisionLab.Controls.Buttons.xaml · Inputs.xaml · Implicit.xaml.
/// </summary>
public static class OvlControl
{
    public static readonly DependencyProperty SizeProperty = DependencyProperty.RegisterAttached(
        "Size", typeof(OvlControlSize), typeof(OvlControl), new FrameworkPropertyMetadata(OvlControlSize.Medium));

    public static OvlControlSize GetSize(DependencyObject element) => (OvlControlSize)element.GetValue(SizeProperty);
    public static void SetSize(DependencyObject element, OvlControlSize value) => element.SetValue(SizeProperty, value);

    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.RegisterAttached(
        "CornerRadius", typeof(CornerRadius), typeof(OvlControl), new FrameworkPropertyMetadata(new CornerRadius(6)));

    public static CornerRadius GetCornerRadius(DependencyObject element) => (CornerRadius)element.GetValue(CornerRadiusProperty);
    public static void SetCornerRadius(DependencyObject element, CornerRadius value) => element.SetValue(CornerRadiusProperty, value);

    /// <summary>포커스 고리 반경: 고리가 테두리 바깥 3px(Margin -3)에 그려지므로 칸 반경에 2를 더한다(시안 outline-offset 1 + 두께 2의 바깥 곡선).</summary>
    public static IValueConverter RingRadius { get; } = new RingRadiusConverter();

    /// <summary>
    /// 반경에 ConverterParameter(숫자, 음수 허용)를 더한다. 0보다 작아지면 0이다. 포커스 고리처럼 요소 바깥이나 안쪽에 겹쳐 그리는 테두리가
    /// 반경 토큰(Ovl.Radius.*) 하나를 따라가게 할 때 쓴다(바깥 3px 고리 = +3, 바깥 1px = +1, 안쪽 2px = -2). 룩이 반경 토큰만 바꿔도 고리 곡선이 맞는다.
    /// </summary>
    public static IValueConverter RadiusOffset { get; } = new RadiusOffsetConverter();

    /// <summary>위 두 모서리는 0, 아래 두 모서리는 반경 + ConverterParameter(예: -1). 둥근 틀 안 맨 아래 띠(대화상자 단추 줄)가 틀 곡선 안쪽에 맞게 한다.</summary>
    public static IValueConverter BottomRadius { get; } = new BottomRadiusConverter();

    /// <summary>
    /// 두 붓이 같은 색(단색, 알파 포함)이면 Visible, 아니면 Collapsed. 단추의 아래쪽 테두리 층처럼 "기본 테두리를 쓰는 단추에만 보이는 층"에 쓴다:
    /// 값 0 = 단추의 BorderBrush, 값 1 = 룩의 기본 단추 테두리(Ovl.btn-line). 주 단추 · 위험 단추 · 켜진 단추 · 꺼진 단추 · 화면이 테두리를 바꾼 단추는 색이 달라 층이 숨는다.
    /// </summary>
    public static IMultiValueConverter SameBrushVisibility { get; } = new SameBrushVisibilityConverter();

    /// <summary>트리 한 단계 들여쓰기 폭. 접기 화살표 칸(16)과 같아 하위 줄의 글이 부모 줄의 글과 맞는다.</summary>
    public const double TreeIndent = 16;

    /// <summary>
    /// 트리 줄 내용 여백(TreeViewItem 템플릿 전용): 줄 바탕 · 고름 칸은 트리 폭 전체에 그리고, 들여쓰기는 내용에만 준다(시안 .tree · .tr).
    /// 최상위 줄과 그 바로 아래 줄은 같은 x에서 시작하고(시안: 묶음 머리 아래 장치 줄이 들여쓰지 않음), 그보다 깊은 줄만 단계마다 TreeIndent만큼 들어간다.
    /// 값은 템플릿이 붙을 때 한 번 계산한다(줄이 다른 부모로 옮겨지는 경우는 다루지 않는다).
    /// </summary>
    public static IValueConverter TreeRowPadding { get; } = new TreeRowPaddingConverter();

    private sealed class RingRadiusConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is CornerRadius radius ? new CornerRadius(radius.TopLeft + 2, radius.TopRight + 2, radius.BottomRight + 2, radius.BottomLeft + 2) : new CornerRadius(8);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    private sealed class RadiusOffsetConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var offset = parameter switch
            {
                double number => number,
                string text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => 0,
            };
            var radius = value is CornerRadius corner ? corner : new CornerRadius(0);
            static double Add(double r, double d) => Math.Max(0, r + d);
            return new CornerRadius(Add(radius.TopLeft, offset), Add(radius.TopRight, offset), Add(radius.BottomRight, offset), Add(radius.BottomLeft, offset));
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    private sealed class BottomRadiusConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var offset = parameter is string text && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
            var radius = value is CornerRadius corner ? corner : new CornerRadius(0);
            return new CornerRadius(0, 0, Math.Max(0, radius.BottomRight + offset), Math.Max(0, radius.BottomLeft + offset));
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    private sealed class SameBrushVisibilityConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
            values.Length == 2 && values[0] is System.Windows.Media.SolidColorBrush first && values[1] is System.Windows.Media.SolidColorBrush second && first.Color == second.Color
                ? Visibility.Visible
                : Visibility.Collapsed;

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    private sealed class TreeRowPaddingConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not TreeViewItem item) return new Thickness(0);
            var depth = 0;
            for (var owner = ItemsControl.ItemsControlFromItemContainer(item); owner is TreeViewItem parent; owner = ItemsControl.ItemsControlFromItemContainer(parent)) depth++;
            var padding = item.Padding;
            return new Thickness(padding.Left + Math.Max(0, depth - 1) * TreeIndent, padding.Top, padding.Right, padding.Bottom);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
