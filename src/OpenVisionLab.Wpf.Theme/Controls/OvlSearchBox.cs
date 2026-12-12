using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 목록 · 표를 좁히는 검색 입력. 돋보기 · 안내 글(Placeholder) · 지우기 단추를 컨트롤이 갖는다(Ovl.TextBox.Search의 Tag 안내 글과 화면이 따로 두던 지우기 단추를 대신한다).
/// 흐름: 글이 있으면 HasText = true → 지우기 단추가 보인다. 지우기 단추를 누르거나 Esc를 누르면 Text를 비우고 입력 칸에 포커스를 둔다.
///   글이 이미 비어 있으면 Esc를 넘긴다(대화상자 닫기 등 바깥 동작이 받도록).
/// 자동화: AutomationProperties.Name을 따로 주지 않으면 Placeholder가 이름이 된다. 지우기 단추의 이름 · 도움말은 ClearButtonText(기본 "지우기", 앱이 번역 문구로 바꾼다)다.
///   지우기 단추는 Tab으로 들르지 않는다(키보드는 Esc로 지운다).
/// 템플릿 부품: PART_ContentHost(ScrollViewer), PART_ClearButton(ButtonBase).
/// 상태 모양(Generic.xaml): OvlNumericBox와 같은 채운 입력 칸(평소 · 올림 · 포커스 · 꺼짐). 바꾼 값 · 오류 상태는 두지 않는다(검색어는 저장 값이 아니다).
/// </summary>
[TemplatePart(Name = "PART_ContentHost", Type = typeof(ScrollViewer))]
[TemplatePart(Name = "PART_ClearButton", Type = typeof(ButtonBase))]
public class OvlSearchBox : TextBox
{
    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(
        nameof(Placeholder), typeof(string), typeof(OvlSearchBox), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty ClearButtonTextProperty = DependencyProperty.Register(
        nameof(ClearButtonText), typeof(string), typeof(OvlSearchBox), new FrameworkPropertyMetadata("지우기"));

    private static readonly DependencyPropertyKey HasTextPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(HasText), typeof(bool), typeof(OvlSearchBox), new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty HasTextProperty = HasTextPropertyKey.DependencyProperty;

    private ButtonBase? _clearButton;

    static OvlSearchBox()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(OvlSearchBox), new FrameworkPropertyMetadata(typeof(OvlSearchBox)));
    }

    public string? Placeholder { get => (string?)GetValue(PlaceholderProperty); set => SetValue(PlaceholderProperty, value); }
    public string? ClearButtonText { get => (string?)GetValue(ClearButtonTextProperty); set => SetValue(ClearButtonTextProperty, value); }
    public bool HasText => (bool)GetValue(HasTextProperty);

    public override void OnApplyTemplate()
    {
        if (_clearButton is not null) _clearButton.Click -= OnClearClick;
        base.OnApplyTemplate();
        _clearButton = GetTemplateChild("PART_ClearButton") as ButtonBase;
        if (_clearButton is not null) _clearButton.Click += OnClearClick;
    }

    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        base.OnTextChanged(e);
        SetValue(HasTextPropertyKey, !string.IsNullOrEmpty(Text));
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && HasText && !IsReadOnly)
        {
            Clear();
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new OvlSearchBoxAutomationPeer(this);

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        if (IsReadOnly) return;
        Clear();
        Focus();
    }
}

/// <summary>역할: 이름이 따로 없으면 안내 글(Placeholder)을 이름으로 알린다.</summary>
public sealed class OvlSearchBoxAutomationPeer(OvlSearchBox owner) : TextBoxAutomationPeer(owner)
{
    protected override string GetNameCore()
    {
        string name = base.GetNameCore();
        return string.IsNullOrEmpty(name) ? ((OvlSearchBox)Owner).Placeholder ?? string.Empty : name;
    }

    protected override string GetClassNameCore() => nameof(OvlSearchBox);
}
