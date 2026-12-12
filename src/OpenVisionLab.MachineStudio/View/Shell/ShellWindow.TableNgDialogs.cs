using System.Windows;
using OpenVisionLab.MachineStudio.View.Dialogs;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Shell;

public partial class ShellWindow
{
    // 뷰모델은 Window를 모르므로 회전 테이블 NG 배출 칸 고르기 창 띄우기를 DataContext가 정해질 때 여기서 채운다(AttachImageSetDialogs와 같은 방식).
    private void AttachTableNgDialogs(MainViewModel? viewModel)
    {
        if (viewModel is null) return;
        viewModel.TableNgSlotPrompt = (info, isRepick) =>
        {
            var model = new TableNgSlotDialogViewModel(info, isRepick);
            new TableNgSlotDialog(model, ShellScale.GetScale(ActualWidth, ActualHeight))
            {
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            }.ShowDialog();
            return model.Choice;
        };
    }
}
