using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 아이콘 하나만 보이는 정사각 단추([⋯] · [+] · 지우기 · 접기). 모양은 약한 단추(Ovl.Button.Subtle)와 같다: 바탕 · 테두리 없음, 올림 ink 8%, 누름 pressed-bg, 꺼짐 dis-fg.
/// 흐름: Icon = OvlIcon 종류 이름(예: "ico.plus", "studio.search"). Icon이 없으면 Content를 가운데에 보인다(아이콘 정의가 없는 기호용).
///   ToolTip이 문자열(또는 문자열 내용의 ToolTip · TextBlock)이고 AutomationProperties.Name이 비어 있으면 같은 글을 이름으로 넣는다 → 이름 없는 아이콘 단추가 생기지 않는다.
///   이 컨트롤이 넣은 이름은 ToolTip이 바뀌면 따라 바뀌고, 화면이 직접 준 이름은 건드리지 않는다.
/// 크기: 기본 Ovl.Size.Control.Medium(28) 정사각, 아이콘 Ovl.Size.Icon(14). 작게는 Width · Height를 Ovl.Size.Control.Small로 준다(Size 첨부 속성은 TC-1 통합 뒤 연결).
/// 템플릿의 이름 있는 요소: Bd, HoverLayer, PressedLayer, Glyph(OvlIcon), Body(ContentPresenter).
/// </summary>
public class OvlIconButton : Button
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(string), typeof(OvlIconButton), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(
        nameof(IconSize), typeof(double), typeof(OvlIconButton), new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private string? _nameFromToolTip;

    static OvlIconButton()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(OvlIconButton), new FrameworkPropertyMetadata(typeof(OvlIconButton)));
    }

    public string? Icon { get => (string?)GetValue(IconProperty); set => SetValue(IconProperty, value); }

    /// <summary>아이콘 가로 크기(DIP). 스타일이 Ovl.Size.Icon을 준다.</summary>
    public double IconSize { get => (double)GetValue(IconSizeProperty); set => SetValue(IconSizeProperty, value); }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ToolTipProperty) SyncNameFromToolTip();
    }

    private void SyncNameFromToolTip()
    {
        string? text = ToolTip switch
        {
            string value => value,
            ToolTip { Content: string value } => value,
            TextBlock block => block.Text,
            _ => null,
        };
        string current = AutomationProperties.GetName(this);
        if (!string.IsNullOrEmpty(current) && current != _nameFromToolTip) return;
        if (string.IsNullOrEmpty(text))
        {
            if (_nameFromToolTip is not null) ClearValue(AutomationProperties.NameProperty);
            _nameFromToolTip = null;
            return;
        }
        SetValue(AutomationProperties.NameProperty, text);
        _nameFromToolTip = text;
    }
}
