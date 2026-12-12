using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Engine;

namespace OpenVisionLab.Machine.Simulation.Faults;

/// <summary>Execution-condition targets and validation exposed by the conditions engine module.</summary>
public interface IExecutionConditionCatalog
{
    IReadOnlyList<SimulationExecutionConditionTarget> GetTargets(SimulationRuntimeConfiguration configuration);
    IReadOnlyList<string> Validate(SimulationRuntimeConfiguration configuration, SimulationExecutionConditions conditions);
    bool RequestsLocalExternalResponder(SimulationExecutionConditions? conditions);
    bool CanUseLocalExternalResponder(SimulationRuntimeConfiguration configuration, SimulationExecutionConditions? conditions);
    bool RequiresLocalExternalResponder(SimulationRuntimeConfiguration configuration);
}

public sealed record SimulationExecutionConditionStep(string SequenceId, string StepId);

public sealed record SimulationExecutionConditionTarget(SimulationExecutionConditionKind Kind, string TargetId,
    string Name, string? ComponentId, string? UnitId, IReadOnlyList<string> StepIds)
{
    public IReadOnlyList<SimulationExecutionConditionStep> Steps { get; init; } = [];
    public string? Unit { get; init; }
}
