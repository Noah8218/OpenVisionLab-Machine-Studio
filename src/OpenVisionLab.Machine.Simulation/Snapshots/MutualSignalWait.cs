using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Simulation.Snapshots;

public sealed record SignalWaitDependency(string UnitId, string SequenceId, string WaitStepId, string SignalId,
    bool Observed, bool Expected, string WriterSequenceId, string WriterStepId, TimeSpan? TimeRemaining, string? TimeoutStepId);

/// <summary>Each dependency is written by the next unit, with the last pointing back to First.</summary>
public sealed record MutualSignalWait(SignalWaitDependency First, SignalWaitDependency Second)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<SignalWaitDependency>? Additional { get; init; }
}
