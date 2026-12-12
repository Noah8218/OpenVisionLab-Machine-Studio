using System.Windows;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 화면이 직접 고른 상태를 정하는 목록 행 단추(Ovl.ListRow.Attached)에 "고른 행"을 알리는 첨부 속성.
/// 단추에는 IsSelected가 없어서, 화면 양식이 데이터의 고름 값을 이 속성에 묶는다(예: Value="{Binding Item.IsSelected}").
/// 테마 템플릿이 이 값으로 고른 행 모양(속성 열에 이어 붙는 반경 · 여백, 왼쪽 강조 막대)을 룩 토큰(Ovl.Look.Row.*)에서 그린다.
/// </summary>
public static class OvlListRow
{
    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.RegisterAttached(
        "IsSelected", typeof(bool), typeof(OvlListRow), new FrameworkPropertyMetadata(false));

    public static bool GetIsSelected(DependencyObject element) => (bool)element.GetValue(IsSelectedProperty);

    public static void SetIsSelected(DependencyObject element, bool value) => element.SetValue(IsSelectedProperty, value);
}
