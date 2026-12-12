using Microsoft.Win32;
using System.Windows;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: 시안 07 "복구 파일 열기" 창. 파일 경로만 고르며 복구 파일 검사 · 병합 복원은 하지 않는다(호출 쪽이 SelectedPath로 처리).
/// 흐름: [파일 선택] → OpenFileDialog(JSON) → 경로 표시 · [현재 작업으로 열기] 켜짐 → 누르면 DialogResult=true.
/// 상태: SelectedPath만 가진다. 다른 파일을 다시 고르면 바뀌고, 고르기를 취소하면 이전 값을 유지한다.
/// </summary>
public partial class RecoveryFileOpenDialog : Window
{
    public RecoveryFileOpenDialog()
    {
        InitializeComponent();
        StartBandHint.Track(this);
    }

    /// <summary>고른 복구 파일 경로. [현재 작업으로 열기]로 닫혔을 때만 호출 쪽이 쓴다.</summary>
    public string? SelectedPath { get; private set; }

    /// <summary>창을 모달로 열어 [현재 작업으로 열기]로 닫히면 고른 경로를, 취소하면 null을 돌려준다.</summary>
    public static string? ShowDialog(Window? owner)
    {
        var dialog = new RecoveryFileOpenDialog();
        if (owner is not null) dialog.Owner = owner;
        return dialog.ShowDialog() == true ? dialog.SelectedPath : null;
    }

    private void OnPickClick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Filter = OpenVisionLanguageService.T("Recovery.DialogFilter"),
            CheckFileExists = true,
            Multiselect = false
        };
        if (picker.ShowDialog(this) != true) return;
        SelectedPath = picker.FileName;
        PathTextBox.Text = picker.FileName;
        OpenButton.IsEnabled = true;
        OpenButton.Focus();
    }

    private void OnOpenClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
