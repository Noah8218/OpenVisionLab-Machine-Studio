using System.Windows;
using OpenVisionLab.MachineStudio.View.Dialogs;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Shell;

public partial class ShellWindow
{
    // 뷰모델은 Window를 모르므로 모듈 창이 쓸 소유 창과 배율을 DataContext가 정해질 때 여기서 채운다.
    private void AttachImageSetDialogs(MainViewModel? viewModel)
    {
        if (viewModel is null) return;
        viewModel.Camera.Shell = () => (this, ShellScale.GetScale(ActualWidth, ActualHeight));
    }
}
