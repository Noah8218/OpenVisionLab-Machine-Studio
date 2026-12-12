using System.Windows;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: [장비·공정 → 레이어·격리 설정…]이 여는 "레이어 · 시뮬레이션 장면 표시" 창(시안 r43Layers). [표시 적용]을 누를 때만 장면 표시를 바꾸고, [취소]는 아무것도 바꾸지 않는다.
/// 연관 클래스: SceneLayerDialogViewModel, MachineLayoutViewModel.SceneItems(표시 거르기).
/// </summary>
public partial class SceneLayerDialog : Window
{
    public SceneLayerDialog(SceneLayerDialogViewModel viewModel, double scale)
    {
        InitializeComponent();
        DataContext = viewModel;
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        viewModel.CloseRequested += Close;
        Closed += (_, _) => viewModel.CloseRequested -= Close;
    }

    /// <summary>창을 띄운다. modal이 false면 비모달(화면 캡처용)이다.</summary>
    public static SceneLayerDialog Open(Window? owner, SceneLayerDialogViewModel viewModel, bool modal = true)
    {
        var scale = owner is { ActualWidth: > 0, ActualHeight: > 0 } ? ShellScale.GetScale(owner.ActualWidth, owner.ActualHeight) : 1.0;
        var dialog = new SceneLayerDialog(viewModel, scale)
        {
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        if (modal) dialog.ShowDialog(); else dialog.Show();
        return dialog;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
