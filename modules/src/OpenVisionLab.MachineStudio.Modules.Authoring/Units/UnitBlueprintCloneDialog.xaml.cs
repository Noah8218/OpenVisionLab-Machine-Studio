using System.Windows;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: [장비·공정 → 현재 유닛 복제 검토…]와 보관 청사진 [배치/외부 참조 검토]가 여는 "유닛 청사진 · 원자적 복제" 창(시안 r43Blueprint).
/// 흐름: 호출자가 Open을 부른다 → 모달 → [청사진 명시 복제]가 성공하면 닫고, 실패하면 원인을 창 안에 둔 채 열려 있다(레시피는 그대로).
/// 연관 클래스: UnitBlueprintCloneDialogViewModel(미리보기 · 반영), SequenceBlockTemplateDialog(같은 틀).
/// </summary>
public partial class UnitBlueprintCloneDialog : Window
{
    public UnitBlueprintCloneDialog(UnitBlueprintCloneDialogViewModel viewModel, double scale)
    {
        InitializeComponent();
        DataContext = viewModel;
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        Loaded += (_, _) =>
        {
            if (ProcessTemplateBox.IsVisible) ProcessTemplateBox.Focus();
            else { CloneXBox.Focus(); CloneXBox.SelectAll(); }
        };
        viewModel.CloseRequested += Close;
        Closed += (_, _) => viewModel.CloseRequested -= Close;
    }

    /// <summary>창을 띄운다. modal이 false면 비모달(화면 캡처용)이다.</summary>
    public static UnitBlueprintCloneDialog Open(Window? owner, UnitBlueprintCloneDialogViewModel viewModel, bool modal = true)
    {
        var scale = owner is { ActualWidth: > 0, ActualHeight: > 0 } ? ShellScale.GetScale(owner.ActualWidth, owner.ActualHeight) : 1.0;
        var dialog = new UnitBlueprintCloneDialog(viewModel, scale)
        {
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        if (modal) dialog.ShowDialog(); else dialog.Show();
        return dialog;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
