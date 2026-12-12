using System.Windows;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: "Ghost · 미적용 영상 변형 미리보기" 창의 표시. 값 · 복사 동작은 DataContext(GhostPreviewViewModel)가 맡고, 창은 복사 뒤 닫기만 따른다.
/// 연관 클래스: GhostPreviewViewModel, ShellWindow.ImageSetDialogs(창 띄우기).
/// </summary>
public partial class GhostPreviewDialog : Window
{
    private readonly GhostPreviewViewModel _viewModel;

    internal GhostPreviewDialog(GhostPreviewViewModel viewModel, double scale)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        WindowWorkArea.Track(this);
        _viewModel.CloseRequested += OnCloseRequested;
        Closed += (_, _) => _viewModel.CloseRequested -= OnCloseRequested;
    }

    private void OnCloseRequested() => DialogResult = true;
}
