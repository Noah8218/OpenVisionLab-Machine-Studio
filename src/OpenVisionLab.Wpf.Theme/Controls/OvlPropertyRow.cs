using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 속성 열의 "이름 | 값" 한 줄. Header = 이름, Content = 편집 컨트롤(OvlNumericBox · ComboBox · OvlSegmented …).
///   RightToolRegionView 등이 Grid · TextBlock · Border로 줄을 직접 조립하던 것을 대신한다.
/// 흐름: IsDirty(바꾼 값)와 HasError(ErrorText가 있음)는 상속 첨부 속성이라 Content 안의 편집 컨트롤까지 내려간다 → 편집 컨트롤 템플릿이 바꾼 값 · 오류 모양을 낸다
///   (OvlNumericBox · OvlSearchBox는 이 값을 읽는다. 암시적 TextBox · ComboBox가 읽게 하는 것은 TC-1 스타일 몫이다).
///   ErrorText는 값 아래에 bad 색 한 줄(줄바꿈 허용)로 늘 보인다(실패에는 원인과 고칠 방법을 숨기지 않는다).
/// 이름 열: 폭은 상속 첨부 속성 LabelWidth(기본 2*, 값 열 3* → 40%)다. 같은 묶음의 줄은 폭이 같으므로 이름 열 끝이 같다.
///   OvlSection이나 바깥 패널에 ovl:OvlPropertyRow.LabelWidth="120"처럼 한 번 적으면 그 안의 모든 줄이 같은 값을 쓴다.
/// 자동화: Header가 문자열이고 편집 컨트롤에 이름이 없으면 그 글을 편집 컨트롤의 AutomationProperties.Name으로 넣는다.
///   ErrorText가 있으면 편집 컨트롤의 AutomationProperties.HelpText를 ErrorText로, 없으면 HelpText로 둔다(이 컨트롤이 넣은 값만 바꾼다).
/// HelpText: 상태 줄 도움말에 보일 글. 이 컨트롤은 값만 들고 자동화 도움말로 내보낸다(상태 줄 연결은 화면 쪽 몫).
/// 템플릿 부품: PART_Header(ContentPresenter), PART_Error(TextBlock).
/// </summary>
[TemplatePart(Name = "PART_Header", Type = typeof(ContentPresenter))]
[TemplatePart(Name = "PART_Error", Type = typeof(TextBlock))]
public class OvlPropertyRow : HeaderedContentControl
{
    public static readonly DependencyProperty IsDirtyProperty = DependencyProperty.RegisterAttached(
        nameof(IsDirty), typeof(bool), typeof(OvlPropertyRow), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    private static readonly DependencyPropertyKey HasErrorPropertyKey = DependencyProperty.RegisterAttachedReadOnly(
        nameof(HasError), typeof(bool), typeof(OvlPropertyRow), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static readonly DependencyProperty HasErrorProperty = HasErrorPropertyKey.DependencyProperty;

    public static readonly DependencyProperty ErrorTextProperty = DependencyProperty.Register(
        nameof(ErrorText), typeof(string), typeof(OvlPropertyRow), new FrameworkPropertyMetadata(null, OnErrorTextChanged));

    public static readonly DependencyProperty HelpTextProperty = DependencyProperty.Register(
        nameof(HelpText), typeof(string), typeof(OvlPropertyRow), new FrameworkPropertyMetadata(null, (d, _) => ((OvlPropertyRow)d).SyncAutomation()));

    public static readonly DependencyProperty LabelWidthProperty = DependencyProperty.RegisterAttached(
        "LabelWidth", typeof(GridLength), typeof(OvlPropertyRow),
        new FrameworkPropertyMetadata(new GridLength(2, GridUnitType.Star), FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure));

    private string? _syncedName;
    private string? _syncedHelp;
    private DependencyObject? _syncedTarget;

    static OvlPropertyRow()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(OvlPropertyRow), new FrameworkPropertyMetadata(typeof(OvlPropertyRow)));
        FocusableProperty.OverrideMetadata(typeof(OvlPropertyRow), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(OvlPropertyRow), new FrameworkPropertyMetadata(false));
    }

    /// <summary>값을 바꾸고 아직 적용하지 않았으면 true. 편집 컨트롤까지 상속된다.</summary>
    public bool IsDirty { get => (bool)GetValue(IsDirtyProperty); set => SetValue(IsDirtyProperty, value); }

    /// <summary>ErrorText가 비어 있지 않으면 true. 편집 컨트롤까지 상속된다.</summary>
    public bool HasError => (bool)GetValue(HasErrorProperty);

    public string? ErrorText { get => (string?)GetValue(ErrorTextProperty); set => SetValue(ErrorTextProperty, value); }
    public string? HelpText { get => (string?)GetValue(HelpTextProperty); set => SetValue(HelpTextProperty, value); }

    public static bool GetIsDirty(DependencyObject element) => (bool)element.GetValue(IsDirtyProperty);

    public static void SetIsDirty(DependencyObject element, bool value) => element.SetValue(IsDirtyProperty, value);

    public static bool GetHasError(DependencyObject element) => (bool)element.GetValue(HasErrorProperty);

    public static GridLength GetLabelWidth(DependencyObject element) => (GridLength)element.GetValue(LabelWidthProperty);

    public static void SetLabelWidth(DependencyObject element, GridLength value) => element.SetValue(LabelWidthProperty, value);

    protected override void OnHeaderChanged(object oldHeader, object newHeader)
    {
        base.OnHeaderChanged(oldHeader, newHeader);
        SyncAutomation();
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        SyncAutomation();
    }

    private static void OnErrorTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var row = (OvlPropertyRow)d;
        row.SetValue(HasErrorPropertyKey, !string.IsNullOrEmpty(e.NewValue as string));
        row.SyncAutomation();
    }

    // 편집 컨트롤의 자동화 이름 · 도움말을 이 줄의 이름 · 오류 문구로 채운다. 화면이 직접 준 값(이 컨트롤이 마지막으로 넣은 값과 다름)은 건드리지 않는다.
    private void SyncAutomation()
    {
        var target = Content as DependencyObject;
        if (!ReferenceEquals(target, _syncedTarget))
        {
            if (_syncedTarget is not null)
            {
                if (_syncedName is not null && AutomationProperties.GetName(_syncedTarget) == _syncedName) _syncedTarget.ClearValue(AutomationProperties.NameProperty);
                if (_syncedHelp is not null && AutomationProperties.GetHelpText(_syncedTarget) == _syncedHelp) _syncedTarget.ClearValue(AutomationProperties.HelpTextProperty);
            }
            _syncedTarget = target;
            _syncedName = null;
            _syncedHelp = null;
        }
        if (target is null) return;

        string name = Header as string ?? string.Empty;
        string currentName = AutomationProperties.GetName(target);
        if (string.IsNullOrEmpty(currentName) || currentName == _syncedName)
        {
            if (name.Length == 0) target.ClearValue(AutomationProperties.NameProperty);
            else target.SetValue(AutomationProperties.NameProperty, name);
            _syncedName = name.Length == 0 ? null : name;
        }

        string help = !string.IsNullOrEmpty(ErrorText) ? ErrorText! : HelpText ?? string.Empty;
        string currentHelp = AutomationProperties.GetHelpText(target);
        if (string.IsNullOrEmpty(currentHelp) || currentHelp == _syncedHelp)
        {
            if (help.Length == 0) target.ClearValue(AutomationProperties.HelpTextProperty);
            else target.SetValue(AutomationProperties.HelpTextProperty, help);
            _syncedHelp = help.Length == 0 ? null : help;
        }
    }
}
