using System.Windows;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

internal static class SequenceGenerationInfo
{
    /// <summary>
    /// "자동 생성 상태" 창. 흐름도 칩과 하단 도크 칩(MainViewModel.ShowSequenceGenerationInfoCommand)이 같은 창을 쓴다.
    /// [다시 만들기] · [자동 생성 끄기]는 그 명령을 지금 실행할 수 있을 때만 두고, 누르면 그 명령을 그대로 실행한다.
    /// </summary>
    internal static void Show(Window? owner, MainViewModel main)
    {
        var editor = main.SequenceEditor;
        var command = editor.GenerationInfoAction switch
        {
            SequenceGenerationInfoAction.Regenerate => main.GenerateUnitSequenceCommand,
            SequenceGenerationInfoAction.TurnOff => main.TurnOffSequenceGenerationCommand,
            _ => null
        };
        if (command?.CanExecute(null) != true) command = null;
        var close = OpenVisionLab.OpenVisionLanguageService.Tr("닫기");
        var result = OpenVisionLab.Wpf.MessageDialogs.WpfMessageDialog.Show(owner, new OpenVisionLab.Wpf.MessageDialogs.WpfMessageDialogOptions
        {
            Title = OpenVisionLab.OpenVisionLanguageService.Tr("자동 생성 상태"),
            Message = editor.GenerationStateText + Environment.NewLine + Environment.NewLine + editor.GenerationHintText,
            DefaultResult = command is null ? OpenVisionLab.Wpf.MessageDialogs.WpfMessageDialogResult.OK : OpenVisionLab.Wpf.MessageDialogs.WpfMessageDialogResult.No,
            PrimaryButtonText = command is null ? close : editor.GenerationInfoActionText,
            SecondaryButtonText = command is null ? string.Empty : close
        });
        if (command is not null && result == OpenVisionLab.Wpf.MessageDialogs.WpfMessageDialogResult.Yes) command.Execute(null);
    }
}
