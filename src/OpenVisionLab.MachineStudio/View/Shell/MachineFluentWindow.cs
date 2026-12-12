namespace OpenVisionLab.MachineStudio.View.Shell;

/// <summary>
/// Keeps the WPF-UI window type unambiguous beside the OpenVisionLab.Wpf namespace.
/// </summary>
public class MachineFluentWindow : global::Wpf.Ui.Controls.FluentWindow
{
    // 안쪽 TextBlock이 전역 양식 대신 상속으로 글자색을 받으므로, 창 기본 글자색을 테마(밝음/어두움)에 맞춘다.
    public MachineFluentWindow() => SetResourceReference(ForegroundProperty, "Ovl.text");
}
