using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: "실행 설정" 창의 표시와 단추 누름을 RunSettingsDialogViewModel 호출과 창 닫기로 옮긴다.
/// 흐름: ShellWindow가 만들어 Owner를 정하고 ShowDialog → [적용]은 TryApply가 성공할 때만 닫고, 실패하면 열어 둔 채 이유를 보인다.
/// 상태: 값은 DataContext(RunSettingsDialogViewModel)에만 두고, 배율은 만들 때 받은 한 번의 값을 내용에 건다.
/// 연관 클래스: RunSettingsDialogViewModel(값 · 적용), MaterialFlowSettingsViewModel(RunSettingsPrompt가 이 창을 띄움), ShellScale(배율 규칙).
/// </summary>
public partial class RunSettingsDialogView : Window
{
    public RunSettingsDialogView(RunSettingsDialogViewModel viewModel, double scale)
    {
        viewModel.CloseRequested += OnCloseRequested;
        Closed += (_, _) => viewModel.CloseRequested -= OnCloseRequested;
        DataContext = viewModel;
        InitializeComponent();
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        WindowWorkArea.Track(this);
    }

    private void OnConditionComboLoaded(object sender, RoutedEventArgs e)
    {
        ConditionComboBox.ApplyTemplate();
        if (ConditionComboBox.Template?.FindName("Tg", ConditionComboBox) is not ToggleButton toggle) return;

        // The transparent Ovl template toggle has no intrinsic size.
        toggle.SetCurrentValue(HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        toggle.SetCurrentValue(VerticalAlignmentProperty, VerticalAlignment.Stretch);
    }

    private void OnCloseRequested(bool accepted) => DialogResult = accepted;
}
