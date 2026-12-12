using System.Windows;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: 위치만 고르는 [스텝 삽입] 창의 표시. 삽입은 StepInsertPositionViewModel이 하고, 성공하면 창을 닫는다.
/// 흐름: 호출하는 쪽이 Owner를 정하고 ShowDialog. [취소] · Esc는 아무것도 넣지 않고 닫는다.
/// 연관 클래스: StepInsertPositionViewModel, StepInsertPositionList.
/// </summary>
internal partial class StepInsertPositionDialog : Window
{
    private readonly StepInsertPositionViewModel _viewModel;

    internal StepInsertPositionDialog(StepInsertPositionViewModel model)
    {
        _viewModel = model;
        DataContext = model;
        InitializeComponent();
        _viewModel.Inserted += OnInserted;
        Closed += (_, _) => _viewModel.Inserted -= OnInserted;
        // 다른 테마 대화상자(SceneLayerDialog 등)와 같이 소유 창 크기의 배율을 내용에 건다. Owner는 생성 뒤에 정해지므로 창 핸들이 생길 때(크기 계산 전) 읽는다.
        SourceInitialized += (_, _) =>
        {
            double scale = Owner is { ActualWidth: > 0, ActualHeight: > 0 } owner ? Shell.ShellScale.GetScale(owner.ActualWidth, owner.ActualHeight) : 1.0;
            ScaleRoot.LayoutTransform = new System.Windows.Media.ScaleTransform(scale, scale);
        };
        // 열자마자 방향키 · Enter로 고를 수 있게 기본 선택 줄에 초점을 둔다.
        Loaded += (_, _) => PositionList.Focus();
    }

    private void OnInserted(object? sender, EventArgs args) => DialogResult = true;
}
