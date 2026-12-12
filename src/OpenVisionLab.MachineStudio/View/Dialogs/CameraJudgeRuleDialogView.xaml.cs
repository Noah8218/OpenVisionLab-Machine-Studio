using System.Windows;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: "판정 규칙 편집" 창. NG 면적 기준 입력을 CameraJudgeRuleViewModel.ApplyPreview에 넘기고 성공할 때만 닫는다.
/// 흐름: CameraJudgeRuleViewModel.ShowDialog → Show(owner, vm) → ShowDialog. [취소]는 미리보기 값을 바꾸지 않는다.
/// 연관 클래스: CameraJudgeRuleViewModel(값 · 검증), RunSettingsDialogView(같은 외형), ShellScale(배율 규칙).
/// </summary>
public partial class CameraJudgeRuleDialogView : Window
{
    public CameraJudgeRuleDialogView(CameraJudgeRuleViewModel viewModel, double scale)
    {
        DataContext = viewModel;
        InitializeComponent();
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        viewModel.PreviewAccepted += OnPreviewAccepted;
        Closed += (_, _) => viewModel.PreviewAccepted -= OnPreviewAccepted;
    }

    internal static bool? Show(Window? owner, CameraJudgeRuleViewModel viewModel)
    {
        var dialog = new CameraJudgeRuleDialogView(viewModel, owner is null ? 1 : ShellScale.GetScale(owner.ActualWidth, owner.ActualHeight));
        if (owner is not null)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        return dialog.ShowDialog();
    }

    private void OnPreviewAccepted() => DialogResult = true;
}
