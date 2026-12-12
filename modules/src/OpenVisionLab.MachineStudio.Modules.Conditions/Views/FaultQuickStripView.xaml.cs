using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Simulation;

/// <summary>
/// 역할: 이상 조건 띠. 표시 상태는 모두 EquipmentFaultsViewModel(DataContext)이 가진다. 접힘은 화면 상태일 뿐 저장하지 않는다.
/// 시안 v26 R13: 띠에는 켠 조건만 보이고, [조건 추가 ▾]가 아직 띠에 없는 조건 목록을 메뉴로 연다(누르면 그 줄이 띠에 들어간다).
/// </summary>
public partial class FaultQuickStripView : UserControl
{
    public FaultQuickStripView() => InitializeComponent();

    private void OnAddConditionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || DataContext is not EquipmentFaultsViewModel faults) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        if (TryFindResource("Ovl.ContextMenu") is Style menuStyle) menu.Style = menuStyle;
        var options = faults.AddableConditions;
        if (options.Count == 0)
            menu.Items.Add(new MenuItem { Header = OpenVisionLanguageService.T("V26Ver.NothingToAdd"), IsEnabled = false });
        foreach (var option in options)
            menu.Items.Add(new MenuItem { Header = option.Label, Command = faults.AddConditionCommand, CommandParameter = option });
        menu.IsOpen = true;
    }
}
