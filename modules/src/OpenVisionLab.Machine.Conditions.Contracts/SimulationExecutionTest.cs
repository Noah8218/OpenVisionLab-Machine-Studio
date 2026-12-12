using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Projects;

public enum ExecutionTestExpectedEnd { TimeoutStop, StepCompleted }

public sealed record SimulationExecutionTest(string Id, SimulationExecutionConditions Conditions);

/// <summary>The criterion travels with the run so later recipe edits cannot change its verdict.</summary>
public sealed record SimulationExecutionTestExpectation(string Name, string SequenceId, string StepId,
    int? ProductNumber, int Visit, ExecutionTestExpectedEnd End, int WaitMilliseconds)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ExecutionTestMaterialExpectation? Material { get; init; }

    public bool HasTarget(MachineProjectDocument project) =>
        project.Sequences.Any(sequence => sequence.Id == SequenceId && sequence.Steps.Any(step => step.Id == StepId));
}

public sealed record ExecutionTestMaterialExpectation(string? HeldLocationId, bool IsUnitLocation,
    int? HeldCount, int? HeldProductNumber, int? ExitedCount);
