using System.Windows;
using System.Windows.Automation.Peers;

namespace OpenVisionLab.MachineStudio.Modules.Diagnostics;

public partial class ExternalTriggerBandView : System.Windows.Controls.UserControl
{
    public ExternalTriggerBandView() => InitializeComponent();

    // LiveSetting은 안내 TextBlock에 있다. 띠가 보이게 바뀔 때 그 피어에 알려야 낭독기가 읽는다.
    private void OnBandVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) UIElementAutomationPeer.FromElement(BandTitle)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
