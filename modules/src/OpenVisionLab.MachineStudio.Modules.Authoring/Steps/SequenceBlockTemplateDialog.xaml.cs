using System.Windows;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: 메뉴 "스텝 묶음 넣기(블록 템플릿)…"가 여는 창(시안 83). 템플릿 · 장치 · 삽입 위치를 고르면 시퀀스 편집기에 스텝 묶음을 편집 1건으로 넣는다.
/// 흐름: 호출자(메뉴)가 Open(소유 창, 시퀀스 편집기)을 부른다 → 모달 → [삽입]이 성공하면 닫고, 실패하면 사유를 창 안에 둔 채 열려 있다.
/// 상태: 창이 열려 있는 동안 편집기를 바꿀 수 없도록 모달로 띄운다. 배율은 열 때 한 번의 값을 내용에 건다.
/// 연관 클래스: SequenceBlockTemplateDialogViewModel(입력 · 삽입), RenameRecipeDialog(같은 틀).
/// </summary>
public partial class SequenceBlockTemplateDialog : Window
{
    public SequenceBlockTemplateDialog(SequenceBlockTemplateDialogViewModel viewModel, double scale)
    {
        InitializeComponent();
        DataContext = viewModel;
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        viewModel.CloseRequested += Close;
        Closed += (_, _) => viewModel.CloseRequested -= Close;
    }

    /// <summary>창을 띄운다. modal이 false면 편집기를 막지 않는 비모달(화면 덤프용)이다.</summary>
    public static SequenceBlockTemplateDialog Open(Window? owner, SequenceEditorViewModel editor, bool modal = true,
        SequenceStepEditorItem? anchor = null, OpenVisionLab.Machine.Sequence.Authoring.SequenceInsertBranchPath path = default)
    {
        var scale = owner is { ActualWidth: > 0, ActualHeight: > 0 } ? ShellScale.GetScale(owner.ActualWidth, owner.ActualHeight) : 1.0;
        var dialog = new SequenceBlockTemplateDialog(new SequenceBlockTemplateDialogViewModel(editor, anchor, path), scale)
        {
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        if (modal) dialog.ShowDialog(); else dialog.Show();
        return dialog;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
