using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.View.Startup;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Sequence;

/// <summary>
/// 선택한 스텝의 초안(StepDraft*)을 고치고 적용/되돌리기를 하는 속성 부품. 오른쪽 검사기와 촬영 작업 스텝 편집기는 전체 모양으로,
/// 왼쪽 스텝 목록(<see cref="SequenceStepListView"/>)은 <see cref="IsInline"/>=true로 선택한 줄 아래에 펼친다.
/// 인라인 모드는 이름 줄 머리와 유닛 설정을 숨기고 안쪽 스크롤을 끈다(목록 스크롤이 맡는다). 데이터 컨텍스트는 SequenceEditorViewModel이다.
/// </summary>
public partial class SequenceStepInspectorView : UserControl
{
    public static readonly DependencyProperty MainContextProperty = DependencyProperty.Register(
        nameof(MainContext), typeof(MainViewModel), typeof(SequenceStepInspectorView));

    public static readonly DependencyProperty IsInlineProperty = DependencyProperty.Register(
        nameof(IsInline), typeof(bool), typeof(SequenceStepInspectorView), new PropertyMetadata(false, OnIsInlineChanged));

    public static readonly DependencyProperty IsEditCardProperty = DependencyProperty.Register(
        nameof(IsEditCard), typeof(bool), typeof(SequenceStepInspectorView), new PropertyMetadata(false, OnIsEditCardChanged));

    /// <summary>
    /// 시안 v24(12차) 2. 시퀀스 편집의 고른 자리 편집 칸. 스텝 값만 고치므로 장치 카드(스텝 삽입 · 장치 추가)와 빈 유닛 안내,
    /// 유닛 시퀀스 설정을 숨긴다. 숨긴 기능은 속성 열 · 흐름도 도구 막대에 그대로 있다.
    /// </summary>
    public bool IsEditCard { get => (bool)GetValue(IsEditCardProperty); set => SetValue(IsEditCardProperty, value); }

    /// <remarks>
    /// 사용자 지시(2026-12-04 "설정 바꿀 수 있는 것만, 상세는 접혀 있다가 펴지게"): 시안 편집 칸은 스텝 목록 펼침과 같은 "이름 | 값" 한 줄 칸을 쓴다.
    /// 그래서 펼침 모양(<see cref="IsInline"/>)을 그대로 켜고, 편집 칸에 필요한 것만 다시 보인다:
    /// 적용 줄([되돌리기] [스텝 적용]), [이 스텝만 테스트], 접힌 [추가 설정], 대상 장치 줄의 [1. 장비 배치에서 보기].
    /// 칸 설명은 늘 보이지 않고 칸 이름의 도움말로 둔다. 오류 문구(StepDraftError · 오류 목록)는 그 자리에 그대로 보인다.
    /// </remarks>
    private static void OnIsEditCardChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not SequenceStepInspectorView view || e.NewValue is not true || view.IsContentPending) return;
        if (!view.IsInline) view.IsInline = true;
        view.SelectedDeviceCard.Visibility = Visibility.Collapsed;
        view.EmptyUnitCard.Visibility = Visibility.Collapsed;
        view.SetResourceReference(BackgroundProperty, "Ovl.panel");
        view.BorderThickness = new Thickness(0);
        view.StepInspectorContent.Margin = new Thickness(12, 10, 10, 8);
        // 내용은 칸 안에서 스크롤하고, 적용 줄은 칸 아래에 늘 보인다.
        view.StepInspectorScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        view.StepInspectorFooter.Visibility = Visibility.Visible;
        view.TestSelectedStepButton.Visibility = Visibility.Visible;
        view.TestSelectedStepButton.Margin = new Thickness(0, 6, 0, 0);
        // 상세(동작 · 오류 경로 · 끝 상태 확인)는 접힌 [추가 설정]에 둔다. 펼치면 그 자리에 열린다.
        view.StepAdditionalSettings.Visibility = Visibility.Visible;
        view.StepTargetShowInEquipmentButton.Visibility = Visibility.Visible;
        view.StepTargetCaptionText.SetBinding(ToolTipProperty, new Binding(nameof(TextBlock.Text)) { Source = view.StepTargetHint });
        view.StepTargetHint.Visibility = Visibility.Collapsed;
        // 타임아웃의 고정 설명은 이름 칸(106 px)에서 세 줄로 접혀 칸이 길어지므로 도움말로 둔다. 잘못된 값은 StepDraftError가 그 자리에 보인다.
        view.StepTimeoutCaption.SetBinding(ToolTipProperty, new Binding(nameof(TextBlock.Text)) { Source = view.StepTimeoutFixedHint });
        view.StepTimeoutFixedHint.Visibility = Visibility.Collapsed;
        // 시안 편집 칸: 대상 · OK 시 · NG 시도 이름 · 타임아웃처럼 "이름 | 값" 한 줄(106 · 6 · 나머지)로 둔다.
        MakeEditCardRow(view.StepTargetCaptionText, view.StepDraftTarget);
        MakeEditCardRow(view.StepNextCaption, view.StepDraftNext);
        MakeEditCardRow(view.StepFailureCaption, view.StepDraftFailure);
        // 사용자 지시(2026-12-04 "스텝 이름 이런 건 이미 알고 있는 거잖아, 불필요한 컨트롤을 빼"): 펼친 칸에는 바꿀 값만 둔다.
        // 이름은 편집 칸 머리에 이미 보이므로 이름 줄과 구조 조작([위로] [아래로] [복제] [삭제])은 접힌 [추가 설정] 안으로 옮긴다.
        // [1. 장비 배치에서 보기]는 값이 아닌 이동이라 편집 칸 머리 아이콘(SequenceStepEditCard)이 맡는다.
        if (view.StepAdditionalSettings.Content is Panel details)
        {
            MoveInto(view.StepNameFields, details, 0);
            view.StepNameFields.Margin = new Thickness(0, 0, 0, 8);
            MoveInto(view.StepInlineButtonBar, details, details.Children.Count);
        }
        view.StepTargetShowInEquipmentButton.Visibility = Visibility.Collapsed;
    }

    private static void MoveInto(FrameworkElement element, Panel target, int index)
    {
        if (element.Parent is not Panel source) return;
        source.Children.Remove(element);
        target.Children.Insert(Math.Min(index, target.Children.Count), element);
    }

    private static void MakeEditCardRow(FrameworkElement caption, FrameworkElement field)
    {
        if (caption.Parent is not Panel parent || !ReferenceEquals(field.Parent, parent)) return;
        var index = Math.Min(parent.Children.IndexOf(caption), parent.Children.IndexOf(field));
        parent.Children.Remove(caption);
        parent.Children.Remove(field);
        var row = new Grid { Margin = new Thickness(0, 9, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(106) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        caption.Margin = new Thickness(0);
        caption.VerticalAlignment = VerticalAlignment.Center;
        if (caption is TextBlock text) text.TextWrapping = TextWrapping.Wrap;
        Grid.SetColumn(field, 2);
        row.Children.Add(caption);
        row.Children.Add(field);
        parent.Children.Insert(index, row);
    }

    /// <summary>
    private readonly StartupDeferredView? _content;

    /// <summary>내용을 미뤄 아직 만들지 않았다. 모양 속성 변경 콜백은 이때 건너뛰고, 내용을 만들 때 한 번에 적용한다.</summary>
    private bool IsContentPending => _content is { IsCreated: false };

    public SequenceStepInspectorView()
    {
        if (SequenceInspectorStartup.DeferContentScope > 0) _content = new StartupDeferredView(this, CreateContent);
        else CreateContent();
    }

    private void CreateContent()
    {
        InitializeComponent();
        SequenceOwnerUnit.Loaded += OnOwnerUnitLoaded;
        // 미뤘다가 만든 경우: 부모 XAML이 내용보다 먼저 건 IsInline · IsEditCard 모양을 지금 적용한다(바로 만든 경우는 _content가 아직 null이다).
        if (_content is null) return;
        if (IsInline) OnIsInlineChanged(this, new DependencyPropertyChangedEventArgs(IsInlineProperty, false, true));
        if (IsEditCard) OnIsEditCardChanged(this, new DependencyPropertyChangedEventArgs(IsEditCardProperty, false, true));
    }

    private void OnOwnerUnitLoaded(object sender, RoutedEventArgs e)
    {
        if (IsInline) return;
        SequenceOwnerUnit.ApplyTemplate();
        if (SequenceOwnerUnit.Template?.FindName("Tg", SequenceOwnerUnit) is not ToggleButton toggle) return;

        // The transparent Ovl toggle needs a pointer surface for this owner field.
        toggle.SetCurrentValue(HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        toggle.SetCurrentValue(VerticalAlignmentProperty, VerticalAlignment.Stretch);
    }

    private void OnEndStoppedRunClick(object sender, RoutedEventArgs e)
    {
        // Keep focus in this inspector while the command removes the stop button.
        StepIdentityName.Focus();
    }

    private void OnStepDraftFieldsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true || StepIdentityName?.IsKeyboardFocused != true) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!StepIdentityName.IsKeyboardFocused || !StepDraftFields.IsEnabled) return;
            if (StepDraftTimeout is { IsVisible: true, IsEnabled: true }) StepDraftTimeout.Focus();
            else StepDraftName.Focus();
        }));
    }

    public bool IsInline { get => (bool)GetValue(IsInlineProperty); set => SetValue(IsInlineProperty, value); }
    public MainViewModel? MainContext { get => (MainViewModel?)GetValue(MainContextProperty); set => SetValue(MainContextProperty, value); }

    private static void OnIsInlineChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not SequenceStepInspectorView view || e.NewValue is not true || view.IsContentPending) return;
        // 지역 값으로 덮어써 기존 Visibility 바인딩을 이 인스턴스에서만 끈다.
        view.StepIdentityHeader.Visibility = Visibility.Collapsed;
        view.SequenceUnitSettings.Visibility = Visibility.Collapsed;
        // 시안 C7: 펼침 안에는 "기본 설정" 소제목과 유효 문구가 없다(오류 목록은 그대로 둔다).
        view.StepBasicHeading.Visibility = Visibility.Collapsed;
        view.StepValidationSummary.Visibility = Visibility.Collapsed;
        view.StepInspectorScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        ApplyInlineExpandedLook(view);
    }

    // 시안 20-E(A4 #24~#35): 인라인 펼침만 시안 모양으로 바꾼다. 입력 칸 · 단추 높이/색은 XAML 스타일의 IsInline 트리거가 맡고,
    // 여기서는 배치를 옮기고 시안에 없는 요소를 숨긴다. 숨긴 요소의 값 · 커맨드는 그대로이고 일반(오른쪽 패널) 모드는 건드리지 않는다.
    private static void ApplyInlineExpandedLook(SequenceStepInspectorView view)
    {
        // #24 펼침 바탕 · 위 테두리 · 안쪽 여백
        view.SetResourceReference(BackgroundProperty, "Ovl.n1");
        view.SetResourceReference(BorderBrushProperty, "Ovl.n3");
        view.BorderThickness = new Thickness(0, 1, 0, 0);
        view.StepInspectorContent.Margin = new Thickness(16, 10, 10, 10);

        // #25 "스텝 이름" 라벨과 입력 칸을 한 줄로(106,6,*). 입력 칸의 접근성 이름(이름)은 XAML 그대로.
        view.StepNameLabelColumn.Width = new GridLength(106);
        view.StepNameGapColumn.Width = new GridLength(6);
        BindTr(view.StepNameCaption, TextBlock.TextProperty, "스텝 이름");
        view.StepNameCaption.Margin = new Thickness(0);
        view.StepNameCaption.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumnSpan(view.StepNameCaption, 1);
        Grid.SetRow(view.StepDraftName, 0);
        Grid.SetColumn(view.StepDraftName, 2);
        Grid.SetColumnSpan(view.StepDraftName, 1);
        view.StepNameModeRow.Visibility = Visibility.Collapsed; // #26 이름 방식 문구 + [자동 이름으로]

        // #30 타임아웃: 왼쪽 라벨 + 고정 설명, 오른쪽 입력 칸. 신호 대기의 "값 옆" 배치는 덮어쓰고 값 줄 아래 한 줄로 둔다.
        view.StepTimeoutLabelColumn.Width = new GridLength(106);
        view.StepTimeoutGapColumn.Width = new GridLength(6);
        Grid.SetRow(view.StepTimeoutFields, 1);
        Grid.SetColumn(view.StepTimeoutFields, 0);
        Grid.SetColumnSpan(view.StepTimeoutFields, 3);
        view.StepTimeoutFields.Margin = new Thickness(0, 9, 0, 0);
        view.StepTimeoutCaption.Margin = new Thickness(0);
        Grid.SetColumnSpan(view.StepTimeoutCaption, 1);
        view.StepTimeoutFixedHint.Visibility = Visibility.Visible;
        Grid.SetColumn(view.StepTimeoutFixedHint, 0);
        view.StepTimeoutFixedHint.Margin = new Thickness(0, 2, 0, 0);
        Grid.SetRow(view.StepDraftTimeout, 0);
        Grid.SetRowSpan(view.StepDraftTimeout, 2);
        Grid.SetColumn(view.StepDraftTimeout, 2);
        Grid.SetColumnSpan(view.StepDraftTimeout, 1);
        view.StepDraftTimeout.VerticalAlignment = VerticalAlignment.Center;
        // 값에 따라 바뀌는 설명(StepTimeoutHint)은 안내일 뿐이다. 잘못된 입력은 StepDraftError가 따로 보인다.
        view.StepTimeoutHint.Visibility = Visibility.Collapsed;

        // #32 아래 단추 줄: 위로 · 아래로 · 복제 · 삭제 4칸. 복사 · 붙여넣기는 XAML 기본값(Collapsed) 그대로 숨긴다.
        // 단추 개체 · 커맨드 바인딩은 그대로 옮기고, 글자만 줄이므로 원래 문구를 접근성 이름으로 남긴다.
        MoveToInlineButtonBar(view, view.MoveStepUpButton, "위로", 4);
        MoveToInlineButtonBar(view, view.MoveStepDownButton, "아래로", 4);
        MoveToInlineButtonBar(view, view.DuplicateStepButton, "복제", 2);
        MoveToInlineButtonBar(view, view.DeleteStepButton, "삭제", 0);
        view.DeleteStepButton.SetResourceReference(ForegroundProperty, "Ovl.n8");
        view.StepButtonWrap.Visibility = Visibility.Collapsed;
        view.StepInlineButtonBar.Visibility = Visibility.Visible;
        view.StepButtonBar.Margin = new Thickness(0);

        // #33 · #34 시안 펼침에 없는 요소(오류 목록은 둔다)
        view.TestSelectedStepButton.Visibility = Visibility.Collapsed;
        view.StepAdditionalSettings.Visibility = Visibility.Collapsed;
        view.StepEstimateText.Visibility = Visibility.Collapsed;
        view.StepValidationState.Visibility = Visibility.Collapsed;

        // #35 아래 띠: 인라인은 입력 칸 · 목록 줄 포커스가 나갈 때 CommitInlineStepEdit가 적용하고, 줄을 바꿀 때는 초안 확인(ResolvePendingStepDraft)이 뜬다.
        view.StepInspectorFooter.Visibility = Visibility.Collapsed;
    }

    // loc:Tr와 같은 언어 변경 바인딩을 코드에서 붙인다.
    private static void BindTr(FrameworkElement target, DependencyProperty property, string korean) =>
        target.SetBinding(property, (System.Windows.Data.BindingBase)new global::OpenVisionLab.MachineStudio.Localization.TrExtension(korean).ProvideValue(null!));

    private static void MoveToInlineButtonBar(SequenceStepInspectorView view, Button button, string label, double rightMargin)
    {
        if (BindingOperations.GetBindingBase(button, ContentControl.ContentProperty) is { } original)
            button.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, original);
        BindTr(button, ContentControl.ContentProperty, label);
        button.Margin = new Thickness(0, 0, rightMargin, 0);
        button.Padding = new Thickness(0, 2, 0, 2);
        button.Visibility = Visibility.Visible;
        view.StepButtonWrap.Children.Remove(button);
        view.StepInlineButtonGrid.Children.Add(button);
    }
}
