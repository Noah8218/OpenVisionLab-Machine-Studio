using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace OpenVisionLab.MachineStudio.View.Shell;

public partial class RuntimeAlarmBandView : UserControl
{
    public RuntimeAlarmBandView()
    {
        InitializeComponent();
        RuntimeAlarmBandDisableCondition.Click += OnRepairButtonClick;
        RuntimeAlarmBandSwitchBuiltIn.Click += OnRepairButtonClick;
    }

    // 명령이 끝나면 이 단추가 Collapsed가 되어 키보드 포커스를 잃으므로, 포커스가 있었다면 남은 단추로 옮긴다.
    private void OnRepairButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsKeyboardFocused: true }) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            var neighbor = ReferenceEquals(sender, RuntimeAlarmBandDisableCondition) ? RuntimeAlarmBandSwitchBuiltIn : RuntimeAlarmBandDisableCondition;
            foreach (var button in new[] { neighbor, RuntimeAlarmBandOpenIntegration, RuntimeAlarmBandGoToCause, RuntimeAlarmBandDismiss })
            {
                if (!ReferenceEquals(button, sender) && button.IsVisible && button.IsEnabled)
                {
                    button.Focus();
                    return;
                }
            }
        }));
    }
}
