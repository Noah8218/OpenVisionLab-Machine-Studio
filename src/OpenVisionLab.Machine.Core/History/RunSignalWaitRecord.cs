using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.History;

/// <summary>Dependencies in writer order observed in one fixed-step snapshot.</summary>
public sealed record RunSignalWaitRecord(long Tick, double SecondsSinceRunStart,
    RunSignalWaitDependency First, RunSignalWaitDependency Second)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RunSignalWaitDependency>? Additional { get; init; }

    public IReadOnlyList<RunSignalWaitDependency> Cycle()
    {
        RunSignalWaitDependency[] edges = [First, Second, .. Additional ?? []];
        var units = new HashSet<string>(StringComparer.Ordinal);
        var sequences = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < edges.Length; i++)
        {
            var edge = edges[i];
            if (edge is null || string.IsNullOrWhiteSpace(edge.UnitId) || !units.Add(edge.UnitId)
                || string.IsNullOrWhiteSpace(edge.SequenceId) || !sequences.Add(edge.SequenceId)
                || string.IsNullOrWhiteSpace(edge.SignalId) || edge.ObservedValue == edge.ExpectedValue
                || string.IsNullOrWhiteSpace(edge.WaitStepId) || string.IsNullOrWhiteSpace(edge.WriterStepId)
                || edge.WriterSequenceId != edges[(i + 1) % edges.Length]?.SequenceId) return [];
        }
        return edges;
    }
}

public sealed record RunSignalWaitDependency(string UnitId, string SequenceId, string WaitStepId, string SignalId,
    bool ObservedValue, bool ExpectedValue, string WriterSequenceId, string WriterStepId,
    double? RemainingSeconds, string? TimeoutStepId);
