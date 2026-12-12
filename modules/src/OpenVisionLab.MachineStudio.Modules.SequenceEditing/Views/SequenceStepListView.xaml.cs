using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Sequence;

/// <summary>
/// 역할: 시퀀스 편집 화면 왼쪽 탐색의 [스텝] 목록. 줄은 "이름 #번호 값"이고 선택한 줄 아래에 스텝 속성을 펼친다.
/// 흐름: 줄 선택 = SequenceEditorViewModel.SelectedStep 설정(흐름도 노드 선택과 같은 값) → 선택 줄만 IsInline 속성 부품을 만든다.
/// 상태: 자체 상태 없음. 선택과 초안(StepDraft*)은 SequenceEditorViewModel이 소유하고 선택은 저장·실행을 일으키지 않는다.
/// 연관 클래스: SequenceStepInspectorView(인라인 모드로 재사용), SequenceEditorViewModel(DataContext), LeftToolRegionView(배치).
/// </summary>
public partial class SequenceStepListView : UserControl, ISequenceStepListView
{
    public static readonly DependencyProperty IsAttachedModeProperty = DependencyProperty.Register(
        nameof(IsAttachedMode), typeof(bool), typeof(SequenceStepListView), new PropertyMetadata(false));

    /// <summary>
    /// 시안 v26 E23 · R09: 1. 장비 배치 목록 [스텝] 모드. 줄은 "#05 이름" 한 줄(말줄임, 전체 이름은 도움말)이고 펼침 화살표 · 줄 안 펼침 속성이 없다.
    /// 속성은 옆 [속성] 열이 보이고, 고른 줄만 흰 바탕 + 아래 줄(대상 장치 · 값)로 그 열과 붙어 보인다(장치 모드와 같은 붙은 행).
    /// </summary>
    public bool IsAttachedMode { get => (bool)GetValue(IsAttachedModeProperty); set => SetValue(IsAttachedModeProperty, value); }

    /// <summary>붙은 행 겹침(ShellWindow.EquipmentLink)이 잇는 고른 줄. 줄이 목록 보이는 범위 밖이면 null.</summary>
    public FrameworkElement? LinkedRowElement
    {
        get
        {
            if (!IsAttachedMode || SequenceStepList.SelectedItem is not { } selected) return null;
            if (SequenceStepList.ItemContainerGenerator.ContainerFromItem(selected) is not ListBoxItem row || !row.IsVisible || row.ActualHeight < 4) return null;
            var listBounds = new Rect(SequenceStepList.RenderSize);
            var rowBounds = row.TransformToAncestor(SequenceStepList).TransformBounds(new Rect(row.RenderSize));
            return listBounds.Contains(new Point(rowBounds.Left + 1, rowBounds.Top + 1)) && rowBounds.Bottom <= listBounds.Bottom + 1 ? row : null;
        }
    }

    public SequenceStepListView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is OpenVisionLab.MachineStudio.ViewModel.SequenceEditorViewModel old)
            {
                old.StepListRevealRequested -= OnRevealRequested;
                old.StepListFollowGuard = null;
            }
            if (e.NewValue is not OpenVisionLab.MachineStudio.ViewModel.SequenceEditorViewModel editor) return;
            editor.StepListRevealRequested += OnRevealRequested;
            // 따라가지 않는 조건(spec5:1002): 이 목록의 칸에 포커스가 있을 때 · 왼쪽이 장치 모드라 목록이 안 보일 때.
            editor.StepListFollowGuard = () => IsVisible && !IsKeyboardFocusWithin;
        };
    }

    private void OnRevealRequested(object? sender, OpenVisionLab.MachineStudio.ViewModel.SequenceStepEditorItem step) =>
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            if (IsLoaded && IsVisible &&
                ReferenceEquals(DataContext, sender) &&
                DataContext is OpenVisionLab.MachineStudio.ViewModel.SequenceEditorViewModel editor &&
                ReferenceEquals(editor.SelectedStep, step) && step.IsListExpanded && SequenceStepList.Items.Contains(step))
            {
                SequenceStepList.ScrollIntoView(step);
            }
        });

    private void OnStepRowPressed(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement row && DataContext is SequenceEditorViewModel editor)
            editor.PressStepRowCommand.Execute(row.DataContext);
    }

    // 선택이 거부되어(초안 확인 취소) 줄 누름 표시가 남지 않게 마우스를 뗄 때 지운다.
    private void OnStepRowReleased(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        (DataContext as OpenVisionLab.MachineStudio.ViewModel.SequenceEditorViewModel)?.ReleaseStepRowCommand.Execute(null);

    // 값을 바꾸고 포커스를 옮기면 반영한다. 바인딩이 LostFocus에서 값을 넘기므로 한 박자 늦춰 호출한다.
    private void OnStepEditorLostKeyboardFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        if (e.OriginalSource is not (TextBox or ComboBox or CheckBox)) return;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
            () => (DataContext as OpenVisionLab.MachineStudio.ViewModel.SequenceEditorViewModel)?.CommitInlineStepCommand.Execute(null));
    }

    internal void FocusStepName(SequenceStepEditorItem step) => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
    {
        if (!IsVisible || DataContext is not SequenceEditorViewModel editor || !ReferenceEquals(editor.SelectedStep, step)) return;
        SequenceStepList.ScrollIntoView(step);
        SequenceStepList.UpdateLayout();
        if (SequenceStepList.ItemContainerGenerator.ContainerFromItem(step) is not ListBoxItem row) return;
        var inspector = SequenceStepContextMenu.Descendants(row).OfType<SequenceStepInspectorView>().FirstOrDefault();
        if (inspector?.FindName("StepDraftName") is TextBox { IsVisible: true, IsEnabled: true } name)
        {
            name.Focus();
            name.SelectAll();
        }
    });
}

/// <summary>종류 칩 켜짐: 값 0(칩 키)과 값 1(SequenceEditorViewModel.StepListKindFilter)이 같으면 true. 빈 키 = 전체.</summary>
public sealed class StepKindChipCheckedConverter : System.Windows.Data.IMultiValueConverter
{
    public static readonly StepKindChipCheckedConverter Instance = new();

    public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        values.Length > 1 && values[0] is string key && string.Equals(key, values[1] as string ?? string.Empty, StringComparison.Ordinal);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// 줄 오른쪽 값 요약(명세 A3-7): 값이 있으면 값, 없으면 "N s" 타임아웃, 둘 다 없으면 종류 이름. 신호 값은 "ON"/"OFF", 촬영 레시피 default는 "기본".
/// 표시만 바꾸고 저장 값·흐름도·표 문구는 바꾸지 않는다. 값 0은 항목, 1·2는 변경 알림용 바인딩이다.
/// </summary>
public sealed class StepRowValueConverter : System.Windows.Data.IMultiValueConverter
{
    public static readonly StepRowValueConverter Instance = new();

    public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        if (values[0] is not OpenVisionLab.MachineStudio.ViewModel.SequenceStepEditorItem step) return values.Length > 1 ? values[1] ?? string.Empty : string.Empty;
        return RowValueText(step);
    }

    public static string RowValueText(OpenVisionLab.MachineStudio.ViewModel.SequenceStepEditorItem step)
    {
        string parameter0 = step.Parameter?.Trim() ?? string.Empty;
        bool? signal = bool.TryParse(parameter0, out bool parsed) ? parsed : parameter0 == "1" ? true : parameter0 == "0" ? false : null;
        string value = step.Action switch
        {
            OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.SetSignal or OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.WaitSignal or OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.IfSignal when signal is { } on => on ? "ON" : "OFF",
            OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.WaitSignal => parameter0,
            OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.Delay => parameter0.Length > 0 ? parameter0 + " s" : string.Empty,
            OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.WaitAxisDone when parameter0.Length == 0 || string.Equals(parameter0, "axisDone", StringComparison.OrdinalIgnoreCase) => string.Empty,
            OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.TriggerCamera when string.Equals(parameter0, "default", StringComparison.OrdinalIgnoreCase) => OpenVisionLab.OpenVisionLanguageService.T("Seq.RecipeDefault"),
            _ => step.StepListParameterText?.Trim() ?? string.Empty
        };
        if (value.Length > 0 && value != "—") return value;
        if (step.TimeoutMs > 0) return (step.TimeoutMs / 1000m).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "s";
        return step.StepListActionText;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
