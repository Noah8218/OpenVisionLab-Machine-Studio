using System.Windows;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: 결과 분석의 "Labeling으로 내보내기" 미리보기 창(시안 labelExportDlg). 값은 LabelingExportPreviewViewModel이 만들고, 창은 [닫기] · Esc로만 닫힌다.
/// 흐름: RunHistoryView가 고른 실행 기록으로 만들어 Owner를 정하고 ShowDialog. 파일을 쓰지 않는다(규격 확정 전).
/// </summary>
public partial class LabelingExportPreviewDialog : Window
{
    internal LabelingExportPreviewDialog(LabelingExportPreviewViewModel viewModel, double scale)
    {
        DataContext = viewModel;
        InitializeComponent();
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        WindowWorkArea.Track(this);
        Loaded += (_, _) => CloseButton.Focus();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
