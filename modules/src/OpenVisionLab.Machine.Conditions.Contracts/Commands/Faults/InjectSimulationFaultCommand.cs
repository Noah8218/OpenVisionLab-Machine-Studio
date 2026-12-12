using OpenVisionLab.Machine.Simulation.Faults;

namespace OpenVisionLab.Machine.Simulation.Commands;

public sealed class InjectSimulationFaultCommand : SimulationCommand
{
    public InjectSimulationFaultCommand(
        SimulationFaultKind kind,
        string targetId,
        bool? forcedValue = null,
        double? analogValue = null)
    {
        Kind = kind;
        TargetId = targetId;
        ForcedValue = forcedValue;
        AnalogValue = analogValue;
    }

    public SimulationFaultKind Kind { get; }
    public string TargetId { get; }
    public bool? ForcedValue { get; }
    public double? AnalogValue { get; }
}
