using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 내용 없이 머리만 있는 탭 막대(작업 탭, 패널 탭, [흐름 | 표 | 타이밍]). 모양은 OvlSegmented와 같은 채운 막대 + 고른 칸 흰 칸이고, 높이 28 · 고른 칸 글자 600이다.
/// 흐름: Items · ItemsSource → 칸(OvlTabStripItem) → 마우스 누름 · 방향키(OvlSegmented와 같은 규칙)가 SelectedItem · SelectedIndex · SelectedValue를 바꾼다.
///   칸 앞 번호 · 뒤 개수는 칸의 ovl:OvlItem.Leading · ovl:OvlItem.Count로 적는다.
/// 자동화: 막대는 Tab, 칸은 TabItem 형식으로 보인다(이름 = 칸 내용). 내용까지 가진 탭은 TabControl 암시적 스타일(TC-1)을 쓴다.
/// 템플릿 부품: 없음(ItemsPresenter만). 칸 템플릿의 이름 있는 요소: Thumb, Leading, Text, Count.
/// </summary>
public class OvlTabStrip : ListBox
{
    static OvlTabStrip()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(OvlTabStrip), new FrameworkPropertyMetadata(typeof(OvlTabStrip)));
        SelectionModeProperty.OverrideMetadata(typeof(OvlTabStrip), new FrameworkPropertyMetadata(SelectionMode.Single, null, (_, _) => SelectionMode.Single));
    }

    protected override bool IsItemItsOwnContainerOverride(object item) => item is OvlTabStripItem;

    protected override DependencyObject GetContainerForItemOverride() => new OvlTabStripItem();

    protected override AutomationPeer OnCreateAutomationPeer() => new OvlTabStripAutomationPeer(this);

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

/// <summary>역할: OvlTabStrip의 칸 하나. 모양은 Themes\Generic.xaml.</summary>
public class OvlTabStripItem : ListBoxItem
{
    static OvlTabStripItem()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(OvlTabStripItem), new FrameworkPropertyMetadata(typeof(OvlTabStripItem)));
    }
}

/// <summary>역할: 탭 막대를 화면 읽기 프로그램에 Tab · TabItem으로 알린다(선택 패턴은 ListBox 것을 그대로 쓴다).</summary>
public sealed class OvlTabStripAutomationPeer(OvlTabStrip owner) : ListBoxAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Tab;

    protected override string GetClassNameCore() => nameof(OvlTabStrip);

    protected override ItemAutomationPeer CreateItemAutomationPeer(object item) => new OvlTabStripItemAutomationPeer(item, this);
}

/// <summary>역할: 탭 막대 칸을 TabItem으로 알린다.</summary>
public sealed class OvlTabStripItemAutomationPeer(object owner, SelectorAutomationPeer selector) : ListBoxItemAutomationPeer(owner, selector)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TabItem;

    protected override string GetClassNameCore() => nameof(OvlTabStripItem);
}
