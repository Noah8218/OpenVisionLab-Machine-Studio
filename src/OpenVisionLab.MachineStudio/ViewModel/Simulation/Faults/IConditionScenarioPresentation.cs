namespace OpenVisionLab.MachineStudio.ViewModel;

public interface IConditionScenarioPresentation
{
    bool IsActive { get; }
    bool IsConfigured { get; }
    long ExecutedTicks { get; }
    string StateText { get; }
    string ProgressText { get; }
    string HealthText { get; }
}

internal sealed class InactiveConditionScenarioPresentation : IConditionScenarioPresentation
{
    public bool IsActive => false;
    public bool IsConfigured => false;
    public long ExecutedTicks => 0;
    public string StateText => string.Empty;
    public string ProgressText => string.Empty;
    public string HealthText => string.Empty;
}
