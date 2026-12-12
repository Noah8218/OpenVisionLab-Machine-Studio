using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 둘 · 셋 중 하나를 고르는 세그먼트([기본 | 전체], [후진 | 전진], ×1 ×2 ×4). 채운 회색 막대 안에서 고른 칸만 흰 칸으로 올린다(사용자 결정 D6 · 작업 탭 A안과 같은 모양).
/// 흐름: Items · ItemsSource → 칸(OvlSegmentedItem) 생성 → 마우스 누름 또는 방향키가 SelectedItem · SelectedIndex · SelectedValue를 바꾼다(SelectedValue는 기본 양방향).
/// 키보드: ← → ↑ ↓는 다음 · 앞 칸을 고르고 포커스도 옮긴다(끝에서 처음으로 돌아감, 꺼진 칸은 건너뜀, 오른쪽에서 왼쪽 쓰기면 ← →를 뒤집음). Home · End는 처음 · 끝 칸.
///   묶음 전체가 Tab 한 번에 들어오고 나간다(ListBox 기본 TabNavigation=Once).
/// 템플릿 부품: 없음(ItemsPresenter만). 칸 템플릿의 이름 있는 요소: Thumb(흰 칸), Text(내용).
/// 상태: 선택은 하나만이다(SelectionMode를 Single로 고정). 칸마다 명령이 다른 기존 자리는 Ovl.Segment(RadioButton)를 계속 쓴다.
/// </summary>
public class OvlSegmented : ListBox
{
    static OvlSegmented()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(OvlSegmented), new FrameworkPropertyMetadata(typeof(OvlSegmented)));
        SelectionModeProperty.OverrideMetadata(typeof(OvlSegmented), new FrameworkPropertyMetadata(SelectionMode.Single, null, (_, _) => SelectionMode.Single));
    }

    protected override bool IsItemItsOwnContainerOverride(object item) => item is OvlSegmentedItem;

    protected override DependencyObject GetContainerForItemOverride() => new OvlSegmentedItem();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (OvlStripNavigation.TryMove(this, e.Key))
        {
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }
}

/// <summary>
/// 역할: OvlSegmented의 칸 하나. 모양은 Themes\Generic.xaml이 정한다(평소 muted · 올림 text · 누름과 고름은 흰 칸 · 꺼짐 dis-fg · 키보드 포커스 칸 안쪽 2px 고리).
/// </summary>
public class OvlSegmentedItem : ListBoxItem
{
    static OvlSegmentedItem()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(OvlSegmentedItem), new FrameworkPropertyMetadata(typeof(OvlSegmentedItem)));
    }
}

/// <summary>
/// 역할: OvlSegmented · OvlTabStrip이 함께 쓰는 방향키 이동. 선택이 포커스를 따라가는 한 줄 고르기(라디오 묶음 · 탭 목록)의 키보드 규칙이다.
/// </summary>
internal static class OvlStripNavigation
{
    internal static bool TryMove(ListBox owner, Key key)
    {
        int count = owner.Items.Count;
        if (count == 0) return false;
        int step = key switch
        {
            Key.Right or Key.Down => 1,
            Key.Left or Key.Up => -1,
            _ => 0,
        };
        if (owner.FlowDirection == FlowDirection.RightToLeft && key is Key.Left or Key.Right) step = -step;

        int target;
        if (key == Key.Home) target = FindEnabled(owner, -1, 1, wrap: false);
        else if (key == Key.End) target = FindEnabled(owner, count, -1, wrap: false);
        else if (step != 0)
        {
            int start = owner.SelectedIndex;
            if (start < 0) start = step > 0 ? -1 : count;
            target = FindEnabled(owner, start, step, wrap: true);
        }
        else return false;

        if (target < 0) return true;
        owner.SelectedIndex = target;
        if (owner.IsKeyboardFocusWithin && owner.ItemContainerGenerator.ContainerFromIndex(target) is UIElement container) container.Focus();
        return true;
    }

    private static int FindEnabled(ListBox owner, int from, int step, bool wrap)
    {
        int count = owner.Items.Count;
        int index = from;
        for (int tried = 0; tried < count; tried++)
        {
            index += step;
            if (index < 0 || index >= count)
            {
                if (!wrap) return -1;
                index = (index + count) % count;
            }
            // 칸이 아직 만들어지지 않았으면(가상화 · 화면 밖) 켜진 칸으로 본다.
            if (owner.ItemContainerGenerator.ContainerFromIndex(index) is not UIElement container || container.IsEnabled) return index;
        }
        return -1;
    }
}
