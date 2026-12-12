using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Simulation.Faults;

public static class ScheduledFaultKinds
{
    public static SimulationFaultKind ToEngineFaultKind(this TestScenarioFaultKind kind) => kind switch
    {
        TestScenarioFaultKind.StuckDigitalInput => SimulationFaultKind.StuckDigitalInput,
        TestScenarioFaultKind.CylinderTravelBlocked => SimulationFaultKind.CylinderTravelBlocked,
        _ => SimulationFaultKind.AxisMotionBlocked
    };
}
