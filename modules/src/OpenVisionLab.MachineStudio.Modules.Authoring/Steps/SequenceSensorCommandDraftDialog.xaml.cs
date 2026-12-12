using System.Windows;
using System.Windows.Media;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: 시안 직접 연결의 두 창("직접 연결 · 키보드 선택" → "센서 → 명령 · 시퀀스 초안")을 한 창의 두 단계로 띄운다.
/// 흐름: 메뉴 · 스텝 넣기 창이 Open을 부른다 → [초안 검토]가 성공하면 같은 창이 초안 단계로 바뀐다 → [입력 적용]이 성공하면 닫는다.
/// 실패하면 사유를 창 안에 두고 열려 있다. 창이 열린 동안 편집기를 바꿀 수 없도록 모달로 띄운다.
/// 연관 클래스: SequenceSensorCommandDraftViewModel(입력 · 삽입), SequenceBlockTemplateDialog(같은 틀).
/// </summary>
public partial class SequenceSensorCommandDraftDialog : Window
{
    public SequenceSensorCommandDraftDialog(SequenceSensorCommandDraftViewModel viewModel, double scale)
    {
        InitializeComponent();
        DataContext = viewModel;
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        viewModel.CloseRequested += Close;
        viewModel.PropertyChanged += OnDraftStageChanged;
        Closed += (_, _) =>
        {
            viewModel.CloseRequested -= Close;
            viewModel.PropertyChanged -= OnDraftStageChanged;
        };
    }

    /// <summary>창을 띄운다. modal이 false면 편집기를 막지 않는 비모달(화면 덤프용)이다.</summary>
    public static SequenceSensorCommandDraftDialog Open(Window? owner, SequenceEditorViewModel editor, bool modal = true,
        SequenceStepEditorItem? anchor = null, SequenceInsertBranchPath path = default)
    {
        var scale = owner is { ActualWidth: > 0, ActualHeight: > 0 } ? ShellScale.GetScale(owner.ActualWidth, owner.ActualHeight) : 1.0;
        var dialog = new SequenceSensorCommandDraftDialog(new SequenceSensorCommandDraftViewModel(editor, anchor, path), scale)
        {
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        if (modal) dialog.ShowDialog(); else dialog.Show();
        return dialog;
    }

    private void OnDraftStageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SequenceSensorCommandDraftViewModel.IsDraftStage)) return;
        double width = ActualWidth;
        UpdateLayout();
        Left -= (ActualWidth - width) / 2;
        WaitStateBox.Focus();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
