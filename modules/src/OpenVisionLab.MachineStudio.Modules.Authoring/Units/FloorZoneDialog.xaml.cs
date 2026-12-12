using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: [장비·공정 → 바닥 구역 좌표 입력…]이 여는 창(시안 "바닥 구역 · 좌표 입력" → "바닥 구역 · 변경 미리보기").
/// 흐름: 좌표를 넣고 [포함 대상 미리보기] → 같은 창이 미리보기로 바뀐다 → [구역 적용]이 성공하면 닫는다. 실패 원인은 창 안에 남는다.
/// 연관 클래스: FloorZoneDialogViewModel(입력 · 미리보기 · 반영).
/// </summary>
public partial class FloorZoneDialog : Window
{
    public FloorZoneDialog(FloorZoneDialogViewModel viewModel, double scale)
    {
        InitializeComponent();
        DataContext = viewModel;
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        Loaded += (_, _) => { ZoneX0Box.Focus(); ZoneX0Box.SelectAll(); };
        viewModel.CloseRequested += Close;
        Closed += (_, _) => viewModel.CloseRequested -= Close;
        ZoneNameBox.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { ZoneNameBox.Focus(); ZoneNameBox.SelectAll(); });
        };
    }

    /// <summary>창을 띄운다. modal이 false면 비모달(화면 캡처용)이다.</summary>
    public static FloorZoneDialog Open(Window? owner, FloorZoneDialogViewModel viewModel, bool modal = true)
    {
        var scale = owner is { ActualWidth: > 0, ActualHeight: > 0 } ? ShellScale.GetScale(owner.ActualWidth, owner.ActualHeight) : 1.0;
        var dialog = new FloorZoneDialog(viewModel, scale)
        {
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        if (modal) dialog.ShowDialog(); else dialog.Show();
        return dialog;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
