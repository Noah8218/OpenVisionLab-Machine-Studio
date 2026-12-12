using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.Machine.Simulation.Engine;

internal sealed record SimulationConditionScheduledFaultInjectionContext(
    object? Schedule,
    long ScenarioTick,
    IList<ServoAxisComponent> Axes,
    DeterministicSignalHub SignalHub,
    DeterministicMachineLayout? MachineLayout,
    IFaultCommandPort FaultCommandHandler,
    long CommandBoundaryTick,
    TimeSpan CommandBoundaryTime);

internal sealed record SimulationConditionScheduledFaultInjectionEvent(
    string Category,
    string Code,
    string Message,
    string? CommandId);

internal sealed record SimulationConditionScheduledFaultInjectionOutcome(
    bool? ScheduledFaultActive = null,
    bool? ConditionScenarioActive = null,
    IReadOnlyList<SimulationConditionScheduledFaultInjectionEvent>? Events = null);

