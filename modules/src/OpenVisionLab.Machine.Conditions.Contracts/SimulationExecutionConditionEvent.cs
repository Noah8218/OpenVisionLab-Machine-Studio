using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Core.History;

public sealed record SimulationExecutionConditionEvent(
    string ConditionId,
    SimulationExecutionConditionKind Kind,
    string TargetId,
    string? StepId,
    int Seed,
    long EventNumber,
    bool Applied,
    string RawValue,
    string AppliedValue,
    long TickIndex,
    TimeSpan SimulationTime,
    string Phase,
    string? SequenceId = null,
    string? InstanceId = null);
