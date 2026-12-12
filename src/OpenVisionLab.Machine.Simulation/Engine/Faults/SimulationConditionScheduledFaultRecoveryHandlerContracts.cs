using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.Machine.Simulation.Engine;

internal sealed record SimulationConditionScheduledFaultRecoveryState(
    bool ScheduledFaultActive,
    bool InterruptedAutomaticRun,
    string? ActiveSequenceId,
    SimulationControlOwner ControlOwner,
    bool AutomaticRunActive,
    bool AutomaticRunWaitingForRepeat,
    int AutomaticRunRemainingDelayTicks);

internal sealed record SimulationConditionScheduledFaultRecoveryContext(
    object? Schedule,
    bool RestartSequence,
    string? CommandId,
    SimulationConditionScheduledFaultRecoveryState State,
    IList<ServoAxisComponent> Axes,
    DeterministicSignalHub SignalHub,
    DeterministicMachineLayout? MachineLayout,
    IReadOnlyDictionary<string, DeterministicSequenceExecutor> SequenceExecutors,
    IFaultCommandPort FaultCommandHandler,
    long CommandBoundaryTick,
    TimeSpan CommandBoundaryTime);

internal sealed record SimulationConditionScheduledFaultRecoveryEvent(
    string Category,
    string Code,
    string Message,
    string? CommandId);

internal sealed record SimulationConditionScheduledFaultRecoveryOutcome(
    SimulationConditionScheduledFaultRecoveryState? State = null,
    IReadOnlyList<SimulationConditionScheduledFaultRecoveryEvent>? Events = null);

