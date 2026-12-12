using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 속성 열의 묶음 = 머리 한 줄(작은 굵은 muted 글) + 줄 목록(OvlPropertyRow …). 상자 · 선이 없다. 접는 묶음은 Expander 암시적 스타일(TC-1)을 쓴다.
/// 설계는 "스타일(Ovl.Section 키)"로 적었지만, Themes\Generic.xaml의 문자열 키 스타일은 앱의 StaticResource · DynamicResource 조회에 잡히지 않는다
///   (WPF는 테마 사전에서 형식 키 · ComponentResourceKey만 찾는다). 그래서 새 동작 없이 DefaultStyleKey만 가진 형식으로 두어 화면이 <ovl:OvlSection Header="이동">만 적게 한다.
/// 흐름: 자식 요소를 그대로 세로로 쌓는다(HeaderedItemsControl, 요소가 자기 칸). 이름 열 폭을 바꾸려면 이 요소에 ovl:OvlPropertyRow.LabelWidth를 적는다(상속).
/// 자동화: Group 형식, 이름 = Header 글(AutomationProperties.Name이 없을 때).
/// 템플릿 부품: PART_Header(ContentPresenter).
/// </summary>
[TemplatePart(Name = "PART_Header", Type = typeof(ContentPresenter))]
public class OvlSection : HeaderedItemsControl
{
    static OvlSection()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(OvlSection), new FrameworkPropertyMetadata(typeof(OvlSection)));
        FocusableProperty.OverrideMetadata(typeof(OvlSection), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(OvlSection), new FrameworkPropertyMetadata(false));
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new OvlSectionAutomationPeer(this);
}

/// <summary>역할: 묶음을 이름 있는 Group으로 알린다. 자식은 시각 트리의 요소 순서대로다.</summary>
public sealed class OvlSectionAutomationPeer(OvlSection owner) : FrameworkElementAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

    protected override string GetClassNameCore() => nameof(OvlSection);

    protected override string GetNameCore()
    {
        string name = base.GetNameCore();
        return string.IsNullOrEmpty(name) ? ((OvlSection)Owner).Header as string ?? string.Empty : name;
    }
}
