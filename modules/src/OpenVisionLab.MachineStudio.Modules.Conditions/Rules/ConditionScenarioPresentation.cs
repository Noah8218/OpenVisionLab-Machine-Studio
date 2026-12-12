using OpenVisionLab;
using OpenVisionLab.Machine.Simulation.Scenarios;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed class ConditionScenarioPresentation(DeterministicConditionScenarioSnapshot scenario) : IConditionScenarioPresentation
{
    public bool IsActive => scenario.IsActive;
    public bool IsConfigured => scenario.IsConfigured;
    public long ExecutedTicks => scenario.ExecutedTicks;

    public string StateText => !scenario.IsConfigured
        ? OpenVisionLanguageService.T("Simulation.ScenarioNotConfigured")
        : OpenVisionLanguageService.T(
            $"Simulation.ConditionState.{scenario.State}",
            scenario.State.ToString(),
            scenario.State.ToString());
    public string ProgressText => !scenario.IsConfigured
        ? OpenVisionLanguageService.T("Simulation.ScenarioNoProgress")
        : string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Simulation.ScenarioProgress"),
            scenario.ExecutedTicks,
            scenario.DurationTicks);
    public string HealthText => !scenario.IsConfigured
        ? OpenVisionLanguageService.T("Simulation.ScenarioNoHealth")
        : string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Simulation.ScenarioHealth"),
            scenario.HealthScore);
}
