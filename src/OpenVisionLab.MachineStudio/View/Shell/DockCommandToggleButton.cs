using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls.Primitives;

namespace OpenVisionLab.MachineStudio.View.Shell;

/// <summary>Dock tabs select through their command for both pointer and automation activation.</summary>
public sealed class DockCommandToggleButton : ToggleButton
{
    protected override AutomationPeer OnCreateAutomationPeer() => new DockCommandToggleButtonAutomationPeer(this);

    internal void InvokeAutomationClick() => OnClick();
}

internal sealed class DockCommandToggleButtonAutomationPeer(DockCommandToggleButton owner) : ToggleButtonAutomationPeer(owner), IToggleProvider, IInvokeProvider
{
    public override object? GetPattern(PatternInterface patternInterface) =>
        patternInterface is PatternInterface.Toggle or PatternInterface.Invoke ? this : base.GetPattern(patternInterface);

    ToggleState IToggleProvider.ToggleState => owner.IsChecked switch
    {
        true => ToggleState.On,
        false => ToggleState.Off,
        null => ToggleState.Indeterminate
    };

    void IToggleProvider.Toggle() => Activate();
    void IInvokeProvider.Invoke() => Activate();

    private void Activate()
    {
        if (!owner.IsEnabled) throw new ElementNotEnabledException();
        owner.InvokeAutomationClick();
    }
}
