using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: "회전 테이블 NG 배출 칸 고르기" 창의 표시. 고른 값은 DataContext(TableNgSlotDialogViewModel).Choice에 남고, 창은 닫기 요청만 따른다.
/// 흐름: 호출하는 쪽이 Owner를 정하고 ShowDialog → 단추를 누르면 true로 닫힌다. 창 오른쪽 위 닫기 · Esc로 닫으면 Choice는 Closed 그대로다.
/// 연관 클래스: TableNgSlotDialogViewModel, TableNgSlots.Resolve.
/// </summary>
internal partial class TableNgSlotDialog : Window
{
    private readonly TableNgSlotDialogViewModel _viewModel;

    internal TableNgSlotDialog(TableNgSlotDialogViewModel model, double scale)
    {
        _viewModel = model;
        DataContext = model;
        InitializeComponent();
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        _viewModel.CloseRequested += OnCloseRequested;
        Closed += (_, _) => _viewModel.CloseRequested -= OnCloseRequested;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
        // 열자마자 Tab 없이 방향키 · Enter로 고를 수 있게 첫 단추에 초점을 둔다(Enter는 추천 칸 기본 단추가 받는다).
        Loaded += (_, _) => MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void OnCloseRequested() => DialogResult = true;
}
