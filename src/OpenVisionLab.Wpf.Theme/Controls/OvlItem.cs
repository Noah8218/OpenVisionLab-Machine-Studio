using System.Windows;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 탭 막대 · 세그먼트 칸의 이름 앞 번호(Leading, 예: 작업 탭 "1 장비 배치")와 이름 뒤 개수(Count, 예: 패널 탭 "장치 12")를 담는 첨부 속성이다.
/// 흐름: 칸(OvlTabStripItem · OvlSegmentedItem)에 직접 적거나 ItemContainerStyle의 Setter로 바인딩한다 → 칸 템플릿이 TemplatedParent에서 읽어 옅은 글자로 그린다.
/// 상태: 값이 null이면 그 자리를 접는다. 번호 · 개수는 자동화 이름에 넣지 않는다(이름은 칸 내용만).
/// </summary>
public static class OvlItem
{
    public static readonly DependencyProperty LeadingProperty = DependencyProperty.RegisterAttached(
        "Leading", typeof(object), typeof(OvlItem), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty CountProperty = DependencyProperty.RegisterAttached(
        "Count", typeof(object), typeof(OvlItem), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static object? GetLeading(DependencyObject element) => element.GetValue(LeadingProperty);

    public static void SetLeading(DependencyObject element, object? value) => element.SetValue(LeadingProperty, value);

    public static object? GetCount(DependencyObject element) => element.GetValue(CountProperty);

    public static void SetCount(DependencyObject element, object? value) => element.SetValue(CountProperty, value);
}
