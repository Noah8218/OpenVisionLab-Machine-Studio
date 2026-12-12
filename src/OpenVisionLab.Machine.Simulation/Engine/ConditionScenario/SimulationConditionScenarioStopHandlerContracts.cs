using OpenVisionLab.Machine.Simulation.Commands;

namespace OpenVisionLab.Machine.Simulation.Engine;

internal sealed record SimulationConditionScenarioStopContext(
    bool ScenarioActive,
    object? Profile,
    long ExecutedTicks,
    SimulationConditionScheduledFaultRecoveryContext RecoveryContext,
    IScheduledFaultRecoveryPort RecoveryHandler);

internal sealed record SimulationConditionScenarioStopState(
    bool ScenarioActive,
    object? LastTransition,
    SimulationConditionScheduledFaultRecoveryState RecoveryState);

internal sealed record SimulationConditionScenarioStopEvent(
    string Category,
    string Code,
    string Message,
    string? CommandId);

internal sealed record SimulationConditionScenarioStopOutcome(
    SimulationCommandResult Result,
    SimulationConditionScenarioStopState? State = null,
    IReadOnlyList<SimulationConditionScenarioStopEvent>? Events = null);

